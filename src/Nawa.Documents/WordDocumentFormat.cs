using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Nawa.Documents;

internal sealed class WordDocumentFormat : IDocumentFormat
{
    private static readonly XNamespace Wn = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public string Kind => "docs";
    public byte[] Create(string title, string content)
    {
        using var memory = new MemoryStream();
        using (var document = WordprocessingDocument.Create(memory, WordprocessingDocumentType.Document, true))
        {
            document.PackageProperties.Title = title;
            var main = document.AddMainDocumentPart();
            var body = new W.Body();
            foreach (var paragraph in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')) body.Append(new W.Paragraph(new W.Run(new W.Text(paragraph) { Space = SpaceProcessingModeValues.Preserve })));
            body.Append(new W.SectionProperties(new W.PageSize { Width = 11906, Height = 16838 }, new W.PageMargin { Top = 1440, Right = 1440U, Bottom = 1440, Left = 1440U, Header = 720U, Footer = 720U, Gutter = 0U }));
            main.Document = new W.Document(body); main.Document.Save();
        }
        return memory.ToArray();
    }
    private static (ArchivePackage Package, string Part, XDocument Xml, XElement Body) Open(byte[] bytes)
    {
        var package = new ArchivePackage(bytes); var part = package.MainPart(); var xml = package.Xml(part);
        var body = xml.Root?.Element(Wn + "body") ?? throw new DocumentOperationException("UNSUPPORTED_FORMAT", "The Word file is not a supported transitional DOCX document.");
        return (package, part, xml, body);
    }
    private static List<XElement> Paragraphs(XElement body) => body.Descendants(Wn + "p").ToList();
    private static bool IsReadOnly(ArchivePackage package, XDocument document, List<string> warnings)
    {
        var readOnly = package.Signed;
        if (package.Signed) warnings.Add("Digital signatures are present. Editing is disabled to avoid invalidating them.");
        var settings = package.Names.FirstOrDefault(x => x.EndsWith("/settings.xml", StringComparison.Ordinal));
        var protection = settings is null ? null : package.Xml(settings).Descendants(Wn + "documentProtection").FirstOrDefault();
        if (protection is not null && (string?)protection.Attribute(Wn + "enforcement") is not ("0" or "false" or "off")) { readOnly = true; warnings.Add("This document is protected and is opened read-only."); }
        if (document.Descendants().Any(x => x.Name.Namespace == Wn && x.Name.LocalName is "ins" or "del" or "moveFrom" or "moveTo")) warnings.Add("Tracked changes are present. Review them with the native Review tools; structured text operations do not rewrite revision-bearing paragraphs.");
        return readOnly;
    }
    public DocumentContent Read(byte[] bytes)
    {
        var (package, _, xml, body) = Open(bytes);
        var warnings = new List<string>();
        var readOnly = IsReadOnly(package, xml, warnings);
        var paragraphs = new JsonArray(); var index = 0;
        foreach (var paragraph in Paragraphs(body))
        {
            var runs = new JsonArray();
            foreach (var run in paragraph.Elements(Wn + "r"))
            {
                var properties = run.Element(Wn + "rPr");
                bool Toggle(string name) => properties?.Element(Wn + name) is { } node && (string?)node.Attribute(Wn + "val") is not ("0" or "false" or "off");
                var size = (string?)properties?.Element(Wn + "sz")?.Attribute(Wn + "val");
                runs.Add(new JsonObject { ["text"] = XmlText.ParagraphText(run, Wn), ["bold"] = Toggle("b"), ["italic"] = Toggle("i"), ["underline"] = properties?.Element(Wn + "u") is not null, ["fontSize"] = double.TryParse(size, CultureInfo.InvariantCulture, out var points) ? points / 2 : null, ["color"] = (string?)properties?.Element(Wn + "color")?.Attribute(Wn + "val") });
            }
            var paragraphProperties = paragraph.Element(Wn + "pPr");
            paragraphs.Add(new JsonObject { ["id"] = "p:" + index++, ["text"] = XmlText.ParagraphText(paragraph, Wn), ["styleId"] = (string?)paragraphProperties?.Element(Wn + "pStyle")?.Attribute(Wn + "val"), ["alignment"] = (string?)paragraphProperties?.Element(Wn + "jc")?.Attribute(Wn + "val") ?? "left", ["runs"] = runs, ["hasDrawing"] = paragraph.Descendants(Wn + "drawing").Any(), ["hasField"] = paragraph.Descendants(Wn + "fldChar").Any() || paragraph.Descendants(Wn + "fldSimple").Any() });
        }
        var tables = new JsonArray(); index = 0;
        foreach (var table in body.Descendants(Wn + "tbl"))
        {
            var rows = new JsonArray();
            foreach (var row in table.Elements(Wn + "tr")) rows.Add(new JsonArray(row.Elements(Wn + "tc").Select(cell => (JsonNode?)JsonValue.Create(string.Join('\n', cell.Elements(Wn + "p").Select(p => XmlText.ParagraphText(p, Wn))))).ToArray()));
            tables.Add(new JsonObject { ["id"] = "table:" + index++, ["rows"] = rows });
        }
        var additional = new JsonArray();
        foreach (var name in package.Names.Where(x => x.StartsWith("word/", StringComparison.Ordinal) && x.EndsWith(".xml", StringComparison.Ordinal) && (x.StartsWith("word/header", StringComparison.Ordinal) || x.StartsWith("word/footer", StringComparison.Ordinal) || x.EndsWith("/footnotes.xml", StringComparison.Ordinal) || x.EndsWith("/endnotes.xml", StringComparison.Ordinal))))
            additional.Add(new JsonObject { ["part"] = name, ["text"] = string.Join('\n', package.Xml(name).Descendants(Wn + "p").Select(p => XmlText.ParagraphText(p, Wn))) });
        var text = string.Join('\n', paragraphs.Select(p => p!["text"]!.GetValue<string>()));
        if (additional.Count > 0) text += "\n\n" + string.Join('\n', additional.Select(p => p!["text"]!.GetValue<string>()));
        var bookmarks = new JsonArray(xml.Descendants(Wn + "bookmarkStart").Select(bookmark => (string?)bookmark.Attribute(Wn + "name")).OfType<string>().Distinct(StringComparer.Ordinal).Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
        XNamespace bibliography = "http://schemas.openxmlformats.org/officeDocument/2006/bibliography";
        var sources = new JsonArray();
        foreach (var name in package.Names.Where(name => name.StartsWith("customXml/", StringComparison.Ordinal) && name.EndsWith(".xml", StringComparison.Ordinal)))
        {
            var sourceXml = package.Xml(name); if (sourceXml.Root?.Name != bibliography + "Sources") continue;
            foreach (var source in sourceXml.Root.Elements(bibliography + "Source").Take(1000))
            {
                var item = new JsonObject { ["tag"] = source.Element(bibliography + "Tag")?.Value, ["type"] = source.Element(bibliography + "SourceType")?.Value };
                foreach (var (key, field) in new[] { ("author", "Author"), ("title", "Title"), ("year", "Year"), ("publisher", "Publisher"), ("journal", "JournalName"), ("url", "URL") }) item[key] = source.Element(bibliography + field)?.Value;
                sources.Add(item);
            }
        }
        return new(text, new JsonObject { ["paragraphs"] = paragraphs, ["tables"] = tables, ["additionalText"] = additional, ["bookmarks"] = bookmarks, ["citationSources"] = sources }, warnings, readOnly);
    }
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments)
    {
        var (package, part, xml, body) = Open(bytes); package.RequireEditable();
        if (IsReadOnly(package, xml, [])) throw new DocumentOperationException("PROTECTED_DOCUMENT", "This protected document is read-only.");
        if (WordAuthoringOperations.Names.Contains(operation, StringComparer.Ordinal)) return WordAuthoringOperations.Apply(bytes, operation, arguments);
        var paragraphs = Paragraphs(body); var changed = 1;
        XElement Selected()
        {
            var id = arguments.Required("paragraphId", 64);
            if (!id.StartsWith("p:", StringComparison.Ordinal) || !int.TryParse(id.AsSpan(2), out var index) || index < 0 || index >= paragraphs.Count) throw new ArgumentException("Choose a paragraph ID returned by documents.read.");
            var paragraph = paragraphs[index];
            if (HasRevisions(paragraph)) throw new DocumentOperationException("TRACKED_CONTENT", "Review tracked changes in this paragraph before applying a structured text operation.");
            if (paragraph.Descendants(Wn + "fldChar").Any() || paragraph.Descendants(Wn + "fldSimple").Any()) throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This paragraph contains a live field. Editing it here could damage the field; use a compatible word processor.");
            return paragraph;
        }
        switch (operation)
        {
            case "set_paragraph_text": XmlText.SetParagraphText(Selected(), Wn, arguments.Required("text")); break;
            case "replace_text":
                var find = arguments.Required("find"); var replacement = arguments.Required("replace"); changed = 0;
                foreach (var paragraph in paragraphs.Where(x => !HasRevisions(x) && !x.Descendants(Wn + "fldChar").Any() && !x.Descendants(Wn + "fldSimple").Any())) changed += XmlText.ReplaceInRuns(paragraph, Wn, find, replacement, arguments.Flag("matchCase", true));
                break;
            case "append_paragraph":
                var added = new XElement(Wn + "p"); XmlText.SetParagraphText(added, Wn, arguments.Required("text"));
                if (arguments.Text("styleId") is { Length: > 0 } style) added.AddFirst(new XElement(Wn + "pPr", new XElement(Wn + "pStyle", new XAttribute(Wn + "val", style))));
                AppendBeforeSection(body, added); break;
            case "format_paragraph": FormatParagraph(Selected(), arguments); break;
            case "insert_table":
                if (arguments["rows"] is not JsonArray inputRows || inputRows.Count is < 1 or > 1000) throw new ArgumentException("Supply between 1 and 1000 table rows.");
                var table = new XElement(Wn + "tbl", new XElement(Wn + "tblPr", new XElement(Wn + "tblW", new XAttribute(Wn + "w", "0"), new XAttribute(Wn + "type", "auto"))));
                var columns = (inputRows[0] as JsonArray)?.Count ?? 0; if (columns is < 1 or > 100) throw new ArgumentException("Supply between 1 and 100 table columns.");
                table.Add(new XElement(Wn + "tblGrid", Enumerable.Range(0, columns).Select(_ => new XElement(Wn + "gridCol", new XAttribute(Wn + "w", "1800")))));
                foreach (var row in inputRows)
                {
                    if (row is not JsonArray cells || cells.Count != columns) throw new ArgumentException("Each table row must have the same number of cells.");
                    table.Add(new XElement(Wn + "tr", cells.Select(cell => new XElement(Wn + "tc", new XElement(Wn + "tcPr", new XElement(Wn + "tcW", new XAttribute(Wn + "w", "1800"), new XAttribute(Wn + "type", "dxa"))), new XElement(Wn + "p", new XElement(Wn + "r", new XElement(Wn + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), cell?.GetValue<string>() ?? "")))))));
                }
                AppendBeforeSection(body, table); break;
            default: Input.Unsupported(Kind, operation); break;
        }
        if (changed == 0) return new(bytes, "No matching text was found.", 0);
        package.SetXml(part, xml); return new(package.Build(), $"Applied {operation}.", changed);
    }
    private static void AppendBeforeSection(XElement body, XElement element) { var section = body.Element(Wn + "sectPr"); if (section is null) body.Add(element); else section.AddBeforeSelf(element); }
    private static bool HasRevisions(XElement paragraph) => paragraph.DescendantsAndSelf().Any(x => x.Name.Namespace == Wn && x.Name.LocalName is "ins" or "del" or "moveFrom" or "moveTo" or "pPrChange" or "rPrChange");
    private static void FormatParagraph(XElement paragraph, JsonObject arguments)
    {
        if (arguments["alignment"] is not null)
        {
            var alignment = arguments.Required("alignment", 32); if (alignment is not ("left" or "right" or "center" or "both")) throw new ArgumentException("Alignment must be left, right, center, or both.");
            var properties = paragraph.Element(Wn + "pPr"); if (properties is null) { properties = new XElement(Wn + "pPr"); paragraph.AddFirst(properties); }
            var node = properties.Element(Wn + "jc"); if (node is null) { node = new XElement(Wn + "jc"); AddOrdered(properties, node, "pStyle keepNext keepLines pageBreakBefore framePr widowControl numPr suppressLineNumbers pBdr shd tabs suppressAutoHyphens kinsoku wordWrap overflowPunct topLinePunct autoSpaceDE autoSpaceDN bidi adjustRightInd snapToGrid spacing ind contextualSpacing mirrorIndents suppressOverlap jc textDirection textAlignment textboxTightWrap outlineLvl divId cnfStyle rPr sectPr pPrChange"); } node.SetAttributeValue(Wn + "val", alignment);
        }
        foreach (var run in paragraph.Elements(Wn + "r"))
        {
            var properties = run.Element(Wn + "rPr"); if (properties is null) { properties = new XElement(Wn + "rPr"); run.AddFirst(properties); }
            foreach (var (argument, element) in new[] { ("bold", "b"), ("italic", "i") }) if (arguments[argument] is not null)
            {
                var node = properties.Element(Wn + element); if (node is null) { node = new XElement(Wn + element); AddOrdered(properties, node, RunPropertyOrder); } node.SetAttributeValue(Wn + "val", arguments.Flag(argument) ? "1" : "0");
            }
            if (arguments["fontSize"] is not null)
            {
                var size = arguments.Number("fontSize"); if (size is < 1 or > 400) throw new ArgumentException("Font size must be between 1 and 400 points.");
                var node = properties.Element(Wn + "sz"); if (node is null) { node = new XElement(Wn + "sz"); AddOrdered(properties, node, RunPropertyOrder); } node.SetAttributeValue(Wn + "val", Math.Round(size * 2).ToString(CultureInfo.InvariantCulture));
            }
        }
    }
    private const string RunPropertyOrder = "rStyle rFonts b bCs i iCs caps smallCaps strike dstrike outline shadow emboss imprint noProof snapToGrid vanish webHidden color spacing w kern position sz szCs highlight u effect bdr shd fitText vertAlign rtl cs em lang eastAsianLayout specVanish oMath rPrChange";
    private static void AddOrdered(XElement parent, XElement element, string order)
    {
        var names = order.Split(' '); var position = Array.IndexOf(names, element.Name.LocalName);
        var next = parent.Elements().FirstOrDefault(x => x.Name.Namespace == Wn && Array.IndexOf(names, x.Name.LocalName) > position);
        if (next is null) parent.Add(element); else next.AddBeforeSelf(element);
    }
}
