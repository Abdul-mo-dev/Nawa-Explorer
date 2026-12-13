using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Documents.Tests;

public sealed class SourceDraftTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-source-draft-" + Guid.NewGuid().ToString("N"));
    public SourceDraftTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private string Recovery => Path.Combine(folder, "recovery");
    private static string Id(JsonNode? value) => value!["id"]!.GetValue<string>();
    private static long Revision(JsonNode? value) => value!["revision"]!.GetValue<long>();
    private DocumentModule Module(List<string>? recent = null) => new(new NoDialogs(), new(), recent is null ? null : (path, _) => { recent.Add(path); return Task.CompletedTask; }, Recovery);
    private static Task<JsonNode?> Create(DocumentModule module, string kind, string content, string name) => module.InvokeAsync("documents.draft", new() { ["kind"] = kind, ["content"] = content, ["name"] = name });

    [Theory]
    [InlineData("html", "<style>p { color: red; }</style><p>日本語 العربية</p>\r\n", "Chat response.html")]
    [InlineData("html", "", "Empty.html")]
    [InlineData("markdown", "# 日本語 العربية\n\n**Kept exactly**\n", "Note.md")]
    [InlineData("text", "plain\r\nsource\n", "Note.txt")]
    public async Task OpensExactSourceWithoutFileDialogSourceFileOrRecentPath(string kind, string content, string name)
    {
        var recent = new List<string>(); await using var module = Module(recent);
        var draft = await Create(module, kind, content, name);
        Assert.Equal("", draft!["path"]!.GetValue<string>()); Assert.Equal(name, draft["title"]!.GetValue<string>()); Assert.Equal(name, draft["suggestedName"]!.GetValue<string>());
        Assert.Equal(content, draft["text"]!.GetValue<string>()); Assert.Equal(kind, draft["kind"]!.GetValue<string>());
        Assert.True(draft["dirty"]!.GetValue<bool>()); Assert.True(draft["requiresSaveAs"]!.GetValue<bool>()); Assert.Equal("", draft["fileRevision"]!.GetValue<string>()); Assert.Null(draft["importedFrom"]);
        var bytes = await module.InvokeAsync("documents.bytes", new() { ["id"] = Id(draft) }); Assert.Equal(Encoding.UTF8.GetBytes(content), Convert.FromBase64String(bytes!["base64"]!.GetValue<string>()));
        Assert.Empty(recent); Assert.Empty(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories));
        var second = await Create(module, kind, content, name); Assert.NotEqual(Id(draft), Id(second)); Assert.Equal(2, (await module.InvokeAsync("documents.list", new()))!.AsArray().Count);
    }

    [Fact]
    public async Task SaveAsIsExplicitAndKeepsOverwriteRevisionUndoAndCloseGuards()
    {
        var recent = new List<string>(); await using var module = Module(recent); var draft = await Create(module, "markdown", "Original", "Review.md"); var id = Id(draft);
        var missing = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.save", new() { ["id"] = id })); Assert.Equal("SAVE_AS_REQUIRED", missing.Code);
        var close = await module.InvokeAsync("documents.close", new() { ["id"] = id }); Assert.True(close!["requiresConfirmation"]!.GetValue<bool>());
        var changed = (await module.InvokeAsync("documents.setText", new() { ["id"] = id, ["content"] = "Edited", ["expectedRevision"] = 0 }))!["document"]!;
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.setText", new() { ["id"] = id, ["content"] = "Stale", ["expectedRevision"] = 0 })); Assert.Equal("STALE_REVISION", stale.Code);
        await module.InvokeAsync("documents.undo", new() { ["id"] = id }); Assert.Equal("Original", (await module.InvokeAsync("documents.read", new() { ["id"] = id }))!["text"]!.GetValue<string>());
        await module.InvokeAsync("documents.redo", new() { ["id"] = id });
        var destination = Path.Combine(folder, "Review.md"); await File.WriteAllTextAsync(destination, "Existing file");
        await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.saveAs", new() { ["id"] = id, ["path"] = destination })); Assert.Equal("Existing file", await File.ReadAllTextAsync(destination));
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("documents.saveAs", new() { ["id"] = id, ["path"] = Path.Combine(folder, "wrong.html") }));
        var saved = (await module.InvokeAsync("documents.saveAs", new() { ["id"] = id, ["path"] = destination, ["overwrite"] = true }))!["document"]!;
        Assert.Equal(destination, saved["path"]!.GetValue<string>()); Assert.False(saved["dirty"]!.GetValue<bool>()); Assert.False(saved["requiresSaveAs"]!.GetValue<bool>()); Assert.Equal("Edited", await File.ReadAllTextAsync(destination)); Assert.Equal(destination, Assert.Single(recent));
        await module.InvokeAsync("documents.undo", new() { ["id"] = id }); Assert.True((await module.InvokeAsync("documents.dirty", new() { ["id"] = id }))!["dirty"]!.GetValue<bool>()); Assert.Equal("Edited", await File.ReadAllTextAsync(destination));
        Assert.True(Revision(saved) > Revision(changed));
    }

    [Fact]
    public async Task IndependentPathlessDraftsRecoverTheirNamesContentAndLocalFields()
    {
        var existing = Path.Combine(folder, "Response.html"); await File.WriteAllTextAsync(existing, "Existing file");
        await using (var first = Module())
        {
            foreach (var text in new[] { "<p>First</p>", "<p>Second</p>" })
            {
                var draft = await Create(first, "html", text, "Response.html");
                await first.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(draft), ["expectedRevision"] = Revision(draft), ["draftGeneration"] = 2, ["editorState"] = new JsonObject { ["version"] = 1, ["content"] = text + "<!-- pending -->" } });
            }
        }
        var recent = new List<string>(); await using var second = Module(recent); var entries = (await second.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray(); Assert.Equal(2, entries.Count);
        var restoredIds = new List<string>(); var recoveredText = new List<string>();
        foreach (var entry in entries)
        {
            Assert.Equal("", entry!["path"]!.GetValue<string>()); Assert.Equal("Response.html", entry["title"]!.GetValue<string>()); Assert.Equal("available", entry["status"]!.GetValue<string>()); Assert.True(entry["unsaved"]!.GetValue<bool>());
            var args = new JsonObject { ["recoveryId"] = entry["id"]!.DeepClone(), ["generation"] = entry["generation"]!.DeepClone() };
            var restored = await second.InvokeAsync("documents.recovery.restore", args); var document = restored!["document"]!; restoredIds.Add(Id(document)); recoveredText.Add(document["text"]!.GetValue<string>());
            Assert.Equal("", document["path"]!.GetValue<string>()); Assert.Equal("Response.html", document["suggestedName"]!.GetValue<string>()); Assert.True(document["dirty"]!.GetValue<bool>()); Assert.True(document["requiresSaveAs"]!.GetValue<bool>());
            Assert.Equal(document["text"]!.GetValue<string>() + "<!-- pending -->", restored["editorState"]!["content"]!.GetValue<string>());
            var duplicate = await Assert.ThrowsAsync<DocumentOperationException>(() => second.InvokeAsync("documents.recovery.restore", args)); Assert.Equal("RECOVERY_ALREADY_OPEN", duplicate.Code);
        }
        Assert.Equal(new[] { "<p>First</p>", "<p>Second</p>" }, recoveredText.Order(StringComparer.Ordinal)); Assert.Empty(recent); Assert.Equal("Existing file", await File.ReadAllTextAsync(existing));
        await second.InvokeAsync("documents.saveAs", new() { ["id"] = restoredIds[0], ["path"] = Path.Combine(folder, "Saved.html") }); Assert.Single((await second.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray());
        var remaining = await second.InvokeAsync("documents.read", new() { ["id"] = restoredIds[1] });
        await second.InvokeAsync("documents.close", new() { ["id"] = restoredIds[1], ["discard"] = true, ["expectedRevision"] = Revision(remaining) }); Assert.Empty((await second.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray());
    }

    [Fact]
    public async Task PathlessDraftDoesNotBreakExportOrGrantImplicitLocalImageBase()
    {
        await using var module = Module(); var draft = await Create(module, "html", "<p>Export draft</p><img src='local.png'>", "Export.html");
        var text = Path.Combine(folder, "export.txt"); await module.InvokeAsync("documents.export", new() { ["id"] = Id(draft), ["path"] = text, ["format"] = "txt", ["expectedRevision"] = Revision(draft) }); Assert.Contains("Export draft", await File.ReadAllTextAsync(text));
        var saved = Path.Combine(folder, "existing.md"); await File.WriteAllTextAsync(saved, "Existing source"); var open = await module.InvokeAsync("documents.open", new() { ["path"] = saved });
        await module.InvokeAsync("documents.export", new() { ["id"] = Id(open), ["path"] = Path.Combine(folder, "existing.txt"), ["format"] = "txt" });
        Assert.Equal("Existing source", await File.ReadAllTextAsync(Path.Combine(folder, "existing.txt")));
        var converted = await module.InvokeAsync("documents.export", new() { ["id"] = Id(draft), ["path"] = Path.Combine(folder, "draft.docx"), ["format"] = "docx", ["allowLocalImages"] = true });
        Assert.NotEmpty(converted!["warnings"]!.AsArray()); Assert.Equal("", (await module.InvokeAsync("documents.read", new() { ["id"] = Id(draft) }))!["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task RejectsUnsupportedKindsInvalidSourceNamesAndOversizedUtf8BeforeOpening()
    {
        await using var module = Module();
        await Assert.ThrowsAsync<DocumentOperationException>(() => Create(module, "docs", "Body", "Wrong.docx"));
        await Assert.ThrowsAsync<ArgumentException>(() => Create(module, "html", "<p>Body</p>", "../escape.html"));
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("documents.draft", new() { ["kind"] = "html", ["content"] = "body", ["path"] = Path.Combine(folder, "implicit.html") }));
        await Assert.ThrowsAsync<DocumentOperationException>(() => Create(module, "text", "binary\0text", "Bad.txt"));
        await Assert.ThrowsAsync<EncoderFallbackException>(() => Create(module, "text", "unpaired\ud800", "Bad.txt"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Create(module, "text", new string('あ', DocumentEngine.MaximumSourceDraftBytes / 3 + 1), "Too large.txt"));
        Assert.Empty((await module.InvokeAsync("documents.list", new()))!.AsArray()); Assert.Empty(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories));
    }

    private sealed class NoDialogs : INativeHost
    {
        public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new InvalidOperationException("Creating a source draft must not invoke a native file dialog.");
    }
}
