// HWPX body/section conversion adapted from GenOffice hwp2docx (Apache-2.0).
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private static List<XElement> Paragraph(XElement source, Context context, bool lastInCell = false, int depth = 0)
    {
        context.Step(); if (depth > 32) throw Limit("Hangul text containers exceed 32 nesting levels.");
        var style = context.Paragraphs.GetValueOrDefault(Attr(source, "paraPrIDRef")) ?? new ParagraphStyle(new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "before", 0), new XAttribute(W + "after", 0))));
        var properties = new XElement(style.Properties); if (Attr(source, "pageBreak") == "1") Property(properties, "pageBreakBefore").SetAttributeValue(W + "val", 1);
        var head = NextHead(context, style); if (head is not null) context.Drop("automatic numbering retained as editable static text"); else if (style.Kind is not null) context.Drop("unresolved paragraph numbering");
        var output = new List<XElement>(); var trailing = new List<XElement>(); var runs = new List<XElement>(); var largest = 20; var mark = 20; var hadObject = false; var emitted = false;
        void Flush(bool force, bool final = false)
        {
            if (runs.Count == 0 && !force) return; var props = new XElement(properties); if (emitted) props.Element(W + "pageBreakBefore")?.Remove();
            if (style.Percent > 0) { var spacing = Property(props, "spacing"); spacing.SetAttributeValue(W + "line", Math.Clamp(Round(largest * 10 * style.Percent / 100), 1, 31680)); spacing.SetAttributeValue(W + "lineRule", runs.Any(r => r.Descendants(Wp + "inline").Any()) ? "atLeast" : "exact"); }
            if (final && lastInCell && !hadObject) Property(props, "spacing").SetAttributeValue(W + "after", 0);
            props.Add(new XElement(W + "rPr", Value("sz", mark), Value("szCs", mark)));
            output.Add(new XElement(W + "p", props, runs)); runs = []; emitted = true;
        }
        foreach (var run in Unwrap(source).Where(e => e.Name.LocalName == "run"))
        {
            context.Step(); var character = context.Characters.GetValueOrDefault(Attr(run, "charPrIDRef")) ?? new Character(new XElement(W + "rPr", Value("sz", 20), Value("szCs", 20))); mark = character.Size; largest = Math.Max(largest, mark);
            foreach (var item in Unwrap(run))
            {
                context.Step(); switch (item.Name.LocalName)
                {
                    case "t":
                        var text = Text(item, context);
                        if (head is not null && text.Length > 0)
                        {
                            runs.AddRange(TextRuns(head.Text + "\u2002", character));
                            if (head.AutoIndent && properties.Element(W + "ind")?.Attribute(W + "hanging") is null && properties.Element(W + "ind")?.Attribute(W + "firstLine") is null)
                            {
                                var width = head.Text.EnumerateRunes().Sum(rune => rune.Value is >= 0x1100 and <= 0xffff && rune.Value != 32 ? character.Size / 2d : character.Size / 4d);
                                width += head.Percent ? character.Size / 2d * head.Offset / 100 : head.Offset / 100;
                                var indent = Property(properties, "ind"); indent.SetAttributeValue(W + "left", Math.Clamp(ReadAttribute(indent, "left") + Round(width * 20), -31680, 31680)); indent.SetAttributeValue(W + "hanging", Math.Clamp(Round(width * 20), 0, 31680));
                            }
                            head = null;
                        }
                        runs.AddRange(TextRuns(text, character)); break;
                    case "secPr": context.CurrentSection = Section(item) ?? context.CurrentSection; context.OutlineId = Attr(item, "outlineShapeIDRef", context.OutlineId); break;
                    case "ctrl": Controls(item, context, depth); break;
                    case "tbl":
                        Flush(false); var caption = Child(item, "caption"); var captionBlocks = caption is null ? [] : SubList(caption, context, depth + 1); var below = Attr(caption, "side") != "TOP";
                        if (!below) output.AddRange(captionBlocks); var table = Table(item, source, properties, context, lastInCell, depth + 1); output.Add(table); if (below) output.AddRange(captionBlocks); hadObject = true; emitted = true; break;
                    case "pic": var picture = PictureRun(item, context, properties); if (picture is not null) runs.Add(picture); break;
                    case "container" or "rect" or "ellipse" or "polygon" or "curve" or "arc" or "line" or "connectLine":
                        var before = trailing.Count; ShapeContent(item, context, runs, trailing, properties, depth + 1); if (trailing.Count > before && Attr(Child(item, "pos"), "treatAsChar") == "1")
                        {
                            hadObject = true; if (BoxGaps(source, item) is { } gaps) { if (gaps.Top > 0) trailing.Insert(before, GapParagraph(gaps.Top)); if (gaps.Bottom > 0) trailing.Add(GapParagraph(gaps.Bottom)); }
                        }
                        break;
                    case "equation": context.Drop("equations not converted"); break;
                    case "ole": context.Drop("embedded OLE behavior not converted"); break;
                    case "textart": context.Drop("text-art shape not converted"); break;
                    case "fieldBegin" or "fieldEnd" or "bookmark": context.Drop("unsupported field or bookmark control"); break;
                }
            }
        }
        Flush(!emitted && (!hadObject || runs.Count > 0), true); output.AddRange(trailing); return output;
    }
    private static string Text(XElement text, Context context)
    {
        var result = new StringBuilder(); foreach (var node in text.Nodes())
        {
            if (node is XText literal) result.Append(literal.Value);
            else if (node is XElement child)
            {
                switch (child.Name.LocalName) { case "tab": result.Append('\t'); break; case "lineBreak": result.Append('\n'); break; case "fwSpace": result.Append('\u2005'); break; case "nbSpace": result.Append('\u00a0'); break; case "hyphen": result.Append('-'); break; case "titleMark" or "markpenBegin" or "markpenEnd": break; default: context.Drop("unhandled inline text marker"); break; }
            }
        }
        return Clean(result.ToString());
    }
    private static IEnumerable<XElement> TextRuns(string text, Character character)
    {
        if (text.Length == 0) yield break; var chunks = text.Split('\u2005');
        for (var i = 0; i < chunks.Length; i++)
        {
            if (i > 0) { var props = new XElement(character.Properties); props.Element(W + "spacing")?.Remove(); props.Add(Value("spacing", Round(20 * character.Size / 2d * character.Scale / 100 * (.25 * (1 + character.Spacing / 100) - .5)))); yield return new XElement(W + "r", props, new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), "\u2002")); }
            if (chunks[i].Length == 0) continue; var properties = new XElement(character.Properties);
            if (character.Spacing != 0) properties.Add(Value("spacing", Math.Clamp(Round(character.Spacing / 100 * character.Size * 5), -31680, 31680)));
            var run = new XElement(W + "r", properties); var buffer = new StringBuilder(); void Emit() { if (buffer.Length > 0) { run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), buffer.ToString())); buffer.Clear(); } }
            foreach (var ch in chunks[i]) { if (ch is '\n' or '\r' or '\t') { Emit(); if (ch != '\r') run.Add(new XElement(W + (ch == '\t' ? "tab" : "br"))); } else buffer.Append(ch); } Emit(); yield return run;
        }
    }
    private static List<XElement> SubList(XElement owner, Context context, int depth)
    { var result = new List<XElement>(); var list = Child(owner, "subList"); foreach (var p in Children(list, "p")) result.AddRange(Paragraph(p, context, depth: depth)); SettleGaps(result, false); return result; }
    private static void Controls(XElement control, Context context, int depth)
    {
        foreach (var node in control.Elements())
        {
            context.Step(); switch (node.Name.LocalName)
            {
                case "header" or "footer":
                    var header = node.Name.LocalName == "header"; var both = Attr(node, "applyPageType", "BOTH") == "BOTH";
                    if ((header ? context.Header : context.Footer) is not null && ((header ? context.HeaderBoth : context.FooterBoth) || !both)) { context.Drop("additional header/footer definition omitted"); break; }
                    var cell = context.Cell; context.Cell = null; List<XElement> body; try { body = SubList(node, context, depth + 1); } finally { context.Cell = cell; }
                    if (header) { context.Header = body; context.HeaderBoth = both; } else { context.Footer = body; context.FooterBoth = both; } break;
                case "pageNum": context.PageNumber ??= new(Attr(node, "pos", "BOTTOM_CENTER"), Attr(node, "formatType", "DIGIT"), Clean(Attr(node, "sideChar"))); break;
                case "pageHiding": if (Attr(node, "hidePageNum") == "1" && context.Page == 0) context.HideFirst = true; break;
                case "newNum": if (Attr(node, "numType") == "PAGE" && context.Page == 0) context.PageStart = (int)Math.Clamp(Number(node, "num", 1), 1, 32767); break;
                case "footNote": context.Drop("footnote not converted"); break; case "endNote": context.Drop("endnote not converted"); break;
                case "colPr": if (Number(node, "colCount", 1) > 1) context.Drop("multi-column control approximated as one column"); break;
                case "fieldBegin" or "fieldEnd" or "bookmark": context.Drop("unsupported field or bookmark control"); break;
            }
        }
    }
    private static XElement? Section(XElement source)
    {
        var page = Child(source, "pagePr"); if (page is null) return null; var width = Math.Clamp(Twips(Number(page, "width", 59528)), 1440, 31680); var height = Math.Clamp(Twips(Number(page, "height", 84188)), 1440, 31680);
        if (Attr(page, "landscape") == "NARROWLY" && width < height) (width, height) = (height, width); var margin = Child(page, "margin"); long M(string side) => Math.Max(0, Twips(Number(margin, side)));
        return new XElement(W + "sectPr", new XElement(W + "pgSz", new XAttribute(W + "w", width), new XAttribute(W + "h", height), new XAttribute(W + "orient", width > height ? "landscape" : "portrait")),
            new XElement(W + "pgMar", new XAttribute(W + "top", M("top") + M("header")), new XAttribute(W + "right", M("right")), new XAttribute(W + "bottom", M("bottom") + M("footer")), new XAttribute(W + "left", M("left") + M("gutter")), new XAttribute(W + "header", M("top")), new XAttribute(W + "footer", M("bottom")), new XAttribute(W + "gutter", 0)), new XElement(W + "cols", new XAttribute(W + "num", 1)));
    }
    private static XElement DefaultSection() => new(W + "sectPr", new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)), new XElement(W + "pgMar", new XAttribute(W + "top", 1440), new XAttribute(W + "right", 1440), new XAttribute(W + "bottom", 1440), new XAttribute(W + "left", 1440), new XAttribute(W + "header", 720), new XAttribute(W + "footer", 720), new XAttribute(W + "gutter", 0)));
    private static void EndSection(List<XElement> body, XElement? section)
    { if (section is null) return; if (body.Count == 0 || body[^1].Name != W + "p") body.Add(GapParagraph(20)); Property(body[^1], "pPr").Add(new XElement(section)); }
    private static void ShapeContent(XElement shape, Context context, List<XElement> runs, List<XElement> trailing, XElement properties, int depth)
    {
        context.Step(); if (depth > 32) throw Limit("Hangul shapes exceed 32 nesting levels.");
        if (shape.Name.LocalName == "container") { foreach (var child in shape.Elements()) if (child.Name.LocalName == "pic") { var picture = PictureRun(child, context, properties); if (picture is not null) runs.Add(picture); } else if (child.Name.LocalName is "container" or "rect" or "ellipse" or "polygon" or "curve" or "arc" or "line" or "connectLine") ShapeContent(child, context, runs, trailing, properties, depth + 1); return; }
        var text = Child(shape, "drawText"); if (text is not null && Child(text, "subList") is not null) { context.Drop("text box flattened into editable flow"); trailing.AddRange(SubList(text, context, depth + 1)); } else context.Drop("unsupported decorative shape omitted");
    }
    private static void AddHeaders(Context context, XElement document)
    {
        var number = context.PageNumber is { Position: not "NONE" } pageNumber ? pageNumber : null; var firstHeader = context.Header?.Select(x => new XElement(x)).ToList() ?? []; var firstFooter = context.Footer?.Select(x => new XElement(x)).ToList() ?? [];
        var header = firstHeader.Select(x => new XElement(x)).ToList(); var footer = firstFooter.Select(x => new XElement(x)).ToList();
        if (number is not null) (number.Position.StartsWith("TOP", StringComparison.Ordinal) ? header : footer).Add(PageNumberParagraph(context, number));
        var section = document.Descendants(W + "sectPr").First();
        void Add(string kind, string type, int index, List<XElement> blocks)
        {
            var part = "word/" + kind + index + ".xml"; var id = "rIdHwp" + kind + index; var root = new XElement(W + (kind == "header" ? "hdr" : "ftr"), new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R), blocks.Count == 0 ? [new XElement(W + "p")] : blocks); OrderProperties(root);
            context.Output.SetXml(part, new XDocument(root)); context.Output.AddRelationship("word/document.xml", id, Rel + kind, kind + index + ".xml"); context.Output.AddContentType(part, WordMime + kind + "+xml");
            var sourceRelationships = context.Output.OptionalXml(ArchivePackage.RelationshipsPart("word/document.xml"));
            foreach (var imageId in root.Descendants().Attributes(R + "embed").Select(a => a.Value).Distinct()) { var link = sourceRelationships?.Root?.Elements().FirstOrDefault(e => (string?)e.Attribute("Id") == imageId); if (link is not null) context.Output.AddRelationship(part, imageId, Rel + "image", (string)link.Attribute("Target")!); }
            section.Add(new XElement(W + (kind + "Reference"), new XAttribute(W + "type", type), new XAttribute(R + "id", id)));
        }
        if (header.Count > 0) Add("header", "default", 1, header); if (footer.Count > 0) Add("footer", "default", 1, footer);
        if (context.HideFirst && number is not null) { if (header.Count > 0) Add("header", "first", 2, firstHeader); Add("footer", "first", 2, firstFooter); section.Add(new XElement(W + "titlePg")); }
        if (context.PageStart is { } start) section.Add(new XElement(W + "pgNumType", new XAttribute(W + "start", start)));
    }
    private static XElement PageNumberParagraph(Context context, PageNumber number)
    {
        var character = context.Characters.GetValueOrDefault("0") ?? new Character(new XElement(W + "rPr", Value("sz", 20), Value("szCs", 20))); var align = number.Position.Contains("LEFT", StringComparison.Ordinal) ? "left" : number.Position.Contains("RIGHT", StringComparison.Ordinal) ? "right" : "center";
        var paragraph = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "before", 0), new XAttribute(W + "after", 0)), Value("jc", align)));
        if (number.Side.Length > 0) paragraph.Add(TextRuns(number.Side + " ", character));
        var format = number.Format switch { "ROMAN_CAPITAL" => " \\* ROMAN", "ROMAN_SMALL" => " \\* roman", "LATIN_CAPITAL" => " \\* ALPHABETIC", "LATIN_SMALL" => " \\* alphabetic", _ => "" };
        XElement Field(string type) => new(W + "r", new XElement(character.Properties), new XElement(W + "fldChar", new XAttribute(W + "fldCharType", type)));
        paragraph.Add(Field("begin"), new XElement(W + "r", new XElement(character.Properties), new XElement(W + "instrText", new XAttribute(XNamespace.Xml + "space", "preserve"), " PAGE" + format + " ")), Field("separate"), TextRuns((context.PageStart ?? 1).ToString(CultureInfo.InvariantCulture), character), Field("end")); if (number.Side.Length > 0) paragraph.Add(TextRuns(" " + number.Side, character)); return paragraph;
    }
    private static long ReadAttribute(XElement? element, string name, long fallback = 0) => long.TryParse((string?)element?.Attribute(W + name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static bool EmptyParagraph(XElement node) => node.Name == W + "p" && !node.Descendants().Any(e => e.Name == W + "t" || e.Name == W + "drawing" || e.Name == W + "br" || e.Name == W + "tab" || e.Name == W + "pageBreakBefore");
    private static XElement GapParagraph(double height) => new(W + "p", new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "before", 0), new XAttribute(W + "after", 0), new XAttribute(W + "line", Math.Clamp(Round(height), 2, 31680)), new XAttribute(W + "lineRule", "exact")), new XElement(W + "rPr", Value("sz", 2), Value("szCs", 2))));
    private static bool AddSpacing(XElement paragraph, string side, double amount)
    {
        if (paragraph.Name != W + "p") return false; var spacing = paragraph.Element(W + "pPr")?.Element(W + "spacing"); if (spacing is null || side == "after" && spacing.Attribute(W + "after") is null) return false;
        var value = ReadAttribute(spacing, side) + Round(amount); if (value < 0 && side == "before" && !paragraph.Elements(W + "r").Any() && (string?)spacing.Attribute(W + "lineRule") == "exact") spacing.SetAttributeValue(W + "line", Math.Max(2, ReadAttribute(spacing, "line") + value)); spacing.SetAttributeValue(W + side, Math.Clamp(value, 0, 31680)); return true;
    }
    private static void SettleGaps(List<XElement> blocks, bool close)
    {
        var result = new List<XElement>(); double? below = null;
        foreach (var block in blocks)
        {
            var gaps = block.Annotation<TableGaps>(); block.RemoveAnnotations<TableGaps>(); var table = block.Name == W + "tbl";
            if (below is { } pending) { if (!table && AddSpacing(block, "before", pending)) { result.Add(block); below = null; continue; } if (!table && pending > 0) result.Add(GapParagraph(pending)); }
            if (gaps is not null) { if (below is { } previous) result.Add(GapParagraph(Math.Max(0, previous) + gaps.Top)); else if (gaps.Top > 0 && (result.Count == 0 || !AddSpacing(result[^1], "after", gaps.Top))) result.Add(GapParagraph(gaps.Top)); below = gaps.Bottom; }
            else if (below is { } remaining && table) { result.Add(GapParagraph(Math.Max(0, remaining))); below = null; } else below = null;
            result.Add(block);
        }
        if (below is { } last && close) result.Add(GapParagraph(Math.Max(0, last))); blocks.Clear(); blocks.AddRange(result);
    }
    private static TableGaps? BoxGaps(XElement paragraph, XElement shape)
    {
        var lines = Children(Child(paragraph, "linesegarray"), "lineseg").ToArray(); var draw = Child(shape, "drawText"); var list = Child(draw, "subList"); if (lines.Length != 1 || list is null) return null;
        var margin = Child(shape, "outMargin"); var height = Number(Child(shape, "sz"), "height"); var lineHeight = Number(lines[0], "vertsize"); if (Math.Abs(lineHeight - height - Number(margin, "top") - Number(margin, "bottom")) > 2) return null;
        var spans = Children(list, "p").SelectMany(p => Children(Child(p, "linesegarray"), "lineseg")).ToArray(); if (spans.Length == 0) return null;
        var span = spans.Max(line => Number(line, "vertpos") + Number(line, "vertsize") + Number(line, "spacing")) - spans.Min(line => Number(line, "vertpos")); if (span <= 0) return null;
        var top = Number(margin, "top") + Number(Child(draw, "textMargin"), "top"); return new(Twips(top), Twips(lineHeight + Number(lines[0], "spacing") - top - span));
    }
}
