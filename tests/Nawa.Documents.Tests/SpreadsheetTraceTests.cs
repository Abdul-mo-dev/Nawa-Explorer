using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Nawa.Documents;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetTraceTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-sheet-trace-" + Guid.NewGuid().ToString("N"));
    public SpreadsheetTraceTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    [Fact]
    public async Task TracingResolvesTablesScopedNamesAndDependentsWithoutChangingBytes()
    {
        var path = Path.Combine(folder, "trace.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("Sales 2026"); sheet.Cell("A1").Value = "Amount"; sheet.Cell("A2").Value = 10; sheet.Cell("A3").Value = 20; sheet.Range("A1:A3").CreateTable("SalesData");
            sheet.Cell("C1").FormulaA1 = "SUM('Sales 2026'!SalesData[Amount])"; sheet.DefinedNames.Add("LocalTotal", "'Sales 2026'!$A$2:$A$3");
            var summary = workbook.AddWorksheet("Summary"); summary.Cell("B1").FormulaA1 = "SUM('Sales 2026'!LocalTotal)"; summary.Cell("B2").FormulaA1 = "'Sales 2026'!A2*3"; workbook.SaveAs(path);
        }
        var bytes = await File.ReadAllBytesAsync(path); var trace = SpreadsheetFormulaTrace.Trace(bytes, "1", "C1");
        Assert.True(trace["complete"]!.GetValue<bool>()); var reference = Assert.Single(trace["references"]!.AsArray())!; Assert.Equal("Sales 2026", reference["sheet"]!.ToString()); Assert.Equal("A2:A3", reference["range"]!.ToString());
        trace = SpreadsheetFormulaTrace.Trace(bytes, "2", "B1"); Assert.True(trace["complete"]!.GetValue<bool>()); Assert.Equal("A2:A3", Assert.Single(trace["references"]!.AsArray())!["range"]!.ToString());
        trace = SpreadsheetFormulaTrace.Trace(bytes, "1", "A2", "dependents"); Assert.Equal(3, trace["references"]!.AsArray().Count); Assert.True(trace["complete"]!.GetValue<bool>()); Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        var engine = new DocumentEngine(); await using var session = await engine.OpenAsync(path); var state = await session.ReadAsync(); var result = state["structure"]!["sheets"]![0]!["cells"]!.AsArray().OfType<JsonObject>().Single(c => c["address"]!.ToString() == "C1"); Assert.Equal("30", result["value"]!.ToString()); Assert.Equal("SUM('Sales 2026'!SalesData[Amount])", result["formula"]!.ToString());
    }
    [Fact]
    public async Task DynamicReferencesAreReportedIncompleteAndStringLiteralsDoNotBecomeRanges()
    {
        var engine = new DocumentEngine(); await using var session = await engine.CreateAsync(Path.Combine(folder, "dynamic.xlsx"), "sheets");
        await session.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = JsonNode.Parse("""[{"address":"A2","value":5},{"address":"B1","formula":"INDIRECT(\"A2\")+A2"},{"address":"B2","formula":"IF(A2>0,\"Z99\",\"X22\")"}]""") });
        var bytes = await session.BytesAsync(); var trace = SpreadsheetFormulaTrace.Trace(bytes, "1", "B1"); Assert.False(trace["complete"]!.GetValue<bool>()); Assert.NotEmpty(trace["warnings"]!.AsArray()); Assert.Equal("A2", Assert.Single(trace["references"]!.AsArray())!["range"]!.ToString());
        trace = SpreadsheetFormulaTrace.Trace(bytes, "1", "B2"); Assert.True(trace["complete"]!.GetValue<bool>()); Assert.Equal("A2", Assert.Single(trace["references"]!.AsArray())!["range"]!.ToString()); Assert.Equal(bytes, await session.BytesAsync());
    }
}
