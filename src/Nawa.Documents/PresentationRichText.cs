using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Rich slide text snapshots and narrowly scoped DrawingML edits. Untouched run properties,
/// paragraph properties, fields, relationships and text-body metadata are retained.</summary>
public static class PresentationRichText
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;

    /// <summary>Reads the editable text without flattening run boundaries or list markers into text.</summary>
    public static JsonArray Read(byte[] bytes, string slideId, string shapeId) => ReadCore(bytes, slideId, shapeId, null, null);

    /// <summary>Reads one native table cell using its source cell index and inherited table text style.</summary>
    public static JsonArray ReadTableCell(byte[] bytes, string slideId, string shapeId, int row, int column) => ReadCore(bytes, slideId, shapeId, row, column);

    private static JsonArray ReadCore(byte[] bytes, string slideId, string shapeId, int? row, int? column)
    {
        var package = new ArchivePackage(bytes); var main = package.MainPart();
        var slide = package.Xml(main).Descendants(P + "sldId").SingleOrDefault(s => s.Attribute("id")?.Value == slideId) ?? throw new ArgumentException("Choose an existing slide.");
        var part = package.RelatedPart(main, slide.Attribute(R + "id")!.Value); var xml = package.Xml(part);
        var shape = xml.Descendants().SingleOrDefault(s => s.Name is { } name && (name == P + "sp" || name == P + "graphicFrame") && s.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(P + "cNvPr")?.Attribute("id")?.Value == shapeId) ?? throw new ArgumentException("Choose a text shape.");
        var body = row is null ? shape.Element(P + "txBody") : shape.Descendants(A + "tbl").FirstOrDefault()?.Elements(A + "tr").ElementAtOrDefault(row.Value)?.Elements(A + "tc").ElementAtOrDefault(column ?? -1)?.Element(A + "txBody");
        if (body is null) throw new ArgumentException("The selected shape or table cell has no text body.");
        var scene = PresentationScene.Read(package, part, xml);
        var rendered = scene["shapes"].Objects().FirstOrDefault(s => s.Text("sourceId") == shapeId && !s.Bool("inherited"));
        var effective = (row is null ? rendered?["paragraphs"] : rendered?["tableCells"]?[row.Value]?[column!.Value]?["paragraphs"]).Objects().ToArray();
        var relationships = package.OptionalXml(ArchivePackage.RelationshipsPart(part));
        var result = new JsonArray(); var paragraphIndex = 0;
        foreach (var paragraph in body.Elements(A + "p"))
        {
            var visual = effective.ElementAtOrDefault(paragraphIndex); var raw = paragraph.Elements().Where(IsTextRun).ToArray();
            var visualRuns = visual?["runs"].Objects().ToArray() ?? [];
            var markerCount = Math.Max(0, visualRuns.Length - Math.Max(1, raw.Length));
            var runs = new JsonArray();
            for (var i = 0; i < raw.Length; i++)
            {
                var item = (visualRuns.ElementAtOrDefault(i + markerCount)?.DeepClone() as JsonObject) ?? new JsonObject();
                item["text"] = Text(raw[i]); item["sourceParagraph"] = paragraphIndex; item["sourceRun"] = i;
                item["field"] = raw[i].Name == A + "fld";
                var runProperties = raw[i].Element(A + "rPr");
                var hyperlink = runProperties?.Element(A + "hlinkClick")?.Attribute(R + "id")?.Value;
                var link = relationships?.Root?.Elements().FirstOrDefault(r => r.Attribute("Id")?.Value == hyperlink && r.Attribute("TargetMode")?.Value == "External")?.Attribute("Target")?.Value ?? "";
                item["hyperlink"] = Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? link : "";
                item["highlight"] = runProperties?.Element(A + "highlight")?.Element(A + "srgbClr")?.Attribute("val") is { } highlight ? "#" + highlight.Value : item.Text("highlight", "transparent");
                runs.Add(item);
            }
            if (runs.Count == 0) runs.Add(new JsonObject { ["text"] = "", ["fontSize"] = 20, ["fontFamily"] = "Arial", ["color"] = "#000000", ["sourceParagraph"] = paragraphIndex, ["sourceRun"] = -1 });
            var properties = paragraph.Element(A + "pPr");
            var itemParagraph = (visual?.DeepClone() as JsonObject) ?? new JsonObject();
            itemParagraph["sourceParagraph"] = paragraphIndex++; itemParagraph["runs"] = runs;
            itemParagraph["text"] = string.Concat(runs.Objects().Select(r => r.Text("text")));
            itemParagraph["list"] = properties?.Element(A + "buNone") is not null ? "none" : properties?.Element(A + "buAutoNum") is not null ? "number" : properties?.Element(A + "buChar") is not null ? "bullet" : visual?.Text("list", markerCount > 0 ? "bullet" : "none") ?? "none";
            itemParagraph["listLevel"] = int.TryParse(properties?.Attribute("lvl")?.Value, out var level) ? level : 0;
            itemParagraph["marker"] = properties?.Element(A + "buChar")?.Attribute("char")?.Value switch { "◦" => "Circle", "▪" or "■" => "Square", "–" or "-" => "Dash", _ => properties?.Element(A + "buAutoNum")?.Attribute("type")?.Value switch { "arabicParenR" => "DecimalParen", "alphaLcParenR" => "LowerAlpha", "alphaUcParenR" => "UpperAlpha", "romanLcParenR" => "LowerRoman", _ => "Default" } };
            result.Add(itemParagraph);
        }
        return result;
    }

    internal static void Apply(XElement body, JsonArray paragraphs, Func<string, string>? hyperlinkRelationship = null)
    {
        if (paragraphs.Count is < 1 or > 10000) throw new ArgumentException("Supply 1–10,000 text paragraphs.");
        var originals = body.Elements(A + "p").Select(p => new XElement(p)).ToArray();
        var allRuns = originals.Select(p => p.Elements().Where(IsTextRun).ToArray()).ToArray();
        var output = new List<XElement>(); var total = 0;
        foreach (var item in paragraphs.Objects())
        {
            var index = item.Int("sourceParagraph", -1); var original = index >= 0 && index < originals.Length ? originals[index] : null;
            var paragraph = original is null ? new XElement(A + "p") : new XElement(original);
            paragraph.Elements().Where(IsTextRun).Remove();
            var properties = paragraph.Element(A + "pPr");
            if (properties is null) { properties = new XElement(A + "pPr"); paragraph.AddFirst(properties); }
            var baseline = item["base"] as JsonObject;
            if (Changed(item, baseline, "alignment")) properties.SetAttributeValue("algn", Allowed(item.Text("alignment", "l"), "l", "ctr", "r", "just", "dist"));
            if (Changed(item, baseline, "listLevel")) properties.SetAttributeValue("lvl", Math.Clamp(item.Int("listLevel"), 0, 8));
            foreach (var (key, attribute) in new[] { ("marginLeft", "marL"), ("marginRight", "marR") })
                if (Changed(item, baseline, key)) { var margin = item.Number(key); if (margin is < 0 or > 9600) throw new ArgumentException("Paragraph margins must be between 0 and 100 inches."); properties.SetAttributeValue(attribute, Math.Round(margin * 9525).ToString(CultureInfo.InvariantCulture)); }
            foreach (var (key, element, child, scale) in new[] { ("spaceBefore", "spcBef", "spcPts", 100d), ("spaceAfter", "spcAft", "spcPts", 100d), ("linePercent", "lnSpc", "spcPct", 100000d) })
                if (Changed(item, baseline, key)) { var amount = item.Number(key); if (amount < 0 || amount > (key == "linePercent" ? 10 : 4000)) throw new ArgumentException("Paragraph spacing is outside the supported range."); properties.Element(A + element)?.Remove(); properties.Add(new XElement(A + element, new XElement(A + child, new XAttribute("val", Math.Round(amount * scale).ToString(CultureInfo.InvariantCulture))))); }
            if (Changed(item, baseline, "list") || Changed(item, baseline, "marker"))
            {
                properties.Elements().Where(e => e.Name.LocalName is "buNone" or "buAutoNum" or "buChar" or "buBlip").Remove();
                var marker = item.Text("marker", "Default");
                properties.Add(item.Text("list") switch { "bullet" => new XElement(A + "buChar", new XAttribute("char", marker switch { "Circle" => "◦", "Square" => "▪", "Dash" => "–", _ => "•" })), "number" => new XElement(A + "buAutoNum", new XAttribute("type", marker switch { "DecimalParen" => "arabicParenR", "LowerAlpha" => "alphaLcParenR", "UpperAlpha" => "alphaUcParenR", "LowerRoman" => "romanLcParenR", _ => "arabicPeriod" })), _ => new XElement(A + "buNone") });
            }
            foreach (var value in item["runs"].Objects())
            {
                var text = value.Text("text"); total += text.Length;
                if (total > 1000000) throw new ArgumentException("A text edit is limited to one million characters.");
                var sourceParagraph = value.Int("sourceParagraph", -1); var sourceRun = value.Int("sourceRun", -1);
                var source = sourceParagraph >= 0 && sourceParagraph < allRuns.Length && sourceRun >= 0 && sourceRun < allRuns[sourceParagraph].Length ? allRuns[sourceParagraph][sourceRun] : null;
                if (source?.Name == A + "fld")
                {
                    if (text != Text(source)) throw new DocumentOperationException("LIVE_FIELD", "A live field must remain intact. Edit the surrounding text or remove the field explicitly.");
                    var field = new XElement(source); PatchRun(field, value, hyperlinkRelationship); Insert(paragraph, field); continue;
                }
                var parts = text.Split('\n');
                for (var part = 0; part < parts.Length; part++)
                {
                    if (part > 0) Insert(paragraph, new XElement(A + "br", source?.Element(A + "rPr") is { } brProperties ? new XElement(brProperties) : null));
                    if (parts[part].Length == 0 && text.Length > 0) continue;
                    var run = source?.Name == A + "r" ? new XElement(source) : new XElement(A + "r", source?.Element(A + "rPr") is { } runProperties ? new XElement(runProperties) : null);
                    var t = run.Element(A + "t"); if (t is null) run.Add(t = new XElement(A + "t")); t.Value = parts[part];
                    PatchRun(run, value, hyperlinkRelationship); Insert(paragraph, run);
                }
            }
            if (!paragraph.Elements().Any(IsTextRun)) Insert(paragraph, new XElement(A + "r", new XElement(A + "t", "")));
            // DrawingML has an ordered paragraph property content model.
            OrderParagraphProperties(properties);
            output.Add(paragraph);
        }
        if (output.Count != paragraphs.Count) throw new ArgumentException("Each text paragraph must be an object.");
        // Fields cannot silently disappear when an ordinary text range is replaced.
        foreach (var field in originals.SelectMany(p => p.Elements(A + "fld")))
            if (!output.SelectMany(p => p.Elements(A + "fld")).Any(f => f.Attribute("id")?.Value == field.Attribute("id")?.Value))
                throw new DocumentOperationException("LIVE_FIELD", "The edit would remove a live field. Keep the field or remove it explicitly.");
        body.Elements(A + "p").Remove(); body.Add(output);
    }
    internal static void Format(XElement body, JsonObject style)
    {
        var paragraphs = new JsonArray(); var sourceParagraph = 0;
        foreach (var paragraph in body.Elements(A + "p"))
        {
            var item = new JsonObject { ["sourceParagraph"] = sourceParagraph }; var runs = new JsonArray(); var sourceRun = 0;
            foreach (var key in new[] { "alignment", "list", "marker", "listLevel", "spaceBefore", "spaceAfter", "marginLeft", "marginRight", "linePercent" }) if (style.ContainsKey(key)) item[key] = style[key]?.DeepClone();
            if (style.ContainsKey("indentDelta")) item["marginLeft"] = Math.Max(0, (double.TryParse(paragraph.Element(A + "pPr")?.Attribute("marL")?.Value, CultureInfo.InvariantCulture, out var indent) ? indent / 9525 : 0) + style.Number("indentDelta"));
            foreach (var source in paragraph.Elements().Where(IsTextRun))
            {
                var value = new JsonObject { ["sourceParagraph"] = sourceParagraph, ["sourceRun"] = sourceRun++, ["text"] = Text(source) };
                foreach (var key in new[] { "bold", "italic", "underline", "strike", "fontFamily", "fontSize", "color", "highlight", "clear" }) if (style.ContainsKey(key)) value[key] = style[key]?.DeepClone();
                runs.Add(value);
            }
            if (runs.Count == 0) { var value = new JsonObject { ["text"] = "", ["sourceParagraph"] = sourceParagraph, ["sourceRun"] = -1 }; foreach (var key in new[] { "bold", "italic", "underline", "strike", "fontFamily", "fontSize", "color", "highlight", "clear" }) if (style.ContainsKey(key)) value[key] = style[key]?.DeepClone(); runs.Add(value); }
            item["runs"] = runs; paragraphs.Add(item); sourceParagraph++;
        }
        if (paragraphs.Count > 0) Apply(body, paragraphs);
    }
    private static void Insert(XElement paragraph, XElement run) { if (paragraph.Element(A + "endParaRPr") is { } end) end.AddBeforeSelf(run); else paragraph.Add(run); }
    private static bool IsTextRun(XElement node) => node.Name == A + "r" || node.Name == A + "br" || node.Name == A + "fld";
    private static string Text(XElement node) => node.Name == A + "br" ? "\n" : node.Element(A + "t")?.Value ?? "";
    private static bool Changed(JsonObject value, JsonObject? baseline, string key) => value.ContainsKey(key) && (baseline is null || !JsonNode.DeepEquals(value[key], baseline[key]));
    private static string Allowed(string value, params string[] values) => values.Contains(value, StringComparer.Ordinal) ? value : throw new ArgumentException("Unsupported paragraph alignment.");
    private static void PatchRun(XElement run, JsonObject value, Func<string, string>? hyperlinkRelationship)
    {
        var baseline = value["base"] as JsonObject; var properties = run.Element(A + "rPr");
        void Ensure() { if (properties is null) { properties = new XElement(A + "rPr"); run.AddFirst(properties); } }
        if (value.Bool("clear") && properties is not null)
        {
            foreach (var name in new[] { "b", "i", "u", "strike", "sz", "spc", "baseline" }) properties.SetAttributeValue(name, null);
            properties.Elements().Where(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "highlight" or "latin" or "ea" or "cs" or "sym").Remove();
        }
        void Flag(string key, string attribute, string enabled, string disabled) { if (!Changed(value, baseline, key)) return; Ensure(); properties!.SetAttributeValue(attribute, value.Bool(key) ? enabled : disabled); }
        Flag("bold", "b", "1", "0"); Flag("italic", "i", "1", "0"); Flag("underline", "u", "sng", "none"); Flag("strike", "strike", "sngStrike", "noStrike");
        if (Changed(value, baseline, "fontSize")) { var size = value.Number("fontSize", 20); if (size is < 1 or > 400) throw new ArgumentException("Font size must be 1–400pt."); Ensure(); properties!.SetAttributeValue("sz", Math.Round(size * 100).ToString(CultureInfo.InvariantCulture)); }
        if (Changed(value, baseline, "fontFamily"))
        {
            var family = value.Text("fontFamily"); if (family.Length is < 1 or > 256) throw new ArgumentException("Choose a valid font family."); Ensure();
            foreach (var script in new[] { "latin", "ea", "cs" }) { var face = properties!.Element(A + script); if (face is null) properties.Add(face = new XElement(A + script)); face.SetAttributeValue("typeface", family); }
        }
        if (Changed(value, baseline, "color"))
        {
            var color = value.Text("color", "#000000").TrimStart('#'); if (color.Length == 8) color = color[2..];
            if (color.Length != 6 || !color.All(Uri.IsHexDigit)) throw new ArgumentException("Choose a six-digit RGB text color."); Ensure();
            properties!.Elements().Where(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill").Remove();
            properties.Add(new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color.ToUpperInvariant()))));
        }
        if (Changed(value, baseline, "highlight"))
        {
            var highlight = value.Text("highlight", "transparent"); Ensure(); properties!.Element(A + "highlight")?.Remove();
            if (highlight != "transparent") { var color = highlight.TrimStart('#'); if (color.Length != 6 || !color.All(Uri.IsHexDigit)) throw new ArgumentException("Choose a six-digit RGB highlight color."); properties.Add(new XElement(A + "highlight", new XElement(A + "srgbClr", new XAttribute("val", color.ToUpperInvariant())))); }
        }
        if (Changed(value, baseline, "hyperlink"))
        {
            var link = value.Text("hyperlink"); Ensure(); properties!.Element(A + "hlinkClick")?.Remove();
            if (link.Length > 0)
            {
                if (link.Length > 16384 || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto") || hyperlinkRelationship is null) throw new ArgumentException("Choose a web or email hyperlink.");
                properties.Add(new XElement(A + "hlinkClick", new XAttribute(R + "id", hyperlinkRelationship(link))));
            }
        }
        if (properties is not null)
        {
            var order = new[] { "ln", "noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill", "effectLst", "effectDag", "highlight", "uLnTx", "uLn", "uFillTx", "uFill", "latin", "ea", "cs", "sym", "hlinkClick", "hlinkMouseOver", "rtl", "extLst" };
            var children = properties.Elements().OrderBy(e => { var i = Array.IndexOf(order, e.Name.LocalName); return i < 0 ? order.Length - 1 : i; }).ToArray(); children.Remove(); properties.Add(children);
        }
    }
    private static void OrderParagraphProperties(XElement properties)
    {
        var order = new[] { "lnSpc", "spcBef", "spcAft", "buClrTx", "buClr", "buSzTx", "buSzPct", "buSzPts", "buFontTx", "buFont", "buNone", "buAutoNum", "buChar", "buBlip", "tabLst", "defRPr", "extLst" };
        var children = properties.Elements().OrderBy(e => { var i = Array.IndexOf(order, e.Name.LocalName); return i < 0 ? order.Length - 1 : i; }).ToArray(); children.Remove(); properties.Add(children);
    }
}

