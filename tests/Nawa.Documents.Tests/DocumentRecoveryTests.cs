using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Documents.Tests;

public sealed class DocumentRecoveryTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-recovery-" + Guid.NewGuid().ToString("N"));
    private string Recovery => Path.Combine(folder, "recovery");
    public DocumentRecoveryTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private DocumentModule Module() => new(new NoNativeHost(), new(), recoveryDirectory: Recovery);
    private static string Id(JsonNode? document) => document!["id"]!.GetValue<string>();
    private static long Revision(JsonNode? document) => document!["revision"]!.GetValue<long>();
    private async Task<JsonObject> Entry(DocumentModule module) => Assert.Single((await module.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray())!.AsObject();
    private static Task<JsonNode?> Restore(DocumentModule module, JsonObject entry) => module.InvokeAsync("documents.recovery.restore", new() { ["recoveryId"] = entry["id"]!.DeepClone(), ["generation"] = entry["generation"]!.DeepClone() });

    [Fact]
    public async Task UnsavedSessionSurvivesAbruptShutdownAndOnlyExplicitSaveChangesSource()
    {
        var path = Path.Combine(folder, "note.md"); await File.WriteAllTextAsync(path, "Original");
        await using (var first = Module())
        {
            var opened = await first.InvokeAsync("documents.open", new() { ["path"] = path }); var changed = await first.InvokeAsync("documents.setText", new() { ["id"] = Id(opened), ["content"] = "Recovered 日本語 العربية", ["expectedRevision"] = Revision(opened) });
            await first.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(opened), ["expectedRevision"] = Revision(changed!["document"]), ["draftGeneration"] = 1 });
            Assert.Equal("Original", await File.ReadAllTextAsync(path));
        }
        await using var second = Module(); var entry = await Entry(second); Assert.Equal("available", entry["status"]!.GetValue<string>());
        var restored = await Restore(second, entry); var document = restored!["document"]!; Assert.True(document["dirty"]!.GetValue<bool>()); Assert.Equal("Recovered 日本語 العربية", document["text"]!.GetValue<string>()); Assert.Equal("Original", await File.ReadAllTextAsync(path));
        await second.InvokeAsync("documents.save", new() { ["id"] = Id(document) }); Assert.Equal("Recovered 日本語 العربية", await File.ReadAllTextAsync(path)); Assert.Empty((await second.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray());
    }
    [Fact]
    public async Task LocalEditorFieldsAreCheckpointedWithoutApplyingOrSavingThem()
    {
        var path = Path.Combine(folder, "draft.txt"); await File.WriteAllTextAsync(path, "Saved body");
        await using (var module = Module())
        {
            var opened = await module.InvokeAsync("documents.open", new() { ["path"] = path });
            var state = new JsonObject { ["version"] = 1, ["content"] = "Unapplied text", ["editorDrafts"] = new JsonObject { ["new-heading"] = "A form draft" } };
            await module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(opened), ["expectedRevision"] = Revision(opened), ["draftGeneration"] = 4, ["editorState"] = state });
            Assert.Equal("Saved body", (await module.InvokeAsync("documents.read", new() { ["id"] = Id(opened) }))!["text"]!.GetValue<string>()); Assert.Equal("Saved body", await File.ReadAllTextAsync(path));
        }
        await using var restoredModule = Module(); var restored = await Restore(restoredModule, await Entry(restoredModule)); Assert.Equal("Unapplied text", restored!["editorState"]!["content"]!.GetValue<string>()); Assert.Equal("A form draft", restored["editorState"]!["editorDrafts"]!["new-heading"]!.GetValue<string>());
    }
    [Fact]
    public async Task NativeWordSnapshotRecoversActualBytesAndRejectsWrongFormat()
    {
        var path = Path.Combine(folder, "native.docx"); var engine = new DocumentEngine(); byte[] nativeBytes;
        await using (var editor = await engine.CreateAsync(path, "docs", content: "Original")) { await editor.ExecuteAsync("append_paragraph", new() { ["text"] = "Native rich draft" }); nativeBytes = await editor.BytesAsync(); }
        await using (var module = Module())
        {
            var opened = await module.InvokeAsync("documents.open", new() { ["path"] = path });
            await module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(opened), ["expectedRevision"] = Revision(opened), ["draftGeneration"] = 1, ["base64"] = Convert.ToBase64String(nativeBytes) });
            await Assert.ThrowsAnyAsync<Exception>(() => module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(opened), ["expectedRevision"] = Revision(opened), ["draftGeneration"] = 2, ["base64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("not a docx")) }));
        }
        await using var second = Module(); var restored = await Restore(second, await Entry(second)); Assert.Contains("Native rich draft", restored!["document"]!["text"]!.GetValue<string>());
        await using var original = await engine.OpenAsync(path); Assert.DoesNotContain("Native rich draft", (await original.ReadAsync())["text"]!.GetValue<string>());
    }
    [Fact]
    public async Task ChangedOrMissingSourceRequiresSaveAsAndCannotBeOverwrittenByRestore()
    {
        var path = Path.Combine(folder, "changed.md"); await File.WriteAllTextAsync(path, "Original");
        await using (var module = Module())
        {
            var opened = await module.InvokeAsync("documents.open", new() { ["path"] = path }); await module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(opened), ["expectedRevision"] = Revision(opened), ["draftGeneration"] = 1, ["base64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("Unsaved draft")) });
        }
        await File.WriteAllTextAsync(path, "External edit"); await using var second = Module(); var entry = await Entry(second); Assert.Equal("source-changed", entry["status"]!.GetValue<string>());
        var restored = (await Restore(second, entry))!["document"]!; Assert.True(restored["requiresSaveAs"]!.GetValue<bool>());
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => second.InvokeAsync("documents.save", new() { ["id"] = Id(restored) })); Assert.Equal("IMPORT_SOURCE_READ_ONLY", error.Code);
        var copy = Path.Combine(folder, "recovered.md"); await second.InvokeAsync("documents.saveAs", new() { ["id"] = Id(restored), ["path"] = copy }); Assert.Equal("External edit", await File.ReadAllTextAsync(path)); Assert.Equal("Unsaved draft", await File.ReadAllTextAsync(copy));
    }
    [Fact]
    public async Task CorruptCheckpointIsListedForExplicitDiscardWithoutDamagingOtherDraftsOrSource()
    {
        var path = Path.Combine(folder, "corrupt.md"); await File.WriteAllTextAsync(path, "Original");
        await using (var module = Module()) { var doc = await module.InvokeAsync("documents.open", new() { ["path"] = path }); await module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(doc), ["expectedRevision"] = Revision(doc), ["editorState"] = new JsonObject { ["version"] = 1, ["content"] = "Draft" } }); }
        var blob = Directory.GetFiles(Recovery, "*.bin", SearchOption.AllDirectories).Single(); await File.WriteAllTextAsync(blob, "tampered");
        await using var second = Module(); var entry = await Entry(second); Assert.False(entry["canRestore"]!.GetValue<bool>()); Assert.Equal("corrupt", entry["status"]!.GetValue<string>());
        await Assert.ThrowsAsync<InvalidDataException>(() => Restore(second, entry));
        await second.InvokeAsync("documents.recovery.discard", new() { ["entries"] = new JsonArray(new JsonObject { ["id"] = entry["id"]!.DeepClone(), ["generation"] = entry["generation"]!.DeepClone() }) });
        Assert.Empty((await second.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray()); Assert.Equal("Original", await File.ReadAllTextAsync(path));
    }
    [Fact]
    public async Task StaleEditorRevisionIsRejectedAndNormalDiscardCloseClearsCheckpoint()
    {
        var path = Path.Combine(folder, "revision.md"); await File.WriteAllTextAsync(path, "Original"); await using var module = Module(); var doc = await module.InvokeAsync("documents.open", new() { ["path"] = path });
        var edited = await module.InvokeAsync("documents.setText", new() { ["id"] = Id(doc), ["content"] = "Latest" });
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(doc), ["expectedRevision"] = 0 })); Assert.Equal("STALE_REVISION", stale.Code);
        await module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(doc), ["expectedRevision"] = Revision(edited!["document"]) }); Assert.Single((await module.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray());
        await module.InvokeAsync("documents.close", new() { ["id"] = Id(doc), ["discard"] = true, ["expectedRevision"] = Revision(edited["document"]) }); Assert.Empty((await module.InvokeAsync("documents.recovery.list", new()))!["entries"]!.AsArray()); Assert.Equal("Original", await File.ReadAllTextAsync(path));
    }
    [Fact]
    public async Task ClearEpochAndGenerationGuardPreventDiscardedOrOlderDraftResurrection()
    {
        var path = Path.Combine(folder, "epoch.md"); await File.WriteAllTextAsync(path, "Original"); await using var session = await new DocumentEngine().OpenAsync(path); var store = new DocumentRecoveryStore(Recovery);
        var snapshot = (await session.CaptureRecoveryAsync(0, 2, new() { ["version"] = 1, ["content"] = "Newer" }))!; var epoch = store.BeginCheckpoint(snapshot.Id); var saved = await store.CheckpointAsync(snapshot, epoch);
        var old = await store.CheckpointAsync(snapshot with { DraftGeneration = 1 }, epoch); Assert.True(old["superseded"]!.GetValue<bool>());
        var newer = await store.CheckpointAsync(snapshot with { DraftGeneration = 3 }, epoch); await Assert.ThrowsAsync<DocumentOperationException>(() => store.DiscardAsync([(snapshot.Id, saved["generation"]!.GetValue<string>())]));
        await store.ClearAsync(snapshot.Id); var late = await store.CheckpointAsync(snapshot, epoch); Assert.True(late["superseded"]!.GetValue<bool>()); Assert.Empty(await store.ListAsync());
        Assert.NotEqual(saved["generation"]!.GetValue<string>(), newer["generation"]!.GetValue<string>());
    }
    [Fact]
    public async Task ImportedWorkbookRecoveryKeepsOriginalReadOnlyAndRetainsPendingCells()
    {
        var path = Path.Combine(folder, "import.csv"); await File.WriteAllTextAsync(path, "Name,Value\nItem,1\n");
        await using (var module = Module())
        {
            var doc = await module.InvokeAsync("documents.open", new() { ["path"] = path }); Assert.True(doc!["requiresSaveAs"]!.GetValue<bool>()); var sheet = doc["structure"]!["sheets"]![0]!["id"]!.GetValue<string>();
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path))), doc["fileRevision"]!.GetValue<string>());
            await module.InvokeAsync("documents.recovery.checkpoint", new() { ["id"] = Id(doc), ["expectedRevision"] = Revision(doc), ["editorState"] = new JsonObject { ["version"] = 1, ["cells"] = new JsonArray(new JsonObject { ["sheetId"] = sheet, ["address"] = "B2", ["text"] = "99" }) } });
        }
        await using var second = Module(); var entry = await Entry(second); Assert.Equal("available", entry["status"]!.GetValue<string>());
        var restored = await Restore(second, entry); Assert.True(restored!["document"]!["requiresSaveAs"]!.GetValue<bool>()); Assert.Equal("99", restored["editorState"]!["cells"]![0]!["text"]!.GetValue<string>()); Assert.Equal("Name,Value\nItem,1\n", await File.ReadAllTextAsync(path));
    }
    private sealed class NoNativeHost : INativeHost
    { public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new InvalidOperationException("Recovery tests must not invoke a native file dialog."); }
}
