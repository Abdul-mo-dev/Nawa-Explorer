using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json.Nodes;
using NawaEvent = Nawa.Core.Contracts.NawaEvent;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

/// <summary>An independently live conversation. Switching pages or sessions does not lose streaming replies.</summary>
public sealed partial class ChatSessionViewModel : FeatureViewModel
{
    private string _conversationId = "", _title = "", _draft = "", _modelId = "", _mode = "agent", _workspaceId = "", _filePath = "", _documentId = "", _runId = "", _status = "", _error = "";
    private readonly HashSet<string> _completed = [];
    private string _pendingSaveRunId = "";
    private long _attachmentVersion;
    public ChatSessionViewModel(ShellViewModel shell) : base(shell)
    {
        Send = Command(SendAsync, () => !IsRunning && !HasPendingSave && (!string.IsNullOrWhiteSpace(Draft) || Attachments.Count > 0) && ModelId.Length > 0);
        Stop = Command(CancelAsync, () => IsRunning);
        AttachFiles = Command(async () => { foreach (var path in await Dialogs.OpenFilesAsync(new(Text["attachFiles"]), true)) if (!Attachments.Contains(path)) Attachments.Add(path); });
        RemoveAttachment = new(value => { if (value is string path) Attachments.Remove(path); });
        CopyConversation = Command(() => Dialogs.CopyTextAsync(ExportText()));
        ExportConversation = Command(async () => { var path = await Dialogs.SaveFileAsync(new(Text["export"], "nawa-conversation.md")); if (path is not null) await File.WriteAllTextAsync(path, ExportText()); });
        RetryPersistence = Command(async () => { await CallAsync("chat.retrySave", new() { ["runId"] = PendingSaveRunId }); PendingSaveRunId = ""; Error = ""; await RefreshTranscriptAsync(); }, () => HasPendingSave && !IsRunning);
        Attachments.CollectionChanged += (_, _) => { Interlocked.Increment(ref _attachmentVersion); Send.Refresh(); };
        InitializeTaskOptions();
        InitializeSelectionCommands();
        InitializeDraft();
    }
    public string ConversationId { get => _conversationId; private set => Set(ref _conversationId, value); }
    public string Title { get => _title.Length == 0 ? Text["newChat"] : _title; private set => Set(ref _title, value); }
    public string Draft { get => _draft; set { if (Set(ref _draft, value)) { Send.Refresh(); QueueDraftSave(); } } }
    public string ModelId { get => _modelId; set { if (Set(ref _modelId, value)) Send.Refresh(); } }
    public string Mode { get => _mode; set { if (Set(ref _mode, value is "workspace" or "file" ? value : "agent")) SetDefaultTaskMode(); } }
    public string WorkspaceId
    {
        get => _workspaceId;
        set
        {
            if (!Set(ref _workspaceId, value) || _loadingDraft) return;
            WorkingDirectory = Workspaces.FirstOrDefault(item => item.Id == value)?.Path ?? "";
            Shell.WorkspaceChatContextChanged(this);
        }
    }
    public string FilePath { get => _filePath; set => Set(ref _filePath, value); }
    public string DocumentId { get => _documentId; set => Set(ref _documentId, value); }
    public string RunId { get => _runId; private set { if (Set(ref _runId, value)) { Raise(nameof(IsRunning)); Send.Refresh(); Stop.Refresh(); RetryPersistence.Refresh(); ReplaceSelection?.Refresh(); } } }
    public bool IsRunning => RunId.Length > 0 && !_completed.Contains(RunId);
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Error { get => _error; private set => Set(ref _error, value); }
    public string PendingSaveRunId { get => _pendingSaveRunId; private set { if (Set(ref _pendingSaveRunId, value)) { Raise(nameof(HasPendingSave)); RetryPersistence.Refresh(); Send.Refresh(); } } }
    public bool HasPendingSave => PendingSaveRunId.Length > 0;
    public ObservableCollection<ModelItem> Models => Shell.ChatModels;
    public ObservableCollection<WorkspaceItem> Workspaces => Shell.Workspaces;
    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];
    public ObservableCollection<ToolActivityViewModel> Activity { get; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<ToolActivityViewModel>> SavedActivity { get; private set; } = new Dictionary<string, IReadOnlyList<ToolActivityViewModel>>();
    public ObservableCollection<ApprovalViewModel> Approvals { get; } = [];
    public ObservableCollection<string> Attachments { get; } = [];
    public AsyncCommand Send { get; }
    public AsyncCommand Stop { get; }
    public AsyncCommand AttachFiles { get; }
    public RelayCommand RemoveAttachment { get; }
    public AsyncCommand CopyConversation { get; }
    public AsyncCommand ExportConversation { get; }
    public AsyncCommand RetryPersistence { get; }

    public async Task LoadAsync(string id, bool preserveComposer = false)
    {
        var value = await CallAsync("conversations.get", new() { ["id"] = id }) ?? throw new KeyNotFoundException(Text["notFound"]);
        ConversationId = id; Title = value.Text("title");
        if (!preserveComposer)
        {
            Mode = value.Text("mode"); WorkspaceId = value.Text("workspaceId");
            FilePath = value["metadata"].Text("filePath", value.Text("filePath"));
            var lastRequest = value["messages"].Objects().LastOrDefault(message => message.Text("role") == "user")?["metadata"];
            var directory = lastRequest.Text("workspacePath", lastRequest?["taskContext"].Text("cwd", value["metadata"].Text("workspacePath")) ?? "");
            if (directory.Length > 0) WorkingDirectory = directory;
            else if (Mode == "file" && FilePath.Length > 0) WorkingDirectory = System.IO.Path.GetDirectoryName(FilePath) ?? WorkingDirectory;
            var savedModel = lastRequest.Text("modelId", value["metadata"].Text("modelId"));
            ModelId = Models.Any(model => model.Id == savedModel) ? savedModel : Shell.PreferredChatModelId();
        }
        var savedDocumentId = value["metadata"].Text("documentId");
        DocumentId = Shell.Documents.FirstOrDefault(item => item.Id == savedDocumentId || FilePath.Length > 0 && string.Equals(item.Path, FilePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))?.Id ?? "";
        if (!preserveComposer && value["metadata"].Bool("selectionOnly"))
            SetCapturedSelection(new JsonObject { ["documentId"] = DocumentId, ["kind"] = "captured", ["revision"] = -1, ["draftGeneration"] = -1, ["text"] = "" });
        ReplaceMessages(value["messages"]);
        var statuses = (await CallAsync("chat.status", new() { ["conversationId"] = id })).Objects().ToArray();
        var active = statuses.LastOrDefault(item => item.Text("status") is "running" or "awaiting-approval");
        RunId = active.Text("runId");
        PendingSaveRunId = statuses.LastOrDefault(item => item.Text("status") == "save-failed").Text("runId");
        Approvals.ReplaceWith((await CallAsync("approvals.list")).Objects().Where(item => item.Text("conversationId") == id).Select(CreateApproval));
        if (!preserveComposer) ApplyTaskOptions(value["metadata"]?["agentOptions"]);
        await RefreshArtifactsAsync();
    }
    public async Task SendAsync()
    {
        if (IsRunning || HasPendingSave) return;
        await EnsureRestoredHistoryAsync();
        if (IsRunning || HasPendingSave) return;
        await FlushTaskOptionsAsync();
        await FlushDraftAsync();
        var acceptedDraft = Draft;
        var message = Draft.Trim(); var attachments = Attachments.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();
        var attachmentsVersion = _attachmentVersion;
        if (message.Length == 0 && attachments.Count == 0) return;
        if (message.Length == 0) message = Text["examineAttachments"];
        if (!Models.Any(model => model.Id == ModelId)) throw new InvalidOperationException(Text["noModel"]);
        var workspace = Workspaces.FirstOrDefault(item => item.Id == WorkspaceId);
        if (Mode == "workspace")
        {
            var directory = WorkingDirectory.Length > 0 ? WorkingDirectory : workspace?.Path ?? "";
            if (directory.Length == 0) throw new InvalidOperationException(Text["selectWorkspaceFirst"]);
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(Text["notFound"] + ": " + directory);
        }
        if (Mode == "file" && !IsSelectionOnly)
        {
            var document = Shell.Documents.FirstOrDefault(item => item.Id == DocumentId || FilePath.Length > 0 && string.Equals(item.Path, FilePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            if (document is not null)
            {
                await document.PrepareChatSnapshotAsync();
                DocumentId = document.Id; FilePath = document.Path;
            }
            else DocumentId = "";
        }
        if (IsSelectionOnly) ValidateCapturedSelection();
        if (ConversationId.Length == 0)
        {
            var created = await CallAsync("conversations.create", new() { ["title"] = message.Length > 80 ? message[..80] : message, ["mode"] = Mode, ["workspaceId"] = workspace?.Id });
            ConversationId = created.Text("id"); Title = created.Text("title");
            if (FilePath.Length > 0) await CallAsync("conversations.update", new() { ["id"] = ConversationId, ["patch"] = new JsonObject { ["metadata"] = new JsonObject { ["filePath"] = FilePath } } });
        }
        var optimistic = new ChatMessageViewModel("pending-" + Guid.NewGuid().ToString("N"), "user", message);
        Messages.Add(optimistic); RunId = "starting"; Error = ""; Status = Text["working"]; Activity.Clear(); Approvals.Clear();
        try
        {
            var result = await CallAsync("chat.send", new()
            {
                ["conversationId"] = ConversationId, ["message"] = message, ["mode"] = Mode, ["modelId"] = ModelId,
                ["workspaceId"] = workspace?.Id, ["workspacePath"] = WorkingDirectory.Length > 0 ? WorkingDirectory : workspace?.Path, ["filePath"] = FilePath, ["documentId"] = DocumentId,
                ["attachments"] = new JsonArray(attachments.Select(path => (JsonNode)new JsonObject { ["path"] = path }).ToArray()),
                ["options"] = TaskOptionsSnapshot(), ["selection"] = IsSelectionOnly ? CapturedSelection?.DeepClone() : null
            });
            var run = result.Text("runId"); RunId = _completed.Contains(run) ? "" : run;
            // Typing or changing sources during acceptance belongs to the following message.
            if (Draft == acceptedDraft) Draft = "";
            if (_attachmentVersion == attachmentsVersion) foreach (var path in attachments) Attachments.Remove(path);
            QueueDraftSave();
            try { await FlushDraftAsync(); } catch (Exception error) { DraftSaveError = error.Message; }
        }
        catch
        {
            RunId = ""; Messages.Remove(optimistic); Status = ""; throw;
        }
    }
    public async Task CancelAsync()
    {
        if (RunId.Length == 0 || RunId == "starting") return;
        await CallAsync("chat.cancel", new() { ["runId"] = RunId }); Status = Text["cancelling"];
    }
    public bool Matches(NawaEvent value)
    {
        var conversation = value.ConversationId ?? value.Data.Text("conversationId");
        if (conversation.Length > 0) return conversation == ConversationId;
        var run = value.Data.Text("runId"); return run.Length > 0 && run == RunId;
    }
    public async Task ApplyEventAsync(NawaEvent value)
    {
        var data = value.Data.Object(); var run = data.Text("runId");
        switch (value.Type)
        {
            case "chat.started": RunId = run; Status = Text["working"]; CaptureTaskContext(data["taskContext"]); _latestArtifactRun = run; RebuildArtifactGroups(); ContextWasCondensed = false; break;
            case "chat.options": ApplyOptionsEvent(data["options"]); break;
            case "chat.artifacts": await RefreshArtifactsAsync(); break;
            case "chat.context": ContextWasCondensed = true; break;
            case "chat.delta":
                var current = Messages.LastOrDefault(item => item.Id == "stream-" + run);
                if (current is null) { current = new("stream-" + run, "assistant", "", streaming: true); Messages.Add(current); }
                current.Content += data.Text("text"); break;
            case "chat.message":
                var pending = Messages.LastOrDefault(item => item.Id == "stream-" + run);
                if (pending is not null) { pending.Content = data.Text("content", pending.Content); pending.IsStreaming = false; pending.Id = "message-" + Guid.NewGuid().ToString("N"); }
                break;
            case "chat.tool":
                var toolId = data.Text("id", data.Text("toolCallId"));
                var tool = Activity.FirstOrDefault(item => item.Id == toolId && toolId.Length > 0);
                if (tool is not null) tool.Update(data); else Activity.Add(new(data));
                break;
            case "approval.requested":
                if (!Approvals.Any(item => item.Id == data.Text("id"))) Approvals.Add(CreateApproval(data));
                Status = Text["approvalRequired"]; break;
            case "chat.completed":
                if (data.Text("status") == "save-failed") PendingSaveRunId = run;
                _completed.Add(run); RunId = ""; Approvals.Clear(); Status = data.Text("status"); if (data.Text("error").Length > 0) Error = data.Text("error");
                await RefreshTranscriptAsync(); break;
            case "chat.error":
                if (data.Text("status") == "save-failed") PendingSaveRunId = run;
                _completed.Add(run); RunId = ""; Approvals.Clear(); Error = data.Text("error", data.Text("message")); Status = Text["failed"];
                await RefreshTranscriptAsync(); break;
            case "chat.persistence-error": PendingSaveRunId = run; Error = data.Text("error"); Status = Text["saveFailed"]; break;
        }
    }
    private ApprovalViewModel CreateApproval(JsonObject data) => new(data, DecideAsync, Shell.ShowError);
    private async Task DecideAsync(string id, bool approved)
    {
        await CallAsync("approvals.decide", new() { ["id"] = id, ["approved"] = approved });
        var item = Approvals.FirstOrDefault(approval => approval.Id == id); if (item is not null) Approvals.Remove(item);
        Status = Text["working"];
    }
    private async Task RefreshTranscriptAsync()
    {
        if (ConversationId.Length == 0) return;
        var conversation = await CallAsync("conversations.get", new() { ["id"] = ConversationId });
        if (conversation is null) return; Title = conversation.Text("title"); ReplaceMessages(conversation["messages"]);
        await RefreshArtifactsAsync();
    }
    private void ReplaceMessages(JsonNode? value)
    {
        var records = value.Objects().ToArray();
        var activityByMessage = new Dictionary<string, IReadOnlyList<ToolActivityViewModel>>();
        var turn = new List<JsonObject>();
        IReadOnlyList<ToolActivityViewModel> latestActivity = Array.Empty<ToolActivityViewModel>();
        void FinishTurn()
        {
            if (turn.Count == 0) return;
            latestActivity = turn.Where(item => item.Text("role") == "tool").Select(ReadSavedActivity).ToArray();
            var firstResponse = turn.FirstOrDefault(item => item.Text("role") == "assistant" && item.Text("content").Length > 0);
            if (firstResponse is not null && firstResponse.Text("id").Length > 0 && latestActivity.Count > 0)
                activityByMessage[firstResponse.Text("id")] = latestActivity;
            turn.Clear();
        }
        foreach (var record in records)
        {
            if (record.Text("role") == "user") FinishTurn();
            turn.Add(record);
        }
        FinishTurn(); SavedActivity = activityByMessage; Raise(nameof(SavedActivity));
        CaptureArtifactAnchors(records);
        // Tool receipts are audit/activity data. Rendering them as assistant prose
        // duplicates the work disclosure and exposes raw protocol JSON as a reply.
        Messages.ReplaceWith(records.Where(item => item.Text("role") == "user" || item.Text("role") == "assistant" && item.Text("content").Length > 0).Select(ChatMessageViewModel.From));
        if (!IsRunning) Activity.ReplaceWith(latestActivity);
    }
    private ToolActivityViewModel ReadSavedActivity(JsonObject receipt)
    {
        var data = receipt["metadata"].Copy();
        data["id"] = data.Text("toolCallId", receipt.Text("id"));
        data["tool"] = data.Text("tool", data["modelMessage"].Text("name", Text["activity"]));
        data["status"] = data.Text("status", "completed");
        try { data["result"] = JsonNode.Parse(receipt.Text("content")); }
        catch (System.Text.Json.JsonException) { data["result"] = receipt.Text("content"); }
        return new(data);
    }
    public string ExportText()
    {
        var builder = new StringBuilder().Append("# ").AppendLine(Title).AppendLine();
        foreach (var message in Messages) builder.Append("## ").AppendLine(message.Role).AppendLine().AppendLine(message.Content).AppendLine();
        return builder.ToString();
    }
}
