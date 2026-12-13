using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetAdvancedTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-sheet-advanced-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public SpreadsheetAdvancedTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static JsonObject Sheet(JsonObject snapshot) => snapshot["structure"]!["sheets"]![0]!.AsObject();
    private static JsonObject Cell(JsonObject snapshot, string address) => Sheet(snapshot)["cells"]!.AsArray().OfType<JsonObject>().Single(c => c["address"]!.ToString() == address);
    private static decimal Value(JsonObject snapshot, string address) => decimal.Parse(Cell(snapshot, address)["value"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task StructuredTableReferencesCalculateWithoutRewritingSourceAndSurviveRowInsertion()
    {
        var path = Path.Combine(folder, "table.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("Sales 2026");
            sheet.Cell("A1").Value = "Quantity"; sheet.Cell("B1").Value = "Price"; sheet.Cell("C1").Value = "Amount"; sheet.Cell("D1").Value = "A1";
            for (var row = 2; row <= 4; row++) { sheet.Cell(row, 1).Value = (row - 1) * 2; sheet.Cell(row, 2).Value = row * 2 - 1; sheet.Cell(row, 4).Value = row * 10; }
            sheet.Range("A1:D4").CreateTable("SalesData");
            for (var row = 2; row <= 4; row++) sheet.Cell(row, 3).FormulaA1 = "[@Quantity]*[@Price]";
            sheet.Cell("F1").FormulaA1 = "SUM(SalesData[Amount])";
            sheet.Cell("F2").FormulaA1 = "SUM(SalesData[[#Data],[Quantity]:[Price]])";
            sheet.Cell("F3").FormulaA1 = "SUM(SalesData[A1])";
            sheet.Cell("F4").FormulaA1 = "SUM(SalesData[#All])";
            workbook.SaveAs(path);
        }
        var original = await File.ReadAllBytesAsync(path); await using var session = await engine.OpenAsync(path);
        var read = await session.ReadAsync(); Assert.Equal(6, Value(read, "C2")); Assert.Equal(20, Value(read, "C3")); Assert.Equal(42, Value(read, "C4")); Assert.Equal(68, Value(read, "F1")); Assert.Equal(27, Value(read, "F2")); Assert.Equal(90, Value(read, "F3")); Assert.Equal(185, Value(read, "F4"));
        Assert.Equal("[@Quantity]*[@Price]", Cell(read, "C2")["formula"]!.ToString()); Assert.Equal(original, await File.ReadAllBytesAsync(path)); Assert.Equal(original, await session.BytesAsync());
        await session.ExecuteAsync("insert_rows", new() { ["sheetId"] = "1", ["index"] = 3, ["count"] = 1 });
        var shifted = await session.ReadAsync(); Assert.Equal(68, Value(shifted, "F1")); Assert.Equal("SUM(SalesData[A1])", Cell(shifted, "F4")["formula"]!.ToString()); Assert.Equal(90, Value(shifted, "F4"));
        using var saved = new ZipArchive(new MemoryStream(await session.BytesAsync())); using var input = saved.GetEntry("xl/tables/table1.xml")!.Open(); var table = XDocument.Load(input); Assert.Equal("A1:D5", table.Root!.Attribute("ref")!.Value);
        await Validate(session);
    }

    [Fact]
    public async Task ArrayFormulaCreatesAllOutputsRecalculatesAndRejectsPartialEditsAtomically()
    {
        await using var session = await engine.CreateAsync(Path.Combine(folder, "array.xlsx"), "sheets");
        await session.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = JsonNode.Parse("""[{"address":"A1","value":2},{"address":"A2","value":4},{"address":"A3","value":6},{"address":"B1","value":3},{"address":"B2","value":5},{"address":"B3","value":7}]""") });
        await session.ExecuteAsync("set_array_formula", new() { ["sheetId"] = "1", ["range"] = "C1:C3", ["formula"] = "A1:A3*B1:B3" });
        var read = await session.ReadAsync(); Assert.Equal(6, Value(read, "C1")); Assert.Equal(20, Value(read, "C2")); Assert.Equal(42, Value(read, "C3")); Assert.Equal("C1:C3", Cell(read, "C3")["arrayRange"]!.ToString()); Assert.Equal("C1", Cell(read, "C3")["arrayAnchor"]!.ToString());
        var before = await session.BytesAsync(); await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "C2", ["value"] = 99 })); Assert.Equal(before, await session.BytesAsync());
        await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("insert_rows", new() { ["sheetId"] = "1", ["index"] = 2, ["count"] = 1 })); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "B2", ["value"] = 10 }); Assert.Equal(40, Value(await session.ReadAsync(), "C2"));
        await session.ExecuteAsync("insert_rows", new() { ["sheetId"] = "1", ["index"] = 1, ["count"] = 1 });
        read = await session.ReadAsync(); Assert.Equal("C2:C4", Cell(read, "C3")["arrayRange"]!.ToString()); Assert.Equal(40, Value(read, "C3"));
        await session.ExecuteAsync("clear_array_formula", new() { ["sheetId"] = "1", ["range"] = "C2:C4" }); await session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "C3", ["value"] = 11 }); Assert.Equal(11, Value(await session.ReadAsync(), "C3")); await Validate(session);
    }

    [Fact]
    public async Task SharedFollowersExposeTheirOwnFormulaAndCanBeEditedWithoutLosingOtherFormulas()
    {
        var path = Path.Combine(folder, "shared.xlsx"); await using (var initial = await engine.CreateAsync(path, "sheets")) { await initial.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = JsonNode.Parse("""[{"address":"A1","value":2},{"address":"A2","value":5},{"address":"B1","formula":"A1*3"},{"address":"B2","formula":"A2*3"}]""") }); await initial.SaveAsync(); }
        Patch(path, "xl/worksheets/sheet1.xml", xml => { var ns = xml.Root!.Name.Namespace; var formulas = xml.Descendants(ns + "f").ToArray(); formulas[0].SetAttributeValue("t", "shared"); formulas[0].SetAttributeValue("si", 0); formulas[0].SetAttributeValue("ref", "B1:B2"); formulas[1].Value = ""; formulas[1].SetAttributeValue("t", "shared"); formulas[1].SetAttributeValue("si", 0); });
        await using var session = await engine.OpenAsync(path); var read = await session.ReadAsync(); Assert.Equal("A2*3", Cell(read, "B2")["formula"]!.ToString()); Assert.Equal(15, Value(read, "B2"));
        await session.ExecuteAsync("set_cell", new() { ["sheetId"] = "1", ["address"] = "B2", ["value"] = 25 }); read = await session.ReadAsync(); Assert.Equal(6, Value(read, "B1")); Assert.Equal(25, Value(read, "B2")); await Validate(session);
    }

    [Fact]
    public async Task WorkbookPrintSetupRoundTripsAreasTitlesMarginsAndHeaderFields()
    {
        await using var session = await engine.CreateAsync(Path.Combine(folder, "print.xlsx"), "sheets");
        await session.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = JsonNode.Parse("""[{"address":"A1","value":"REPEAT_TITLE"},{"address":"B2","value":"VISIBLE_PRINT_VALUE"},{"address":"L90","value":"OUTSIDE_PRINT_AREA"}]""") });
        await session.ExecuteAsync("set_column_width", new() { ["sheetId"] = "1", ["index"] = 2, ["width"] = 38 });
        await session.ExecuteAsync("set_print_setup", new() { ["sheetId"] = "1", ["settings"] = new JsonObject { ["paper"] = "Letter", ["landscape"] = true, ["range"] = "A1:D65", ["repeatRows"] = "1:1", ["repeatColumns"] = "A:A", ["gridlines"] = true, ["headings"] = false, ["header"] = "&L&A&CNative report&R&P / &N", ["footer"] = "&CConfidential && internal", ["margins"] = new JsonObject { ["left"] = .5, ["right"] = .75, ["top"] = .6, ["bottom"] = .8 } } });
        var read = await session.ReadAsync(); var sheet = Sheet(read); var plan = SpreadsheetPrintLayout.Create(sheet);
        Assert.Equal(792, plan.Width); Assert.Equal(612, plan.Height); Assert.Equal(36, plan.Margin); Assert.Equal(54, plan.RightMargin); Assert.True(plan.Pages.Count > 1); Assert.All(plan.Pages, page => { Assert.Equal(1, page.Rows[0].Index); Assert.Equal(1, page.Columns[0].Index); Assert.DoesNotContain(page.Columns, c => c.Index > 4); Assert.DoesNotContain(page.Rows, r => r.Index > 65); });
        var pdf = SpreadsheetPdfRenderer.Render(read["structure"]!.AsObject(), "1", "print.xlsx"); using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        var text = string.Join('\n', document.GetPages().Select(p => p.Text)).Normalize(NormalizationForm.FormKC); Assert.Contains("VISIBLE_PRINT_VALUE", text); Assert.Contains("Native report", text); Assert.Contains("Confidential & internal", text); Assert.DoesNotContain("OUTSIDE_PRINT_AREA", text); await Validate(session);
    }

    [Theory]
    [InlineData("R")]
    [InlineData("r")]
    [InlineData("C")]
    [InlineData("c")]
    public async Task ReservedRAndCNamesAreRejectedWithoutChangingWorkbook(string name)
    {
        await using var session = await engine.CreateAsync(Path.Combine(folder, "reserved.xlsx"), "sheets"); var before = await session.BytesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteAsync("set_named_range", new() { ["sheetId"] = "1", ["name"] = name, ["range"] = "A1:B2" })); Assert.Equal(before, await session.BytesAsync());
    }

    [Fact]
    public void PrintManualBreaksPageOrderAndUnsupportedAreasAreExplicit()
    {
        var sheet = new JsonObject { ["id"] = "1", ["name"] = "Breaks", ["cells"] = new JsonArray(), ["printSettings"] = new JsonObject { ["areas"] = new JsonArray("A1:D6"), ["rowBreaks"] = new JsonArray(3), ["columnBreaks"] = new JsonArray(2), ["scale"] = 1, ["pageOrder"] = "downThenOver", ["repeatRows"] = "1:1" } };
        var plan = SpreadsheetPrintLayout.Create(sheet); Assert.Equal(4, plan.Pages.Count); Assert.Equal(new[] { 1, 2, 3 }, plan.Pages[0].Rows.Select(r => r.Index)); Assert.Equal(new[] { 1, 4, 5, 6 }, plan.Pages[1].Rows.Select(r => r.Index)); Assert.Equal(new[] { 3, 4 }, plan.Pages[2].Columns.Select(c => c.Index));
        sheet["printSettings"]!["unsupportedAreas"] = true; Assert.Equal("PRINT_REFERENCE", Assert.Throws<DocumentOperationException>(() => SpreadsheetPrintLayout.Create(sheet)).Code); Assert.Single(SpreadsheetPrintLayout.Create(sheet, new(Range: "A1:B2")).Pages);
        var fields = SpreadsheetPrintHeaders.Expand("&L&A&C&P+2 of &N&R&& &F", "Sheet A", "book.xlsx", 3, 9, new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero)); Assert.Equal("Sheet A", fields["left"]); Assert.Equal("5 of 9", fields["center"]); Assert.Equal("& book.xlsx", fields["right"]);
    }

    private static async Task Validate(DocumentSession session)
    { using var document = SpreadsheetDocument.Open(new MemoryStream(await session.BytesAsync()), false); Assert.Empty(new OpenXmlValidator().Validate(document)); }
    private static void Patch(string path, string part, Action<XDocument> edit)
    {
        var parts = new Dictionary<string, byte[]>(); using (var zip = new ZipArchive(new MemoryStream(File.ReadAllBytes(path)))) foreach (var entry in zip.Entries) { using var stream = entry.Open(); using var memory = new MemoryStream(); stream.CopyTo(memory); parts.Add(entry.FullName, memory.ToArray()); }
        var xml = XDocument.Parse(Encoding.UTF8.GetString(parts[part])); edit(xml); parts[part] = Encoding.UTF8.GetBytes(xml.ToString()); using var result = new MemoryStream(); using (var zip = new ZipArchive(result, ZipArchiveMode.Create, true)) foreach (var item in parts) { using var stream = zip.CreateEntry(item.Key).Open(); stream.Write(item.Value); } File.WriteAllBytes(path, result.ToArray());
    }
}
