using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class OfficeChartParityTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-chart-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    public OfficeChartParityTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData("column")][InlineData("bar")][InlineData("line")][InlineData("pie")][InlineData("doughnut")][InlineData("area")]
    [InlineData("scatter")][InlineData("bubble")][InlineData("radar")][InlineData("stock")][InlineData("surface")][InlineData("combo")]
    public async Task AuthoredChartsRoundTripOfficeSchemaNativeSceneAndVectorPdf(string type)
    {
        await using var session = await engine.CreateAsync(Path.Combine(folder, type + ".pptx"), "slides", "Native charts", "");
        var args = new JsonObject { ["slideId"] = "256", ["type"] = type, ["title"] = "Chart_日本語_العربية", ["categories"] = new JsonArray(1, 3, 9), ["width"] = 9, ["height"] = 5 };
        var rows = new JsonArray(); var seriesCount = type == "pie" ? 1 : type == "stock" ? 4 : 2;
        for (var i = 0; i < seriesCount; i++) rows.Add(new JsonObject { ["name"] = "Series " + (i + 1), ["type"] = i == 0 ? "column" : "line", ["values"] = type == "stock" ? new JsonArray(5 + i, 7 + i, 6 + i) : new JsonArray(2 + i, 4 + i, 7 + i), ["xValues"] = new JsonArray(1, 3, 9), ["bubbleSizes"] = new JsonArray(2, 8, 18), ["secondaryAxis"] = type == "combo" && i == 1 });
        args["series"] = rows; await session.ExecuteAsync("insert_chart", args); var bytes = await session.BytesAsync();
        using (var office = PresentationDocument.Open(new MemoryStream(bytes), false)) { var errors = new OpenXmlValidator().Validate(office).Take(10).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
        var read = await session.ReadAsync(); var slide = read["structure"]!["slides"]![0]!.AsObject(); var chart = Assert.Single(slide["shapes"]!.AsArray().OfType<JsonObject>(), s => s["kind"]?.ToString() == "chart")["chart"]!.AsObject();
        Assert.Equal(type, chart["type"]!.ToString()); Assert.True(chart["nativePreview"]!.GetValue<bool>()); Assert.Equal(seriesCount, chart["series"]!.AsArray().Count);
        var png = NativeChartRenderer.RenderPng(chart, 800, 500); AssertColoredInk(png); SaveArtifact(type, png);
        using var renderer = new SlideRenderer(); var pdf = renderer.Pdf([slide], 1280, 720); using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf); Assert.Empty(parsed.GetPage(1).GetImages()); Assert.Contains("Chart_", parsed.GetPage(1).Text); if (type is not ("pie" or "doughnut")) Assert.Contains("Series", parsed.GetPage(1).Text);
        await session.SaveAsync(); await using var reopened = await engine.OpenAsync(session.Path); var again = await reopened.ReadAsync(); Assert.Equal(type, again["structure"]!["slides"]![0]!["shapes"]!.AsArray().OfType<JsonObject>().Single(s => s["kind"]?.ToString() == "chart")["chart"]!["type"]!.ToString());
    }
    [Theory]
    [InlineData("column")][InlineData("bar")][InlineData("line")][InlineData("pie")][InlineData("doughnut")][InlineData("area")]
    [InlineData("scatter")][InlineData("bubble")][InlineData("radar")][InlineData("stock")][InlineData("surface")][InlineData("combo")]
    public async Task WorksheetChartReferencesRemainLiveAfterCellEdits(string type)
    {
        await using var session = await engine.CreateAsync(Path.Combine(folder, "sheet-" + type + ".xlsx"), "sheets"); var cells = new JsonArray(); var columns = type == "stock" ? 5 : 3;
        for (var r = 1; r <= 4; r++) for (var col = 0; col < columns; col++) cells.Add(new JsonObject { ["address"] = ((char)('A' + col)).ToString() + r, ["value"] = r == 1 ? JsonValue.Create("Column " + col) : JsonValue.Create((r - 1) * (col + 2)) });
        await session.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = cells });
        await session.ExecuteAsync("create_chart", new() { ["sheetId"] = "1", ["type"] = type, ["range"] = "A1:" + (char)('A' + columns - 1) + "4", ["headers"] = true, ["title"] = "Live reference" });
        await session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "B2", ["value"] = 17 });
        var read = await session.ReadAsync(); var chart = Assert.Single(read["structure"]!["sheets"]![0]!["charts"]!.AsArray())!.AsObject(); Assert.Equal(17, chart["series"]![0]!["values"]![0]!.GetValue<double>()); Assert.True(chart["nativePreview"]!.GetValue<bool>());
        using var document = SpreadsheetDocument.Open(new MemoryStream(await session.BytesAsync()), false); var errors = new OpenXmlValidator().Validate(document).Take(10).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
    [Fact]
    public void ReaderKeepsSparsePointsDateLabelsSecondaryAxesHiddenRowsAndThemeColors()
    {
        var xml = XDocument.Parse("""
          <c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><c:date1904 val="1"/><c:chart><c:plotArea><c:barChart><c:barDir val="col"/><c:grouping val="stacked"/><c:ser><c:idx val="0"/><c:order val="0"/><c:spPr><a:solidFill><a:schemeClr val="accent1"/></a:solidFill></c:spPr><c:cat><c:numRef><c:f>Sheet!A1:A4</c:f><c:numCache><c:formatCode>yyyy-mm-dd</c:formatCode><c:ptCount val="4"/><c:pt idx="0"><c:v>0</c:v></c:pt><c:pt idx="1"><c:v>1</c:v></c:pt><c:pt idx="2"><c:v>2</c:v></c:pt><c:pt idx="3"><c:v>3</c:v></c:pt></c:numCache></c:numRef></c:cat><c:val><c:numLit><c:ptCount val="4"/><c:pt idx="0"><c:v>-2</c:v></c:pt><c:pt idx="3"><c:v>9</c:v></c:pt></c:numLit></c:val></c:ser><c:axId val="1"/><c:axId val="2"/></c:barChart><c:lineChart><c:ser><c:val><c:numLit><c:pt idx="0"><c:v>99</c:v></c:pt></c:numLit></c:val></c:ser><c:axId val="3"/><c:axId val="4"/></c:lineChart><c:dateAx><c:axId val="1"/><c:axPos val="b"/></c:dateAx><c:valAx><c:axId val="2"/><c:axPos val="l"/></c:valAx><c:catAx><c:axId val="3"/><c:axPos val="b"/></c:catAx><c:valAx><c:axId val="4"/><c:scaling><c:min val="0"/><c:max val="200"/></c:scaling><c:axPos val="r"/></c:valAx></c:plotArea><c:plotVisOnly val="1"/></c:chart></c:chartSpace>
          """);
        var result = OfficeChartReader.Read(xml, new Dictionary<string, string> { ["accent1"] = "#AABBCC" }, _ => [1]);
        Assert.Equal("combo", result["type"]!.ToString()); var first = result["series"]![0]!; Assert.Equal(3, first["values"]!.AsArray().Count); Assert.Null(first["values"]![1]); Assert.Equal("1904-01-01", first["categories"]![0]!.ToString()); Assert.EndsWith("AABBCC", first["color"]!.ToString(), StringComparison.OrdinalIgnoreCase); Assert.Equal("secondary", result["series"]![1]!["axis"]!.ToString()); Assert.Equal(200, result["axes"]!["y2"]!["max"]!.GetValue<double>());
        xml.Descendants(C + "ptCount").First().SetAttributeValue("val", int.MaxValue); var bounded = OfficeChartReader.Read(xml); Assert.False(bounded["nativePreview"]!.GetValue<bool>()); Assert.True(bounded["series"]![0]!["values"]!.AsArray().Count <= OfficeChartReader.MaximumPoints);
    }
    [Theory]
    [InlineData("funnel")][InlineData("waterfall")][InlineData("clusteredColumn")][InlineData("boxWhisker")][InlineData("treemap")][InlineData("sunburst")]
    public void ModernChartExDataRendersWithoutBrowserOrOffice(string layout)
    {
        var xml = XDocument.Parse($$"""
        <cx:chartSpace xmlns:cx="http://schemas.microsoft.com/office/drawing/2014/chartex"><cx:chartData><cx:data id="0"><cx:strDim><cx:lvl ptCount="4"><cx:pt idx="0">North</cx:pt><cx:pt idx="1">North</cx:pt><cx:pt idx="2">South</cx:pt><cx:pt idx="3">South</cx:pt></cx:lvl><cx:lvl ptCount="4"><cx:pt idx="0">A</cx:pt><cx:pt idx="1">B</cx:pt><cx:pt idx="2">C</cx:pt><cx:pt idx="3">D</cx:pt></cx:lvl></cx:strDim><cx:numDim><cx:lvl ptCount="4"><cx:pt idx="0">4</cx:pt><cx:pt idx="1">9</cx:pt><cx:pt idx="2">6</cx:pt><cx:pt idx="3">2</cx:pt></cx:lvl></cx:numDim></cx:data></cx:chartData><cx:chart><cx:plotArea><cx:plotAreaRegion><cx:series layoutId="{{layout}}"><cx:dataId val="0"/></cx:series></cx:plotAreaRegion></cx:plotArea></cx:chart></cx:chartSpace>
        """);
        var chart = OfficeChartReader.Read(xml); Assert.True(chart["nativePreview"]!.GetValue<bool>()); Assert.Equal(4, chart["series"]![0]!["values"]!.AsArray().Count); var png = NativeChartRenderer.RenderPng(chart, 800, 500); AssertColoredInk(png); SaveArtifact(layout, png);
    }
    [Fact]
    public void NegativeColumnsAreBelowZeroAndScatterUsesNumericSpacing()
    {
        JsonObject Chart(string type, JsonArray values) => new() { ["type"] = type, ["legend"] = false, ["nativePreview"] = true, ["axes"] = new JsonObject { ["x"] = new JsonObject { ["min"] = 0, ["max"] = 10 }, ["y"] = new JsonObject { ["min"] = -10, ["max"] = 10 } }, ["series"] = new JsonArray(new JsonObject { ["type"] = type, ["color"] = "#E00000", ["values"] = values, ["xValues"] = new JsonArray(1, 2, 9), ["marker"] = "circle", ["markerSize"] = 12 }) };
        using var negative = SKBitmap.Decode(NativeChartRenderer.RenderPng(Chart("column", new JsonArray(-8, 4, -5)), 500, 320));
        Assert.True(negative.Pixels.Select((p, i) => (p, y: i / negative.Width)).Count(x => x.p.Red > 180 && x.p.Green < 30 && x.y > 170) > 500);
        var scatterChart = Chart("scatter", new JsonArray(4, 4, 4)); scatterChart["series"]![0]!["scatterStyle"] = "marker"; using var scatter = SKBitmap.Decode(NativeChartRenderer.RenderPng(scatterChart, 500, 320));
        var occupied = Enumerable.Range(0, scatter.Width).Where(x => Enumerable.Range(0, scatter.Height).Any(y => { var p = scatter.GetPixel(x, y); return p.Red > 180 && p.Green < 30; })).ToArray(); var runs = new List<(int First, int Last)>(); foreach (var x in occupied) { if (runs.Count == 0 || x > runs[^1].Last + 1) runs.Add((x, x)); else runs[^1] = (runs[^1].First, x); } Assert.Equal(3, runs.Count); Assert.True(runs[2].First - runs[1].Last > (runs[1].First - runs[0].Last) * 3);
    }
    private static void AssertColoredInk(byte[] bytes) { using var bitmap = SKBitmap.Decode(bytes); Assert.NotNull(bitmap); Assert.True(bitmap.Pixels.Count(p => p.Alpha > 0 && Math.Max(p.Red, Math.Max(p.Green, p.Blue)) - Math.Min(p.Red, Math.Min(p.Green, p.Blue)) > 50) > 100); }
    private static void SaveArtifact(string name, byte[] bytes) { if (Environment.GetEnvironmentVariable("NAWA_CHART_ARTIFACTS") is { Length: > 0 } folder) { Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, name + ".png"), bytes); } }
}
