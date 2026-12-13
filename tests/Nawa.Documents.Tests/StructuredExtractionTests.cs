using System.Text.Json.Nodes;

namespace Nawa.Documents.Tests;

public sealed class StructuredExtractionTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-evidence-" + Guid.NewGuid().ToString("N"));
    public StructuredExtractionTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task SpreadsheetEvidenceRetainsRealWorksheetAndSourceRow()
    {
        var engine = new DocumentEngine(); var path = Path.Combine(folder, "rows.xlsx");
        await using (var session = await engine.CreateAsync(path, "sheets", content: "Product\tAmount\n日本語\t24\nالعربية\t13")) { }
        var result = await engine.ExtractAsync(path); var blocks = result["blocks"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Equal(3, blocks.Length); var row = Assert.Single(blocks, x => x["rowStart"]!.GetValue<int>() == 2);
        Assert.Equal("Sheet1", row["sheetName"]!.GetValue<string>()); Assert.Equal("sheet:1:row:2", row["locator"]!.GetValue<string>());
        Assert.Contains("A2: 日本語", row["text"]!.GetValue<string>()); Assert.Contains("B2: 24", row["text"]!.GetValue<string>());
        Assert.False(result["metadata"]!["partial"]!.GetValue<bool>());
    }

    [Fact]
    public async Task WordEvidenceUsesParagraphLocatorsWithoutInventingPages()
    {
        var engine = new DocumentEngine(); var path = Path.Combine(folder, "paragraphs.docx");
        await using (var session = await engine.CreateAsync(path, "docs", content: "First paragraph\nSecond paragraph")) { }
        var result = await engine.ExtractAsync(path); var blocks = result["blocks"]!.AsArray(); Assert.Equal(2, blocks.Count);
        Assert.Equal("paragraph:p:1", blocks[1]!["locator"]!.GetValue<string>()); Assert.Null(blocks[1]!["page"]);
        Assert.Contains("Second paragraph", result["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task SlideNotesHaveTheirOwnSourceLocatorAndAreIncludedInSearchText()
    {
        var engine = new DocumentEngine(); var path = Path.Combine(folder, "slides.pptx");
        await using (var session = await engine.CreateAsync(path, "slides", "Quarterly review", "Visible body"))
        {
            var read = await session.ReadAsync(); var id = read["structure"]!["slides"]![0]!["id"]!.GetValue<string>();
            await session.ExecuteAsync("set_slide_notes", new() { ["slideId"] = id, ["text"] = "Speaker evidence 日本語" }); await session.SaveAsync();
        }
        var result = await engine.ExtractAsync(path); var note = Assert.Single(result["blocks"]!.AsArray().OfType<JsonObject>(), x => x["locator"]!.GetValue<string>() == "slide:1:notes");
        Assert.Equal(1, note["slideNumber"]!.GetValue<int>()); Assert.Contains("Speaker evidence", note["text"]!.GetValue<string>());
        Assert.Contains("Speaker evidence", result["text"]!.GetValue<string>());
    }
}
