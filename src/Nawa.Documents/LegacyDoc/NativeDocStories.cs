// GenOffice doc2docx sections/headers/notes/comments port. Apache-2.0; source-provenance.json.
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeDocImporter
{
    private sealed record Section(int Start, int End, XElement Properties);
    private sealed record AuxiliaryStory(string Kind, int Id, int Start, int End, XElement Properties);
    private sealed partial class Reader
    {
        private readonly List<Section> sections = [];
        private readonly List<AuxiliaryStory> auxiliaryStories = [];
        private void ReadSections()
        {
            var pair = TablePair(6);
            if (pair.Length == 0) { sections.Add(new(0, fib.Body, SectionProperties([]))); return; }
            if (pair.Length < 4 || (pair.Length - 4) % 16 != 0) throw Corrupt("The Word section table is malformed.");
            var count = (pair.Length - 4) / 16; if (count > 4096) throw Limit("The Word file has too many sections.");
            var raw = text.ToCharArray();
            for (var i = 0; i < count; i++)
            {
                var start = Int(U32(table, pair.Offset + i * 4), "section CP"); var end = Int(U32(table, pair.Offset + (i + 1) * 4), "section CP");
                // The last PlcSed sentinel can cover later stories; only intermediate
                // section boundaries split the body. This is also how MS-DOC producers
                // such as LibreOffice write a body with header/footer text.
                if (start < 0 || end < start || start > fib.Body || i == 0 && start != 0 || i < count - 1 && end > fib.Body || i == count - 1 && end < fib.Body) throw Corrupt("A Word section has invalid story bounds.");
                end = Math.Min(end, fib.Body);
                var address = U32(table, pair.Offset + (count + 1) * 4 + i * 12 + 2); byte[] props = [];
                if (address != uint.MaxValue) { var at = Int(address, "section properties"); Require(word, at, 2, "section properties"); var length = U16(word, at); Require(word, at + 2, length, "section properties"); props = word.AsSpan(at + 2, length).ToArray(); }
                sections.Add(new(start, end, SectionProperties(props)));
                if (end > 0 && raw[end - 1] == '\u000c') raw[end - 1] = '\r';
            }
            text = new string(raw); if (sections.Count == 0) sections.Add(new(0, fib.Body, SectionProperties([])));
        }
        private XElement SectionProperties(byte[] input)
        {
            var size = E("pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838));
            var margin = E("pgMar", new XAttribute(W + "top", 1440), new XAttribute(W + "right", 1440), new XAttribute(W + "bottom", 1440), new XAttribute(W + "left", 1440), new XAttribute(W + "header", 708), new XAttribute(W + "footer", 708), new XAttribute(W + "gutter", 0));
            var columns = E("cols", new XAttribute(W + "space", 708)); var columnWidths = new Dictionary<int, int>(); var columnSpaces = new Dictionary<int, int>();
            var borders = E("pgBorders"); var pageNumbers = E("pgNumType"); var grid = E("docGrid"); var title = false; var restart = false; int? pageStart = null; string? breakType = null; var even = true;
            foreach (var s in Sprms(input))
            {
                if (s.Data.Length == 0 || ((s.Code >> 10) & 7) != 4) continue; var op = s.Code & 0x1ff; var b = s.Data[0]; var u = s.Data.Length >= 2 ? U16(s.Data, 0) : b;
                switch (op)
                {
                    case 3: case 4: if (s.Data.Length >= 3) (op == 3 ? columnWidths : columnSpaces)[b] = U16(s.Data, 1); break;
                    case 5: even = b != 0; break; case 6: columns.SetAttributeValue(W + "sep", b == 0 ? "0" : "1"); break;
                    case 9: breakType = b switch { 0 => "continuous", 1 => "nextColumn", 3 => "evenPage", 4 => "oddPage", _ => "nextPage" }; break;
                    case 0x0a: title = b != 0; break; case 0x0b: if (u > 44) throw Limit("A legacy section has more than 45 text columns."); columns.SetAttributeValue(W + "num", u + 1); break;
                    case 0x0c: columns.SetAttributeValue(W + "space", u); break;
                    case 0x0e: pageNumbers.SetAttributeValue(W + "fmt", b switch { 1 => "upperRoman", 2 => "lowerRoman", 3 => "upperLetter", 4 => "lowerLetter", _ => "decimal" }); break;
                    case 0x11: restart = b != 0; break; case 0x1c: pageStart = u; break;
                    case 0x17: margin.SetAttributeValue(W + "header", u); break; case 0x18: margin.SetAttributeValue(W + "footer", u); break;
                    case 0x1d: size.SetAttributeValue(W + "orient", b == 0 ? "portrait" : "landscape"); break;
                    case 0x1f: size.SetAttributeValue(W + "w", Math.Clamp((int)u, 144, 31680)); break; case 0x20: size.SetAttributeValue(W + "h", Math.Clamp((int)u, 144, 31680)); break;
                    case 0x21: margin.SetAttributeValue(W + "left", u); break; case 0x22: margin.SetAttributeValue(W + "right", u); break;
                    case 0x23: margin.SetAttributeValue(W + "top", s.Data.Length >= 2 ? I16(s.Data, 0) : b); break; case 0x24: margin.SetAttributeValue(W + "bottom", s.Data.Length >= 2 ? I16(s.Data, 0) : b); break; case 0x25: margin.SetAttributeValue(W + "gutter", u); break;
                    case >= 0x2b and <= 0x2e: case >= 0x34 and <= 0x37:
                        var wide = op >= 0x34; var side = new[] { "top", "left", "bottom", "right" }[op - (wide ? 0x34 : 0x2b)]; var border = Border(side, s.Data, 0, wide); if (border is not null) { borders.Element(W + side)?.Remove(); borders.Add(border); } break;
                    case 0x2f: borders.SetAttributeValue(W + "offsetFrom", (u & 0x20) != 0 ? "page" : "text"); borders.SetAttributeValue(W + "zOrder", (u & 8) != 0 ? "back" : "front"); if ((u & 7) is 1 or 2) borders.SetAttributeValue(W + "display", (u & 7) == 1 ? "firstPage" : "notFirstPage"); break;
                    case 0x30: if (s.Data.Length >= 4) grid.SetAttributeValue(W + "charSpace", I32(s.Data, 0)); break;
                    case 0x31: grid.SetAttributeValue(W + "linePitch", u); break; case 0x32: grid.SetAttributeValue(W + "type", u switch { 1 => "linesAndChars", 2 => "lines", 3 => "snapToChars", _ => "default" }); break;
                }
            }
            if (!even && columnWidths.Count > 0)
            {
                columns.SetAttributeValue(W + "equalWidth", "0"); var count = (int?)columns.Attribute(W + "num") ?? columnWidths.Count;
                for (var i = 0; i < count; i++) columns.Add(E("col", new XAttribute(W + "w", columnWidths.GetValueOrDefault(i, 2400)), new XAttribute(W + "space", columnSpaces.GetValueOrDefault(i, (int?)columns.Attribute(W + "space") ?? 708))));
            }
            if (restart && pageStart is not null) pageNumbers.SetAttributeValue(W + "start", pageStart);
            return E("sectPr", breakType is not null ? V("type", breakType) : null, size, margin, borders.HasElements ? borders : null, pageNumbers.HasAttributes ? pageNumbers : null, columns, title ? E("titlePg") : null, grid.HasAttributes ? grid : null);
        }
        private void AttachSections(XElement body)
        {
            for (var i = 0; i < sections.Count; i++)
            {
                var section = sections[i]; var properties = new XElement(section.Properties); AttachHeaderFooters(properties, i);
                if (i == sections.Count - 1) body.Add(properties);
                else
                {
                    var last = body.Elements().LastOrDefault(x => x.Annotation<CpRange>() is { } range && range.End <= section.End);
                    if (last is not null && last.Name == W + "p") { var ppr = last.Element(W + "pPr"); if (ppr is null) { ppr = E("pPr"); last.AddFirst(ppr); } ppr.Add(properties); }
                    else { var paragraph = E("p", E("pPr", properties)); if (last is not null) last.AddAfterSelf(paragraph); else body.AddFirst(paragraph); }
                }
            }
        }
        private void AttachHeaderFooters(XElement section, int index)
        {
            var cps = Bytes(11); if (cps.Length == 0) { if (fib.Stories[2] > 0) Warn("Header/footer text has no story directory and could not be positioned."); return; }
            if (cps.Length % 4 != 0) throw Corrupt("The header/footer story directory is malformed.");
            var start = fib.Start(2); var limit = fib.Stories[2]; var variants = new[] { ("header", "even"), ("header", "default"), ("footer", "even"), ("footer", "default"), ("header", "first"), ("footer", "first") };
            var added = new List<XElement>();
            for (var v = 0; v < 6; v++)
            {
                var at = (6 + index * 6 + v) * 4; if (at + 8 > cps.Length) continue; var from = Int(U32(cps, at), "header CP"); var to = Int(U32(cps, at + 4), "header CP");
                if (from > to || to > limit) throw Corrupt("A header/footer story has invalid text bounds."); if (from == to) continue; var (kind, type) = variants[v];
                // Word stories include a guard paragraph after their final ordinary paragraph.
                var end = start + to; if (end > start + from && text[end - 1] == '\r') end--;
                var old = currentPart; currentPart = $"word/{kind}-legacy-{index}-{v}.xml";
                var xml = E(kind == "header" ? "hdr" : "ftr", BuildStory(start + from, end)); package.SetXml(currentPart, new XDocument(xml));
                package.AddContentType(currentPart, "application/vnd.openxmlformats-officedocument.wordprocessingml." + kind + "+xml");
                var part = currentPart; currentPart = old; var id = Relation(kind, part["word/".Length..]); added.Add(E(kind + "Reference", new XAttribute(W + "type", type), new XAttribute(R + "id", id)));
            }
            section.AddFirst(added.OrderBy(x => x.Name.LocalName == "headerReference" ? 0 : 1));
        }
        private void ReadNotes()
        {
            foreach (var (kind, story, referenceIndex, textIndex) in new[] { ("footnote", 1, 2, 3), ("endnote", 4, 46, 47) })
            {
                var refs = Bytes(referenceIndex); var texts = Bytes(textIndex); if (refs.Length == 0 || texts.Length == 0) { if (fib.Stories[story] != 0) Warn("Some " + kind + " text has no reference directory and could not be anchored."); continue; }
                if (refs.Length < 10 || (refs.Length - 4) % 6 != 0) throw Corrupt("The " + kind + " directory is malformed."); var count = (refs.Length - 4) / 6;
                if (texts.Length != (count + 2) * 4 || count > 20_000) throw Corrupt("The " + kind + " text directory has an invalid size.");
                for (var i = 0; i < count; i++)
                {
                    var reference = Int(U32(refs, i * 4), "note reference"); var custom = U16(refs, (count + 1) * 4 + i * 2) == 0;
                    var from = Int(U32(texts, i * 4), "note CP"); var end = Int(U32(texts, (i + 1) * 4), "note CP");
                    if (reference >= fib.Body || end < from || end > fib.Stories[story]) throw Corrupt("A legacy note points outside its story.");
                    var id = i + 1; var mark = E(kind + "Reference", new XAttribute(W + "id", id)); if (custom) mark.SetAttributeValue(W + "customMarkFollows", "1"); specialRuns[reference] = mark;
                    from += fib.Start(story); end += fib.Start(story);
                    if (!custom) { var self = text.IndexOf('\u0002', from, end - from); if (self >= 0) specialRuns[self] = E(kind + "Ref"); }
                    auxiliaryStories.Add(new(kind, id, from, end, E(kind, new XAttribute(W + "id", id))));
                }
            }
        }
        private (List<string> Text, List<byte[]> Extra) Sttb(int index)
        {
            var bytes = Bytes(index); var strings = new List<string>(); var extras = new List<byte[]>(); if (bytes.Length < 4) return (strings, extras);
            var wide = U16(bytes, 0) == 0xffff; var at = wide ? 2 : 0; Require(bytes, at, 4, "string table"); var count = U16(bytes, at); var extra = U16(bytes, at + 2); at += 4;
            if (count > 20_000) throw Limit("A legacy Word string table has too many records.");
            for (var i = 0; i < count; i++)
            {
                Require(bytes, at, wide ? 2 : 1, "string length"); var n = wide ? U16(bytes, at) : bytes[at]; at += wide ? 2 : 1; var length = n * (wide ? 2 : 1); Require(bytes, at, length + extra, "string record");
                strings.Add(XmlSafe((wide ? Encoding.Unicode : Encoding.Latin1).GetString(bytes, at, length))); at += length; extras.Add(bytes.AsSpan(at, extra).ToArray()); at += extra;
            }
            return (strings, extras);
        }
        private void ReadComments()
        {
            var refs = Bytes(4); var texts = Bytes(5); if (refs.Length == 0 || texts.Length == 0) { if (fib.Stories[3] > 0) Warn("Some annotation text has no reference directory and could not be anchored."); return; }
            if (refs.Length < 4 || (refs.Length - 4) % 34 != 0) throw Corrupt("The legacy comment directory is malformed."); var count = (refs.Length - 4) / 34;
            if (texts.Length != (count + 2) * 4 || count > 20_000) throw Corrupt("The comment text directory has an invalid size.");
            var authors = Sttb(51).Text; var tags = Sttb(37).Extra.Select(x => x.Length >= 6 ? I32(x, 2) : -1).ToList(); var bkf = Bytes(42); var bkl = Bytes(43); var dates = Bytes(112);
            for (var i = 0; i < count; i++)
            {
                var reference = Int(U32(refs, i * 4), "comment reference"); var baseAt = (count + 1) * 4 + i * 30; var authorId = U16(refs, baseAt + 20); var tag = I32(refs, baseAt + 26);
                var initialCount = Math.Min((int)U16(refs, baseAt), 9); var initials = XmlSafe(Encoding.Unicode.GetString(refs, baseAt + 2, initialCount * 2));
                var from = Int(U32(texts, i * 4), "comment CP"); var end = Int(U32(texts, (i + 1) * 4), "comment CP");
                if (end < from || end > fib.Stories[3]) throw Corrupt("A legacy comment has invalid text bounds.");
                var comment = E("comment", new XAttribute(W + "id", i), new XAttribute(W + "author", authorId < authors.Count ? authors[authorId] : ""), new XAttribute(W + "initials", initials));
                if (dates.Length == count * 18)
                {
                    var date = U32(dates, i * 18); try { var d = new DateTime(1900 + (int)((date >> 20) & 511), (int)((date >> 16) & 15), (int)((date >> 11) & 31), (int)((date >> 6) & 31), (int)(date & 63), 0, DateTimeKind.Utc); comment.SetAttributeValue(W + "date", d.ToString("s", CultureInfo.InvariantCulture) + "Z"); } catch (ArgumentOutOfRangeException) { }
                }
                auxiliaryStories.Add(new("comment", i, fib.Start(3) + from, fib.Start(3) + end, comment));
                if (reference < fib.Body) specialRuns[reference] = E("commentReference", new XAttribute(W + "id", i)); else Warn("A comment anchored outside the body retains its text, but its old annotation location could not be mapped.");
                if (tag != -1 && bkf.Length >= 12 && (bkf.Length - 4) % 8 == 0 && bkl.Length >= 8)
                {
                    var n = (bkf.Length - 4) / 8; var item = tags.Count > 0 ? tags.IndexOf(tag) : i;
                    if (item >= 0 && item < n)
                    {
                        var rightIndex = U16(bkf, (n + 1) * 4 + item * 4); var a = Int(U32(bkf, item * 4), "annotation CP");
                        if (rightIndex * 4 + 4 <= bkl.Length) { var b = Int(U32(bkl, rightIndex * 4), "annotation CP"); if (a < b && b <= fib.Body) { AddMark(beforeMarks, a, E("commentRangeStart", new XAttribute(W + "id", i))); AddMark(afterMarks, b, E("commentRangeEnd", new XAttribute(W + "id", i))); } }
                    }
                }
            }
        }
        private static void AddMark(Dictionary<int, List<XElement>> marks, int cp, XElement mark)
        { if (!marks.TryGetValue(cp, out var list)) marks[cp] = list = []; list.Add(mark); }
        private void WriteAuxiliaryStories()
        {
            foreach (var group in auxiliaryStories.GroupBy(x => x.Kind))
            {
                var old = currentPart; currentPart = "word/" + group.Key + "s.xml"; var xml = E(group.Key + "s");
                if (group.Key is "footnote" or "endnote")
                {
                    xml.Add(E(group.Key, new XAttribute(W + "type", "separator"), new XAttribute(W + "id", -1), E("p", E("r", E("separator")))));
                    xml.Add(E(group.Key, new XAttribute(W + "type", "continuationSeparator"), new XAttribute(W + "id", 0), E("p", E("r", E("continuationSeparator")))));
                }
                foreach (var item in group) { var node = new XElement(item.Properties); node.Add(BuildStory(item.Start, item.End)); xml.Add(node); }
                package.SetXml(currentPart, new XDocument(xml)); package.AddContentType(currentPart, "application/vnd.openxmlformats-officedocument.wordprocessingml." + group.Key + "s+xml"); currentPart = old; EnsureRelation(group.Key + "s", group.Key + "s.xml");
            }
        }
    }
}
