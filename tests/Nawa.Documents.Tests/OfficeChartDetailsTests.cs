using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ClosedXML.Excel;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class OfficeChartDetailsTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-chart-details-" + Guid.NewGuid().ToString("N"));
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public OfficeChartDetailsTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task LiveChartCachesUseCellNumberFormatsAndTheWorkbookDateEpoch(bool date1904)
    {
        var path = Path.Combine(folder, "dates.xlsx");
        using (var workbook = new XLWorkbook())
        {
            workbook.Use1904DateSystem = date1904; var sheet = workbook.AddWorksheet("Dates");
            sheet.Cell("A1").Value = "Date"; sheet.Cell("B1").Value = "Rate";
            sheet.Cell("A2").Value = 45000; sheet.Cell("A3").Value = 45001;
            sheet.Range("A2:A3").Style.NumberFormat.Format = "yyyy-mm-dd";
            sheet.Cell("B2").Value = .125; sheet.Cell("B3").Value = .75;
            sheet.Range("B2:B3").Style.NumberFormat.Format = "0.0%"; workbook.SaveAs(path);
        }
        var engine = new DocumentEngine(); await using var session = await engine.OpenAsync(path);
        await session.ExecuteAsync("create_chart", new() { ["sheetId"] = "1", ["type"] = "line", ["range"] = "A1:B3" });
        var read = await session.ReadAsync(); var series = read["structure"]!["sheets"]![0]!["charts"]![0]!["series"]![0]!;
        Assert.Equal(DateTime.FromOADate(45000 + (date1904 ? 1462 : 0)).ToString("yyyy-MM-dd"), series["categories"]![0]!.ToString());
        Assert.Equal("0.0%", series["valueFormat"]!.ToString());
        await session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "A2", ["value"] = 45002 });
        var before = await session.BytesAsync(); read = await session.ReadAsync();
        Assert.Equal(DateTime.FromOADate(45002 + (date1904 ? 1462 : 0)).ToString("yyyy-MM-dd"), read["structure"]!["sheets"]![0]!["charts"]![0]!["series"]![0]!["categories"]![0]!.ToString());
        Assert.Equal(before, await session.BytesAsync());
    }

    [Fact]
    public async Task WorkbookThemeControlsCellsAndChartSeriesWithoutInventingDefaultColors()
    {
        var path = Path.Combine(folder, "theme.xlsx");
        using (var workbook = new XLWorkbook()) { var sheet = workbook.AddWorksheet("Data"); sheet.Cell("A1").Value = "Label"; sheet.Cell("B1").Value = "Value"; sheet.Cell("A2").Value = "One"; sheet.Cell("B2").Value = 17; workbook.SaveAs(path); }
        var engine = new DocumentEngine();
        await using (var session = await engine.OpenAsync(path)) { await session.ExecuteAsync("create_chart", new() { ["sheetId"] = "1", ["range"] = "A1:B2" }); await session.SaveAsync(); }
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            foreach (var name in archive.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".xml", StringComparison.Ordinal) && (n.Contains("/theme/", StringComparison.Ordinal) || n.Contains("/charts/", StringComparison.Ordinal) || n.EndsWith("/styles.xml", StringComparison.Ordinal))).ToArray())
            {
                XDocument xml; using (var stream = archive.GetEntry(name)!.Open()) xml = XDocument.Load(stream);
                if (name.Contains("/theme/", StringComparison.Ordinal)) xml.Descendants(A + "accent1").First().ReplaceNodes(new XElement(A + "srgbClr", new XAttribute("val", "8A2277")));
                else if (name.Contains("/charts/", StringComparison.Ordinal)) { var series = xml.Descendants(C + "ser").First(); series.Element(C + "spPr")?.Remove(); series.Add(new XElement(C + "spPr", new XElement(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "accent1"))))); }
                else { var font = xml.Root!.Element(S + "fonts")!.Elements(S + "font").First(); font.Element(S + "color")?.Remove(); font.Add(new XElement(S + "color", new XAttribute("theme", "4"))); }
                archive.GetEntry(name)!.Delete(); using var output = archive.CreateEntry(name).Open(); xml.Save(output);
            }
        }
        await using var reopened = await engine.OpenAsync(path); var read = await reopened.ReadAsync(); var sheetModel = read["structure"]!["sheets"]![0]!;
        Assert.EndsWith("8A2277", sheetModel["charts"]![0]!["series"]![0]!["color"]!.ToString(), StringComparison.OrdinalIgnoreCase);
        var cell = sheetModel["cells"]!.AsArray().OfType<JsonObject>().Single(c => c["address"]!.ToString() == "A1");
        Assert.Equal("#8A2277", cell["style"]!["foreground"]!.ToString());
    }

    [Fact]
    public void DataTablesAreSelectableVectorTextAndAxisLabelsRotateInTheNativePreview()
    {
        var chart = new JsonObject { ["type"] = "column", ["nativePreview"] = true, ["legend"] = false, ["dataTable"] = true,
            ["axes"] = new JsonObject { ["x"] = new JsonObject { ["labelRotation"] = -55 } },
            ["series"] = new JsonArray(new JsonObject { ["type"] = "column", ["name"] = "Actual revenue", ["categories"] = new JsonArray("Category Alpha", "Category Beta"), ["values"] = new JsonArray(123.5, 456.25), ["valueFormat"] = "0.00", ["color"] = "#148144" }) };
        using var output = new MemoryStream(); using (var pdf = SKDocument.CreatePdf(output)) { var canvas = pdf.BeginPage(800, 500); NativeChartRenderer.Draw(canvas, chart, new(0, 0, 800, 500)); pdf.EndPage(); pdf.Close(); }
        using var document = UglyToad.PdfPig.PdfDocument.Open(output.ToArray()); var page = document.GetPage(1);
        Assert.Empty(page.GetImages()); Assert.Contains("Actual revenue", page.Text); Assert.Contains("123.50", page.Text); Assert.Contains("456.25", page.Text);
        var png = NativeChartRenderer.RenderPng(chart, 800, 500); chart["axes"]!["x"]!["labelRotation"] = 0;
        Assert.False(png.AsSpan().SequenceEqual(NativeChartRenderer.RenderPng(chart, 800, 500)));
        if (Environment.GetEnvironmentVariable("NAWA_CHART_ARTIFACTS") is { Length: > 0 } target) { Directory.CreateDirectory(target); File.WriteAllBytes(Path.Combine(target, "data-table-rotated-labels.png"), png); }
    }
}
