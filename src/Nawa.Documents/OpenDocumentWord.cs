using System.Globalization;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class OpenDocumentImporter
{
    private static byte[] ConvertWord(Context context, string title) => new WordBuilder(context, title).Build();
    private sealed class WordBuilder
    {
        private readonly Context context; private readonly ArchivePackage package; private readonly XDocument document;
        private readonly XElement body, numbering = new(W + "numbering"); private int imageId, linkId, listId;
        private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing", Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
        internal WordBuilder(Context ctx, string title)
        {
            context = ctx; package = new(new WordDocumentFormat().Create(title, "")); document = package.Xml("word/document.xml"); body = document.Root!.Element(W + "body")!; body.RemoveNodes();
        }
        internal byte[] Build()
        {
            body.Add(Blocks(context.Body)); if (!body.HasElements || body.Elements().Last().Name == W + "tbl") body.Add(new XElement(W + "p")); body.Add(Section());
            package.SetXml("word/document.xml", document);
            if (listId > 0) { numbering.ReplaceNodes(numbering.Elements(W + "abstractNum").Concat(numbering.Elements(W + "num")).ToArray()); package.SetXml("word/numbering.xml", new(numbering)); package.AddRelationship("word/document.xml", "rOdfNumbering", R.NamespaceName + "/numbering", "numbering.xml"); package.AddContentType("word/numbering.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml"); }
            return package.Build();
        }
        private IEnumerable<XElement> Blocks(XElement container, int? number = null, int depth = 0)
        {
            if (depth > 32) throw new InvalidDataException("The document list/section nesting exceeds 32 levels.");
            foreach (var element in container.Elements())
            {
                context.CheckBlock();
                if (element.Name == T + "p" || element.Name == T + "h") yield return Paragraph(element, number, depth);
                else if (element.Name == T + "list")
                {
                    var num = number ?? AddNumbering((string?)element.Attribute(T + "style-name"));
                    foreach (var item in element.Elements()) foreach (var child in Blocks(item, item.Name == T + "list-header" ? null : num, number is null ? 0 : depth + 1)) yield return child;
                }
                else if (element.Name == Tb + "table") yield return Table(element);
                else if (element.Name == T + "section") { if ((string?)element.Attribute(T + "display") != "none") foreach (var child in Blocks(element, number, depth)) yield return child; }
                else if (element.Name == D + "frame")
                {
                    if (element.Descendants(D + "image").Any()) { var drawing = Drawing(element); if (drawing is not null) yield return new XElement(W + "p", new XElement(W + "r", drawing)); }
                    else if (element.Descendants(D + "text-box").FirstOrDefault() is { } textBox) { context.Drop("frame positioning"); foreach (var child in Blocks(textBox, number, depth)) yield return child; }
                    else context.Drop("shapes and embedded objects");
                }
                else if (element.Name.Namespace == T && element.Name.LocalName.EndsWith("index", StringComparison.Ordinal) || element.Name == T + "table-of-content")
                {
                    if (element.Element(T + "index-body") is { } cached) { context.Drop("live indexes (cached text retained)"); foreach (var child in Blocks(cached)) yield return child; } else context.Drop("unavailable indexes");
                }
                else if (element.Name == O + "annotation") context.Drop("comments");
                else if (element.Name == T + "tracked-changes") context.Drop("tracked changes");
                else if (element.Name.Namespace == T && element.Name.LocalName is "sequence-decls" or "soft-page-break" or "variable-decls" or "user-field-decls") { }
                else context.Drop("unsupported document blocks");
            }
        }
        private XElement Paragraph(XElement source, int? number = null, int depth = 0)
        {
            var paragraph = new XElement(W + "p"); var properties = new XElement(W + "pPr"); var style = context.Properties((string?)source.Attribute(T + "style-name"), "paragraph-properties", "paragraph");
            if (source.Name == T + "h") { var heading = Math.Clamp((int?)source.Attribute(T + "outline-level") ?? 1, 1, 6); properties.Add(new XElement(W + "outlineLvl", new XAttribute(W + "val", heading - 1))); }
            if (number.HasValue) properties.Add(new XElement(W + "numPr", new XElement(W + "ilvl", new XAttribute(W + "val", Math.Clamp(depth, 0, 8))), new XElement(W + "numId", new XAttribute(W + "val", number.Value))));
            var alignment = Property(style, F + "text-align"); if (alignment is "left" or "start" or "center" or "right" or "end" or "justify") properties.Add(new XElement(W + "jc", new XAttribute(W + "val", alignment switch { "start" => "left", "end" => "right", "justify" => "both", _ => alignment })));
            if (Property(style, S + "writing-mode") is "rl-tb" or "rl") properties.Add(new XElement(W + "bidi"));
            if (Property(style, F + "break-before") == "page") properties.Add(new XElement(W + "pageBreakBefore"));
            if (Property(style, F + "keep-with-next") == "always") properties.Add(new XElement(W + "keepNext"));
            var spacing = new XElement(W + "spacing"); foreach (var (sourceKey, key) in new[] { ("margin-top", "before"), ("margin-bottom", "after") }) if (Length(Property(style, F + sourceKey)) is { } amount) spacing.SetAttributeValue(W + key, Math.Max(0, Twips(amount)));
            var lineHeight = Property(style, F + "line-height");
            if (lineHeight?.EndsWith('%') == true && double.TryParse(lineHeight[..^1], CultureInfo.InvariantCulture, out var percentage) && percentage is > 0 and < 2000) { spacing.SetAttributeValue(W + "line", (long)Math.Round(percentage * 2.4)); spacing.SetAttributeValue(W + "lineRule", "auto"); }
            else if (Length(lineHeight) is { } line && line > 0) { spacing.SetAttributeValue(W + "line", Twips(line)); spacing.SetAttributeValue(W + "lineRule", "atLeast"); }
            if (spacing.HasAttributes) properties.Add(spacing);
            var indentation = new XElement(W + "ind"); foreach (var (sourceKey, key) in new[] { ("margin-left", "left"), ("margin-right", "right") }) if (Length(Property(style, F + sourceKey)) is { } amount) indentation.SetAttributeValue(W + key, Twips(amount));
            if (Length(Property(style, F + "text-indent")) is { } first) indentation.SetAttributeValue(W + (first < 0 ? "hanging" : "firstLine"), Math.Abs(Twips(first))); if (indentation.HasAttributes) properties.Add(indentation);
            SortProperties(properties, "pStyle keepNext keepLines pageBreakBefore numPr bidi spacing ind jc outlineLvl"); if (properties.HasElements) paragraph.Add(properties);
            foreach (var run in context.Runs(source))
            {
                if (run.Image is not null) { if (Drawing(run.Image) is { } drawing) paragraph.Add(new XElement(W + "r", drawing)); continue; }
                var content = Run(run, source.Name == T + "h");
                if (run.Link is not null)
                {
                    var id = "rOdfLink" + ++linkId; ExternalRelationship("word/document.xml", id, "hyperlink", run.Link); paragraph.Add(new XElement(W + "hyperlink", new XAttribute(R + "id", id), content));
                }
                else paragraph.Add(content);
            }
            return paragraph;
        }
        private static XElement Run(Inline source, bool heading)
        {
            var properties = new XElement(W + "rPr"); var style = source.Style;
            var bold = Property(style, F + "font-weight"); if (bold is not null || heading) properties.Add(new XElement(W + "b", new XAttribute(W + "val", bold is "bold" or "700" or "800" or "900" || bold is null && heading ? "1" : "0")));
            var italic = Property(style, F + "font-style"); if (italic is not null) properties.Add(new XElement(W + "i", new XAttribute(W + "val", italic is "italic" or "oblique" ? "1" : "0")));
            var underline = Property(style, S + "text-underline-style") ?? Property(style, S + "text-underline-type"); if (underline is not null) properties.Add(new XElement(W + "u", new XAttribute(W + "val", underline == "none" ? "none" : Property(style, S + "text-underline-type") == "double" ? "double" : "single")));
            var strike = Property(style, S + "text-line-through-style") ?? Property(style, S + "text-line-through-type"); if (strike is not null) properties.Add(new XElement(W + "strike", new XAttribute(W + "val", strike == "none" ? "0" : "1")));
            if (Length(Property(style, F + "font-size")) is { } size && size > 0) { var halfPoints = Math.Clamp((int)Math.Round(size / 6350d), 2, 800); properties.Add(new XElement(W + "sz", new XAttribute(W + "val", halfPoints)), new XElement(W + "szCs", new XAttribute(W + "val", halfPoints))); }
            else if (heading) properties.Add(new XElement(W + "sz", new XAttribute(W + "val", 32)));
            if (Color(Property(style, F + "color")) is { } color) properties.Add(new XElement(W + "color", new XAttribute(W + "val", color)));
            if (Color(Property(style, F + "background-color")) is { } fill) properties.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "fill", fill)));
            var font = Property(style, S + "font-name") ?? Property(style, F + "font-family"); if (!string.IsNullOrEmpty(font)) properties.Add(new XElement(W + "rFonts", new XAttribute(W + "ascii", font), new XAttribute(W + "hAnsi", font), new XAttribute(W + "eastAsia", font), new XAttribute(W + "cs", font)));
            var position = Property(style, S + "text-position"); if (position?.StartsWith("super", StringComparison.Ordinal) == true || position?.StartsWith("sub", StringComparison.Ordinal) == true) properties.Add(new XElement(W + "vertAlign", new XAttribute(W + "val", position.StartsWith("super", StringComparison.Ordinal) ? "superscript" : "subscript")));
            if (Property(style, F + "font-variant") == "small-caps") properties.Add(new XElement(W + "smallCaps")); else if (Property(style, F + "text-transform") == "uppercase") properties.Add(new XElement(W + "caps"));
            SortProperties(properties, "rStyle rFonts b bCs i iCs caps smallCaps strike dstrike color sz szCs u shd vertAlign rtl lang"); var run = new XElement(W + "r"); if (properties.HasElements) run.Add(properties);
            var start = 0; for (var index = 0; index <= source.Text.Length; index++)
            {
                if (index < source.Text.Length && source.Text[index] is not ('\n' or '\t')) continue;
                if (index > start) run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), source.Text[start..index]));
                if (index < source.Text.Length) run.Add(new XElement(W + (source.Text[index] == '\t' ? "tab" : "br"))); start = index + 1;
            }
            return run;
        }
        private int AddNumbering(string? style)
        {
            var id = ++listId; var definition = new XElement(W + "abstractNum", new XAttribute(W + "abstractNumId", id), new XElement(W + "multiLevelType", new XAttribute(W + "val", "multilevel")));
            for (var level = 0; level < 9; level++)
            {
                var source = context.ListLevel(style, level + 1); var bullet = source is null || source.Name == T + "list-level-style-bullet";
                var format = (string?)source?.Attribute(S + "num-format") ?? "1"; var numFormat = bullet ? "bullet" : format switch { "a" => "lowerLetter", "A" => "upperLetter", "i" => "lowerRoman", "I" => "upperRoman", _ => "decimal" };
                var text = bullet ? (string?)source?.Attribute(T + "bullet-char") ?? (string?)source?.Attribute(S + "bullet-char") ?? "•" : ((string?)source?.Attribute(S + "num-prefix") ?? "") + "%" + (level + 1) + ((string?)source?.Attribute(S + "num-suffix") ?? ".");
                definition.Add(new XElement(W + "lvl", new XAttribute(W + "ilvl", level), new XElement(W + "start", new XAttribute(W + "val", 1)), new XElement(W + "numFmt", new XAttribute(W + "val", numFormat)), new XElement(W + "lvlText", new XAttribute(W + "val", text)), new XElement(W + "lvlJc", new XAttribute(W + "val", "left")), new XElement(W + "pPr", new XElement(W + "ind", new XAttribute(W + "left", (level + 1) * 720), new XAttribute(W + "hanging", 360)))));
            }
            numbering.Add(definition, new XElement(W + "num", new XAttribute(W + "numId", id), new XElement(W + "abstractNumId", new XAttribute(W + "val", id)))); return id;
        }
        private static void SortProperties(XElement properties, string order)
        {
            var names = order.Split(' '); var children = properties.Elements().OrderBy(x => Array.IndexOf(names, x.Name.LocalName)).ToArray(); properties.ReplaceNodes(children);
        }
        private XElement Section()
        {
            var layout = context.PageLayout; var width = Length((string?)layout?.Attribute(F + "page-width")) ?? 7560000; var height = Length((string?)layout?.Attribute(F + "page-height")) ?? 10692000;
            var section = new XElement(W + "sectPr", new XElement(W + "pgSz", new XAttribute(W + "w", Math.Clamp(Twips(width), 1440, 31680)), new XAttribute(W + "h", Math.Clamp(Twips(height), 1440, 31680)), new XAttribute(W + "orient", width > height ? "landscape" : "portrait")));
            var margin = new XElement(W + "pgMar"); foreach (var side in new[] { "top", "right", "bottom", "left" }) margin.SetAttributeValue(W + side, Math.Max(0, Twips(Length((string?)layout?.Attribute(F + "margin-" + side) ?? (string?)layout?.Attribute(F + "margin")) ?? 914400)));
            margin.SetAttributeValue(W + "header", 720); margin.SetAttributeValue(W + "footer", 720); margin.SetAttributeValue(W + "gutter", 0); section.Add(margin); return section;
        }
        private XElement? Drawing(XElement frame)
        {
            var image = context.ReadImage(frame); if (image is null) return null; var id = ++imageId; var name = "odf-image-" + id + "." + image.Extension; var rid = "rOdfImage" + id;
            package.SetBytes("word/media/" + name, image.Bytes); package.AddContentType("word/media/" + name, image.Mime); package.AddRelationship("word/document.xml", rid, R.NamespaceName + "/image", "media/" + name);
            var picture = new XElement(Pic + "pic", new XElement(Pic + "nvPicPr", new XElement(Pic + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)), new XElement(Pic + "cNvPicPr")), new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rid)), new XElement(A + "stretch", new XElement(A + "fillRect"))), new XElement(Pic + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", image.Width), new XAttribute("cy", image.Height))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
            return new XElement(W + "drawing", new XElement(Wp + "inline", new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 0), new XAttribute("distR", 0), new XElement(Wp + "extent", new XAttribute("cx", image.Width), new XAttribute("cy", image.Height)), new XElement(Wp + "docPr", new XAttribute("id", id), new XAttribute("name", (string?)frame.Attribute(D + "name") ?? name)), new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName), picture))));
        }
        private void ExternalRelationship(string owner, string id, string type, string target)
        {
            var path = ArchivePackage.RelationshipsPart(owner); var xml = package.OptionalXml(path) ?? new XDocument(new XElement(ArchivePackage.Relationships + "Relationships"));
            xml.Root!.Add(new XElement(ArchivePackage.Relationships + "Relationship", new XAttribute("Id", id), new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target), new XAttribute("TargetMode", "External"))); package.SetXml(path, xml);
        }
        private sealed record Cell(XElement Source, int Row, int Column, int Columns, int Rows);
        private XElement Table(XElement source)
        {
            var rows = new List<XElement>();
            foreach (var row in source.Descendants(Tb + "table-row").Where(x => x.Ancestors(Tb + "table").FirstOrDefault() == source)) { var repeat = Repeat(row, Tb + "number-rows-repeated", 10_000); if (rows.Count + repeat > 10_000) throw new InvalidDataException("The table has too many repeated rows."); for (var i = 0; i < repeat; i++) rows.Add(row); }
            if (rows.Count == 0) return new XElement(W + "tbl", new XElement(W + "tr", new XElement(W + "tc", new XElement(W + "p"))));
            var declared = new List<long>(); foreach (var column in source.Descendants(Tb + "table-column").Where(x => x.Ancestors(Tb + "table").FirstOrDefault() == source))
            {
                var repeat = Repeat(column, Tb + "number-columns-repeated", 512); if (declared.Count + repeat > 512) throw new InvalidDataException("The table declares more than 512 columns.");
                var properties = context.Properties((string?)column.Attribute(Tb + "style-name"), "table-column-properties", "table-column"); var width = Length(Property(properties, S + "column-width")) ?? 1143000; for (var i = 0; i < repeat; i++) declared.Add(Math.Max(1, Twips(width)));
            }
            var expanded = rows.Select(row => row.Elements().Where(x => x.Name == Tb + "table-cell" || x.Name == Tb + "covered-table-cell").SelectMany(cell => Enumerable.Repeat(cell, Repeat(cell, Tb + "number-columns-repeated", 512))).Take(513).ToArray()).ToArray();
            var columns = Math.Max(declared.Count, expanded.Max(row => row.Length)); if (columns is < 1 or > 512 || (long)columns * rows.Count > 100_000) throw new DocumentOperationException("IMPORT_LIMIT", "The OpenDocument table exceeds 512 columns or 100,000 grid cells.");
            while (declared.Count < columns) declared.Add(Math.Max(200, 9360 / columns));
            var occupancy = new Dictionary<(int Row, int Column), Cell>(); var rowCount = rows.Count;
            for (var row = 0; row < expanded.Length; row++) for (var column = 0; column < expanded[row].Length; column++)
            {
                var node = expanded[row][column]; if (node.Name == Tb + "covered-table-cell") continue;
                var spanColumns = Repeat(node, Tb + "number-columns-spanned", 512); var spanRows = Repeat(node, Tb + "number-rows-spanned", 10_000);
                if (column + spanColumns > columns || (long)(row + spanRows) * columns > 100_000) throw new InvalidDataException("A table span exceeds the table import bounds.");
                var cell = new Cell(node, row, column, spanColumns, spanRows); rowCount = Math.Max(rowCount, row + spanRows);
                for (var dr = 0; dr < spanRows; dr++) for (var dc = 0; dc < spanColumns; dc++) if (!occupancy.TryAdd((row + dr, column + dc), cell)) throw new InvalidDataException("The source table contains overlapping merged cells.");
            }
            var borders = new XElement(W + "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(side => new XElement(W + side, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", 4), new XAttribute(W + "color", "auto"))));
            var table = new XElement(W + "tbl", new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", declared.Sum()), new XAttribute(W + "type", "dxa")), borders, new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed"))), new XElement(W + "tblGrid", declared.Select(width => new XElement(W + "gridCol", new XAttribute(W + "w", width)))));
            for (var row = 0; row < rowCount; row++)
            {
                context.Cancellation.ThrowIfCancellationRequested(); var target = new XElement(W + "tr"); if (row < rows.Count && rows[row].Ancestors(Tb + "table-header-rows").Any()) target.Add(new XElement(W + "trPr", new XElement(W + "tblHeader")));
                for (var column = 0; column < columns; column++)
                {
                    var cell = occupancy.GetValueOrDefault((row, column)); if (cell is not null && column != cell.Column) continue;
                    var properties = new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", declared.Skip(column).Take(cell?.Columns ?? 1).Sum()), new XAttribute(W + "type", "dxa")));
                    if (cell is { Columns: > 1 }) properties.Add(new XElement(W + "gridSpan", new XAttribute(W + "val", cell.Columns)));
                    if (cell is { Rows: > 1 }) properties.Add(row == cell.Row ? new XElement(W + "vMerge", new XAttribute(W + "val", "restart")) : new XElement(W + "vMerge"));
                    var tc = new XElement(W + "tc", properties);
                    if (cell is not null && row == cell.Row)
                    {
                        var style = context.Properties((string?)cell.Source.Attribute(Tb + "style-name"), "table-cell-properties", "table-cell"); if (Color(Property(style, F + "background-color")) is { } fill) properties.Add(new XElement(W + "shd", new XAttribute(W + "fill", fill), new XAttribute(W + "val", "clear")));
                        foreach (var child in cell.Source.Elements())
                        {
                            if (child.Name == T + "p" || child.Name == T + "h") tc.Add(Paragraph(child));
                            else if (child.Name == T + "list") foreach (var paragraph in child.Descendants().Where(x => x.Name == T + "p" || x.Name == T + "h")) tc.Add(Paragraph(paragraph));
                            else if (child.Name == Tb + "table") context.Drop("nested tables");
                        }
                    }
                    if (!tc.Elements(W + "p").Any()) tc.Add(new XElement(W + "p")); target.Add(tc);
                }
                table.Add(target);
            }
            return table;
        }
    }
}
