using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetInteractionTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-sheet-interaction-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public SpreadsheetInteractionTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private Task<DocumentSession> Create() => engine.CreateAsync(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".xlsx"), "sheets");
    private static JsonObject Args(string text) => JsonNode.Parse(text)!.AsObject();
    private static JsonObject Sheet(JsonObject read, string id = "1") => read["structure"]!["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.ToString() == id);
    private static JsonObject? Cell(JsonObject sheet, string address) => sheet["cells"]!.AsArray().OfType<JsonObject>().FirstOrDefault(c => c["address"]!.ToString() == address);
    private static async Task Valid(DocumentSession session)
    {
        using var memory = new MemoryStream(await session.BytesAsync()); using var document = SpreadsheetDocument.Open(memory, false);
        var errors = new OpenXmlValidator().Validate(document).Take(10).Select(e => e.Description + " at " + e.Path?.XPath).ToArray();
        Assert.True(errors.Length == 0, string.Join('\n', errors));
    }

    [Fact]
    public async Task FillHandleExtendsNumberSeriesAndStylesAsOneUndoTransaction()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":2},{"address":"A2","value":4}]}"""));
        await session.ExecuteAsync("format_cells", Args("""{"sheetId":"1","range":"A1:A2","format":{"bold":true,"numberFormat":"0.00"}}"""));
        await session.ExecuteAsync("autofill_range", Args("""{"sheetId":"1","sourceRange":"A1:A2","range":"A1:A6"}"""));
        var sheet = Sheet(await session.ReadAsync()); Assert.Equal("12.00", Cell(sheet, "A6")!["formattedValue"]!.ToString()); Assert.True(Cell(sheet, "A6")!["style"]!["bold"]!.GetValue<bool>());
        await Valid(session); await session.UndoAsync(); Assert.Null(Cell(Sheet(await session.ReadAsync()), "A6"));
        await session.UndoAsync(true); Assert.Equal("12.00", Cell(Sheet(await session.ReadAsync()), "A6")!["formattedValue"]!.ToString());
    }

    [Fact]
    public async Task FillHandleSupportsRelativeAndAbsoluteFormulasAndReverseTextSeries()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":3},{"address":"B1","formula":"$A$1+A1"},{"address":"D3","value":"Item03"},{"address":"D4","value":"Item04"}]}"""));
        await session.ExecuteAsync("autofill_range", Args("""{"sheetId":"1","sourceRange":"B1","range":"B1:B3"}"""));
        Assert.Equal("$A$1+A3", Cell(Sheet(await session.ReadAsync()), "B3")!["formula"]!.ToString());
        await session.ExecuteAsync("autofill_range", Args("""{"sheetId":"1","sourceRange":"D3:D4","range":"D1:D4"}"""));
        Assert.Equal("Item01", Cell(Sheet(await session.ReadAsync()), "D1")!["value"]!.ToString());
        await Valid(session);
    }

    [Fact]
    public async Task FillCopyRepeatsSeedRatherThanInventingASeries()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":1},{"address":"A2","value":2}]}"""));
        await session.ExecuteAsync("autofill_range", Args("""{"sheetId":"1","sourceRange":"A1:A2","range":"A1:A5","mode":"copy"}"""));
        var sheet = Sheet(await session.ReadAsync()); Assert.Equal("1", Cell(sheet, "A3")!["value"]!.ToString()); Assert.Equal("2", Cell(sheet, "A4")!["value"]!.ToString());
    }

    [Fact]
    public async Task RichPasteShiftsReferencesKeepsEdgeBordersAndUndoesTogether()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"B2","value":7}"""));
        await session.ExecuteAsync("paste_cells", Args("""{"sheetId":"1","cells":[{"address":"C3","sourceAddress":"A1","formula":"B2+$B$2","format":{"bold":true,"numberFormat":"0.00","borders":{"bottom":{"style":"double","color":"#FF0000"}}}},{"address":"D3","value":"日本語 العربية"}]}"""));
        var pasted = Cell(Sheet(await session.ReadAsync()), "C3")!; Assert.Equal("D4+$B$2", pasted["formula"]!.ToString()); Assert.Equal("double", pasted["style"]!["borders"]!["bottom"]!["style"]!.ToString());
        await Valid(session); await session.UndoAsync(); Assert.Null(Cell(Sheet(await session.ReadAsync()), "C3")); Assert.Null(Cell(Sheet(await session.ReadAsync()), "D3"));
    }

    [Fact]
    public async Task PasteSpecialValuesAndFormatsRemainSeparateAndSkipBlanksWorks()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"A1","value":42}"""));
        await session.ExecuteAsync("paste_cells", Args("""{"sheetId":"1","mode":"formats","cells":[{"address":"A1","value":99,"format":{"italic":true}}]}"""));
        Assert.Equal("42", Cell(Sheet(await session.ReadAsync()), "A1")!["value"]!.ToString());
        await session.ExecuteAsync("paste_cells", Args("""{"sheetId":"1","mode":"values","cells":[{"address":"A1","value":5,"formula":"1+1","format":{"bold":true}}]}"""));
        var cell = Cell(Sheet(await session.ReadAsync()), "A1")!; Assert.Equal("5", cell["value"]!.ToString()); Assert.Null(cell["formula"]); Assert.True(cell["style"]!["italic"]!.GetValue<bool>()); Assert.False(cell["style"]!["bold"]!.GetValue<bool>());
        await session.ExecuteAsync("paste_cells", Args("""{"sheetId":"1","skipBlanks":true,"cells":[{"address":"A1","value":null}]}"""));
        Assert.Equal("5", Cell(Sheet(await session.ReadAsync()), "A1")!["value"]!.ToString());
    }

    [Fact]
    public async Task InvalidValidationPasteIsAtomicAndValidationChoicesAreExposed()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_data_validation", Args("""{"sheetId":"1","range":"B1:B3","type":"list","values":["Open","Closed"],"allowBlank":true}"""));
        var rule = Sheet(await session.ReadAsync())["dataValidations"]![0]!; Assert.Equal("\"Open,Closed\"", rule["formula1"]!.ToString()); Assert.True(rule["showDropDown"]!.GetValue<bool>());
        var before = await session.BytesAsync();
        var exception = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("paste_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":"must not persist"},{"address":"B1","value":"Invalid"}]}""")));
        Assert.Equal("VALIDATION_FAILED", exception.Code); Assert.Equal(before, await session.BytesAsync());
    }

    [Fact]
    public async Task CutMovePreservesAbsoluteReferenceTargetsAndSupportsOverlappingRanges()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":1},{"address":"B1","value":2},{"address":"F1","formula":"$A$1+$B$1"}]}"""));
        await session.ExecuteAsync("move_range", Args("""{"sheetId":"1","sourceSheetId":"1","sourceRange":"A1:B1","address":"B1"}"""));
        var sheet = Sheet(await session.ReadAsync()); Assert.Null(Cell(sheet, "A1")); Assert.Equal("1", Cell(sheet, "B1")!["value"]!.ToString()); Assert.Equal("2", Cell(sheet, "C1")!["value"]!.ToString()); Assert.Equal("$B$1+$C$1", Cell(sheet, "F1")!["formula"]!.ToString());
        await Valid(session); await session.UndoAsync(); Assert.Equal("$A$1+$B$1", Cell(Sheet(await session.ReadAsync()), "F1")!["formula"]!.ToString());
    }

    [Fact]
    public async Task CutAcrossSheetsKeepsOriginalFormulaMeaningAndRetargetsDependents()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":4},{"address":"B1","formula":"A1*2"},{"address":"D1","formula":"B1"}]}"""));
        await session.ExecuteAsync("add_sheet", Args("""{"name":"Summary"}"""));
        await session.ExecuteAsync("move_range", Args("""{"sheetId":"2","sourceSheetId":"1","sourceRange":"B1","address":"C3"}"""));
        var read = await session.ReadAsync(); Assert.Equal("'Sheet1'!A1*2", Cell(Sheet(read, "2"), "C3")!["formula"]!.ToString()); Assert.Equal("'Summary'!C3", Cell(Sheet(read), "D1")!["formula"]!.ToString()); Assert.Null(Cell(Sheet(read), "B1"));
        await Valid(session);
    }

    [Fact]
    public async Task AmbiguousPartialReferenceMoveIsRejectedWithoutLosingTheCutCells()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_cells", Args("""{"sheetId":"1","cells":[{"address":"A1","value":4},{"address":"A2","value":5},{"address":"D1","formula":"SUM(A1:A2)"}]}"""));
        var before = await session.BytesAsync(); var exception = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("move_range", Args("""{"sheetId":"1","sourceSheetId":"1","sourceRange":"A1","address":"C3"}""")));
        Assert.Equal("PARTIAL_RANGE_MOVE", exception.Code); Assert.Equal(before, await session.BytesAsync());
    }

    [Fact]
    public async Task CutMovesItsValidationWhileRetainingTheRestOfTheOriginalRule()
    {
        await using var session = await Create();
        await session.ExecuteAsync("set_data_validation", Args("""{"sheetId":"1","range":"A1:A5","type":"list","values":["Open","Closed"],"allowBlank":true}"""));
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"A3","value":"Open"}"""));
        await session.ExecuteAsync("move_range", Args("""{"sheetId":"1","sourceSheetId":"1","sourceRange":"A3","address":"C3"}"""));
        var rules = Sheet(await session.ReadAsync())["dataValidations"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Contains(rules, r => r["range"]!.ToString() == "A1:A2 A4:A5"); Assert.Contains(rules, r => r["range"]!.ToString() == "C3");
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"A3","value":"No longer validated"}"""));
        var exception = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"C3","value":"Invalid"}"""))); Assert.Equal("VALIDATION_FAILED", exception.Code);
        await Valid(session);
    }

    [Fact]
    public void OfficeClipboardClassesAndOriginalNumericValueAreImported()
    {
        var data = SpreadsheetClipboardCodec.FromHtml("<html><head><style>td{font-family:Calibri}.xl65{font-weight:700;background-color:#ffff00;mso-number-format:0.00%;border-bottom:double #ff0000}</style></head><body><table><tr><td class='xl65' x:num='0.125'>12.50%</td><td>Second</td></tr><tr><td>Last</td></tr></table></body></html>")!;
        var cell = data["cells"]![0]!; Assert.Equal(0.125, cell["value"]!.GetValue<double>()); Assert.True(cell["format"]!["bold"]!.GetValue<bool>()); Assert.Equal("0.00%", cell["format"]!["numberFormat"]!.ToString()); Assert.Equal("double", cell["format"]!["borders"]!["bottom"]!["style"]!.ToString());
        Assert.Equal(4, data["cells"]!.AsArray().Count);
    }

    [Fact]
    public async Task ChartAnchorMoveAndResizePreservesItsLiveDataAndIsOneUndoStep()
    {
        await using var session = await Create();
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Region,Sales\nEast,12\nWest,20"}"""));
        await session.ExecuteAsync("create_chart", Args("""{"sheetId":"1","range":"A1:B3","type":"column","title":"Sales","anchor":"E2"}"""));
        var chart = Sheet(await session.ReadAsync())["charts"]![0]!.AsObject(); var id = chart["id"]!.ToString(); var before = await session.BytesAsync(); Assert.True(chart["positioned"]!.GetValue<bool>());
        await session.ExecuteAsync("set_chart_bounds", new() { ["sheetId"] = "1", ["chartId"] = id, ["address"] = "C4", ["offsetX"] = 8, ["offsetY"] = 6, ["width"] = 420, ["height"] = 230 });
        chart = Sheet(await session.ReadAsync())["charts"]![0]!.AsObject(); Assert.Equal(id, chart["id"]!.ToString()); Assert.Equal(3, chart["from"]!["column"]!.GetValue<int>()); Assert.Equal(4, chart["from"]!["row"]!.GetValue<int>()); Assert.Equal(420, chart["width"]!.GetValue<double>()); Assert.Equal(12d, chart["series"]![0]!["values"]![0]!.GetValue<double>());
        await Valid(session); await session.UndoAsync(); Assert.Equal(before, await session.BytesAsync());
    }

    [Fact]
    public async Task SlicerAnchorMovePreservesOfficeBindingAndFiltering()
    {
        await using var session = await Create();
        await session.ExecuteAsync("import_delimited", Args("""{"sheetId":"1","content":"Region,Sales\nEast,12\nWest,20"}"""));
        await session.ExecuteAsync("create_pivot", Args("""{"sheetId":"1","range":"A1:B3","address":"E2","name":"SalesPivot","rowFields":["Region"],"values":[{"field":"Sales","aggregate":"sum"}]}"""));
        var pivot = Sheet(await session.ReadAsync())["pivots"]![0]!["id"]!.ToString();
        await session.ExecuteAsync("create_slicer", new() { ["sheetId"] = "1", ["pivotId"] = pivot, ["field"] = "Region", ["address"] = "J2" });
        var slicer = Sheet(await session.ReadAsync())["slicers"]![0]!.AsObject(); var id = slicer["id"]!.ToString();
        await session.ExecuteAsync("set_slicer_bounds", new() { ["sheetId"] = "1", ["slicerId"] = id, ["address"] = "G8", ["width"] = 240, ["height"] = 180 });
        slicer = Sheet(await session.ReadAsync())["slicers"]![0]!.AsObject(); Assert.Equal(7, slicer["from"]!["column"]!.GetValue<int>()); Assert.Equal(8, slicer["from"]!["row"]!.GetValue<int>()); Assert.Equal(240d, slicer["width"]!.GetValue<double>()); Assert.Equal(pivot, slicer["pivotId"]!.ToString());
        await session.ExecuteAsync("set_slicer_selection", new() { ["sheetId"] = "1", ["slicerId"] = id, ["selectedValues"] = new JsonArray("West") });
        Assert.Single(Sheet(await session.ReadAsync())["slicers"]![0]!["items"]!.AsArray().OfType<JsonObject>(), i => i["selected"]!.GetValue<bool>());
        using var memory = new MemoryStream(await session.BytesAsync()); using var document = SpreadsheetDocument.Open(memory, false);
        var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2021).Validate(document).Take(10).Select(e => e.Description).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors));
    }

    [Fact]
    public void HtmlClipboardImportsOfficeFormattingUnicodeAndMergedCellsWithoutExecutingMarkup()
    {
        var data = SpreadsheetClipboardCodec.FromHtml("<table><tr><th colspan='2' style='font-size:18pt;background-color:#abc'>日本語<br>العربية<script>discard()</script></th></tr><tr><td style='font-weight:700;color:rgb(255,0,0)'>12</td><td><i>Text</i></td></tr></table>")!;
        Assert.Equal(2, data["rows"]!.GetValue<int>()); Assert.Equal(2, data["columns"]!.GetValue<int>()); Assert.Equal(4, data["cells"]!.AsArray().Count);
        Assert.Equal("日本語\nالعربية", data["cells"]![0]!["value"]!.ToString()); Assert.Equal("#AABBCC", data["cells"]![0]!["format"]!["background"]!.ToString()); Assert.Equal(2, data["merges"]![0]!["columnSpan"]!.GetValue<int>());
        var html = SpreadsheetClipboardCodec.ToHtml(data); Assert.DoesNotContain("discard", html); Assert.Contains("font-weight:bold", html);
    }
}
