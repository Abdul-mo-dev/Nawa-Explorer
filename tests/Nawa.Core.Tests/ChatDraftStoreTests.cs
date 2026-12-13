using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Core.Tests;

public sealed class ChatDraftStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nawa-drafts-" + Guid.NewGuid().ToString("N"));
    private ChatDraftStore Store() => new(new NawaEnvironment(directory, directory, directory));
    [Fact]
    public async Task DraftSurvivesRestartWithIndependentSourceAndModelChoices()
    {
        var store = Store();
        var saved = await store.InvokeAsync("drafts.save", new() { ["id"] = "test-draft", ["expectedRevision"] = 0, ["state"] = new JsonObject { ["text"] = "日本語 العربية next question", ["mode"] = "workspace", ["modelId"] = "local", ["workspaceId"] = "root", ["attachments"] = new JsonArray("/workspace/a.csv"), ["options"] = new JsonObject { ["reasoning"] = "high" } } });
        Assert.Equal(1, saved!["revision"]!.GetValue<long>());
        var reopened = await Store().InvokeAsync("drafts.get", new() { ["id"] = "test-draft" });
        Assert.Equal("日本語 العربية next question", reopened!["state"]!["text"]!.GetValue<string>());
        Assert.Equal("/workspace/a.csv", reopened["state"]!["attachments"]![0]!.GetValue<string>());
        Assert.Equal("high", reopened["state"]!["options"]!["reasoning"]!.GetValue<string>());
    }
    [Fact]
    public async Task StaleSaveAndLateSaveAfterDeleteCannotOverwriteOrResurrectDraft()
    {
        var store = Store();
        JsonObject Save(long revision, string text) => new() { ["id"] = "concurrent", ["expectedRevision"] = revision, ["state"] = new JsonObject { ["text"] = text, ["mode"] = "agent" } };
        await store.InvokeAsync("drafts.save", Save(0, "first"));
        await store.InvokeAsync("drafts.save", Save(1, "newer"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.InvokeAsync("drafts.save", Save(1, "late old writer")));
        Assert.Equal("newer", (await store.InvokeAsync("drafts.get", new() { ["id"] = "concurrent" }))!["state"]!["text"]!.GetValue<string>());
        await store.InvokeAsync("drafts.delete", new() { ["id"] = "concurrent", ["expectedRevision"] = 2 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.InvokeAsync("drafts.save", Save(3, "resurrection")));
        Assert.Empty((JsonArray)(await store.InvokeAsync("drafts.list", new()))!);
    }
    [Fact]
    public async Task DraftPayloadRejectsCapturedDocumentsAndOversizedText()
    {
        var store = Store();
        await Assert.ThrowsAsync<ArgumentException>(() => store.InvokeAsync("drafts.save", new() { ["id"] = "sensitive", ["expectedRevision"] = 0, ["state"] = new JsonObject { ["documentSnapshot"] = "whole document", ["mode"] = "file" } }));
        await Assert.ThrowsAsync<ArgumentException>(() => store.InvokeAsync("drafts.save", new() { ["id"] = "large", ["expectedRevision"] = 0, ["state"] = new JsonObject { ["text"] = new string('a', 200_001), ["mode"] = "agent" } }));
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
