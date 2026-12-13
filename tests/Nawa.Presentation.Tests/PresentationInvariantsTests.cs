using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Services;
using Nawa.Presentation.ViewModels;

namespace Nawa.Presentation.Tests;

public sealed class PresentationInvariantsTests
{
    [Fact]
    public async Task ModelChoicesExcludeDisabledAndWrongCapabilities()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Equal(["chat"], fixture.Shell.ChatModels.Select(model => model.Id));
        Assert.Equal(["images"], fixture.Shell.ImageModels.Select(model => model.Id));
        Assert.Equal(["embedding"], fixture.Shell.EmbeddingModels.Select(model => model.Id));
        Assert.Equal("chat", fixture.Shell.Chat.ModelId);
    }

    [Fact]
    public async Task EmbeddedSettingsNavigationPreservesDraftUntilExplicitSave()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Shell.Settings.General.AgentInstructions = "Use Japanese and retain sources.";
        Assert.True(await fixture.Shell.Settings.SelectSectionAsync("models"));
        Assert.Equal("models", fixture.Shell.Settings.SelectedSection);
        Assert.Equal("Use Japanese and retain sources.", fixture.Shell.Settings.General.AgentInstructions);
        Assert.DoesNotContain(fixture.Api.Calls, call => call.Method == "settings.update");
        Assert.True(await fixture.Shell.Settings.SelectSectionAsync("general"));
        Assert.Equal("Use Japanese and retain sources.", fixture.Shell.Settings.General.AgentInstructions);
        await fixture.Shell.Settings.Save.ExecuteAsync();
        Assert.Equal("Use Japanese and retain sources.", fixture.Api.Preferences["systemPrompt"]!.GetValue<string>());
        Assert.False(fixture.Shell.Settings.HasUnsavedChanges);
    }

    [Fact]
    public async Task SourceCloseCancelKeepsDraftSaveWritesAndDiscardLeavesDiskUnchanged()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("note.txt"); await System.IO.File.WriteAllTextAsync(path, "original 日本語 العربية");
        var document = await fixture.Shell.OpenDocumentAsync(path);
        document.Content = "edited 日本語 العربية";
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Cancel);
        Assert.False(await fixture.Shell.CloseDocumentAsync(document));
        Assert.Contains(document, fixture.Shell.Documents);
        Assert.Equal("original 日本語 العربية", await System.IO.File.ReadAllTextAsync(path));
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Save);
        Assert.True(await fixture.Shell.CloseDocumentAsync(document));
        Assert.Equal("edited 日本語 العربية", await System.IO.File.ReadAllTextAsync(path));
        document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "discard this";
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Discard);
        Assert.True(await fixture.Shell.CloseDocumentAsync(document));
        Assert.Equal("edited 日本語 العربية", await System.IO.File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task BackgroundDocumentRevisionCannotSilentlyOverwriteAnOlderLocalDraft()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("concurrent.txt"); await System.IO.File.WriteAllTextAsync(path, "base");
        var document = await fixture.Shell.OpenDocumentAsync(path); var baseline = document.Revision;
        document.Content = "local draft";
        await fixture.Api.InvokeAsync("documents.execute", new() { ["id"] = document.Id, ["operation"] = "set_content", ["expectedRevision"] = baseline, ["args"] = new JsonObject { ["content"] = "agent edit" } });
        await fixture.Shell.RefreshDocumentsAsync();
        Assert.Equal(baseline, document.Revision);
        var error = await Assert.ThrowsAsync<DocumentOperationException>(document.ApplyDraftsAsync);
        Assert.Equal("STALE_REVISION", error.Code);
        Assert.Equal("local draft", document.Content);
        Assert.Equal("agent edit", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
        Assert.Equal("base", await System.IO.File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task MetadataRefreshCannotRebaseTextThatHasNotBeenLoadedYet()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("metadata-gap.txt"); await System.IO.File.WriteAllTextAsync(path, "visible base");
        var document = await fixture.Shell.OpenDocumentAsync(path); var visibleRevision = document.Revision;
        await fixture.Api.InvokeAsync("documents.execute", new() { ["id"] = document.Id, ["operation"] = "set_content", ["expectedRevision"] = visibleRevision, ["args"] = new JsonObject { ["content"] = "new agent content" } });
        await fixture.Shell.RefreshDocumentsAsync();
        Assert.Equal(visibleRevision, document.Revision); Assert.Equal("visible base", document.Content);
        document.Content = "typed on the still visible older content";
        var error = await Assert.ThrowsAsync<DocumentOperationException>(document.ApplyDraftsAsync);
        Assert.Equal("STALE_REVISION", error.Code); Assert.Equal("typed on the still visible older content", document.Content);
    }

    [Fact]
    public async Task SourceSaveAsCancellationDoesNotCloseOrLoseAppliedChanges()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("cancel-save.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "not saved yet";
        fixture.Dialogs.SavePath = null;
        Assert.False(await document.SaveAsync(true));
        Assert.True(document.IsDirty);
        Assert.Equal("saved", await System.IO.File.ReadAllTextAsync(path));
        Assert.Equal("not saved yet", document.Content);
    }

    [Fact]
    public async Task FileChatAppliesLocalDraftAndUsesLiveDocumentIdentity()
    {
        await using var fixture = await Fixture.CreateAsync();
        var path = fixture.File("context.md"); await System.IO.File.WriteAllTextAsync(path, "# Saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "# Current unsaved 日本語";
        await document.OpenFileChat.ExecuteAsync();
        var chat = fixture.Shell.Chat; Assert.Equal("file", chat.Mode); Assert.Equal(document.Id, chat.DocumentId);
        chat.Draft = "Summarize the current document"; await chat.SendAsync();
        var sent = fixture.Api.Calls.Last(call => call.Method == "chat.send").Arguments;
        Assert.Equal(document.Id, sent["documentId"]!.GetValue<string>());
        Assert.Equal("# Current unsaved 日本語", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
        Assert.Equal("# Saved", await System.IO.File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task FileChatFollowupCapturesNewDraftAndClearsClosedDocumentIdentity()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("followup.md"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); await document.OpenFileChat.ExecuteAsync(); var chat = fixture.Shell.Chat;
        chat.Draft = "First turn"; await chat.SendAsync(); await chat.ApplyEventAsync(new("chat.completed", new JsonObject { ["runId"] = chat.RunId, ["status"] = "completed" }, chat.ConversationId));
        document.Content = "Draft edited after the first turn"; chat.Draft = "Use the latest content"; await chat.SendAsync();
        Assert.Equal("Draft edited after the first turn", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
        Assert.Equal("saved", await System.IO.File.ReadAllTextAsync(path));
        await chat.ApplyEventAsync(new("chat.completed", new JsonObject { ["runId"] = chat.RunId, ["status"] = "completed" }, chat.ConversationId));
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Discard); Assert.True(await fixture.Shell.CloseDocumentAsync(document));
        chat.Draft = "Read the saved file"; await chat.SendAsync(); Assert.Equal("", fixture.Api.Calls.Last(call => call.Method == "chat.send").Arguments["documentId"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReopenedFileConversationDoesNotReuseAStaleDocumentSessionId()
    {
        await using var fixture = await Fixture.CreateAsync();
        var conversation = fixture.Api.AddConversation("file", new() { ["documentId"] = "from-previous-process", ["filePath"] = fixture.File("saved.md") });
        await fixture.Shell.OpenConversationAsync(conversation);
        Assert.Equal("", fixture.Shell.Chat.DocumentId);
        Assert.Equal(fixture.File("saved.md"), fixture.Shell.Chat.FilePath);
    }

    [Fact]
    public async Task FailedReceiptCanBeRetriedAfterRunCompletesWithoutSendingAgain()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = fixture.Shell.Chat; chat.Draft = "Update this document"; await chat.SendAsync(); var run = chat.RunId;
        await chat.ApplyEventAsync(new("chat.error", new JsonObject { ["runId"] = run, ["status"] = "save-failed", ["error"] = "Disk full" }, chat.ConversationId));
        await chat.ApplyEventAsync(new("chat.completed", new JsonObject { ["runId"] = run, ["status"] = "save-failed" }, chat.ConversationId));
        Assert.False(chat.IsRunning); Assert.True(chat.HasPendingSave); Assert.True(chat.RetryPersistence.CanExecute(null));
        await chat.RetryPersistence.ExecuteAsync();
        Assert.Equal(run, fixture.Api.Calls.Last(call => call.Method == "chat.retrySave").Arguments["runId"]!.GetValue<string>());
        Assert.Single(fixture.Api.Calls, call => call.Method == "chat.send");
        Assert.False(chat.HasPendingSave);
    }

    [Fact]
    public async Task NativeSpreadsheetDraftsRetainNumbersBooleansAndExplicitText()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.Shell.CreateDocumentAsync("sheets", fixture.File("data.xlsx")) ?? throw new InvalidOperationException();
        var sheet = Assert.Single(document.Worksheets);
        document.SetCellDraft(sheet.Id, "A1", "13"); document.SetCellDraft(sheet.Id, "B1", "true"); document.SetCellDraft(sheet.Id, "C1", "0012"); document.SetCellDraft(sheet.Id, "D1", "'42"); document.SetCellDraft(sheet.Id, "E1", "=SUM(A1:A2)");
        await document.ApplyDraftsAsync();
        var args = fixture.Api.Calls.Last(call => call.Method == "documents.execute").Arguments["args"]!;
        var cells = args["cells"]!.AsArray();
        Assert.Equal(13d, cells[0]!["value"]!.GetValue<double>()); Assert.True(cells[1]!["value"]!.GetValue<bool>());
        Assert.Equal("0012", cells[2]!["value"]!.GetValue<string>()); Assert.Equal("42", cells[3]!["value"]!.GetValue<string>()); Assert.Equal("SUM(A1:A2)", cells[4]!["formula"]!.GetValue<string>());
        Assert.True(document.IsDirty);
        Assert.True(await document.SaveAsync());
    }

    [Fact]
    public async Task TypingDuringDelayedReadIsNeverReplacedByTheOlderSnapshot()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("read-race.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); var started = Signal(); var release = Signal();
        fixture.Api.AfterDocumentCall = async (method, _, _) => { if (method == "documents.read") { started.TrySetResult(); await release.Task; } };
        var loading = document.LoadAsync(true); await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); document.Content = "typed while reading 日本語"; release.SetResult(); await loading;
        Assert.Equal("typed while reading 日本語", document.Content); Assert.True(document.HasLocalDraft);
    }

    [Fact]
    public async Task AnOlderCompletedReadCannotReplaceANewerLoadedRevision()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("old-read.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); var started = Signal(); var release = Signal(); var first = true;
        fixture.Api.AfterDocumentCall = async (method, _, _) => { if (method == "documents.read" && first) { first = false; started.TrySetResult(); await release.Task; } };
        var loading = document.LoadAsync(true); await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await document.ExecuteAsync("set_content", new() { ["content"] = "newer accepted snapshot" }); var latestRevision = document.Revision;
        release.SetResult(); await loading;
        Assert.Equal("newer accepted snapshot", document.Content); Assert.Equal(latestRevision, document.Revision);
    }

    [Fact]
    public async Task SeparateNativeCommandsSerializeTheirDocumentMutations()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("serialized.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); var started = Signal(); var release = Signal();
        fixture.Api.BeforeDocumentCall = async (method, _) => { if (method == "documents.save") { started.TrySetResult(); await release.Task; } };
        var saving = document.SaveAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); var editing = document.ExecuteAsync("set_content", new() { ["content"] = "after save" });
        Assert.DoesNotContain(fixture.Api.Calls, call => call.Method == "documents.execute");
        release.SetResult(); await Task.WhenAll(saving, editing);
        Assert.Equal("after save", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
        Assert.Equal("saved", await System.IO.File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task TypingDuringApplyKeepsTheNewDraftAndRebasesOnlyTheSubmittedValue()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("apply-race.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "first edit"; var started = Signal(); var release = Signal();
        fixture.Api.AfterDocumentCall = async (method, _, _) => { if (method == "documents.execute") { started.TrySetResult(); await release.Task; } };
        var applying = document.ApplyDraftsAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); document.Content = "second edit while applying"; release.SetResult(); await applying;
        Assert.Equal("second edit while applying", document.Content); Assert.True(document.HasLocalDraft);
        Assert.Equal("first edit", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
        fixture.Api.AfterDocumentCall = null; await document.ApplyDraftsAsync();
        Assert.Equal("second edit while applying", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task TypingDuringSaveRemainsDirtyAndSaveDoesNotAuthorizeClosing()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("save-race.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "save this revision"; var started = Signal(); var release = Signal();
        fixture.Api.AfterDocumentCall = async (method, _, _) => { if (method == "documents.save") { started.TrySetResult(); await release.Task; } };
        var saving = document.SaveAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); document.Content = "newer unsaved text العربية"; release.SetResult();
        Assert.False(await saving); Assert.Equal("newer unsaved text العربية", document.Content); Assert.True(document.IsDirty);
        Assert.Equal("save this revision", await System.IO.File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task SaveAsCapturesEditsAfterTheDestinationDialogCompletes()
    {
        await using var fixture = await Fixture.CreateAsync(); var original = fixture.File("before.txt"); var destination = fixture.File("after.txt"); await System.IO.File.WriteAllTextAsync(original, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(original); document.Content = "before picker"; var started = Signal(); var selected = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Dialogs.SavePicker = () => { started.SetResult(); return selected.Task; };
        var saving = document.SaveAsync(true); await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); document.Content = "edited while picker pending"; selected.SetResult(destination);
        Assert.True(await saving); Assert.Equal("edited while picker pending", await System.IO.File.ReadAllTextAsync(destination)); Assert.Equal("saved", await System.IO.File.ReadAllTextAsync(original));
    }

    [Fact]
    public async Task CloseUsesExplicitDiscardAndRejectsAChangedEngineRevision()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("close-race.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "discard approved local draft"; fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Discard);
        fixture.Api.BeforeDocumentCall = async (method, _) =>
        {
            if (method == "documents.close") await fixture.Api.InvokeAsync("documents.execute", new() { ["id"] = document.Id, ["operation"] = "set_content", ["expectedRevision"] = document.Revision, ["args"] = new JsonObject { ["content"] = "new agent change" } });
        };
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => fixture.Shell.CloseDocumentAsync(document)); Assert.Equal("STALE_REVISION", error.Code);
        Assert.Contains(document, fixture.Shell.Documents); Assert.False(document.IsClosing);
        Assert.Equal("new agent change", (await fixture.Api.InvokeAsync("documents.read", new() { ["id"] = document.Id }))!["text"]!.GetValue<string>());
        Assert.True(fixture.Api.Calls.Last(call => call.Method == "documents.close").Arguments["discard"]!.GetValue<bool>());
    }

    [Fact]
    public async Task CleanCloseDoesNotGrantDiscardPermissionAndExistingTabAlwaysActivates()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("tab.txt"); await System.IO.File.WriteAllTextAsync(path, "saved");
        var document = await fixture.Shell.OpenDocumentAsync(path); await fixture.Shell.NavigateAsync("agent"); Assert.False(fixture.Shell.IsDocumentPage);
        fixture.Shell.SelectedDocument = document; Assert.True(fixture.Shell.IsDocumentPage); Assert.Same(document, fixture.Shell.CurrentPage);
        Assert.True(await fixture.Shell.CloseDocumentAsync(document));
        Assert.False(fixture.Api.Calls.Last(call => call.Method == "documents.close").Arguments["discard"]!.GetValue<bool>());
    }

    [Fact]
    public async Task StagedNativeFormDraftSurvivesRefreshAndRequiresExplicitApplication()
    {
        await using var fixture = await Fixture.CreateAsync(); var document = await fixture.Shell.CreateDocumentAsync("docs", fixture.File("staged.docx")) ?? throw new InvalidOperationException();
        document.SetEditorDraft("new-paragraph", "Unsubmitted paragraph"); Assert.True(document.IsDirty);
        await document.LoadAsync(true); Assert.Equal("Unsubmitted paragraph", document.GetEditorDraft("new-paragraph"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => document.SaveAsync());
        document.SetEditorDraft("new-paragraph", "Typed during request"); document.ClearEditorDraft("new-paragraph", "Unsubmitted paragraph"); Assert.Equal("Typed during request", document.GetEditorDraft("new-paragraph"));
        document.ClearEditorDraft("new-paragraph", "Typed during request"); Assert.False(document.HasStagedDrafts);
    }

    [Fact]
    public async Task UndoDiscardingALocalDraftDoesNotAlsoUndoTheAppliedDocument()
    {
        await using var fixture = await Fixture.CreateAsync(); var path = fixture.File("undo.txt"); await System.IO.File.WriteAllTextAsync(path, "base");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "applied"; await document.ApplyDraftsAsync(); document.Content = "local draft";
        await document.Undo.ExecuteAsync();
        Assert.Equal("applied", document.Content); Assert.DoesNotContain(fixture.Api.Calls, call => call.Method == "documents.undo");
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class Fixture : IAsyncDisposable
{
    private Fixture(string directory, TestApi api, TestInteraction dialogs, ShellViewModel shell) { Directory = directory; Api = api; Dialogs = dialogs; Shell = shell; }
    public string Directory { get; }
    public TestApi Api { get; }
    public TestInteraction Dialogs { get; }
    public ShellViewModel Shell { get; }
    public string File(string name) => Path.Combine(Directory, name);
    public static async Task<Fixture> CreateAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-presentation-" + Guid.NewGuid().ToString("N")); System.IO.Directory.CreateDirectory(directory);
        var api = new TestApi(); var dialogs = new TestInteraction(); var shell = new ShellViewModel(api, dialogs, new ImmediateDispatcher()); await shell.InitializeAsync();
        Assert.False(shell.HasError, shell.Error); return new(directory, api, dialogs, shell);
    }
    public async ValueTask DisposeAsync() { await Shell.DisposeAsync(); await Api.DisposeAsync(); System.IO.Directory.Delete(Directory, true); }
}

internal sealed class ImmediateDispatcher : IUiDispatcher { public Task InvokeAsync(Func<Task> action, CancellationToken cancellationToken = default) => action(); }
internal sealed class TestApi : INawaApi, IAsyncDisposable
{
    private readonly DocumentModule documents;
    public TestApi(string? recoveryDirectory = null) { documents = new(new TestNativeHost(), new(), recoveryDirectory: recoveryDirectory); }
    private readonly Dictionary<string, JsonObject> conversations = [];
    private readonly Dictionary<string, JsonObject> drafts = [];
    public List<(string Method, JsonObject Arguments)> Calls { get; } = [];
    public JsonObject Preferences { get; } = new() { ["language"] = "en", ["defaultModelId"] = "embedding" };
    public JsonArray SkillEntries { get; } = new();
    public JsonArray ArtifactEntries { get; } = new();
    public JsonObject KnowledgeConfiguration { get; } = new() { ["backend"] = "native", ["serverUrl"] = "http://127.0.0.1:5187", ["timeoutMs"] = 60000, ["ocrLanguage"] = "eng", ["hasKey"] = false };
    public JsonArray KnowledgeSources { get; } = new();
    public JsonArray AnalyticsSources { get; } = new();
    public JsonArray KnowledgeHits { get; } = new();
    public event Action<NawaEvent>? Event;
    public Func<string, JsonObject, Task>? BeforeDocumentCall { get; set; }
    public Func<string, JsonObject, Task>? BeforeCall { get; set; }
    public Func<string, JsonObject, JsonNode?, Task>? AfterDocumentCall { get; set; }
    public void Publish(NawaEvent value) => Event?.Invoke(value);
    public string AddConversation(string mode, JsonObject? metadata = null)
    {
        var id = Guid.NewGuid().ToString("N"); conversations[id] = new() { ["id"] = id, ["title"] = "Conversation", ["mode"] = mode, ["metadata"] = metadata, ["messages"] = new JsonArray() }; return id;
    }
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
    {
        args ??= new(); Calls.Add((method, (JsonObject)args.DeepClone()));
        if (BeforeCall is not null) await BeforeCall(method, args);
        if (documents.CanHandle(method))
        {
            if (BeforeDocumentCall is not null) await BeforeDocumentCall(method, args);
            var value = await documents.InvokeAsync(method, args, ct);
            if (AfterDocumentCall is not null) await AfterDocumentCall(method, args, value);
            return value;
        }
        switch (method)
        {
            case "drafts.list": return new JsonArray(drafts.Values.Where(item => !item.Bool("deleted")).Select(item => (JsonNode)item.DeepClone()).ToArray());
            case "drafts.get": return drafts.GetValueOrDefault(args.Text("id") ?? "")?.DeepClone();
            case "drafts.save": case "drafts.delete":
                var draftId = args.Text("id") ?? ""; var old = drafts.GetValueOrDefault(draftId); var revision = old.Long("revision");
                if (args.Long("expectedRevision") != revision || old.Bool("deleted")) throw new InvalidOperationException("Draft conflict");
                var record = new JsonObject { ["id"] = draftId, ["revision"] = revision + 1, ["updatedAt"] = DateTimeOffset.UtcNow.ToString("O"), ["deleted"] = method == "drafts.delete", ["state"] = args["state"]?.DeepClone() };
                drafts[draftId] = record; return record.DeepClone();
            case "localModels.inspect": return new JsonObject { ["revision"] = 0, ["profiles"] = new JsonArray(), ["models"] = new JsonArray(), ["binaries"] = new JsonArray(), ["directory"] = Path.Combine(Path.GetTempPath(), "local-models"), ["download"] = new JsonObject { ["state"] = "idle", ["received"] = 0, ["total"] = 0 } };
            case "analytics.catalog": return AnalyticsSources.DeepClone();
            case "settings.get": return Preferences.DeepClone();
            case "settings.update": foreach (var (key, value) in args["patch"]!.AsObject()) Preferences[key] = value?.DeepClone(); return Preferences.DeepClone();
            case "knowledge.settings": return KnowledgeConfiguration.DeepClone();
            case "knowledge.configure":
                foreach (var (key, value) in args) if (key is not ("apiKey" or "clearKey")) KnowledgeConfiguration[key] = value?.DeepClone();
                if (!string.IsNullOrEmpty(args.Text("apiKey"))) KnowledgeConfiguration["hasKey"] = true; if (args.Bool("clearKey")) KnowledgeConfiguration["hasKey"] = false; return KnowledgeConfiguration.DeepClone();
            case "knowledge.test": return new JsonObject { ["backend"] = KnowledgeConfiguration["backend"]!.DeepClone(), ["available"] = true, ["sharedRoots"] = 2 };
            case "knowledge.inventory":
                var allSources = KnowledgeSources.Objects().Where(item => item.Text("workspaceId") == args.Text("workspaceId")).ToArray();
                return new JsonObject { ["items"] = new JsonArray(allSources.Skip(args.Int("offset")).Take(args.Int("limit", 250)).Select(item => item.DeepClone()).ToArray()), ["total"] = allSources.Length };
            case "knowledge.status": return new JsonArray(KnowledgeSources.Objects().Where(item => item.Text("workspaceId") == args.Text("workspaceId")).Select(item => item.DeepClone()).ToArray());
            case "knowledge.jobs": return new JsonArray();
            case "knowledge.index": return new JsonObject { ["jobId"] = "index-job", ["status"] = "running" };
            case "knowledge.search": return KnowledgeHits.DeepClone();
            case "knowledge.verify": return new JsonArray(args["sources"].Objects().Select(source => { var saved = KnowledgeSources.Objects().Single(item => item.Text("path") == source.Text("path")); var value = saved.Copy(); value["verified"] = saved.Text("status") == "indexed"; return (JsonNode)value; }).ToArray());
            case "knowledge.cancel": case "knowledge.remove": return JsonValue.Create(true);
            case "models.list": return JsonNode.Parse("""[{"id":"chat","name":"Chat","enabled":true,"capabilities":["chat","tools"]},{"id":"images","name":"Images","enabled":true,"capabilities":["images"]},{"id":"embedding","name":"Vectors","enabled":true,"capabilities":["embedding"]},{"id":"disabled","name":"Disabled chat","enabled":false,"capabilities":["chat"]}]""");
            case "workspaces.list": case "files.list": case "files.recents": case "files.starred": case "files.search":
            case "approvals.list": case "chat.status": case "guide.topics": return new JsonArray();
            case "skills.list": return SkillEntries.DeepClone();
            case "chat.options.get": return new JsonObject { ["options"] = conversations.GetValueOrDefault(args["conversationId"]?.ToString() ?? "")?["metadata"]?["agentOptions"]?.DeepClone() ?? new JsonObject() };
            case "chat.options.set":
                var conversation = conversations[args["conversationId"]!.ToString()]; var metadata = conversation["metadata"] as JsonObject ?? new JsonObject();
                metadata["agentOptions"] = args["options"]!.DeepClone(); conversation["metadata"] = metadata;
                return new JsonObject { ["options"] = args["options"]!.DeepClone() };
            case "chat.results.list": return ArtifactEntries.DeepClone();
            case "chat.results.check":
                var result = ArtifactEntries.OfType<JsonObject>().Single(item => item["id"]?.ToString() == args["artifactId"]?.ToString());
                result["verificationStatus"] = "passed"; result["checks"] = new JsonArray(new JsonObject { ["kind"] = "json-syntax", ["status"] = "passed", ["fingerprint"] = "fixture-hash" }); return result.DeepClone();
            case "guide.get": return new JsonObject { ["title"] = "Guide", ["markdown"] = "# Guide" };
            case "conversations.list": return new JsonArray(conversations.Values.Select(item => (JsonNode)item.DeepClone()).ToArray());
            case "conversations.delete": conversations.Remove(args.Text("id") ?? ""); return JsonValue.Create(true);
            case "conversations.create": return conversations[AddConversation(args["mode"]?.ToString() ?? "agent")].DeepClone();
            case "conversations.get": return conversations.GetValueOrDefault(args["id"]!.ToString())?.DeepClone();
            case "conversations.update": foreach (var (key, value) in args["patch"]!.AsObject()) conversations[args["id"]!.ToString()][key] = value?.DeepClone(); return JsonValue.Create(true);
            case "chat.send": return new JsonObject { ["runId"] = Guid.NewGuid().ToString("N"), ["conversationId"] = args["conversationId"]!.DeepClone() };
            case "chat.retrySave": return new JsonObject { ["saved"] = 1 };
            default: throw new NotSupportedException(method);
        }
    }
    public ValueTask DisposeAsync() => documents.DisposeAsync();
}
internal sealed class TestNativeHost : INativeHost
{ public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => Task.FromResult<JsonNode?>(new JsonObject { ["cancelled"] = true }); }
internal sealed class TestInteraction : IUserInteraction
{
    public Queue<SaveChangesDecision> Decisions { get; } = new();
    public string? SavePath { get; set; }
    public Func<Task<string?>>? SavePicker { get; set; }
    public IReadOnlyList<string> OpenPaths { get; set; } = [];
    public Task<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<SaveChangesDecision> ConfirmSaveAsync(string title, string message, CancellationToken cancellationToken = default) => Task.FromResult(Decisions.Count > 0 ? Decisions.Dequeue() : SaveChangesDecision.Cancel);
    public Task<IReadOnlyList<string>> OpenFilesAsync(FileDialogRequest request, bool multiple = false, CancellationToken cancellationToken = default) => Task.FromResult(OpenPaths);
    public Task<string?> SaveFileAsync(FileDialogRequest request, CancellationToken cancellationToken = default) => SavePicker?.Invoke() ?? Task.FromResult(SavePath);
    public Task<string?> PickFolderAsync(string title, string? initialDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    public Task CopyTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task OpenExternalAsync(Uri uri, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RevealAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
