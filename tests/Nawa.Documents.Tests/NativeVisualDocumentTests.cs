using System.IO.Compression;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;

namespace Nawa.Documents.Tests;

public sealed class NativeVisualDocumentTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-visual-doc-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentEngine engine = new();
    public NativeVisualDocumentTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string FilePath(string name) => Path.Combine(folder, name);
    private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public async Task SlideCanvasChangesRoundTripAsValidOpenXmlAndCloneNotesAndChartsIndependently()
    {
        await using var session = await engine.CreateAsync(FilePath("canvas.pptx"), "slides", "日本語 العربية", "A real presentation");
        await session.ExecuteAsync("insert_shape", Args("""{"slideId":"256","geometry":"diamond","x":1,"y":2,"width":3,"height":2,"fill":"#2563EB","stroke":"#111111"}"""));
        await session.ExecuteAsync("insert_table", Args("""{"slideId":"256","rows":[["Name","Value"],["Revenue","12"]],"x":4,"y":2,"width":5,"height":2}"""));
        await session.ExecuteAsync("insert_chart", Args("""{"slideId":"256","type":"column","title":"Revenue","categories":["Q1","Q2"],"series":[{"name":"Actual","values":[10,20]}],"x":1,"y":4,"width":8,"height":3}"""));
        await session.ExecuteAsync("set_slide_notes", Args("""{"slideId":"256","text":"Speaker notes العربية"}"""));
        await session.ExecuteAsync("set_transition", Args("""{"slideId":"256","type":"fade"}"""));
        await session.ExecuteAsync("duplicate_slide", Args("""{"slideId":"256"}"""));
        var snapshot = await session.ReadAsync(); var slides = snapshot["structure"]!["slides"]!.AsArray();
        Assert.Equal(2, slides.Count); var duplicate = slides[1]!; var duplicateId = duplicate["id"]!.GetValue<string>();
        Assert.Equal("Speaker notes العربية", duplicate["notes"]!.GetValue<string>());
        var chartId = duplicate["shapes"]!.AsArray().First(x => x!["kind"]!.GetValue<string>() == "chart")!["id"]!.GetValue<string>();
        await session.ExecuteAsync("update_chart", new() { ["slideId"] = duplicateId, ["shapeId"] = chartId, ["type"] = "line", ["categories"] = new JsonArray("Q1", "Q2"), ["series"] = JsonNode.Parse("""[{"name":"Actual","values":[30,40]}]""") });
        await session.ExecuteAsync("set_slide_notes", new() { ["slideId"] = duplicateId, ["text"] = "Changed only in duplicate" });
        await session.SaveAsync();
        await using var reopened = await engine.OpenAsync(session.Path); slides = (await reopened.ReadAsync())["structure"]!["slides"]!.AsArray();
        Assert.Equal("Speaker notes العربية", slides[0]!["notes"]!.GetValue<string>());
        Assert.Equal("Changed only in duplicate", slides[1]!["notes"]!.GetValue<string>());
        var firstValue = slides[0]!["shapes"]!.AsArray().First(x => x!["kind"]!.GetValue<string>() == "chart")!["series"]![0]!["values"]![0]!.GetValue<double>();
        Assert.Equal(10, firstValue);
        using var package = PresentationDocument.Open(session.Path, false);
        var errors = new OpenXmlValidator().Validate(package).Select(error => error.Description + " " + error.Path?.XPath).Take(10).ToArray();
        Assert.True(errors.Length == 0, string.Join('\n', errors));
    }

    [Fact]
    public async Task NativeSnapshotsRequireTheVisibleRevisionValidateBeforeReplacingAndRemainUndoable()
    {
        await using var first = await engine.CreateAsync(FilePath("first.docx"), "docs", content: "Original");
        await using var second = await engine.CreateAsync(FilePath("second.docx"), "docs", content: "Visual editor result");
        var replacement = new JsonObject { ["base64"] = Convert.ToBase64String(await second.BytesAsync()) };
        Assert.Equal("REVISION_REQUIRED", (await Assert.ThrowsAsync<DocumentOperationException>(() => first.ExecuteAsync("replace_document", replacement))).Code);
        Assert.Equal("STALE_REVISION", (await Assert.ThrowsAsync<DocumentOperationException>(() => first.ExecuteAsync("replace_document", replacement, 99))).Code);
        await Assert.ThrowsAnyAsync<Exception>(() => first.ExecuteAsync("replace_document", new() { ["base64"] = Convert.ToBase64String([1, 2, 3]) }, 0));
        Assert.Contains("Original", (await first.ReadAsync())["text"]!.GetValue<string>());
        await first.ExecuteAsync("replace_document", replacement, 0); Assert.True(first.Dirty);
        Assert.Contains("Visual editor result", (await first.ReadAsync())["text"]!.GetValue<string>());
        await first.UndoAsync(); Assert.False(first.Dirty);
        Assert.Contains("Original", (await first.ReadAsync())["text"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("docs", "dotx", "docx")]
    [InlineData("slides", "ppsx", "potx")]
    public async Task TemplateAndShowVariantsHaveMatchingPackageTypes(string kind, string source, string destination)
    {
        await using var session = await engine.CreateAsync(FilePath("variant." + source), kind, "Title", "Body");
        await session.SaveAsync(FilePath("saved." + destination));
        using OpenXmlPackage package = kind == "docs" ? WordprocessingDocument.Open(session.Path, false) : PresentationDocument.Open(session.Path, false);
        Assert.Empty(new OpenXmlValidator().Validate(package));
        if (package is WordprocessingDocument word) Assert.Equal(DocumentFormat.OpenXml.WordprocessingDocumentType.Document, word.DocumentType);
        if (package is PresentationDocument presentation) Assert.Equal(DocumentFormat.OpenXml.PresentationDocumentType.Template, presentation.DocumentType);
    }

    [Fact]
    public async Task ImportedDelimitedEditsNeverOverwriteTheSourceAndNeedANativeCopy()
    {
        var source = FilePath("input.csv"); await File.WriteAllTextAsync(source, "Name,Value\nA,12\n"); var original = await File.ReadAllBytesAsync(source);
        await using var session = await engine.OpenAsync(source);
        Assert.True((await session.ReadAsync())["requiresSaveAs"]!.GetValue<bool>());
        await session.ExecuteAsync("set_cell", Args("""{"sheetId":"1","address":"B2","value":20}"""));
        Assert.Equal("IMPORT_SOURCE_READ_ONLY", (await Assert.ThrowsAsync<DocumentOperationException>(() => session.SaveAsync())).Code);
        await session.SaveAsync(FilePath("copy.xlsx")); Assert.Equal(original, await File.ReadAllBytesAsync(source));
        Assert.False((await session.ReadAsync())["requiresSaveAs"]!.GetValue<bool>());
    }
}
