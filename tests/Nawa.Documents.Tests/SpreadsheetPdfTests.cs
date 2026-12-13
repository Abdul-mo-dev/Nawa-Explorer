using System.Text.Json.Nodes;

namespace Nawa.Documents.Tests;

public sealed class SpreadsheetPdfTests
{
    [Fact]
    public void PaginationCoversVisibleCellsOnceWithRepeatedHeaderRowsInsidePageBounds()
    {
        var cells = new JsonArray(); for (var row = 1; row <= 120; row++) for (var column = 1; column <= 12; column++) cells.Add(new JsonObject { ["address"] = ((char)('A' + column - 1)).ToString() + row, ["value"] = row * column });
        var sheet = new JsonObject { ["id"] = "1", ["name"] = "Paginated data", ["cells"] = cells,
            ["rows"] = new JsonArray(new JsonObject { ["index"] = 2, ["hidden"] = true }, new JsonObject { ["index"] = 30, ["height"] = 40 }),
            ["columns"] = new JsonArray(new JsonObject { ["first"] = 3, ["last"] = 3, ["hidden"] = true }) };
        var source = sheet.ToJsonString(); var plan = SpreadsheetPrintLayout.Create(sheet, new(RepeatHeaderRows: 1)); var coverage = new Dictionary<(int, int), int>();
        Assert.True(plan.Pages.Count > 1);
        foreach (var page in plan.Pages)
        {
            Assert.Equal(1, page.Rows[0].Index); Assert.DoesNotContain(page.Rows, r => r.Index == 2); Assert.DoesNotContain(page.Columns, c => c.Index == 3);
            Assert.True((page.Rows.Sum(r => r.Points) + plan.ColumnHeadingHeight) * page.Scale <= plan.Height - plan.Margin * 2 - plan.TitleHeight - plan.FooterHeight + .001);
            Assert.True((page.Columns.Sum(c => c.Points) + plan.RowHeadingWidth) * page.Scale <= plan.Width - plan.Margin * 2 + .001);
            foreach (var row in page.Rows.Where(r => r.Index != 1)) foreach (var column in page.Columns) coverage[(row.Index, column.Index)] = coverage.GetValueOrDefault((row.Index, column.Index)) + 1;
        }
        Assert.Equal(118 * 11, coverage.Count); Assert.All(coverage.Values, count => Assert.Equal(1, count)); Assert.Equal(source, sheet.ToJsonString());
    }

    [Fact]
    public void SparseFullGridAndUnreadablyWideFitsAreRejectedBeforeRendering()
    {
        var sheet = new JsonObject { ["cells"] = new JsonArray(new JsonObject { ["address"] = "XFD1048576", ["value"] = 1 }) };
        Assert.Equal("PRINT_LIMIT", Assert.Throws<DocumentOperationException>(() => SpreadsheetPrintLayout.Create(sheet)).Code);
        Assert.Single(SpreadsheetPrintLayout.Create(sheet, new(Range: "XFD1048576")).Pages);
        Assert.Equal("PRINT_LAYOUT", Assert.Throws<DocumentOperationException>(() => SpreadsheetPrintLayout.Create(sheet, new(Range: "A1:ZZ2", FitColumns: true))).Code);
        var blank = SpreadsheetPrintLayout.Create(new() { ["cells"] = new JsonArray() }, new(Paper: "Letter", Landscape: true)); Assert.Equal(792, blank.Width); Assert.Equal(612, blank.Height); Assert.Single(blank.Pages);
    }

    [Fact]
    public async Task NativePdfHasPaginatedFormattedValuesChartPageAndLeavesWorkbookUnchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), "nawa-sheet-pdf-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            var engine = new DocumentEngine(); await using var session = await engine.CreateAsync(path, "sheets");
            var edits = new JsonArray { new JsonObject { ["address"] = "A1", ["value"] = "Item" }, new JsonObject { ["address"] = "B1", ["value"] = "Revenue" }, new JsonObject { ["address"] = "D1", ["formula"] = "SUM(B2:B80)" } };
            for (var row = 2; row <= 80; row++) { edits.Add(new JsonObject { ["address"] = "A" + row, ["value"] = row == 4 ? "HIDDEN_SOURCE_MARKER" : "Item " + row }); edits.Add(new JsonObject { ["address"] = "B" + row, ["value"] = row }); }
            await session.ExecuteAsync("set_cells", new() { ["sheetId"] = "1", ["cells"] = edits });
            await session.ExecuteAsync("format_cells", new() { ["sheetId"] = "1", ["range"] = "D1", ["format"] = new JsonObject { ["numberFormat"] = "#,##0.00", ["bold"] = true, ["background"] = "#DDEEFF" } });
            await session.ExecuteAsync("set_row_height", new() { ["sheetId"] = "1", ["index"] = 4, ["height"] = 0 });
            await session.ExecuteAsync("create_chart", new() { ["sheetId"] = "1", ["range"] = "A1:B3", ["type"] = "column", ["title"] = "Revenue chart" });
            var snapshot = await session.ReadAsync(); var structure = snapshot["structure"]!.AsObject(); var before = await session.BytesAsync(); var options = new SpreadsheetPrintOptions(Range: "A1:D80", RepeatHeaderRows: 1);
            var plan = SpreadsheetPrintLayout.Create(structure["sheets"]![0]!.AsObject(), options); var pdf = SpreadsheetPdfRenderer.Render(structure, "1", "Worksheet report", options);
            using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf); Assert.Equal(plan.Pages.Count + 1, parsed.NumberOfPages);
            var text = string.Join('\n', parsed.GetPages().Select(page => page.Text)); Assert.Contains("3,239.00", text); Assert.Contains("Revenue chart", text); Assert.DoesNotContain("HIDDEN_SOURCE_MARKER", text);
            Assert.All(parsed.GetPages(), page => { Assert.InRange(page.Width, 595, 596); Assert.InRange(page.Height, 841, 843); });
            Assert.Equal(before, await session.BytesAsync());
            var png = await PdfRendering.RenderPageAsync(pdf, 1, 600); Assert.True(png.Length > 1000); Assert.Equal(new byte[] { 137, 80, 78, 71 }, png[..4]);
        }
        finally { File.Delete(path); }
    }
}
