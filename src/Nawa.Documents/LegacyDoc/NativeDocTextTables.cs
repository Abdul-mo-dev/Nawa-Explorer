// Native port of GenOffice doc2docx text/tables/resolve. Apache-2.0; see source-provenance.json.
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeDocImporter
{
    private sealed record Unit(int Start, int End, int TextEnd, FormatRun? Format, int Depth, bool CellEnd, bool RowEnd);
    private sealed record CpRange(int Start, int End);
    private sealed class TableRow(List<List<XElement>> cells, byte[] sprms)
    {
        public List<List<XElement>> Cells = cells;
        public byte[] Sprms = sprms;
        public int[] Boundaries = [];
        public List<Props> CellProperties = [];
        public Props RowProperties = new(), TableProperties = new();
        public HashSet<int> HorizontalContinuations = [];
    }
    private sealed partial class Reader
    {
        private readonly Dictionary<int, XElement> specialRuns = [];
        private readonly Dictionary<int, List<XElement>> beforeMarks = [], afterMarks = [];
        private int outputParagraphs;
        private List<XElement> BuildStory(int start, int end)
        {
            if (start < 0 || end < start || end > text.Length) throw Corrupt("A Word story has invalid text bounds.");
            var units = Units(start, end); var output = new List<XElement>(); var at = 0; var fields = new List<bool>();
            while (at < units.Count)
            {
                if (units[at].Depth > 0) output.Add(BuildTable(units, ref at, units[at].Depth, fields));
                else output.Add(Paragraph(units[at++], fields));
            }
            if (fields.Count != 0) Warn("One legacy field was incomplete; its available result and instruction are preserved for review.");
            if (output.Count == 0) output.Add(E("p")); return output;
        }
        private List<Unit> Units(int start, int end)
        {
            var result = new List<Unit>(); var from = start;
            for (var cp = start; cp < end; cp++)
            {
                if ((cp & 16383) == 0) ct.ThrowIfCancellationRequested();
                if (text[cp] is not '\r' and not '\u0007') continue;
                Add(cp, cp + 1); from = cp + 1;
            }
            if (from < end) Add(end, end);
            void Add(int stop, int after)
            {
                if (result.Count > 100_000) throw Limit("A Word story exceeds 100,000 paragraph/cell units.");
                var format = ParagraphAt(Math.Min(stop, text.Length - 1)); var depth = 0; var cell = stop < end && text[stop] == '\u0007'; var row = false; var inside = false;
                foreach (var s in Sprms(format?.Sprms ?? []))
                {
                    if (s.Data.Length == 0) continue;
                    switch (s.Code)
                    {
                        case 0x2416: inside = s.Data[0] != 0; break;
                        case 0x2417: row = s.Data[0] != 0; break;
                        case 0x6649: if (s.Data.Length >= 4) depth = I32(s.Data, 0); break;
                        case 0x664a: if (s.Data.Length >= 4) depth += I32(s.Data, 0); break;
                        case 0x244b: cell |= s.Data[0] != 0; break;
                        case 0x244c: row |= s.Data[0] != 0; break;
                    }
                }
                if (depth == 0 && (inside || cell || row)) depth = 1;
                if (depth is < 0 or > 16) throw Limit("Nested legacy tables exceed 16 levels.");
                result.Add(new(from, after, stop, format, depth, cell, row));
            }
            return result;
        }
        private XElement Paragraph(Unit unit, List<bool> fields)
        {
            if (++outputParagraphs > 100_000) throw Limit("The imported Word document exceeds 100,000 paragraphs."); Step();
            var style = unit.Format?.Style ?? 0; var props = Resolve(style).P.Copy();
            if (styles.TryGetValue(style, out var defined) && defined.Kind == "paragraph") props.Set("pStyle", StyleId(style));
            AddNumbering(props, unit.Format?.Sprms ?? []); ApplyParagraph(props, unit.Format?.Sprms ?? []);
            var markProps = CharacterProps(style, CharacterAt(Math.Min(unit.TextEnd, text.Length - 1)));
            props.Items["rPr"] = markProps.Xml("rPr"); var paragraph = E("p", props.Xml("pPr")); paragraph.AddAnnotation(new CpRange(unit.Start, unit.End));
            var buffer = new StringBuilder(); FormatRun? bufferedFormat = null; bool instruction = false; var firstBuffer = true;
            void Flush()
            {
                if (buffer.Length == 0) return; var value = XmlSafe(buffer.ToString()); buffer.Clear(); if (value.Length == 0) return;
                paragraph.Add(E("r", CharacterProps(style, bufferedFormat).Xml("rPr"), E(instruction ? "instrText" : "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));
            }
            for (var cp = unit.Start; cp < unit.TextEnd; cp++)
            {
                if ((cp & 16383) == 0) ct.ThrowIfCancellationRequested(); var ch = text[cp]; var formatting = CharacterAt(cp); var isInstruction = fields.Count > 0 && fields[^1];
                if (firstBuffer || !ReferenceEquals(formatting, bufferedFormat) || instruction != isInstruction) { Flush(); bufferedFormat = formatting; instruction = isInstruction; firstBuffer = false; }
                if (beforeMarks.TryGetValue(cp, out var before)) { Flush(); paragraph.Add(before.Select(x => new XElement(x))); }
                if (specialRuns.TryGetValue(cp, out var mark)) { Flush(); paragraph.Add(E("r", CharacterProps(style, formatting).Xml("rPr"), new XElement(mark))); if (ch is not '\u0002' and not '\u0005') buffer.Append(ch); }
                else if (images.TryGetValue(cp, out var image)) { Flush(); paragraph.Add(ImageRun(image)); }
                else if (floating.TryGetValue(cp, out var drawings)) { Flush(); foreach (var drawing in drawings) paragraph.Add(DrawingRun(drawing)); if (ch >= 32) buffer.Append(ch); }
                else switch (ch)
                {
                    case '\u0013': Flush(); if (fields.Count >= 64) throw Limit("Legacy fields exceed 64 nesting levels."); fields.Add(true); paragraph.Add(E("r", E("fldChar", new XAttribute(W + "fldCharType", "begin"), new XAttribute(W + "dirty", "false")))); break;
                    case '\u0014': Flush(); if (fields.Count > 0) fields[^1] = false; paragraph.Add(E("r", E("fldChar", new XAttribute(W + "fldCharType", "separate")))); break;
                    case '\u0015': Flush(); if (fields.Count > 0) fields.RemoveAt(fields.Count - 1); paragraph.Add(E("r", E("fldChar", new XAttribute(W + "fldCharType", "end")))); break;
                    case '\t': Flush(); paragraph.Add(E("r", CharacterProps(style, formatting).Xml("rPr"), E("tab"))); break;
                    case '\u000b': case '\n': Flush(); paragraph.Add(E("r", E("br"))); break;
                    case '\u000c': Flush(); paragraph.Add(E("r", E("br", new XAttribute(W + "type", "page")))); break;
                    case '\u001e': Flush(); paragraph.Add(E("r", CharacterProps(style, formatting).Xml("rPr"), E("noBreakHyphen"))); break;
                    case '\u001f': Flush(); paragraph.Add(E("r", CharacterProps(style, formatting).Xml("rPr"), E("softHyphen"))); break;
                    case '\u0001': Warn("An embedded object without a supported picture representation was omitted. Its original binary source is unchanged."); break;
                    case '\u0008': break; // OfficeArt floating anchor, emitted by the drawing map above.
                    default: if (ch >= 32) buffer.Append(ch); break;
                }
                if (afterMarks.TryGetValue(cp + 1, out var after)) { Flush(); paragraph.Add(after.Select(x => new XElement(x))); }
            }
            Flush();
            // Empty anchors at the final paragraph mark still belong to this paragraph.
            if (beforeMarks.TryGetValue(unit.TextEnd, out var finalBefore)) paragraph.Add(finalBefore.Select(x => new XElement(x)));
            if (unit.TextEnd == unit.Start && afterMarks.TryGetValue(unit.TextEnd, out var finalAfter)) paragraph.Add(finalAfter.Select(x => new XElement(x)));
            return paragraph;
        }
        private XElement BuildTable(List<Unit> units, ref int at, int level, List<bool> fields)
        {
            var rows = new List<TableRow>(); var cells = new List<List<XElement>>(); var cell = new List<XElement>(); var start = units[at].Start; var last = start;
            byte[] lastSprms = [];
            void EndCell() { if (cell.Count == 0 || cell[^1].Name != W + "p") cell.Add(E("p")); cells.Add(cell); cell = []; }
            void EndRow(byte[] sprms)
            {
                if (cell.Count > 0) EndCell(); if (cells.Count == 0) EndCell();
                if (cells.Count > 63 || rows.Count >= 10_000) throw Limit("A legacy table exceeds its row/cell limits.");
                var row = new TableRow(cells, sprms); ParseTableRow(row); rows.Add(row); cells = [];
            }
            while (at < units.Count && units[at].Depth >= level)
            {
                var unit = units[at]; last = unit.End;
                if (unit.Depth > level) { cell.Add(BuildTable(units, ref at, unit.Depth, fields)); continue; }
                at++; lastSprms = unit.Format?.Sprms ?? [];
                if (!unit.RowEnd || unit.TextEnd > unit.Start) cell.Add(Paragraph(unit, fields));
                if (unit.RowEnd) EndRow(lastSprms);
                else if (unit.CellEnd) EndCell();
            }
            if (cell.Count > 0 || cells.Count > 0) { Warn("A legacy table has no final row marker; its available cells were retained."); EndRow(lastSprms); }
            var edges = rows.SelectMany(x => x.Boundaries).Distinct().Order().ToArray();
            if (edges.Length < 2 || edges.Length > 256) throw Corrupt("The legacy table grid is empty or exceeds 255 columns.");
            var first = rows[0]; var tblPr = E("tblPr");
            if (!first.TableProperties.Items.ContainsKey("tblW")) first.TableProperties.Items["tblW"] = E("tblW", new XAttribute(W + "w", edges[^1] - edges[0]), new XAttribute(W + "type", "dxa"));
            if (!first.TableProperties.Items.ContainsKey("tblLayout")) first.TableProperties.Items["tblLayout"] = E("tblLayout", new XAttribute(W + "type", "fixed"));
            foreach (var key in new[] { "tblStyle", "tblpPr", "tblOverlap", "bidiVisual", "tblW", "jc", "tblCellSpacing", "tblInd", "tblBorders", "shd", "tblLayout", "tblCellMar" }) if (first.TableProperties.Items.TryGetValue(key, out var p)) tblPr.Add(new XElement(p));
            var tbl = E("tbl", tblPr, E("tblGrid", Enumerable.Range(0, edges.Length - 1).Select(i => E("gridCol", new XAttribute(W + "w", edges[i + 1] - edges[i])))));
            foreach (var row in rows)
            {
                var rowOrder = new[] { "gridBefore", "gridAfter", "wBefore", "wAfter", "cantSplit", "trHeight", "tblHeader", "tblCellSpacing", "jc", "hidden" };
                var trPr = E("trPr", row.RowProperties.Items.OrderBy(x => Array.IndexOf(rowOrder, x.Key)).Select(x => new XElement(x.Value)));
                var before = Array.IndexOf(edges, row.Boundaries[0]); if (before > 0) trPr.AddFirst(V("gridBefore", before));
                var after = edges.Length - 1 - Array.IndexOf(edges, row.Boundaries[^1]); if (after > 0) trPr.AddFirst(V("gridAfter", after));
                var tr = E("tr", trPr); XElement? previousCell = null;
                for (var i = 0; i < row.Cells.Count; i++)
                {
                    var span = Array.IndexOf(edges, row.Boundaries[i + 1]) - Array.IndexOf(edges, row.Boundaries[i]); var width = row.Boundaries[i + 1] - row.Boundaries[i];
                    if (row.HorizontalContinuations.Contains(i) && previousCell is not null)
                    {
                        var pr = previousCell.Element(W + "tcPr")!; var oldSpan = (int?)pr.Element(W + "gridSpan")?.Attribute(W + "val") ?? 1; pr.Element(W + "gridSpan")?.Remove(); pr.Element(W + "tcW")!.AddAfterSelf(V("gridSpan", oldSpan + span));
                        pr.Element(W + "tcW")!.SetAttributeValue(W + "w", ((int?)pr.Element(W + "tcW")!.Attribute(W + "w") ?? 0) + width);
                        previousCell.Add(row.Cells[i].Where(x => x.Value.Length > 0)); continue;
                    }
                    var props = row.CellProperties[i]; var tcPr = E("tcPr", E("tcW", new XAttribute(W + "w", width), new XAttribute(W + "type", "dxa")), span > 1 ? V("gridSpan", span) : null);
                    foreach (var key in new[] { "vMerge", "tcBorders", "shd", "noWrap", "tcMar", "textDirection", "tcFitText", "vAlign", "hideMark" }) if (props.Items.TryGetValue(key, out var p)) tcPr.Add(new XElement(p));
                    previousCell = E("tc", tcPr, row.Cells[i]); tr.Add(previousCell);
                }
                tbl.Add(tr);
            }
            tbl.AddAnnotation(new CpRange(start, last)); return tbl;
        }
        private void ParseTableRow(TableRow row)
        {
            byte[]? definition = null; var parsed = Sprms(row.Sprms).ToList(); foreach (var s in parsed) if (s.Code == 0xd608) definition = s.Data;
            var actualCells = row.Cells.Count;
            if (definition is null)
            {
                Warn("A legacy table row has no cell-width definition; equal editable columns were used.");
                row.Boundaries = Enumerable.Range(0, actualCells + 1).Select(i => i * 2400).ToArray();
                row.CellProperties = Enumerable.Range(0, actualCells).Select(_ => new Props()).ToList();
            }
            else
            {
                if (definition.Length < 1 || definition[0] is < 1 or > 63) throw Corrupt("A legacy table row has an invalid cell count."); var count = definition[0]; var tc = 1 + (count + 1) * 2;
                Require(definition, 0, tc, "table cell boundaries"); row.Boundaries = Enumerable.Range(0, count + 1).Select(i => (int)I16(definition, 1 + i * 2)).ToArray();
                if (row.Boundaries.Zip(row.Boundaries.Skip(1)).Any(x => x.First >= x.Second)) throw Corrupt("The legacy table has non-increasing cell boundaries.");
                while (row.Cells.Count < count) row.Cells.Add([E("p")]);
                if (row.Cells.Count > count) { Warn("A legacy table had extra content cells; their paragraphs were retained in its last physical cell."); foreach (var extra in row.Cells.Skip(count)) row.Cells[count - 1].AddRange(extra); row.Cells.RemoveRange(count, row.Cells.Count - count); }
                for (var i = 0; i < count; i++)
                {
                    var p = new Props(); var where = tc + i * 20;
                    if (where + 20 <= definition.Length)
                    {
                        var flags = U16(definition, where); if ((flags & 2) != 0) row.HorizontalContinuations.Add(i);
                        if ((flags & 0x40) != 0) p.Set("vMerge", "restart"); else if ((flags & 0x20) != 0) p.Set("vMerge", "continue");
                        var align = (flags >> 7) & 3; if (align is 1 or 2) p.Set("vAlign", align == 1 ? "center" : "bottom");
                        if ((flags & 4) != 0) p.Set("textDirection", (flags & 8) != 0 ? "btLr" : "tbRl");
                        for (var b = 0; b < 4; b++) AddBorder(p, "tcBorders", new[] { "top", "left", "bottom", "right" }[b], definition, where + 4 + b * 4, false);
                    }
                    row.CellProperties.Add(p);
                }
            }
            row.TableProperties.Items["tblCellMar"] = E("tblCellMar", E("left", new XAttribute(W + "w", 108), new XAttribute(W + "type", "dxa")), E("right", new XAttribute(W + "w", 108), new XAttribute(W + "type", "dxa")));
            foreach (var s in parsed)
            {
                if (((s.Code >> 10) & 7) != 5 || s.Data.Length == 0) continue;
                var op = s.Code & 0x1ff; var bytes = s.Data; var val = bytes.Length >= 2 ? I16(bytes, 0) : bytes[0];
                switch (op)
                {
                    case 0: row.TableProperties.Set("jc", val switch { 1 => "center", 2 => "right", _ => "left" }); break;
                    case 2: foreach (var side in new[] { "left", "right" }) row.TableProperties.Items["tblCellMar"].Element(W + side)!.SetAttributeValue(W + "w", Math.Max(0, (int)val)); break;
                    case 3: row.RowProperties.Set("cantSplit", val == 0 ? "off" : "on"); break;
                    case 4: row.RowProperties.Set("tblHeader", val == 0 ? "off" : "on"); break;
                    case 7: row.RowProperties.Items["trHeight"] = E("trHeight", new XAttribute(W + "val", Math.Abs((int)val)), new XAttribute(W + "hRule", val < 0 ? "exact" : "atLeast")); break;
                    case 5: case 0x13:
                        for (var side = 0; side < 6; side++) AddBorder(row.TableProperties, "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }[side], bytes, side * (op == 5 ? 4 : 8), op != 5);
                        break;
                    case 9:
                        for (var i = 0; i < row.Cells.Count; i++) { var shade = Shading(bytes, i * 2, false); if (shade is not null) row.CellProperties[i].Items["shd"] = shade; } break;
                    case 0x12: case 0x16: case 0x0c: case 0x70: case 0x71: case 0x72:
                        var start = op is 0x16 or 0x71 ? 22 : op is 0x0c or 0x72 ? 44 : 0;
                        for (var i = start; i < row.Cells.Count; i++) { var shade = Shading(bytes, (i - start) * 10, true); if (shade is not null) row.CellProperties[i].Items["shd"] = shade; } break;
                    case 0x2c:
                        if (bytes.Length >= 3) for (var i = (int)bytes[0]; i < Math.Min(bytes[1], row.Cells.Count); i++) row.CellProperties[i].Set("vAlign", bytes[2] switch { 1 => "center", 2 => "bottom", _ => "top" }); break;
                    case 0x2d: case 0x2e:
                        if (bytes.Length >= 12) for (var i = (int)bytes[0]; i < Math.Min(bytes[1], row.Cells.Count); i += op == 0x2e ? 2 : 1) { var shade = Shading(bytes, 2, true); if (shade is not null) row.CellProperties[i].Items["shd"] = shade; } break;
                    case 0x60: var tableShade = Shading(bytes, 0, true); if (tableShade is not null) row.TableProperties.Items["shd"] = tableShade; break;
                    case 0x20: case 0x2f:
                        if (bytes.Length >= (op == 0x20 ? 7 : 11)) for (var i = (int)bytes[0]; i < Math.Min(bytes[1], row.Cells.Count); i++) for (var b = 0; b < 4; b++) if ((bytes[2] & (1 << b)) != 0) AddBorder(row.CellProperties[i], "tcBorders", new[] { "top", "left", "bottom", "right" }[b], bytes, 3, op == 0x2f); break;
                    case 0x32: case 0x34:
                        if (bytes.Length >= 6) for (var i = op == 0x34 ? 0 : bytes[0]; i < (op == 0x34 ? row.Cells.Count : Math.Min(bytes[1], row.Cells.Count)); i++)
                        {
                            var p = row.CellProperties[i]; if (!p.Items.TryGetValue("tcMar", out var margin)) p.Items["tcMar"] = margin = E("tcMar");
                            for (var side = 0; side < 4; side++) if ((bytes[2] & (1 << side)) != 0) { var name = new[] { "top", "left", "bottom", "right" }[side]; margin.Element(W + name)?.Remove(); margin.Add(E(name, new XAttribute(W + "w", Math.Max(0, (int)I16(bytes, 4))), new XAttribute(W + "type", "dxa"))); }
                        }
                        break;
                }
            }
        }
    }
}
