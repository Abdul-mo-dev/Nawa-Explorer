using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Bounded semantic reader for classic DrawingML and Office 2016 chartEx charts.
/// Source packages are never changed by a preview. Sparse caches keep their point indices.</summary>
public static class OfficeChartReader
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace X = "http://schemas.microsoft.com/office/drawing/2014/chartex";
    internal static readonly string[] Palette = ["#1469BC", "#E8663F", "#2D8C74", "#8064A2", "#C49A24", "#4BACC6", "#B14875", "#748C45"];
    public const int MaximumPoints = 10000;
    public const int MaximumSeries = 20;

    public static JsonObject Read(XDocument xml, IReadOnlyDictionary<string, string>? theme = null, Func<string, IEnumerable<int>>? hiddenPoints = null)
    {
        if (xml.Root?.Name.Namespace == X) return ReadExtended(xml, theme);
        var chart = xml.Root?.Element(C + "chart"); var plot = chart?.Element(C + "plotArea");
        var result = new JsonObject { ["title"] = Text(chart?.Element(C + "title")), ["type"] = "unknown", ["series"] = new JsonArray(), ["nativePreview"] = true,
            ["legend"] = chart?.Element(C + "legend") is not null, ["legendPosition"] = V(chart?.Element(C + "legend"), "legendPos", "b"), ["blanks"] = V(chart, "dispBlanksAs", "gap"),
            ["fill"] = Color(xml.Root?.Element(C + "spPr"), "#FFFFFF", theme), ["plotFill"] = Color(plot?.Element(C + "spPr"), "transparent", theme) };
        var warnings = new List<string>(); var groups = plot?.Elements().Where(e => e.Name.Namespace == C && e.Name.LocalName.EndsWith("Chart", StringComparison.Ordinal)).ToArray() ?? [];
        var axes = plot?.Elements().Where(e => e.Name.LocalName is "catAx" or "valAx" or "dateAx").ToArray() ?? [];
        var allSeries = (JsonArray)result["series"]!; var types = new HashSet<string>(StringComparer.Ordinal); var date1904 = B(xml.Root, "date1904");
        var firstAxes = groups.FirstOrDefault()?.Elements(C + "axId").Select(e => e.Attribute("val")?.Value).ToHashSet() ?? [];
        XElement? Primary(bool category) => axes.FirstOrDefault(a => firstAxes.Contains(V(a, "axId")) && (category ? a.Name.LocalName is "catAx" or "dateAx" : a.Name.LocalName == "valAx"));
        var primaryY = Primary(false); var categoryAxis = Primary(true); var scatterAxes = axes.Where(a => firstAxes.Contains(V(a, "axId")) && a.Name.LocalName == "valAx").ToArray();
        if (categoryAxis is null && scatterAxes.Length >= 2) { categoryAxis = scatterAxes.FirstOrDefault(a => V(a, "axPos") is "b" or "t") ?? scatterAxes[0]; primaryY = scatterAxes.FirstOrDefault(a => a != categoryAxis); }
        var secondaryY = axes.FirstOrDefault(a => a.Name.LocalName == "valAx" && a != primaryY && a != categoryAxis);
        result["axes"] = new JsonObject { ["x"] = Axis(categoryAxis, theme), ["y"] = Axis(primaryY, theme), ["y2"] = secondaryY is null ? null : Axis(secondaryY, theme) };
        foreach (var group in groups)
        {
            var type = group.Name.LocalName switch
            {
                "barChart" or "bar3DChart" => V(group, "barDir") == "bar" ? "bar" : "column", "lineChart" or "line3DChart" => "line",
                "pieChart" or "pie3DChart" or "ofPieChart" => "pie", "doughnutChart" => "doughnut", "areaChart" or "area3DChart" => "area",
                "scatterChart" => "scatter", "bubbleChart" => "bubble", "radarChart" => "radar", "stockChart" => "stock", "surfaceChart" or "surface3DChart" => "surface", _ => "unknown"
            };
            types.Add(type); if (type == "unknown") warnings.Add("An unrecognized chart plot is preserved but cannot be drawn.");
            if (group.Name.LocalName == "ofPieChart") warnings.Add("The primary pie is displayed; a secondary pie/bar split is preserved in the file.");
            if (group.Elements(C + "ser").Count() + allSeries.Count > MaximumSeries) warnings.Add("This chart exceeds the 20-series preview budget.");
            foreach (var series in group.Elements(C + "ser").Take(MaximumSeries - allSeries.Count))
            {
                var numericCategory = series.Element(C + "xVal"); var category = series.Element(C + "cat"); var val = series.Element(C + "val") ?? series.Element(C + "yVal");
                var cats = Points(category, warnings); var values = Points(val, warnings); var xs = Points(numericCategory, warnings); var sizes = Points(series.Element(C + "bubbleSize"), warnings);
                var count = Math.Max(Math.Max(cats.Length, values.Length), Math.Max(xs.Length, sizes.Length));
                var hidden = new HashSet<int>(); if (hiddenPoints is not null && !IsFalse(V(chart, "plotVisOnly", "1"))) foreach (var formula in series.Descendants(C + "f")) hidden.UnionWith(hiddenPoints(formula.Value));
                var indices = Enumerable.Range(0, count).Where(i => !hidden.Contains(i)).ToArray();
                var format = category?.Descendants(C + "formatCode").FirstOrDefault()?.Value; var isDate = categoryAxis?.Name.LocalName == "dateAx";
                var levels = category?.Descendants(C + "lvl").Select(l => Points(l, warnings)).ToArray() ?? [];
                string Label(int i)
                {
                    if (levels.Length > 0) return string.Join(" / ", levels.Reverse().Select(l => At(l, i)).Where(s => s.Length > 0));
                    var text = At(cats, i); if (!string.IsNullOrEmpty(format) && TryNumber(text, out var value))
                    { try { if (date1904 && (isDate || new ExcelNumberFormat.NumberFormat(format).IsDateTimeFormat)) value += 1462; return new ExcelNumberFormat.NumberFormat(format).Format(value, CultureInfo.InvariantCulture); } catch (FormatException) { } }
                    return text;
                }
                var palette = Math.Max(0, I(series, "idx", allSeries.Count)); var color = Color(series.Element(C + "spPr"), theme?.GetValueOrDefault("accent" + (palette % 6 + 1)) ?? Palette[palette % Palette.Length], theme);
                var labelNode = series.Element(C + "dLbls") ?? group.Element(C + "dLbls"); var marker = series.Element(C + "marker"); var line = series.Element(C + "spPr")?.Element(A + "ln");
                var row = new JsonObject { ["name"] = series.Element(C + "tx")?.Descendants(C + "v").FirstOrDefault()?.Value ?? "Series " + (allSeries.Count + 1), ["type"] = type,
                    ["grouping"] = V(group, "grouping", "standard"), ["axis"] = secondaryY is not null && group.Elements(C + "axId").Any(e => e.Attribute("val")?.Value == V(secondaryY, "axId")) ? "secondary" : "primary",
                    ["categories"] = Strings(indices.Select(Label)), ["values"] = Numbers(indices.Select(i => At(values, i))), ["xValues"] = Numbers(indices.Select(i => At(xs, i))), ["bubbleSizes"] = Numbers(indices.Select(i => At(sizes, i))),
                    ["color"] = color, ["noFill"] = series.Element(C + "spPr")?.Element(A + "noFill") is not null, ["noLine"] = line?.Element(A + "noFill") is not null,
                    ["lineWidth"] = Math.Clamp(N(line?.Attribute("w"), 19050) / 12700, .1, 20), ["dash"] = line?.Element(A + "prstDash")?.Attribute("val")?.Value ?? "solid",
                    ["marker"] = V(marker, "symbol", type is "scatter" or "bubble" or "radar" ? "circle" : B(group, "marker") ? "circle" : "none"), ["markerSize"] = Math.Clamp(D(marker, "size", 5), 2, 72),
                    ["scatterStyle"] = V(group, "scatterStyle", "marker"), ["radarStyle"] = V(group, "radarStyle", "standard"), ["smooth"] = B(series, "smooth"), ["depth"] = group.Name.LocalName.Contains("3D", StringComparison.Ordinal),
                    ["hole"] = Math.Clamp(D(group, "holeSize", 50), 10, 90) / 100, ["firstAngle"] = D(group, "firstSliceAng", 0), ["explosion"] = Math.Clamp(D(series, "explosion", 0), 0, 400) / 100,
                    ["gapWidth"] = Math.Clamp(D(group, "gapWidth", 150), 0, 500), ["overlap"] = Math.Clamp(D(group, "overlap", 0), -100, 100), ["valueFormat"] = val?.Descendants(C + "formatCode").FirstOrDefault()?.Value ?? "General",
                    ["labels"] = Labels(labelNode), ["pointStyles"] = new JsonObject(), ["trendlines"] = new JsonArray(), ["errorBars"] = new JsonArray() };
                var pointStyles = (JsonObject)row["pointStyles"]!;
                foreach (var p in series.Elements(C + "dPt"))
                {
                    var index = Array.IndexOf(indices, I(p, "idx", -1)); if (index < 0) continue;
                    pointStyles[index.ToString(CultureInfo.InvariantCulture)] = new JsonObject { ["color"] = Color(p.Element(C + "spPr"), "", theme), ["noFill"] = p.Element(C + "spPr")?.Element(A + "noFill") is not null, ["explosion"] = D(p, "explosion", D(series, "explosion", 0)) / 100 };
                }
                foreach (var label in labelNode?.Elements(C + "dLbl") ?? [])
                { var index = Array.IndexOf(indices, I(label, "idx", -1)); if (index < 0) continue; var key = index.ToString(CultureInfo.InvariantCulture); var p = pointStyles[key] as JsonObject; if (p is null) { p = new JsonObject(); pointStyles[key] = p; } p["label"] = Labels(label); p["label"]!["text"] = Text(label.Element(C + "tx")); }
                foreach (var t in series.Elements(C + "trendline")) ((JsonArray)row["trendlines"]!).Add(new JsonObject { ["type"] = V(t, "trendlineType"), ["order"] = I(t, "order", 2), ["period"] = I(t, "period", 2), ["color"] = Color(t.Element(C + "spPr"), color, theme), ["forward"] = D(t, "forward", 0), ["backward"] = D(t, "backward", 0), ["equation"] = B(t, "dispEq"), ["rSquared"] = B(t, "dispRSqr") });
                foreach (var e in series.Elements(C + "errBars")) ((JsonArray)row["errorBars"]!).Add(new JsonObject { ["direction"] = V(e, "errDir", "y"), ["type"] = V(e, "errBarType", "both"), ["valueType"] = V(e, "errValType", "fixedVal"), ["value"] = D(e, "val", 0), ["plus"] = Numbers(Points(e.Element(C + "plus"), warnings)), ["minus"] = Numbers(Points(e.Element(C + "minus"), warnings)), ["noEndCap"] = B(e, "noEndCap") });
                allSeries.Add(row);
            }
        }
        result["type"] = types.Count == 1 ? types.First() : types.Count > 1 ? "combo" : "unknown";
        result["dataTable"] = plot?.Element(C + "dTable") is not null;
        if (plot?.Element(C + "dTable") is { } table) result["dataTableOptions"] = new JsonObject
        { ["horizontalBorders"] = !IsFalse(V(table, "showHorzBorder", "1")), ["verticalBorders"] = !IsFalse(V(table, "showVertBorder", "1")), ["outline"] = !IsFalse(V(table, "showOutline", "1")), ["legendKeys"] = B(table, "showKeys") };
        result["nativePreview"] = types.Count > 0 && !types.Contains("unknown") && !warnings.Any(w => w.Contains("budget", StringComparison.Ordinal));
        result["previewWarning"] = warnings.Count == 0 ? null : string.Join(" ", warnings.Distinct()); return result;
    }
    private static JsonObject ReadExtended(XDocument xml, IReadOnlyDictionary<string, string>? theme)
    {
        var chart = xml.Root?.Element(X + "chart"); var series = chart?.Descendants(X + "series").Take(MaximumSeries + 1).ToArray() ?? []; var data = xml.Root?.Element(X + "chartData")?.Elements(X + "data").ToArray() ?? [];
        var warnings = new List<string>(); var output = new JsonArray(); var types = new HashSet<string>();
        foreach (var s in series.Take(MaximumSeries))
        {
            var type = s.Attribute("layoutId")?.Value switch { "funnel" => "funnel", "sunburst" => "sunburst", "treemap" => "treemap", "waterfall" => "waterfall", "clusteredColumn" => "histogram", "paretoLine" => "pareto", "boxWhisker" => "boxWhisker", _ => "unknown" }; types.Add(type);
            var block = data.FirstOrDefault(d => d.Attribute("id")?.Value == V(s, "dataId", "0", X)) ?? data.FirstOrDefault(); var levels = block?.Elements(X + "strDim").SelectMany(d => d.Elements(X + "lvl")).Select(l => ExtendedPoints(l, warnings)).ToArray() ?? [];
            var values = ExtendedPoints(block?.Elements(X + "numDim").FirstOrDefault()?.Element(X + "lvl"), warnings); var properties = s.Element(X + "layoutPr"); var binning = properties?.Element(X + "binning");
            output.Add(new JsonObject { ["type"] = type, ["name"] = s.Element(X + "tx")?.Descendants(X + "v").FirstOrDefault()?.Value ?? "", ["values"] = Numbers(values), ["categories"] = Strings(levels.FirstOrDefault() ?? []), ["levels"] = new JsonArray(levels.Select(l => (JsonNode)Strings(l)).ToArray()),
                ["color"] = Color(s.Element(X + "spPr"), Palette[(output.Count) % Palette.Length], theme), ["labels"] = new JsonObject { ["value"] = s.Element(X + "dataLabels") is not null },
                ["subtotals"] = new JsonArray(properties?.Element(X + "subtotals")?.Elements(X + "idx").Select(i => (JsonNode?)JsonValue.Create(Math.Clamp((int?)i.Attribute("val") ?? -1, -1, MaximumPoints))).ToArray() ?? []),
                ["binWidth"] = D(binning, "binSize", 0, X), ["binCount"] = I(binning, "binCount", 0, X), ["closedRight"] = binning?.Attribute("intervalClosed")?.Value != "l", ["underflow"] = OptionalNumber(binning?.Attribute("underflow")), ["overflow"] = OptionalNumber(binning?.Attribute("overflow")),
                ["exclusive"] = properties?.Element(X + "statistics")?.Attribute("quartileMethod")?.Value != "inclusive", ["showMean"] = !IsFalse(properties?.Element(X + "visibility")?.Attribute("meanMarker")?.Value), ["showOutliers"] = !IsFalse(properties?.Element(X + "visibility")?.Attribute("outliers")?.Value) });
        }
        if (series.Length > MaximumSeries) warnings.Add("This chart exceeds the 20-series preview budget.");
        var typeName = types.Contains("pareto") && types.Contains("histogram") ? "pareto" : types.Count == 1 ? types.First() : "unknown";
        return new JsonObject { ["type"] = typeName, ["title"] = Text(chart?.Element(X + "title")), ["series"] = output, ["legend"] = chart?.Element(X + "legend") is not null, ["nativePreview"] = typeName != "unknown" && warnings.Count == 0, ["previewWarning"] = warnings.Count == 0 ? typeName == "unknown" ? "This modern chart layout is preserved but has no native preview." : null : string.Join(" ", warnings), ["axes"] = new JsonObject() };
    }
    private static JsonObject Axis(XElement? e, IReadOnlyDictionary<string, string>? theme) => new()
    { ["min"] = OptionalNumber(e?.Element(C + "scaling")?.Element(C + "min")?.Attribute("val")), ["max"] = OptionalNumber(e?.Element(C + "scaling")?.Element(C + "max")?.Attribute("val")), ["majorUnit"] = D(e, "majorUnit", 0), ["logBase"] = D(e?.Element(C + "scaling"), "logBase", 0), ["reversed"] = V(e?.Element(C + "scaling"), "orientation") == "maxMin", ["title"] = Text(e?.Element(C + "title")), ["format"] = e?.Element(C + "numFmt")?.Attribute("formatCode")?.Value ?? "General", ["hidden"] = B(e, "delete"), ["labelsHidden"] = V(e, "tickLblPos") == "none", ["grid"] = e?.Element(C + "majorGridlines") is not null, ["color"] = Color(e?.Element(C + "spPr"), "#666666", theme), ["labelRotation"] = N(e?.Element(C + "txPr")?.Element(A + "bodyPr")?.Attribute("rot"), 0) / 60000 };
    private static JsonObject Labels(XElement? e) => new() { ["value"] = B(e, "showVal"), ["category"] = B(e, "showCatName"), ["series"] = B(e, "showSerName"), ["percent"] = B(e, "showPercent"), ["hidden"] = B(e, "delete"), ["position"] = V(e, "dLblPos", "outEnd"), ["format"] = e?.Element(C + "numFmt")?.Attribute("formatCode")?.Value ?? "General" };
    private static string?[] Points(XElement? e, List<string> warnings)
    {
        if (e is null) return []; var points = e.Descendants(C + "pt").Take(MaximumPoints + 1).ToArray(); var count = Math.Max(I(e.Descendants(C + "ptCount").FirstOrDefault()?.Attribute("val"), 0), points.Select(p => I(p.Attribute("idx"), -1) + 1).DefaultIfEmpty().Max());
        if (count > MaximumPoints || points.Length > MaximumPoints) warnings.Add("This chart exceeds the 10,000-point preview budget."); count = Math.Clamp(count, 0, MaximumPoints); var result = new string?[count];
        foreach (var p in points) { var i = I(p.Attribute("idx"), -1); if (i >= 0 && i < count) result[i] = Truncate(p.Element(C + "v")?.Value); } return result;
    }
    private static string?[] ExtendedPoints(XElement? level, List<string> warnings)
    {
        if (level is null) return []; var n = I(level.Attribute("ptCount"), 0); var points = level.Elements(X + "pt").Take(MaximumPoints + 1).ToArray(); n = Math.Max(n, points.Select(p => I(p.Attribute("idx"), -1) + 1).DefaultIfEmpty().Max());
        if (n > MaximumPoints || points.Length > MaximumPoints) warnings.Add("This chart exceeds the 10,000-point preview budget."); var result = new string?[Math.Clamp(n, 0, MaximumPoints)]; foreach (var p in points) { var i = I(p.Attribute("idx"), -1); if (i >= 0 && i < result.Length) result[i] = Truncate(p.Value); } return result;
    }
    private static string Truncate(string? s) => (s ?? "").Length > 2000 ? s![..2000] : s ?? "";
    private static string Text(XElement? e) => Truncate(string.Concat(e?.Descendants(A + "t").Select(t => t.Value) ?? []));
    private static string At(string?[] values, int i) => i < values.Length ? values[i] ?? "" : "";
    private static JsonArray Strings(IEnumerable<string?> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v ?? "")).ToArray());
    private static JsonArray Numbers(IEnumerable<string?> values) => new(values.Select(v => TryNumber(v, out var n) ? (JsonNode?)JsonValue.Create(n) : null).ToArray());
    private static bool TryNumber(string? v, out double n) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && double.IsFinite(n) && Math.Abs(n) <= 1e100;
    private static double? OptionalNumber(XAttribute? a) => TryNumber(a?.Value, out var n) ? n : null;
    private static double N(XAttribute? a, double fallback) => OptionalNumber(a) ?? fallback;
    private static double D(XElement? e, string key, double fallback, XNamespace? ns = null) => N(e?.Element((ns ?? C) + key)?.Attribute("val"), fallback);
    private static int I(XAttribute? a, int fallback) => int.TryParse(a?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    private static int I(XElement? e, string key, int fallback, XNamespace? ns = null) => I(e?.Element((ns ?? C) + key)?.Attribute("val"), fallback);
    private static string V(XElement? e, string key, string fallback = "", XNamespace? ns = null) => e?.Element((ns ?? C) + key)?.Attribute("val")?.Value ?? fallback;
    private static bool B(XElement? e, string key) => V(e, key) is "1" or "true";
    private static bool IsFalse(string? value) => value is "0" or "false";
    private static string Color(XElement? e, string fallback, IReadOnlyDictionary<string, string>? theme)
    {
        var color = (e?.Element(A + "solidFill") ?? e?.Element(A + "ln")?.Element(A + "solidFill"))?.Elements().FirstOrDefault(); if (color is null) return fallback;
        var value = color.Name.LocalName == "schemeClr" ? theme?.GetValueOrDefault(color.Attribute("val")?.Value ?? "") : "#" + (color.Attribute("lastClr")?.Value ?? color.Attribute("val")?.Value); if (value is null) return fallback;
        if (!SkiaSharp.SKColor.TryParse(value.StartsWith('#') ? value : "#" + value, out var c)) return fallback;
        double r = c.Red, g = c.Green, b = c.Blue, alpha = 255;
        foreach (var t in color.Elements()) { var f = N(t.Attribute("val"), 100000) / 100000; switch (t.Name.LocalName) { case "lumMod": case "shade": r *= f; g *= f; b *= f; break; case "lumOff": r += 255 * f; g += 255 * f; b += 255 * f; break; case "tint": r = r * f + 255 * (1 - f); g = g * f + 255 * (1 - f); b = b * f + 255 * (1 - f); break; case "alpha": alpha *= f; break; } }
        byte Byte(double n) => (byte)Math.Clamp(Math.Round(n), 0, 255); return new SkiaSharp.SKColor(Byte(r), Byte(g), Byte(b), Byte(alpha)).ToString();
    }
}