internal sealed partial class PresentationDocumentFormat
{
    private static bool ApplyRichText(ArchivePackage package, string main, XDocument presentation, string operation, JsonObject args)
    {
        if (operation is not ("set_rich_text" or "set_table_rich_text")) return false;
        var selected = Slides(presentation).FirstOrDefault(s => s.Attribute("id")?.Value == args.Required("slideId", 32)) ?? throw new ArgumentException("Choose a slide.");
        var part = package.RelatedPart(main, selected.Attribute(R + "id")!.Value); var xml = package.Xml(part);
        var shape = xml.Descendants().FirstOrDefault(s => (s.Name == Pn + "sp" || s.Name == Pn + "graphicFrame") && ShapeId(s) == args.Required("shapeId", 32)) ?? throw new ArgumentException("Choose a text shape.");
        var cell = operation == "set_table_rich_text" ? shape.Descendants(A + "tbl").FirstOrDefault()?.Elements(A + "tr").ElementAtOrDefault(args.Int("row", -1))?.Elements(A + "tc").ElementAtOrDefault(args.Int("column", -1)) : null;
        if (operation == "set_table_rich_text" && (cell is null || cell.Attribute("hMerge")?.Value is "1" or "true" || cell.Attribute("vMerge")?.Value is "1" or "true")) throw new ArgumentException("Choose an editable table cell.");
        var body = operation == "set_table_rich_text" ? cell!.Element(A + "txBody") : shape.Element(Pn + "txBody");
        if (body is null) throw new ArgumentException("This shape or table cell has no text body.");
        if (args["paragraphs"] is not JsonArray paragraphs) throw new ArgumentException("Supply rich text paragraphs.");
        string Hyperlink(string target)
        {
            var relationPart = ArchivePackage.RelationshipsPart(part); var relations = package.OptionalXml(relationPart);
            var existing = relations?.Root?.Elements().FirstOrDefault(r => r.Attribute("Type")?.Value == R.NamespaceName + "/hyperlink" && r.Attribute("TargetMode")?.Value == "External" && r.Attribute("Target")?.Value == target);
            if (existing?.Attribute("Id") is { } existingId) return existingId.Value;
            var id = "rNawaLink" + Guid.NewGuid().ToString("N"); package.AddRelationship(part, id, R.NamespaceName + "/hyperlink", target);
            relations = package.Xml(relationPart); relations.Root!.Elements().Single(r => r.Attribute("Id")?.Value == id).SetAttributeValue("TargetMode", "External"); package.SetXml(relationPart, relations); return id;
        }
        PresentationRichText.Apply(body, paragraphs, Hyperlink); package.SetXml(part, xml); return true;
    }
}
