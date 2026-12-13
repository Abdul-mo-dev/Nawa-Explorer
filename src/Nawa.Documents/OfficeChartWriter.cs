using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal static class OfficeChartWriter
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    internal static readonly string[] Types = ["column", "bar", "line", "pie", "doughnut", "area", "scatter", "bubble", "radar", "stock", "surface", "combo"];
    internal static XDocument Create(JsonObject args)
    {
        var type = args.Text("type", "column"); if (!Types.Contains(type, StringComparer.Ordinal)) throw new ArgumentException("Choose a supported Office chart type: " + string.Join(", ", Types));
        if (args["categories"] is not JsonArray categories || categories.Count is < 1 or > OfficeChartReader.MaximumPoints || args["series"] is not JsonArray source || source.Count is < 1 or > OfficeChartReader.MaximumSeries) throw new ArgumentException("Charts require 1–10,000 categories and 1–20 series.");
        if (type == "pie" && source.Count != 1) throw new ArgumentException("A pie chart uses exactly one series."); if (type == "stock" && source.Count is not (3 or 4)) throw new ArgumentException("Stock charts require High/Low/Close or Open/High/Low/Close series."); if (type == "surface" && source.Count < 2) throw new ArgumentException("A surface chart needs at least two series.");
        var rows = source.OfType<JsonObject>().ToArray(); if (rows.Length != source.Count) throw new ArgumentException("Each chart series must be an object.");
        var groups = rows.Select((row, i) => (Row: row, Index: i, Type: type == "combo" ? row.Text("type", i == 0 ? "column" : "line") : type, Axis: row.Flag("secondaryAxis") ? 1 : 0)).GroupBy(r => (r.Type, r.Axis, Grouping: r.Row.Text("grouping", args.Text("grouping", "standard")))).ToArray();
        if (type == "combo" && groups.Any(g => g.Key.Type is not ("column" or "bar" or "line" or "area"))) throw new ArgumentException("Combination charts support columns, bars, lines and areas.");
        if (groups.Any(g => g.Key.Grouping is not ("standard" or "clustered" or "stacked" or "percentStacked"))) throw new ArgumentException("Use standard, clustered, stacked or percentStacked grouping.");
        var plot = new XElement(C + "plotArea", new XElement(C + "layout"));
        foreach (var group in groups)
        {
            var kind = group.Key.Type; var element = new XElement(C + (kind switch { "column" or "bar" => "barChart", "line" => "lineChart", "pie" => "pieChart", "doughnut" => "doughnutChart", "area" => "areaChart", "scatter" => "scatterChart", "bubble" => "bubbleChart", "radar" => "radarChart", "stock" => "stockChart", "surface" => "surfaceChart", _ => throw new ArgumentException("Invalid chart type.") }));
            if (kind is "column" or "bar") element.Add(Val("barDir", kind == "bar" ? "bar" : "col"), Val("grouping", group.Key.Grouping == "standard" ? "clustered" : group.Key.Grouping));
            else if (kind is "line" or "area") element.Add(Val("grouping", group.Key.Grouping == "clustered" ? "standard" : group.Key.Grouping));
            else if (kind == "scatter") element.Add(Val("scatterStyle", args.Text("scatterStyle", "lineMarker")));
            else if (kind == "radar") element.Add(Val("radarStyle", args.Text("radarStyle", "marker")));
            else if (kind == "surface") element.Add(Val("wireframe", "0"));
            if (kind is not ("surface" or "stock")) element.Add(Val("varyColors", kind is "pie" or "doughnut" ? "1" : "0"));
            foreach (var item in group)
            {
                var row = item.Row; var values = row["values"] as JsonArray; var valueFormula = row.Text("formula");
                if (valueFormula.Length == 0 && (values is null || values.Count != categories.Count || values.Any(v => !Finite(v)))) throw new ArgumentException("Each series needs a finite numeric value for each category.");
                if (kind is "pie" or "doughnut" && valueFormula.Length == 0 && values!.All(v => Number(v) == 0)) throw new ArgumentException("A pie or doughnut series needs a non-zero value.");
                var color = row.Text("color", OfficeChartReader.Palette[item.Index % OfficeChartReader.Palette.Length]).TrimStart('#'); if (color.Length != 6 || color.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Chart colors must be six-digit RGB values.");
                var ser = new XElement(C + "ser", Val("idx", item.Index), Val("order", item.Index), new XElement(C + "tx", row.Text("nameFormula") is { Length: > 0 } nameFormula ? new XElement(C + "strRef", new XElement(C + "f", nameFormula)) : new XElement(C + "v", row.Text("name", "Series " + (item.Index + 1)))));
                if (kind != "surface") ser.Add(new XElement(C + "spPr", kind is "line" or "scatter" or "stock" ? new XElement(A + "ln", new XAttribute("w", "25400"), new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color)))) : new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color)))));
                if (kind is "line" or "scatter" or "radar" or "stock") ser.Add(new XElement(C + "marker", Val("symbol", row.Text("marker", kind == "stock" ? "none" : "circle")), Val("size", "5")));
                if (row.Flag("dataLabels", args.Flag("dataLabels"))) ser.Add(new XElement(C + "dLbls", Val("showVal", "1")));
                if (kind is "scatter" or "bubble")
                {
                    var x = row["xValues"] as JsonArray ?? categories; var formula = row.Text("xFormula", row.Text("categoryFormula"));
                    if (formula.Length == 0 && (x.Count != categories.Count || x.Any(v => !Finite(v)))) throw new ArgumentException("Scatter and bubble charts require numeric X values.");
                    ser.Add(Source("xVal", x, formula, true), Source("yVal", values, valueFormula, true));
                    if (kind == "bubble") { var sizes = row["bubbleSizes"] as JsonArray; var sizeFormula = row.Text("bubbleSizeFormula"); if (sizeFormula.Length == 0 && (sizes is null || sizes.Count != categories.Count || sizes.Any(v => !Finite(v) || Number(v) < 0))) throw new ArgumentException("Bubble charts require a nonnegative size per point."); ser.Add(Source("bubbleSize", sizes, sizeFormula, true)); }
                }
                else ser.Add(Source("cat", categories, row.Text("categoryFormula"), false), Source("val", values, valueFormula, true));
                if (kind is "line" or "scatter") ser.Add(Val("smooth", row.Flag("smooth") ? "1" : "0")); element.Add(ser);
            }
            if (kind is "column" or "bar") { element.Add(Val("gapWidth", Math.Clamp(args.Int("gapWidth", 150), 0, 500))); if (group.Key.Grouping is "stacked" or "percentStacked") element.Add(Val("overlap", "100")); }
            if (kind == "doughnut") element.Add(Val("firstSliceAng", "0"), Val("holeSize", Math.Clamp(args.Int("holeSize", 50), 10, 90)));
            if (kind == "stock") element.Add(new XElement(C + "hiLowLines"));
            if (kind == "bubble") element.Add(Val("bubbleScale", "100"), Val("showNegBubbles", "0"), Val("sizeRepresents", "area"));
            if (kind is not ("pie" or "doughnut")) element.Add(Val("axId", 51001 + group.Key.Axis * 2), Val("axId", 51002 + group.Key.Axis * 2));
            plot.Add(element);
        }
        foreach (var axis in groups.Where(g => g.Key.Type is not ("pie" or "doughnut")).Select(g => g.Key.Axis).Distinct())
        {
            var numeric = type is "scatter" or "bubble"; var horizontal = type == "bar"; var xId = 51001 + axis * 2; var yId = xId + 1;
            var x = new XElement(C + (numeric ? "valAx" : "catAx"), Val("axId", xId), new XElement(C + "scaling", Val("orientation", "minMax")), Val("delete", axis == 1 ? "1" : "0"), Val("axPos", horizontal ? "l" : "b"), Val("tickLblPos", "nextTo"), Val("crossAx", yId), Val("crosses", "autoZero"));
            if (numeric) x.Add(Val("crossBetween", "midCat")); else x.Add(Val("auto", "1"), Val("lblAlgn", "ctr"), Val("lblOffset", "100")); plot.Add(x);
            plot.Add(new XElement(C + "valAx", Val("axId", yId), new XElement(C + "scaling", Val("orientation", "minMax")), Val("axPos", axis == 1 ? "r" : horizontal ? "b" : "l"), new XElement(C + "majorGridlines"), new XElement(C + "numFmt", new XAttribute("formatCode", groups.Any(g => g.Key.Axis == axis && g.Key.Grouping == "percentStacked") ? "0%" : "General"), new XAttribute("sourceLinked", "1")), Val("tickLblPos", "nextTo"), Val("crossAx", xId), Val("crosses", axis == 1 ? "max" : "autoZero"), Val("crossBetween", "between")));
        }
        var chart = new XElement(C + "chart"); var title = args.Text("title"); if (title.Length > 200) throw new ArgumentException("Chart titles must not exceed 200 characters.");
        if (title.Length > 0) chart.Add(new XElement(C + "title", new XElement(C + "tx", new XElement(C + "rich", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p", new XElement(A + "r", new XElement(A + "t", title))))), new XElement(C + "layout"), Val("overlay", "0")));
        chart.Add(plot, new XElement(C + "legend", Val("legendPos", "b"), new XElement(C + "layout"), Val("overlay", "0")), Val("plotVisOnly", "1"), Val("dispBlanksAs", "gap")); return new XDocument(new XElement(C + "chartSpace", new XAttribute(XNamespace.Xmlns + "c", C), new XAttribute(XNamespace.Xmlns + "a", A), Val("date1904", args.Flag("date1904") ? "1" : "0"), chart));
    }
    private static XElement Source(string name, JsonArray? values, string formula, bool numeric)
    {
        if (formula.Length > 2000) throw new ArgumentException("The chart source reference is too long.");
        if (formula.Length > 0) return new(C + name, new XElement(C + (numeric ? "numRef" : "strRef"), new XElement(C + "f", formula)));
        var literal = new XElement(C + (numeric ? "numLit" : "strLit")); if (numeric) literal.Add(new XElement(C + "formatCode", "General")); literal.Add(Val("ptCount", values?.Count ?? 0));
        foreach (var item in (values ?? []).Select((v, i) => (v, i))) literal.Add(new XElement(C + "pt", new XAttribute("idx", item.i), new XElement(C + "v", numeric ? Number(item.v).ToString("R", CultureInfo.InvariantCulture) : item.v?.ToString() ?? ""))); return new(C + name, literal);
    }
    private static XElement Val(string key, object value) => new(C + key, new XAttribute("val", value));
    private static double Number(JsonNode? v) => double.Parse(v?.ToString() ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture);
    private static bool Finite(JsonNode? v) => double.TryParse(v?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && Math.Abs(n) <= 1e100;
}
