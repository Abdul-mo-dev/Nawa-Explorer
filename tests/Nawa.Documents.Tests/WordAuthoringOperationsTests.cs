using System.IO.Compression;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class WordAuthoringOperationsTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-word-authoring-" + Guid.NewGuid().ToString("N"));
    public WordAuthoringOperationsTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public async Task AgentDesignAndReferenceOperationsProduceEditableFieldsWithRevisionUndoAndSaveGuards()
    {
        var path = Path.Combine(folder, "authoring.docx");
        await using var session = await new DocumentEngine().CreateAsync(path, "docs", "Authoring", "Original report");
        var original = await session.BytesAsync();
        await session.ExecuteAsync("set_theme", new() { ["preset"] = "ion" }, expectedRevision: 0);
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_page_border", new(), expectedRevision: 0)); Assert.Equal("STALE_REVISION", stale.Code);
        await session.ExecuteAsync("set_theme_fonts", new() { ["headingFont"] = "Arial", ["bodyFont"] = "Calibri", ["eastAsianFont"] = "Yu Gothic" });
        await session.ExecuteAsync("set_page_border", new() { ["enabled"] = true, ["color"] = "#123456", ["width"] = 2 });
        await session.ExecuteAsync("set_watermark", new() { ["text"] = "REVIEW", ["diagonal"] = false });
        await session.ExecuteAsync("set_citation_source", new() { ["tag"] = "Report2026", ["type"] = "Report", ["author"] = "Research Team", ["title"] = "Native field study", ["year"] = "2026", ["publisher"] = "Independent Press" });
        var sources = (await session.ReadAsync())["structure"]!["citationSources"]!.AsArray(); Assert.Single(sources); Assert.Equal("Report2026", sources[0]!["tag"]!.ToString());
        await session.ExecuteAsync("append_citation", new() { ["tag"] = "Report2026" });
        await session.ExecuteAsync("append_bibliography", new());
        await session.ExecuteAsync("append_index_entry", new() { ["text"] = "Photosynthesis converts light energy.", ["term"] = "Photosynthesis" });
        await session.ExecuteAsync("append_index", new());
        await session.ExecuteAsync("append_bookmark", new() { ["name"] = "Conclusion", ["text"] = "Final conclusion" });
        Assert.Contains((await session.ReadAsync())["structure"]!["bookmarks"]!.AsArray(), node => node?.ToString() == "Conclusion");
        Assert.Contains("Final conclusion", (await session.ReadAsync())["text"]!.ToString());
        await session.ExecuteAsync("append_cross_reference", new() { ["bookmark"] = "Conclusion" });
        var beforeUpdate = await session.BytesAsync(); await session.ExecuteAsync("update_fields", new());
        var bytes = await session.BytesAsync();
        using (var package = WordprocessingDocument.Open(new MemoryStream(bytes, false), false))
        { var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(error => error.Description + " " + error.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
        var text = (await session.ReadAsync())["text"]!.ToString();
        Assert.Contains("Original report", text); Assert.Contains("Native field study", text); Assert.Contains("Photosynthesis", text); Assert.Contains("Final conclusion", text);
        var native = NativeWordDocumentCodec.Load(bytes); Assert.True(native.Header.Blocks.Count <= 2, "Repeated native operations must not add empty watermark paragraphs.");
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(NativeDocumentRenderer.RenderPdf("docs", bytes, new()));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(pdf.GetPage(1).Text, "REVIEW"));
        Assert.Equal(original, await File.ReadAllBytesAsync(path)); Assert.True(session.Dirty);
        if (!bytes.AsSpan().SequenceEqual(beforeUpdate)) { await session.UndoAsync(); Assert.Equal(beforeUpdate, await session.BytesAsync()); await session.UndoAsync(true); }
        await session.SaveAsync(); Assert.Equal(await session.BytesAsync(), await File.ReadAllBytesAsync(path));
        var operations = DocumentCapabilities.Get("docs")["operations"]!.AsArray().OfType<JsonObject>().Select(node => node["name"]!.ToString()).ToArray();
        Assert.Contains("set_watermark", operations); Assert.Contains("append_bibliography", operations); Assert.Contains("append_cross_reference", operations);
    }

    [Fact]
    public async Task OpaqueSourcePartsAreRefusedWithoutChangingBytesOrUndoHistory()
    {
        var path = Path.Combine(folder, "opaque.docx");
        await using (var original = await new DocumentEngine().CreateAsync(path, "docs", "Opaque", "Keep my package")) { }
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        { using var stream = archive.CreateEntry("word/unmodeled-payload.bin").Open(); stream.Write(new byte[] { 3, 1, 4, 1, 5, 9 }); }
        await using var session = await new DocumentEngine().OpenAsync(path); var bytes = await session.BytesAsync();
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => session.ExecuteAsync("set_theme", new() { ["preset"] = "office" }));
        Assert.Equal("UNSUPPORTED_CONTENT", error.Code); Assert.Contains("unmodeled-payload.bin", error.Message);
        Assert.Equal(bytes, await session.BytesAsync()); Assert.False(session.Dirty); Assert.False((await session.UndoAsync())["changed"]!.GetValue<bool>());
        await session.ExecuteAsync("replace_text", new() { ["find"] = "Keep", ["replace"] = "Preserve" });
        using var retained = new ZipArchive(new MemoryStream(await session.BytesAsync(), false)); Assert.NotNull(retained.GetEntry("word/unmodeled-payload.bin"));
    }
}
