using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal static partial class PresentationScene
{
    private static void ReadTable(ArchivePackage package, string main, XElement table, JsonObject item, XElement? defaults, XDocument? theme, Dictionary<string, string> colors, Func<XElement, XElement?, XElement?, JsonArray> paragraphs, List<string> warnings)
    {
        var rows = table.Elements(A + "tr").ToArray(); var columns = table.Element(A + "tblGrid")?.Elements(A + "gridCol").ToArray() ?? [];
        if (rows.Length > 2048 || columns.Length > 512 || rows.Sum(r => r.Elements(A + "tc").Count()) > 10000) throw new DocumentOperationException("TABLE_LIMIT", "A slide table exceeds the native 10,000-cell/2,048-row/512-column preview limit.");
        var properties = table.Element(A + "tblPr"); var tableStyles = Related(package, main, "tableStyles"); var definitions = tableStyles is null ? null : package.Xml(tableStyles);
        var styleId = properties?.Element(A + "tableStyleId")?.Value ?? definitions?.Root?.Attribute("def")?.Value ?? "";
        var style = properties?.Element(A + "tableStyle") ?? definitions?.Root?.Elements(A + "tblStyle").FirstOrDefault(s => string.Equals(s.Attribute("styleId")?.Value, styleId, StringComparison.OrdinalIgnoreCase)) ?? BuiltinTableStyle(styleId, colors);
        if (style is null && styleId.Length > 0 && styleId != "{2D5ABB26-0587-4C30-8999-92F81FD0307D}") warnings.Add("The table style '" + styleId + "' has no known or embedded definition. Explicit cell formatting is shown and the original style ID is retained.");
        item["kind"] = "table"; item["tableRtl"] = True(properties?.Attribute("rtl")); item["tableStyleId"] = styleId;
        foreach (var flag in new[] { "firstRow", "lastRow", "firstCol", "lastCol", "bandRow", "bandCol" }) item[flag] = True(properties?.Attribute(flag));
        item["rows"] = new JsonArray(rows.Select(row => (JsonNode)new JsonArray(row.Elements(A + "tc").Select(cell => (JsonNode?)JsonValue.Create(string.Join('\n', cell.Descendants(A + "p").Select(p => XmlText.ParagraphText(p, A))))).ToArray())).ToArray());
        item["columnWidths"] = new JsonArray(columns.Select(c => (JsonNode?)JsonValue.Create(Inches(c, "w") * 96)).ToArray()); item["rowHeights"] = new JsonArray(rows.Select(r => (JsonNode?)JsonValue.Create(Inches(r, "h") * 96)).ToArray());
        var tableBackground = style?.Element(A + "tblBg"); item["tableBackground"] = TableFill(tableBackground?.Element(A + "fill") ?? properties, tableBackground?.Element(A + "fillRef"), theme, colors).Color;
        var cells = new JsonArray(); var count = Math.Max(1, columns.Length == 0 ? rows.Select(r => r.Elements(A + "tc").Count()).DefaultIfEmpty(1).Max() : columns.Length);
        for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
        {
            var sourceCells = rows[rowIndex].Elements(A + "tc").ToArray(); var row = new JsonArray(); var column = 0;
            for (var cellIndex = 0; cellIndex < sourceCells.Length; cellIndex++)
            {
                var cell = sourceCells[cellIndex]; var cp = cell.Element(A + "tcPr"); var span = Math.Clamp((int?)cell.Attribute("gridSpan") ?? 1, 1, Math.Max(1, count - column)); var rowSpan = Math.Clamp((int?)cell.Attribute("rowSpan") ?? 1, 1, rows.Length - rowIndex);
                var parts = TableRegions(style, properties, rowIndex, column, rows.Length, count).ToArray(); var fill = "transparent"; JsonObject? gradient = null; var borders = new JsonObject(); var textDefault = new XElement(A + "defRPr");
                foreach (var region in parts)
                {
                    var cs = region.Element(A + "tcStyle"); var layerFill = TableFill(cs?.Element(A + "fill"), cs?.Element(A + "fillRef"), theme, colors);
                    if (layerFill.Present) { fill = layerFill.Color; gradient = layerFill.Gradient; }
                    var tx = region.Element(A + "tcTxStyle"); if (tx is not null) textDefault = Merge([textDefault, TableTextDefaults(tx)], A + "defRPr");
                    var edges = cs?.Element(A + "tcBdr");
                    foreach (var side in new[] { "left", "right", "top", "bottom" })
                    {
                        var outer = region.Name.LocalName == "wholeTbl";
                        var edge = side switch
                        {
                            "left" when outer && column > 0 => edges?.Element(A + "insideV"),
                            "right" when outer && column + span < count => edges?.Element(A + "insideV"),
                            "top" when outer && rowIndex > 0 => edges?.Element(A + "insideH"),
                            "bottom" when outer && rowIndex + rowSpan < rows.Length => edges?.Element(A + "insideH"),
                            _ => edges?.Element(A + side)
                        };
                        if (edge is not null) borders[side] = TableBorder(edge.Element(A + "ln"), edge.Element(A + "lnRef"), theme, colors);
                    }
                }
                var ownFill = TableFill(cp, null, theme, colors); if (ownFill.Present) { fill = ownFill.Color; gradient = ownFill.Gradient; }
                foreach (var (xmlName, name) in new[] { ("lnL", "left"), ("lnR", "right"), ("lnT", "top"), ("lnB", "bottom"), ("lnTlToBr", "diagonalDown"), ("lnBlToTr", "diagonalUp") })
                    if (cp?.Element(A + xmlName) is { } edge) borders[name] = TableBorder(edge, null, theme, colors);
                if (cp?.Elements().Any(e => e.Name.LocalName is "blipFill" or "pattFill" or "cell3D") == true || parts.Any(p => p.Descendants().Any(e => e.Name.LocalName is "blipFill" or "pattFill" or "cell3D"))) warnings.Add("A table cell picture/pattern fill or 3D bevel is preserved but not reproduced in this native preview.");
                var textDefaults = new XElement(A + "lstStyle"); for (var level = 1; level <= 9; level++) { var p = Merge([defaults?.Element(A + ("lvl" + level + "pPr"))], A + ("lvl" + level + "pPr")); var merged = Merge([p.Element(A + "defRPr"), textDefault], A + "defRPr"); p.Element(A + "defRPr")?.Remove(); p.Add(merged); textDefaults.Add(p); }
                var body = cell.Element(A + "txBody"); var bodyProperties = body?.Element(A + "bodyPr"); var text = body is null ? new JsonArray() : paragraphs(body, textDefaults, null);
                row.Add(new JsonObject { ["gridColumn"] = column, ["paragraphs"] = text, ["text"] = string.Join('\n', text.OfType<JsonObject>().Select(p => p["text"]?.ToString() ?? "")), ["fill"] = fill, ["gradient"] = gradient, ["borders"] = borders, ["rowSpan"] = rowSpan, ["columnSpan"] = span, ["horizontalMerge"] = True(cell.Attribute("hMerge")), ["verticalMerge"] = True(cell.Attribute("vMerge")), ["textAnchor"] = cp?.Attribute("anchor")?.Value ?? bodyProperties?.Attribute("anchor")?.Value ?? "t", ["insetLeft"] = Inches(cp, "marL", .1) * 96, ["insetRight"] = Inches(cp, "marR", .1) * 96, ["insetTop"] = Inches(cp, "marT", .05) * 96, ["insetBottom"] = Inches(cp, "marB", .05) * 96, ["textRotation"] = N(bodyProperties, "rot") / 60000, ["verticalText"] = cp?.Attribute("vert")?.Value ?? bodyProperties?.Attribute("vert")?.Value ?? "horz", ["fontScale"] = N(bodyProperties?.Element(A + "normAutofit"), "fontScale", 100000) / 100000 });
                // Normal DrawingML carries explicit hMerge followers. Some producers
                // omit them; infer a compact row only when the grid has more columns.
                column += sourceCells.Length < count && span > 1 && (cellIndex + 1 >= sourceCells.Length || !True(sourceCells[cellIndex + 1].Attribute("hMerge"))) ? span : 1;
            }
            cells.Add(row);
        }
        item["tableCells"] = cells;
    }
    private static IEnumerable<XElement> TableRegions(XElement? style, XElement? properties, int row, int column, int rows, int columns)
    {
        if (style is null) yield break;
        bool Flag(string key) => True(properties?.Attribute(key));
        var firstRow = Flag("firstRow") && row == 0; var lastRow = Flag("lastRow") && row == rows - 1; var firstColumn = Flag("firstCol") && column == 0; var lastColumn = Flag("lastCol") && column == columns - 1;
        var names = new List<string> { "wholeTbl" };
        if (Flag("bandRow") && !firstRow && !lastRow) names.Add((row - (Flag("firstRow") ? 1 : 0)) % 2 == 0 ? "band1H" : "band2H");
        if (Flag("bandCol") && !firstColumn && !lastColumn) names.Add((column - (Flag("firstCol") ? 1 : 0)) % 2 == 0 ? "band1V" : "band2V");
        if (lastColumn) names.Add("lastCol"); if (firstColumn) names.Add("firstCol"); if (lastRow) names.Add("lastRow"); if (lastRow && lastColumn) names.Add("seCell"); if (lastRow && firstColumn) names.Add("swCell"); if (firstRow) names.Add("firstRow"); if (firstRow && lastColumn) names.Add("neCell"); if (firstRow && firstColumn) names.Add("nwCell");
        foreach (var name in names) if (style.Element(A + name) is { } region) yield return region;
    }
    private static XElement TableTextDefaults(XElement style)
    {
        var result = new XElement(A + "defRPr"); foreach (var flag in new[] { "b", "i" }) if (style.Attribute(flag) is { } value) result.SetAttributeValue(flag, value.Value is "on" or "1" or "true" ? "1" : "0");
        var reference = style.Element(A + "fontRef"); var prefix = reference?.Attribute("idx")?.Value == "major" ? "+mj-" : "+mn-";
        foreach (var (bucket, suffix) in new[] { ("latin", "lt"), ("ea", "ea"), ("cs", "cs") })
        { if (style.Element(A + "font")?.Element(A + bucket) is { } face) result.Add(new XElement(face)); else if (reference is not null) result.Add(new XElement(A + bucket, new XAttribute("typeface", prefix + suffix))); }
        var color = style.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("Clr", StringComparison.Ordinal)) ?? reference?.Elements().FirstOrDefault(); if (color is not null) result.Add(new XElement(A + "solidFill", new XElement(color)));
        return result;
    }
    private static (bool Present, string Color, JsonObject? Gradient) TableFill(XElement? container, XElement? reference, XDocument? theme, Dictionary<string, string> colors)
    {
        var fill = container?.Elements().FirstOrDefault(e => e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill"); var palette = colors;
        if (fill is null && reference is not null && N(reference, "idx") >= 1)
        {
            var index = (int)N(reference, "idx"); var list = theme?.Descendants(A + (index >= 1001 ? "bgFillStyleLst" : "fillStyleLst")).FirstOrDefault(); fill = list?.Elements().ElementAtOrDefault(index >= 1001 ? index - 1001 : index - 1);
            palette = new Dictionary<string, string>(colors) { ["phClr"] = NodeColor(reference.Elements().FirstOrDefault(), "transparent", colors) };
        }
        if (fill is null) return (false, "transparent", null);
        if (fill.Name == A + "noFill") return (true, "transparent", null);
        if (fill.Name == A + "solidFill") return (true, NodeColor(fill.Elements().FirstOrDefault(), "transparent", palette), null);
        if (fill.Name == A + "gradFill") return (true, "transparent", new JsonObject { ["angle"] = N(fill.Element(A + "lin"), "ang") / 60000, ["radial"] = fill.Element(A + "path") is not null, ["stops"] = new JsonArray(fill.Element(A + "gsLst")?.Elements(A + "gs").Select(stop => (JsonNode)new JsonObject { ["position"] = N(stop, "pos") / 100000, ["color"] = NodeColor(stop.Elements().FirstOrDefault(), "transparent", palette) }).ToArray() ?? []) });
        return (true, "transparent", null);
    }
    private static JsonObject TableBorder(XElement? line, XElement? reference, XDocument? theme, Dictionary<string, string> colors)
    {
        var palette = colors;
        if (line is null && reference is not null)
        { var index = (int)N(reference, "idx"); if (index < 1) return new() { ["color"] = "transparent", ["width"] = 0 }; line = theme?.Descendants(A + "lnStyleLst").FirstOrDefault()?.Elements(A + "ln").ElementAtOrDefault(index - 1); palette = new Dictionary<string, string>(colors) { ["phClr"] = NodeColor(reference.Elements().FirstOrDefault(), colors["tx1"], colors) }; }
        return new() { ["color"] = FillColor(line, "transparent", palette), ["width"] = N(line, "w", 12700) / 9525, ["dash"] = line?.Element(A + "prstDash")?.Attribute("val")?.Value ?? "solid", ["compound"] = line?.Attribute("cmpd")?.Value ?? "sng" };
    }
}
