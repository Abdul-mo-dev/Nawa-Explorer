using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class ChatSessionViewModel
{
    private readonly SemaphoreSlim _draftGate = new(1, 1);
    private CancellationTokenSource? _draftDelay;
    private string _draftIdentity = Guid.NewGuid().ToString("N"), _draftSaveError = "", _workingDirectory = "";
    private long _draftRevision, _draftEditVersion, _savedDraftVersion;
    private bool _loadingDraft, _deletedDraft, _restoredHistoryPending;
    private Task _draftSaveTask = Task.CompletedTask, _historyRestoreTask = Task.CompletedTask;
    public string DraftId => _draftIdentity;
    public long DraftRevision => _draftRevision;
    public string DraftSaveError { get => _draftSaveError; private set => Set(ref _draftSaveError, value); }
    public string WorkingDirectory
    {
        get => _workingDirectory;
        set
        {
            if (!Set(ref _workingDirectory, value ?? "")) return;
            QueueDraftSave(); if (!_loadingDraft) Shell.WorkspaceChatContextChanged(this);
        }
    }
    public string ContextPath => Mode == "file" ? FilePath : WorkingDirectory.Length > 0 ? WorkingDirectory : Workspaces.FirstOrDefault(workspace => workspace.Id == WorkspaceId)?.Path ?? "";
    public AsyncCommand RetryDraftSave { get; private set; } = null!;
    public RelayCommand UseOpenedFolder { get; private set; } = null!;
    private void InitializeDraft()
    {
        RetryDraftSave = Command(FlushDraftAsync);
        UseOpenedFolder = new(() =>
        {
            var directory = Shell.Files.CurrentDirectoryPath;
            WorkspaceId = Workspaces.Where(item => ShellViewModel.Within(directory, item.Path)).OrderByDescending(item => item.Path.Length).FirstOrDefault()?.Id ?? "";
            WorkingDirectory = directory;
            Raise(nameof(ContextPath));
        });
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ConversationId) or nameof(ModelId) or nameof(Mode) or nameof(WorkspaceId) or nameof(FilePath) or nameof(DocumentId) or nameof(Reasoning) or nameof(ProjectInstructions) or nameof(ReadApproval)) QueueDraftSave();
            if (args.PropertyName is nameof(WorkingDirectory) or nameof(WorkspaceId) or nameof(FilePath) or nameof(Mode)) Raise(nameof(ContextPath));
        };
        Attachments.CollectionChanged += (_, _) => QueueDraftSave();
    }
    private JsonObject ComposerState() => new()
    {
        ["conversationId"] = ConversationId, ["text"] = Draft, ["mode"] = Mode, ["modelId"] = ModelId,
        ["workspaceId"] = WorkspaceId, ["workingDirectory"] = WorkingDirectory, ["filePath"] = FilePath, ["documentId"] = DocumentId,
        ["attachments"] = Attachments.ToJsonArray(), ["options"] = TaskOptionsSnapshot(), ["selectionOnly"] = IsSelectionOnly
    };
    private void QueueDraftSave()
    {
        if (_loadingDraft || _deletedDraft) return;
        Interlocked.Increment(ref _draftEditVersion);
        _draftDelay?.Cancel(); _draftDelay?.Dispose(); _draftDelay = new();
        _draftSaveTask = DebouncedSaveAsync(_draftDelay.Token);
    }
    private async Task DebouncedSaveAsync(CancellationToken ct)
    {
        try { await Task.Delay(400, ct); await SaveDraftCoreAsync(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { DraftSaveError = error.Message; }
    }
    private async Task SaveDraftCoreAsync()
    {
        await _draftGate.WaitAsync();
        try
        {
            if (_deletedDraft || _loadingDraft || _savedDraftVersion == _draftEditVersion) return;
            // Empty never-used sessions do not create history clutter or writes just by opening a view.
            if (_draftRevision == 0 && ConversationId.Length == 0 && Draft.Length == 0 && Attachments.Count == 0) return;
            var version = _draftEditVersion;
            var result = await CallAsync("drafts.save", new() { ["id"] = _draftIdentity, ["expectedRevision"] = _draftRevision, ["state"] = ComposerState() });
            _draftRevision = result.Long("revision"); _savedDraftVersion = version; DraftSaveError = "";
        }
        finally { _draftGate.Release(); }
    }
    public async Task FlushDraftAsync()
    {
        _draftDelay?.Cancel();
        await _draftSaveTask;
        try { await SaveDraftCoreAsync(); }
        catch (Exception error) { DraftSaveError = error.Message; throw; }
    }
    public void RestoreDraft(JsonObject record)
    {
        _loadingDraft = true;
        try
        {
            var state = record["state"].Object();
            _draftIdentity = record.Text("id"); _draftRevision = record.Long("revision");
            ConversationId = state.Text("conversationId"); _restoredHistoryPending = ConversationId.Length > 0;
            Draft = state.Text("text"); Mode = state.Text("mode", "agent"); ModelId = state.Text("modelId", Shell.PreferredChatModelId());
            WorkspaceId = state.Text("workspaceId"); WorkingDirectory = state.Text("workingDirectory"); FilePath = state.Text("filePath"); DocumentId = state.Text("documentId");
            Attachments.ReplaceWith(state["attachments"].Strings()); ApplyTaskOptions(state["options"]);
            if (state.Bool("selectionOnly")) SetCapturedSelection(new() { ["documentId"] = DocumentId, ["kind"] = "captured", ["revision"] = -1, ["draftGeneration"] = -1, ["text"] = "" });
            _savedDraftVersion = _draftEditVersion;
        }
        finally { _loadingDraft = false; }
    }
    public Task EnsureRestoredHistoryAsync()
    {
        if (!_restoredHistoryPending) return _historyRestoreTask;
        _restoredHistoryPending = false;
        return _historyRestoreTask = RestoreHistoryAsync();
    }
    private async Task RestoreHistoryAsync()
    {
        try
        {
            // Preserve composer edits made while the independent transcript request is in flight.
            await LoadAsync(ConversationId, preserveComposer: true);
        }
        catch { _restoredHistoryPending = true; throw; }
    }
    public async Task DeleteDraftAsync()
    {
        _draftDelay?.Cancel(); await _draftSaveTask; await _draftGate.WaitAsync();
        try
        {
            if (_draftRevision > 0) await CallAsync("drafts.delete", new() { ["id"] = DraftId, ["expectedRevision"] = _draftRevision });
            _deletedDraft = true;
        }
        finally { _draftGate.Release(); }
    }
}
