using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetParityTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-spreadsheet-parity-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public SpreadsheetParityTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private Task<DocumentSession> Create(string name = "test") => engine.CreateAsync(Path.Combine(folder, name + ".xlsx"), "sheets");
    private static JsonObject Args(string text) => (JsonObject)JsonNode.Parse(text)!;
    private static JsonObject Sheet(JsonObject read, string id = "1") => read["structure"]!["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == id);
    private static JsonObject? Cell(JsonObject sheet, string address) => sheet["cells"]!.AsArray().OfType<JsonObject>().FirstOrDefault(c => c["address"]!.GetValue<string>() == address);
    private static async Task Valid(DocumentSession session)
    {
        using var stream = new MemoryStream(await session.BytesAsync()); using var workbook = SpreadsheetDocument.Open(stream, false);
        var errors = new OpenXmlValidator().Validate(workbook).Take(20).Select(e => e.Description + " at " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }
    [Fact]
    public async Task FormulasReferencesStylesAndUndoAreNative()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":10},{"address":"A2","value":20},{"address":"B1","formula":"SUM(A1:A2)"},{"address":"C1","formula":"IF(B1=30,\"日本語 العربية\",\"bad\")"}]}"""));
        var sheet = Sheet(await session.ReadAsync()); Assert.Equal(30d, Cell(sheet, "B1")!["value"]!.GetValue<double>()); Assert.Equal("日本語 العربية", Cell(sheet, "C1")!["value"]!.GetValue<string>());
        await session.ExecuteAsync("add_sheet", Args("""{"name":"Summary"}"""));
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"2","address":"A1","formula":"'Sheet1'!$B$1*2"}"""));
        await session.ExecuteAsync("rename_sheet", Args("""{"sheetId":"1","name":"Sales 2026"}"""));
        await session.ExecuteAsync("insert_rows", Args("""{"sheetId":"1","index":1,"count":2}"""));
        var summary = Cell(Sheet(await session.ReadAsync(), "2"), "A1")!; Assert.Equal("'Sales 2026'!$B$3*2", summary["formula"]!.GetValue<string>()); Assert.Equal(60d, summary["value"]!.GetValue<double>());
        await session.ExecuteAsync("format_cells", Args("""{"sheetId":"1","range":"A3:B4","format":{"bold":true,"background":"#DDEEFF","numberFormat":"0.00","border":"thin","horizontalAlignment":"right"}}"""));
        var styled = Cell(Sheet(await session.ReadAsync()), "B3")!; Assert.Equal("30.00", styled["formattedValue"]!.GetValue<string>()); Assert.True(styled["style"]!["bold"]!.GetValue<bool>());
        await Valid(session); await session.UndoAsync(); Assert.NotEqual("30.00", Cell(Sheet(await session.ReadAsync()), "B3")!["formattedValue"]!.GetValue<string>());
        await session.ExecuteAsync("delete_sheet", Args("""{"sheetId":"1"}""")); Assert.Equal("#REF!*2", Cell(Sheet(await session.ReadAsync(), "2"), "A1")!["formula"]!.GetValue<string>());
    }
    [Fact]
    public async Task SortingFilteringAndCsvRoundTripPreserveTypedValues()
    {
        await using var session = await Create();
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Name,Amount,Note\r\nGamma,30,\"hello, 日本語\"\r\nAlpha,10,\"two\nlines\"\r\nBeta,20,0012","delimiter":","}"""));
        await session.ExecuteAsync("sort_range", Args("""{"sheetId":"1","range":"A1:C4","column":2,"headers":true}"""));
        Assert.Equal("Alpha", Cell(Sheet(await session.ReadAsync()), "A2")!["value"]!.GetValue<string>());
        await session.ExecuteAsync("set_row_height", Args("""{"sheetId":"1","index":4,"height":0}"""));
        await session.ExecuteAsync("set_filter", Args("""{"sheetId":"1","range":"A1:C4","column":2,"operator":"gt","value":15}"""));
        var rows = Sheet(await session.ReadAsync())["rows"]!.AsArray().OfType<JsonObject>().ToArray(); Assert.True(rows.Single(r => r["index"]!.GetValue<int>() == 2)["hidden"]!.GetValue<bool>());
        await session.ExecuteAsync("clear_filter", Args("""{"sheetId":"1"}"""));
        rows = Sheet(await session.ReadAsync())["rows"]!.AsArray().OfType<JsonObject>().ToArray(); Assert.True(rows.Single(r => r["index"]!.GetValue<int>() == 4)["hidden"]!.GetValue<bool>());
        var exported = SpreadsheetDelimited.Export(await session.BytesAsync(), "1"); var parsed = SpreadsheetDelimited.Parse(exported); Assert.Equal("two\nlines", parsed[1][2]); Assert.Equal("0012", parsed[2][2]); Assert.Equal("hello, 日本語", parsed[3][2]);
        await Valid(session);
    }
    [Theory]
    [InlineData("column")][InlineData("bar")][InlineData("line")][InlineData("pie")]
    public async Task ChartsAreNativeStandardPartsAndRefreshCaches(string type)
    {
        await using var session = await Create(type);
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Region,Sales\nEast,12\nWest,20"}"""));
        await session.ExecuteAsync("create_chart", new() { ["sheetId"] = "1", ["range"] = "A1:B3", ["type"] = type, ["title"] = "売上 المبيعات" });
        var chart = Sheet(await session.ReadAsync())["charts"]![0]!; Assert.Equal(type, chart["type"]!.GetValue<string>()); Assert.Equal(12d, chart["series"]![0]!["values"]![0]!.GetValue<double>());
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"B2","value":99}""")); Assert.Equal(99d, Sheet(await session.ReadAsync())["charts"]![0]!["series"]![0]!["values"]![0]!.GetValue<double>());
        await session.ExecuteAsync("set_row_height", Args("""{"sheetId":"1","index":2,"height":0}"""));
        var visibleValues = Sheet(await session.ReadAsync())["charts"]![0]!["series"]![0]!["values"]!.AsArray(); Assert.Single(visibleValues); Assert.Equal(20d, visibleValues[0]!.GetValue<double>());
        await Valid(session); await session.ExecuteAsync("delete_chart", new() { ["sheetId"] = "1", ["chartId"] = chart["id"]!.DeepClone() }); Assert.Empty(Sheet(await session.ReadAsync())["charts"]!.AsArray());
    }
    [Fact]
    public async Task PivotHasRealCachesNativeAggregatesAndProtectedOutput()
    {
        await using var session = await Create("pivot");
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Region,Quarter,Sales\nEast,Q1,10\nEast,Q2,20\nWest,Q1,30\nWest,Q2,40"}"""));
        await session.ExecuteAsync("add_sheet", Args("""{"name":"Summary"}"""));
        await session.ExecuteAsync("create_pivot", Args("""{"sheetId":"1","range":"A1:C5","destinationSheetId":"2","address":"A1","name":"SalesPivot","rowFields":["Region"],"columnFields":["Quarter"],"values":[{"field":"Sales","aggregate":"sum"}]}"""));
        var summary = Sheet(await session.ReadAsync(), "2"); var id = summary["pivots"]![0]!["id"]!.GetValue<string>(); Assert.Equal(10m, Cell(summary, "B2")!["value"]!.GetValue<decimal>());
        using (var zip = new ZipArchive(new MemoryStream(await session.BytesAsync()))) Assert.Contains(zip.Entries, e => e.FullName.Contains("pivotCache", StringComparison.Ordinal) && e.FullName.EndsWith("-records.xml", StringComparison.Ordinal));
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_cell", Args("""{"sheetId":"2","address":"B2","value":999}"""))); Assert.Equal("PIVOT_OUTPUT", error.Code);
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"C2","value":50}"""));
        await session.ExecuteAsync("refresh_pivot", new() { ["sheetId"] = "2", ["pivotId"] = id }); Assert.Equal(50m, Cell(Sheet(await session.ReadAsync(), "2"), "B2")!["value"]!.GetValue<decimal>());
        await Valid(session);
        await session.ExecuteAsync("delete_pivot", new() { ["sheetId"] = "2", ["pivotId"] = id }); Assert.Empty(Sheet(await session.ReadAsync(), "2")["pivots"]!.AsArray()); await Valid(session);
    }
    [Fact]
    public async Task NamedRangesCopySeriesValidationAndConditionalStylesWorkTogether()
    {
        await using var session = await Create("data-tools");
        await session.ExecuteAsync("fill_series", Args("""{"sheetId":"1","range":"A1:A3","start":10,"step":10}"""));
        await session.ExecuteAsync("set_named_range", Args("""{"sheetId":"1","name":"Sales","range":"A1:A3"}"""));
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"B1","formula":"SUM(Sales)"}"""));
        Assert.Equal(60d, Cell(Sheet(await session.ReadAsync()), "B1")!["value"]!.GetValue<double>());
        await session.ExecuteAsync("copy_range", Args("""{"sheetId":"1","range":"A1:B1","address":"C2","mode":"all"}"""));
        Assert.Equal(10m, Cell(Sheet(await session.ReadAsync()), "C2")!["value"]!.GetValue<decimal>());
        Assert.Equal(60d, Cell(Sheet(await session.ReadAsync()), "D2")!["value"]!.GetValue<double>());
        await session.ExecuteAsync("set_conditional_format", Args("""{"sheetId":"1","range":"A1:A3","operator":"greaterThan","values":[15],"format":{"background":"#DFF0D8","bold":true}}"""));
        var cells = Sheet(await session.ReadAsync()); Assert.Equal("#DFF0D8", Cell(cells, "A2")!["style"]!["background"]!.GetValue<string>()); Assert.NotEqual("#DFF0D8", Cell(cells, "A1")!["style"]!["background"]?.GetValue<string>());
        await session.ExecuteAsync("set_data_validation", Args("""{"sheetId":"1","range":"E1:E5","type":"list","values":["Open","Closed"]}"""));
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"E1","value":"Open"}""")); var before = await session.BytesAsync();
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":999},{"address":"E2","value":"Invalid"}]}"""))); Assert.Equal("VALIDATION_FAILED", error.Code); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("set_data_validation", Args("""{"sheetId":"1","range":"F1:F5","type":"whole","operator":"between","first":1,"second":5}"""));
        await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"F1","value":2.5}""")));
        await Valid(session);
    }
    [Fact]
    public async Task GoalSeekCommitsOnlyConvergedSolutionsAndDuplicateRemovalMovesWholeRows()
    {
        await using var session = await Create("goal");
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":2},{"address":"B1","formula":"A1*3"}]}"""));
        await session.ExecuteAsync("goal_seek", Args("""{"sheetId":"1","targetCell":"B1","changingCell":"A1","targetValue":99,"minimum":0,"maximum":100}"""));
        Assert.Equal(33m, Cell(Sheet(await session.ReadAsync()), "A1")!["value"]!.GetValue<decimal>());
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"B1","formula":"A1*A1+1"}""")); var before = await session.BytesAsync();
        var failed = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("goal_seek", Args("""{"sheetId":"1","targetCell":"B1","changingCell":"A1","targetValue":-1,"minimum":-100,"maximum":100}"""))); Assert.Equal("GOAL_SEEK_NO_SOLUTION", failed.Code); Assert.Equal(before, await session.BytesAsync());
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","address":"D1","content":"Name,Value\nA,1\nA,1\nB,2"}"""));
        await session.ExecuteAsync("remove_duplicates", Args("""{"sheetId":"1","range":"D1:E4","headers":true}""")); var sheet = Sheet(await session.ReadAsync()); Assert.Equal("B", Cell(sheet, "D3")!["value"]!.GetValue<string>()); Assert.Null(Cell(sheet, "D4")); await Valid(session);
    }
    [Fact]
    public async Task StructuralChangesKeepNativePivotSourceAndDestinationInSync()
    {
        await using var session = await Create("pivot-shift");
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Region,Sales\nEast,10\nWest,20"}"""));
        await session.ExecuteAsync("add_sheet", Args("""{"name":"Summary"}"""));
        await session.ExecuteAsync("create_pivot", Args("""{"sheetId":"1","range":"A1:B3","destinationSheetId":"2","address":"A1","name":"SummaryPivot","rowFields":["Region"],"values":[{"field":"Sales","aggregate":"sum"}]}"""));
        var id = Sheet(await session.ReadAsync(), "2")["pivots"]![0]!["id"]!.GetValue<string>();
        await session.ExecuteAsync("insert_rows", Args("""{"sheetId":"2","index":1,"count":2}"""));
        Assert.Equal("A3:B6", Sheet(await session.ReadAsync(), "2")["pivots"]![0]!["range"]!.GetValue<string>());
        await session.ExecuteAsync("insert_rows", Args("""{"sheetId":"1","index":3,"count":1}"""));
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A3","value":"East"},{"address":"B3","value":5}]}"""));
        await session.ExecuteAsync("refresh_pivot", new() { ["sheetId"] = "2", ["pivotId"] = id }); Assert.Equal(15m, Cell(Sheet(await session.ReadAsync(), "2"), "B4")!["value"]!.GetValue<decimal>());
        var before = await session.BytesAsync(); await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("delete_columns", Args("""{"sheetId":"1","index":2,"count":1}"""))); Assert.Equal(before, await session.BytesAsync());
        await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("clear_cells", Args("""{"sheetId":"2","range":"B4"}"""))); await Valid(session);
    }
    [Fact]
    public async Task UnavailableDataTableDependenciesCannotBecomeFalseIfErrorResults()
    {
        var path = Path.Combine(folder, "array-dependency.xlsx"); await using (var created = await engine.CreateAsync(path, "sheets", content: "1\t2")) { }
        var parts = new Dictionary<string, byte[]>(); using (var original = new ZipArchive(new MemoryStream(await File.ReadAllBytesAsync(path)))) foreach (var entry in original.Entries) { using var input = entry.Open(); using var memory = new MemoryStream(); input.CopyTo(memory); parts[entry.FullName] = memory.ToArray(); }
        var ns = (System.Xml.Linq.XNamespace)"http://schemas.openxmlformats.org/spreadsheetml/2006/main"; var xml = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(parts["xl/worksheets/sheet1.xml"])); var cell = xml.Descendants(ns + "c").First(); cell.RemoveNodes(); cell.Attribute("t")?.Remove(); cell.Add(new System.Xml.Linq.XElement(ns + "f", new System.Xml.Linq.XAttribute("t", "dataTable"), new System.Xml.Linq.XAttribute("ref", "A1:B1"))); parts["xl/worksheets/sheet1.xml"] = Encoding.UTF8.GetBytes(xml.ToString()); parts["customData/preserve.bin"] = [7, 8, 9];
        using (var output = new MemoryStream()) { using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) foreach (var (name, bytes) in parts) { using var stream = zip.CreateEntry(name).Open(); stream.Write(bytes); } await File.WriteAllBytesAsync(path, output.ToArray()); }
        await using var session = await engine.OpenAsync(path);
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"C1","formula":"IFERROR(SUM(A1:B1),7)"}"""));
        var result = Cell(Sheet(await session.ReadAsync()), "C1")!; Assert.Null(result["value"]); Assert.NotNull(result["calculationError"]);
        using var saved = new ZipArchive(new MemoryStream(await session.BytesAsync())); using var preserved = saved.GetEntry("customData/preserve.bin")!.Open(); using var bytes2 = new MemoryStream(); preserved.CopyTo(bytes2); Assert.Equal(new byte[] { 7, 8, 9 }, bytes2.ToArray());
    }
}
