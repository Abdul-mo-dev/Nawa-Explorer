using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed class SpreadsheetStyles
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly ArchivePackage package; private readonly string main, part; private readonly XDocument styles;
    private readonly IReadOnlyDictionary<string, string> theme;
    internal SpreadsheetStyles(ArchivePackage package, string main)
    {
        this.package = package; this.main = main;
        theme = SpreadsheetTheme.Read(package, main);
        var relation = package.OptionalXml(ArchivePackage.RelationshipsPart(main))?.Root?.Elements().FirstOrDefault(x => ((string?)x.Attribute("Type"))?.EndsWith("/styles", StringComparison.Ordinal) == true);
        part = relation is null ? main[..(main.LastIndexOf('/') + 1)] + "styles.xml" : package.RelatedPart(main, (string?)relation.Attribute("Id") ?? "");
        styles = package.OptionalXml(part) ?? Default();
    }
    private static XDocument Default() => new(new XElement(S + "styleSheet",
        new XElement(S + "fonts", new XAttribute("count", 1), new XElement(S + "font", new XElement(S + "sz", new XAttribute("val", 11)), new XElement(S + "color", new XAttribute("theme", 1)), new XElement(S + "name", new XAttribute("val", "Calibri")), new XElement(S + "family", new XAttribute("val", 2)))),
        new XElement(S + "fills", new XAttribute("count", 2), new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "none"))), new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "gray125")))),
        new XElement(S + "borders", new XAttribute("count", 1), new XElement(S + "border", new XElement(S + "left"), new XElement(S + "right"), new XElement(S + "top"), new XElement(S + "bottom"), new XElement(S + "diagonal"))),
        new XElement(S + "cellStyleXfs", new XAttribute("count", 1), new XElement(S + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0))),
        new XElement(S + "cellXfs", new XAttribute("count", 1), new XElement(S + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("xfId", 0))),
        new XElement(S + "cellStyles", new XAttribute("count", 1), new XElement(S + "cellStyle", new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0)))));
    private XElement At(string group, int index) => styles.Root!.Element(S + group)?.Elements().ElementAtOrDefault(index) ?? throw new InvalidDataException("The workbook has an invalid style index.");
    private static bool Flag(XElement? element) => element is not null && element.Attribute("val")?.Value is not ("0" or "false");
    internal JsonObject Describe(int index)
    {
        var xf = At("cellXfs", index); var font = At("fonts", (int?)xf.Attribute("fontId") ?? 0); var fill = At("fills", (int?)xf.Attribute("fillId") ?? 0); var alignment = xf.Element(S + "alignment");
        var borders = new JsonObject(); foreach (var edge in At("borders", (int?)xf.Attribute("borderId") ?? 0).Elements().Where(e => e.Attribute("style") is not null)) borders[edge.Name.LocalName] = new JsonObject { ["style"] = edge.Attribute("style")!.Value, ["color"] = Color(edge.Element(S + "color")) ?? "#808080" };
        return new JsonObject { ["fontFamily"] = (string?)font.Element(S + "name")?.Attribute("val") ?? "Calibri", ["fontSize"] = (double?)font.Element(S + "sz")?.Attribute("val") ?? 11,
            ["bold"] = Flag(font.Element(S + "b")), ["italic"] = Flag(font.Element(S + "i")), ["underline"] = Flag(font.Element(S + "u")), ["strike"] = Flag(font.Element(S + "strike")),
            ["foreground"] = Color(font.Element(S + "color")), ["background"] = fill.Element(S + "patternFill")?.Attribute("patternType")?.Value == "solid" ? Color(fill.Descendants(S + "fgColor").FirstOrDefault()) : null,
            ["horizontalAlignment"] = (string?)alignment?.Attribute("horizontal") ?? "general", ["verticalAlignment"] = (string?)alignment?.Attribute("vertical") ?? "bottom", ["wrapText"] = alignment?.Attribute("wrapText")?.Value is "1" or "true", ["numberFormat"] = NumberFormat(index), ["borders"] = borders };
    }
    private string? Color(XElement? color)
    {
        string? result = null;
        if ((string?)color?.Attribute("rgb") is { } rgb && rgb.Length is 6 or 8) result = "#" + rgb[^6..];
        else if ((int?)color?.Attribute("theme") is { } index)
        { string[] names = ["lt1", "dk1", "lt2", "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"]; if (index >= 0 && index < names.Length) result = theme.GetValueOrDefault(names[index]); }
        else if ((int?)color?.Attribute("indexed") is int indexed && indexed >= 0 && indexed < 64)
        { var c = ClosedXML.Excel.XLColor.FromIndex(indexed).Color; result = $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
        if (result is null || !double.TryParse(color?.Attribute("tint")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var tint) || !double.IsFinite(tint) || tint == 0) return result;
        if (!SkiaSharp.SKColor.TryParse(result, out var parsed)) return result;
        tint = Math.Clamp(tint, -1, 1); parsed.ToHsl(out var hue, out var saturation, out var lightness);
        var shaded = SkiaSharp.SKColor.FromHsl(hue, saturation, (float)(tint < 0 ? lightness * (1 + tint) : lightness * (1 - tint) + 100 * tint));
        return $"#{shaded.Red:X2}{shaded.Green:X2}{shaded.Blue:X2}";
    }
    internal string NumberFormat(int index)
    {
        var id = (int?)At("cellXfs", index).Attribute("numFmtId") ?? 0;
        var custom = styles.Root!.Element(S + "numFmts")?.Elements(S + "numFmt").FirstOrDefault(x => (int?)x.Attribute("numFmtId") == id);
        if (custom is not null) return (string?)custom.Attribute("formatCode") ?? "General";
        return id switch { 0 => "General", 1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00", 9 => "0%", 10 => "0.00%", 11 => "0.00E+00", 12 => "# ?/?", 13 => "# ??/??", 14 => "m/d/yy", 15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy", 18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "m/d/yy h:mm", 37 => "#,##0 ;(#,##0)", 38 => "#,##0 ;[Red](#,##0)", 39 => "#,##0.00;(#,##0.00)", 40 => "#,##0.00;[Red](#,##0.00)", 45 => "mm:ss", 46 => "[h]:mm:ss", 47 => "mmss.0", 48 => "##0.0E+0", 49 => "@", _ => "General" };
    }
    internal int Apply(int current, JsonObject changes)
    {
        var xf = new XElement(At("cellXfs", current));
        var fontKeys = new[] { "bold", "italic", "underline", "strike", "fontFamily", "fontSize", "foreground" };
        if (fontKeys.Any(changes.ContainsKey))
        {
            var font = new XElement(At("fonts", (int?)xf.Attribute("fontId") ?? 0));
            foreach (var (key, tag) in new[] { ("bold", "b"), ("italic", "i"), ("underline", "u"), ("strike", "strike") })
            {
                if (!changes.ContainsKey(key)) continue; font.Element(S + tag)?.Remove(); if (changes.Flag(key)) font.Add(new XElement(S + tag));
            }
            if (changes.ContainsKey("fontFamily")) { var family = changes.Required("fontFamily", 100); if (string.IsNullOrWhiteSpace(family)) throw new ArgumentException("Choose a font name."); SetFont(font, "name", family); }
            if (changes.ContainsKey("fontSize")) { var size = changes.Number("fontSize"); if (size is < 1 or > 409) throw new ArgumentException("Font size must be between 1 and 409 points."); SetFont(font, "sz", size.ToString(CultureInfo.InvariantCulture)); }
            if (changes.ContainsKey("foreground"))
            {
                font.Element(S + "color")?.Remove(); var color = changes.Text("foreground");
                font.Add(new XElement(S + "color", color.Length == 0 ? new XAttribute("auto", "1") : new XAttribute("rgb", Rgb(color))));
            }
            // CT_Font is an ordered sequence in the spreadsheet schema.
            OrderChildren(font, ["b", "i", "strike", "condense", "extend", "outline", "shadow", "u", "vertAlign", "sz", "color", "name", "family", "charset", "scheme"]);
            xf.SetAttributeValue("fontId", Add("fonts", font)); xf.SetAttributeValue("applyFont", "1");
        }
        if (changes.ContainsKey("background"))
        {
            var color = changes.Text("background");
            var fill = color.Length == 0 ? new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "none"))) : new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "solid"), new XElement(S + "fgColor", new XAttribute("rgb", Rgb(color))), new XElement(S + "bgColor", new XAttribute("indexed", 64))));
            xf.SetAttributeValue("fillId", Add("fills", fill)); xf.SetAttributeValue("applyFill", "1");
        }
        if (changes.ContainsKey("numberFormat"))
        {
            var code = changes.Required("numberFormat", 255); var group = styles.Root!.Element(S + "numFmts");
            if (group is null) { group = new XElement(S + "numFmts", new XAttribute("count", 0)); styles.Root.AddFirst(group); }
            var format = group.Elements().FirstOrDefault(x => (string?)x.Attribute("formatCode") == code);
            if (format is null) { var id = Math.Max(164, group.Elements().Select(x => (int?)x.Attribute("numFmtId") ?? 0).DefaultIfEmpty(163).Max() + 1); format = new XElement(S + "numFmt", new XAttribute("numFmtId", id), new XAttribute("formatCode", code)); group.Add(format); group.SetAttributeValue("count", group.Elements().Count()); }
            xf.SetAttributeValue("numFmtId", (string?)format.Attribute("numFmtId")); xf.SetAttributeValue("applyNumberFormat", "1");
        }
        if (changes.ContainsKey("border"))
        {
            var value = changes.Text("border"); if (value is not ("none" or "thin" or "medium" or "thick" or "dashed" or "dotted" or "double")) throw new ArgumentException("Unsupported border style.");
            var border = new XElement(At("borders", (int?)xf.Attribute("borderId") ?? 0));
            foreach (var edge in new[] { "left", "right", "top", "bottom" }) { var node = border.Element(S + edge); if (node is null) { node = new XElement(S + edge); border.Add(node); } node.RemoveAttributes(); node.RemoveNodes(); if (value != "none") { node.SetAttributeValue("style", value); node.Add(new XElement(S + "color", new XAttribute("rgb", Rgb(changes.Text("borderColor", "#808080"))))); } }
            OrderChildren(border, ["start", "end", "left", "right", "top", "bottom", "diagonal", "vertical", "horizontal"]);
            xf.SetAttributeValue("borderId", Add("borders", border)); xf.SetAttributeValue("applyBorder", "1");
        }
        if (changes["borders"] is JsonObject edges)
        {
            var border = new XElement(S + "border");
            foreach (var edge in new[] { "start", "end", "left", "right", "top", "bottom", "diagonal", "vertical", "horizontal" })
            {
                if (edge is "start" or "end" && !edges.ContainsKey(edge)) continue;
                var node = new XElement(S + edge); var definition = edges[edge] as JsonObject;
                var value = definition?.Text("style", "none") ?? "none";
                if (value is not ("none" or "thin" or "medium" or "thick" or "dashed" or "dotted" or "double" or "hair" or "mediumDashed" or "dashDot" or "mediumDashDot" or "dashDotDot" or "mediumDashDotDot" or "slantDashDot")) throw new ArgumentException("Unsupported cell-edge border style.");
                if (value != "none") { node.SetAttributeValue("style", value); node.Add(new XElement(S + "color", new XAttribute("rgb", Rgb(definition!.Text("color", "#808080"))))); }
                border.Add(node);
            }
            xf.SetAttributeValue("borderId", Add("borders", border)); xf.SetAttributeValue("applyBorder", "1");
        }
        if (new[] { "horizontalAlignment", "verticalAlignment", "wrapText" }.Any(changes.ContainsKey))
        {
            var alignment = xf.Element(S + "alignment"); if (alignment is null) { alignment = new XElement(S + "alignment"); var before = xf.Element(S + "protection") ?? xf.Element(S + "extLst"); if (before is null) xf.Add(alignment); else before.AddBeforeSelf(alignment); }
            foreach (var (key, attribute, allowed) in new[] { ("horizontalAlignment", "horizontal", new[] { "general", "left", "center", "right", "justify", "fill", "distributed" }), ("verticalAlignment", "vertical", new[] { "top", "center", "bottom", "justify", "distributed" }) })
            { if (!changes.ContainsKey(key)) continue; var value = changes.Text(key); if (!allowed.Contains(value)) throw new ArgumentException("Unsupported cell alignment."); alignment.SetAttributeValue(attribute, value); }
            if (changes.ContainsKey("wrapText")) alignment.SetAttributeValue("wrapText", changes.Flag("wrapText") ? "1" : "0");
            xf.SetAttributeValue("applyAlignment", "1");
        }
        return Add("cellXfs", xf);
    }
    private int Add(string groupName, XElement value)
    {
        var group = styles.Root!.Element(S + groupName) ?? throw new InvalidDataException("The workbook style table is incomplete.");
        var items = group.Elements().ToArray(); for (var i = 0; i < items.Length; i++) if (XNode.DeepEquals(items[i], value)) return i;
        if (items.Length >= 65_000) throw new DocumentOperationException("STYLE_LIMIT", "The workbook style limit would be exceeded.");
        group.Add(value); group.SetAttributeValue("count", items.Length + 1); return items.Length;
    }
    private static void SetFont(XElement font, string element, string value) { font.Element(S + element)?.Remove(); font.Add(new XElement(S + element, new XAttribute("val", value))); }
    private static void OrderChildren(XElement parent, string[] order)
    {
        var children = parent.Elements().OrderBy(e => { var index = Array.IndexOf(order, e.Name.LocalName); return index < 0 ? int.MaxValue : index; }).ToArray();
        parent.ReplaceNodes(children);
    }
    private static string Rgb(string value) { var hex = value.TrimStart('#'); if (!Regex.IsMatch(hex, "^(?:[A-Fa-f0-9]{6}|[A-Fa-f0-9]{8})$", RegexOptions.CultureInvariant)) throw new ArgumentException("Use a hexadecimal RGB or ARGB color."); return (hex.Length == 6 ? "FF" + hex : hex).ToUpperInvariant(); }
    internal int AddDifferential(JsonObject changes)
    {
        var index = Apply(0, changes); var xf = At("cellXfs", index); var differential = new XElement(S + "dxf");
        if (new[] { "bold", "italic", "underline", "strike", "fontFamily", "fontSize", "foreground" }.Any(changes.ContainsKey)) differential.Add(new XElement(At("fonts", (int?)xf.Attribute("fontId") ?? 0)));
        if (changes.ContainsKey("numberFormat")) differential.Add(new XElement(S + "numFmt", new XAttribute("numFmtId", (int?)xf.Attribute("numFmtId") ?? 0), new XAttribute("formatCode", changes.Text("numberFormat"))));
        if (changes.ContainsKey("background")) differential.Add(new XElement(At("fills", (int?)xf.Attribute("fillId") ?? 0)));
        if (xf.Element(S + "alignment") is { } alignment) differential.Add(new XElement(alignment));
        if (changes.ContainsKey("border")) differential.Add(new XElement(At("borders", (int?)xf.Attribute("borderId") ?? 0)));
        var group = styles.Root!.Element(S + "dxfs"); if (group is null) { group = new XElement(S + "dxfs", new XAttribute("count", 0)); var next = styles.Root.Elements().FirstOrDefault(e => e.Name.LocalName is "tableStyles" or "colors" or "extLst"); if (next is null) styles.Root.Add(group); else next.AddBeforeSelf(group); }
        return Add("dxfs", differential);
    }
    internal JsonObject ConditionalStyle(JsonObject normal, XElement rule)
    {
        var index = (int?)rule.Attribute("dxfId"); if (index is null) return normal;
        var differential = styles.Root!.Element(S + "dxfs")?.Elements(S + "dxf").ElementAtOrDefault(index.Value); if (differential is null) return normal;
        var result = (JsonObject)normal.DeepClone(); var font = differential.Element(S + "font");
        if (font is not null)
        {
            foreach (var (key, tag) in new[] { ("bold", "b"), ("italic", "i"), ("underline", "u"), ("strike", "strike") }) if (font.Element(S + tag) is { } node) result[key] = Flag(node);
            if (font.Element(S + "color") is { } color) result["foreground"] = Color(color);
            if (font.Element(S + "name")?.Attribute("val") is { } name) result["fontFamily"] = name.Value;
            if ((double?)font.Element(S + "sz")?.Attribute("val") is { } size) result["fontSize"] = size;
        }
        if (differential.Element(S + "fill")?.Descendants(S + "fgColor").FirstOrDefault() is { } fill) result["background"] = Color(fill);
        if (differential.Element(S + "numFmt")?.Attribute("formatCode") is { } format) result["numberFormat"] = format.Value;
        if (differential.Element(S + "alignment") is { } align) { if (align.Attribute("horizontal") is { } horizontal) result["horizontalAlignment"] = horizontal.Value; if (align.Attribute("vertical") is { } vertical) result["verticalAlignment"] = vertical.Value; if (align.Attribute("wrapText") is { } wrap) result["wrapText"] = wrap.Value is "1" or "true"; }
        return result;
    }
    internal void Save()
    {
        if (!package.Contains(part)) { var folder = main[..(main.LastIndexOf('/') + 1)]; package.AddRelationship(main, "rNawaStyles" + Guid.NewGuid().ToString("N"), ArchivePackage.RelationshipIds.NamespaceName + "/styles", part[folder.Length..]); package.AddContentType(part, "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"); }
        package.SetXml(part, styles);
    }
}
