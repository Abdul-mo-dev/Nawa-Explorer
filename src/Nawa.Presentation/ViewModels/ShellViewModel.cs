using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using INawaApi = Nawa.Core.Contracts.INawaApi;
using NawaEvent = Nawa.Core.Contracts.NawaEvent;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

/// <summary>Shared native application state. Navigation never destroys an open editor or active chat.</summary>
public sealed partial class ShellViewModel : ObservableObject, IAsyncDisposable
{
    private readonly Channel<NawaEvent> _events = Channel.CreateUnbounded<NawaEvent>(new() { SingleReader = true });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _initialize = new(1, 1);
    private readonly IUiDispatcher _dispatcher;
    private readonly Task _eventPump;
    private bool _initialized, _loading, _filesPanelOpen = true, _historyOpen;
    private string _page = "files", _error = "", _notice = "";
    private WorkspaceItem? _workspace;
    private ChatSessionViewModel _chat;
    private DocumentTabViewModel? _document;
    private JsonObject _preferences = new();
    private readonly Dictionary<string, ChatSessionViewModel> _modeSessions = new(StringComparer.Ordinal);
    private readonly object _workspaceRefreshGate = new();
    private Task? _workspaceRefreshTask;
    private bool _workspaceRefreshPending;

    public ShellViewModel(INawaApi api, IUserInteraction interaction, IUiDispatcher? dispatcher = null, UiText? text = null)
    {
        Api = api; Interaction = interaction; Text = text ?? new(); _dispatcher = dispatcher ?? new SynchronizationContextDispatcher();
        Navigation = new([new("agent", "chat", Text), new("files", "folder", Text), new("knowledge", "library", Text), new("history", "history", Text), new("media", "image", Text), new("guide", "help", Text)]);
        _chat = new(this); ChatSessions.Add(_chat); _modeSessions["agent"] = _chat;
        Files = new(this); History = new(this); Knowledge = new(this); Analytics = new(this); Media = new(this); Guide = new(this); Settings = new(this);
        Navigate = new(async (value, _) => await NavigateAsync(value?.ToString() ?? "agent"), onError: ShowError);
        NewChat = new(() => { CreateChat(); return Task.CompletedTask; }, onError: ShowError);
        OpenFile = new(PickAndOpenAsync, onError: ShowError);
        SaveDocument = new(async () => { if (SelectedDocument is not null) await SelectedDocument.SaveAsync(); }, () => SelectedDocument is { CanSave: true, IsClosing: false }, ShowError);
        OpenSettings = new(async (value, _) => await OpenSettingsAsync(value?.ToString() ?? "general"), onError: ShowError);
        DismissError = new(() => Error = ""); DismissNotice = new(() => Notice = "");
        CloseFilesPanel = new(() => IsFilesPanelOpen = false);
        CloseHistory = new(() => IsHistoryOpen = false);
        InitializeExplorerShell();
        InitializeChatLayout();
        Text.Changed += LanguageChanged;
        Api.Event += OnApiEvent;
        _eventPump = ProcessEventsAsync();
    }

    public INawaApi Api { get; }
    public IUserInteraction Interaction { get; }
    public UiText Text { get; }
    public ObservableCollection<NavigationItem> Navigation { get; }
    public ObservableCollection<WorkspaceItem> Workspaces { get; } = [];
    public ObservableCollection<ModelItem> Models { get; } = [];
    public ObservableCollection<ModelItem> ChatModels { get; } = [];
    public ObservableCollection<ModelItem> ImageModels { get; } = [];
    public ObservableCollection<ModelItem> EmbeddingModels { get; } = [];
    public ObservableCollection<DocumentTabViewModel> Documents { get; } = [];
    public ObservableCollection<ChatSessionViewModel> ChatSessions { get; } = [];
    public JsonObject Preferences => _preferences;
    public string Theme => Preferences.Text("theme", "system");
    public string Pattern => Preferences.Text("pattern", "arabesque");
    public double FontSize => Preferences.Number("fontSize", 14);
    public bool IsRightToLeft => Text.IsRightToLeft;
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }
    public string Error { get => _error; set { if (Set(ref _error, value)) { Raise(nameof(HasError)); Settings?.NotifyFeedback(); } } }
    public bool HasError => Error.Length > 0;
    public string Notice { get => _notice; set { if (Set(ref _notice, value)) { Raise(nameof(HasNotice)); Settings?.NotifyFeedback(); } } }
    public bool HasNotice => Notice.Length > 0;
    public bool IsFilesPanelOpen { get => _filesPanelOpen; private set => Set(ref _filesPanelOpen, value); }
    public bool IsHistoryOpen { get => _historyOpen; private set => Set(ref _historyOpen, value); }
    public string SelectedPageKey { get => _page; private set { if (Set(ref _page, value)) { Raise(nameof(CurrentPage)); Raise(nameof(IsDocumentPage)); NotifyChatLayout(); } } }
    public bool IsDocumentPage => SelectedPageKey == "document";
    public object CurrentPage => SelectedPageKey switch { "files" => Files, "settings" => Settings, "history" => History, "knowledge" => Knowledge, "analytics" => Analytics, "media" => Media, "guide" => Guide, "document" when SelectedDocument is not null => SelectedDocument, _ => Chat };
    public WorkspaceItem? SelectedWorkspace
    {
        get => _workspace;
        set { if (Set(ref _workspace, value)) { Chat.WorkspaceId = value?.Id ?? ""; Knowledge.SelectedWorkspace = value; } }
    }
    public ChatSessionViewModel Chat { get => _chat; private set { if (value.Mode is "agent" or "workspace") _modeSessions[value.Mode] = value; if (Set(ref _chat, value)) Raise(nameof(CurrentPage)); } }
    public DocumentTabViewModel? SelectedDocument
    {
        get => _document;
        set { if (Set(ref _document, value)) SaveDocument.Refresh(); if (value is not null) SelectedPageKey = "document"; Raise(nameof(CurrentPage)); NotifyChatLayout(); }
    }
    public FilesViewModel Files { get; }
    public HistoryViewModel History { get; }
    public KnowledgeViewModel Knowledge { get; }
    public AnalyticsViewModel Analytics { get; }
    public MediaViewModel Media { get; }
    public GuideViewModel Guide { get; }
    public SettingsViewModel Settings { get; }
    public AsyncCommand Navigate { get; }
    public AsyncCommand NewChat { get; }
    public AsyncCommand OpenFile { get; }
    public AsyncCommand SaveDocument { get; }
    public AsyncCommand OpenSettings { get; }
    public RelayCommand DismissError { get; }
    public RelayCommand DismissNotice { get; }
    public RelayCommand CloseFilesPanel { get; }
    public RelayCommand CloseHistory { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _initialize.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;
            IsLoading = true;
            await RefreshPreferencesAsync(cancellationToken);
            await RefreshWorkspacesAsync(cancellationToken);
            await RefreshModelsAsync(cancellationToken);
            Chat.ModelId = PreferredChatModelId();
            SelectedWorkspace = Workspaces.FirstOrDefault(item => item.Id == Preferences.Text("activeWorkspaceId")) ?? Workspaces.FirstOrDefault();
            await RefreshDocumentsAsync(cancellationToken);
            await Settings.InitializeAsync();
            await Files.ShowHomeAsync();
            RememberFileLocation();
            await RestoreChatDraftsAsync();
            _initialized = true;
            autoSavePump ??= AutoSaveLoopAsync(_lifetime.Token);
        }
        catch (Exception error) { ShowError(error); }
        finally { IsLoading = false; _initialize.Release(); }
    }
    public void ShowError(Exception error) => Error = error.Message;
    public string PreferredChatModelId() => ChatModels.FirstOrDefault(item => item.Id == Preferences.Text("defaultModelId"))?.Id ?? ChatModels.FirstOrDefault()?.Id ?? "";
    public async Task RefreshPreferencesAsync(CancellationToken cancellationToken = default)
    {
        _preferences = (await Api.InvokeAsync("settings.get", ct: cancellationToken)).Copy();
        Text.Language = Preferences.Text("language", "en"); Raise(nameof(Preferences)); Raise(nameof(Theme)); Raise(nameof(Pattern)); Raise(nameof(FontSize)); NotifySavedLayout();
    }
    public async Task UpdatePreferencesAsync(JsonObject patch, CancellationToken cancellationToken = default)
    {
        await Api.InvokeAsync("settings.update", new() { ["patch"] = patch.DeepClone() }, cancellationToken);
        await RefreshPreferencesAsync(cancellationToken);
    }
    public async Task RefreshModelsAsync(CancellationToken cancellationToken = default)
    {
        Models.ReplaceWith((await Api.InvokeAsync("models.list", ct: cancellationToken)).Objects().Select(ModelItem.From));
        ChatModels.ReplaceWith(Models.Where(item => item.CanChat)); ImageModels.ReplaceWith(Models.Where(item => item.CanGenerateImages)); EmbeddingModels.ReplaceWith(Models.Where(item => item.CanEmbed));
        foreach (var session in ChatSessions) if (!session.IsRunning && !ChatModels.Any(item => item.Id == session.ModelId)) session.ModelId = PreferredChatModelId();
    }
    public Task RefreshWorkspacesAsync(CancellationToken cancellationToken = default)
    {
        Task operation;
        lock (_workspaceRefreshGate)
        {
            _workspaceRefreshPending = true;
            operation = _workspaceRefreshTask ??= RefreshWorkspacesLoopAsync();
        }
        return cancellationToken.CanBeCanceled ? operation.WaitAsync(cancellationToken) : operation;
    }
    private async Task RefreshWorkspacesLoopAsync()
    {
        // Publish the shared task before executing synchronous API fixtures or
        // collection notifications. Concurrent UI/event requests await one drain.
        await Task.Yield();
        try
        {
            while (true)
            {
                lock (_workspaceRefreshGate)
                {
                    if (!_workspaceRefreshPending) { _workspaceRefreshTask = null; return; }
                    _workspaceRefreshPending = false;
                }
                var roots = (await Api.InvokeAsync("workspaces.list", ct: _lifetime.Token)).Objects().Select(WorkspaceItem.From).ToArray();
                var selected = SelectedWorkspace?.Id;
                Workspaces.ReplaceWith(roots);
                SelectBrowseWorkspace(Workspaces.FirstOrDefault(item => item.Id == selected) ?? Workspaces.FirstOrDefault());
                // Reconcile only after the complete registration snapshot is in
                // place, retaining existing tree nodes, expansion and drafts.
                if (IsFilesPanelOpen) await Files.LoadAsync();
            }
        }
        catch
        {
            lock (_workspaceRefreshGate) _workspaceRefreshTask = null;
            throw;
        }
    }
    public async Task RefreshDocumentsAsync(CancellationToken cancellationToken = default)
    {
        var snapshots = (await Api.InvokeAsync("documents.list", ct: cancellationToken)).Objects().ToArray();
        foreach (var snapshot in snapshots)
        {
            var existing = Documents.FirstOrDefault(item => item.Id == snapshot.Text("id"));
            if (existing is not null) existing.UpdateDescriptor(snapshot);
            else Documents.Add(new(this, snapshot));
        }
        foreach (var closed in Documents.Where(item => snapshots.All(value => value.Text("id") != item.Id)).ToArray()) Documents.Remove(closed);
        if (SelectedDocument is not null && !Documents.Contains(SelectedDocument)) SelectedDocument = Documents.LastOrDefault();
    }
    public async Task NavigateAsync(string page)
    {
        if (page is not ("agent" or "files" or "history" or "knowledge" or "analytics" or "media" or "guide" or "document" or "settings")) return;
        if (page == "document" && SelectedDocument is null) return;
        // The Explorer file browser occupies its own tab. Open conversations
        // and document sessions keep their drafts when the user changes tabs.
        if (page == "files")
        {
            await ShowFilesAsync();
            return;
        }
        if (page == "history")
        {
            IsHistoryOpen = !IsHistoryOpen;
            if (IsHistoryOpen) await History.LoadAsync();
            return;
        }
        IsHistoryOpen = false;
        if (page == "agent" && Chat.Mode != "agent")
        {
            if (_modeSessions.TryGetValue("agent", out var agent) && ChatSessions.Contains(agent)) Chat = agent;
            else { CreateChat(); return; }
        }
        SelectedPageKey = page;
        switch (page)
        {
            case "knowledge": await Knowledge.LoadAsync(); break;
            case "analytics": await Analytics.LoadAsync(); break;
            case "guide": await Guide.LoadAsync(); break;
        }
    }
    public ChatSessionViewModel CreateChat(string mode = "agent", string? workspaceId = null, string? filePath = null)
    {
        var session = new ChatSessionViewModel(this) { Mode = mode, WorkspaceId = workspaceId ?? SelectedWorkspace?.Id ?? "", ModelId = PreferredChatModelId(), FilePath = filePath ?? "" };
        var root = Workspaces.FirstOrDefault(item => item.Id == session.WorkspaceId);
        var directory = Files.CurrentDirectoryPath;
        session.WorkingDirectory = mode == "file" ? System.IO.Path.GetDirectoryName(filePath ?? "") ?? ""
            : mode == "workspace" && root is not null && (directory.Length == 0 || !Within(directory, root.Path)) ? root.Path
            : directory.Length > 0 ? directory : root?.Path ?? "";
        ChatSessions.Add(session); RegisterSidebarSession(session); SelectChat(session); return session;
    }
    public ChatSessionViewModel SwitchChatMode(string mode, ChatSessionViewModel? origin = null)
    {
        if (origin is not null && ChatSessions.Contains(origin) && !ReferenceEquals(Chat, origin)) SelectChat(origin);
        if (mode is not ("agent" or "workspace") || Chat.Mode == mode) return Chat;
        if (_modeSessions.TryGetValue(mode, out var existing) && ChatSessions.Contains(existing)) { SelectChat(existing); return existing; }
        var modelId = Chat.ModelId;
        var workspaceId = SelectedWorkspace?.Id ?? Chat.WorkspaceId;
        var session = CreateChat(mode, workspaceId);
        if (ChatModels.Any(model => model.Id == modelId)) session.ModelId = modelId;
        return session;
    }
    public async Task OpenConversationAsync(string id)
    {
        var existing = ChatSessions.FirstOrDefault(item => item.ConversationId == id);
        if (existing is null) { existing = new(this); await existing.LoadAsync(id); ChatSessions.Add(existing); }
        if (existing.Mode == "file" && existing.FilePath.Length > 0 && !Documents.Any(item => item.Path == existing.FilePath) && File.Exists(existing.FilePath))
            await OpenDocumentAsync(existing.FilePath);
        SelectChat(existing);
    }
    public void SelectChat(ChatSessionViewModel session)
    {
        if (!ChatSessions.Contains(session)) return;
        Chat = session;
        // Restore this session's workspace without silently rewriting an old
        // conversation when its former workspace registration is unavailable.
        var workspace = Workspaces.FirstOrDefault(item => item.Id == session.WorkspaceId);
        if (Set(ref _workspace, workspace, nameof(SelectedWorkspace))) Knowledge.SelectedWorkspace = workspace;
        RegisterSidebarSession(session); _chatSidebarOpen = true; IsHistoryOpen = false;
        if (session.Mode == "workspace") _selectedWorkspaceChat = session;
        if (session.Mode == "file" && Documents.FirstOrDefault(item => item.Id == session.DocumentId || session.FilePath.Length > 0 && item.Path == session.FilePath) is { } document) SelectedDocument = document;
        else SelectedPageKey = session.Mode == "workspace" ? "files" : "agent";
        NotifyChatLayout();
    }
    public async Task OpenSettingsAsync(string section = "general")
    {
        if (!await Settings.SelectSectionAsync(section)) return;
        if (!IsSettingsPage) _beforeSettings = SelectedPageKey;
        IsHistoryOpen = false; SelectedPageKey = "settings";
    }
    private async Task PickAndOpenAsync()
    {
        foreach (var path in await Interaction.OpenFilesAsync(new(Text["openFile"]), true)) await OpenDocumentAsync(path);
    }
    public async Task<DocumentTabViewModel> OpenDocumentAsync(string path)
    {
        var snapshot = (await Api.InvokeAsync("documents.open", new() { ["path"] = path })).Object();
        await RefreshDocumentsAsync();
        var document = Documents.FirstOrDefault(item => item.Id == snapshot.Text("id")) ?? throw new InvalidOperationException(Text["notFound"]);
        await document.LoadAsync(); SelectedDocument = document;
        if (Preferences.Bool("openChatInNewDocuments", true)) ShowFileChat(document);
        return document;
    }
    public async Task<DocumentTabViewModel?> CreateDocumentAsync(string kind, string? path = null)
    {
        var descriptor = (await Api.InvokeAsync("documents.new", new() { ["kind"] = kind, ["path"] = path })).Object();
        await RefreshDocumentsAsync();
        var doc = Documents.FirstOrDefault(item => item.Id == descriptor.Text("id"));
        if (doc is not null) { await doc.LoadAsync(); SelectedDocument = doc; }
        return doc;
    }
    public async Task<DocumentTabViewModel> OpenSourceDraftAsync(string kind, string content, string suggestedName)
    {
        var descriptor = (await Api.InvokeAsync("documents.draft", new() { ["kind"] = kind, ["content"] = content, ["name"] = suggestedName })).Object();
        await RefreshDocumentsAsync();
        var document = Documents.FirstOrDefault(item => item.Id == descriptor.Text("id")) ?? throw new InvalidOperationException(Text["notFound"]);
        await document.LoadAsync(); SelectedDocument = document; return document;
    }
    public async Task<bool> CloseDocumentAsync(DocumentTabViewModel document)
    {
        if (document.IsClosing) return false;
        document.SetClosing(true); SaveDocument.Refresh();
        try
        {
            var decision = await document.PrepareCloseDecisionAsync();
            if (decision is null || !document.MatchesCloseDecision(decision)) return false;
            var result = await Api.InvokeAsync("documents.close", new() { ["id"] = document.Id, ["discard"] = decision.Discard, ["expectedRevision"] = decision.Revision });
            if (result.Bool("requiresConfirmation")) return false;
            Documents.Remove(document);
            if (SelectedDocument == document)
            {
                if (IsDocumentPage)
                {
                    SelectedDocument = Documents.LastOrDefault();
                    if (SelectedDocument is null) await ShowFilesAsync();
                }
                else if (Set(ref _document, Documents.LastOrDefault(), nameof(SelectedDocument))) SaveDocument.Refresh();
            }
            return true;
        }
        finally { document.SetClosing(false); SaveDocument.Refresh(); }
    }
    public async Task<bool> CanCloseAsync()
    {
        var active = ChatSessions.Where(session => session.IsRunning).ToArray();
        if (active.Length > 0)
        {
            if (!await Interaction.ConfirmAsync(Text["app"], Text["stopTasksBeforeClose"])) return false;
            var stopped = new HashSet<string>(); var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (ChatSessions.Any(session => session.IsRunning))
            {
                foreach (var session in ChatSessions.Where(session => session.IsRunning && session.RunId != "starting").ToArray())
                    if (stopped.Add(session.RunId)) await session.CancelAsync();
                if (DateTimeOffset.UtcNow >= deadline) { Error = Text["tasksStillStopping"]; return false; }
                await Task.Delay(25);
            }
        }
        await FlushChatDraftsAsync();
        if (!await Settings.CanCloseAsync()) return false;
        var decisions = new List<(DocumentTabViewModel Document, DocumentCloseDecision Decision)>();
        foreach (var document in Documents.ToArray())
        {
            var decision = await document.PrepareCloseDecisionAsync(); if (decision is null) return false;
            decisions.Add((document, decision));
        }
        foreach (var (document, decision) in decisions)
        {
            if (!document.MatchesCloseDecision(decision)) { Notice = Text["documentChangedDuringClose"]; return false; }
            var latest = await Api.InvokeAsync("documents.get", new() { ["id"] = document.Id });
            if (latest.Long("revision") != decision.Revision || !decision.Discard && latest.Bool("dirty")) { Notice = Text["documentChangedDuringClose"]; return false; }
        }
        if (ChatSessions.Any(session => session.IsRunning) || decisions.Any(item => !item.Document.MatchesCloseDecision(item.Decision)) || Settings.HasUnsavedChanges) return false;
        if (!await ClearRecoveryForShutdownAsync(decisions)) return false;
        return true;
    }
    private void LanguageChanged()
    {
        Raise(nameof(IsRightToLeft)); Navigation.ReplaceWith(Navigation.ToArray());
        Settings.NotifyLanguageChanged();
        if (_initialized) _ = DispatchSafelyAsync(Guide.ReloadLanguageAsync);
    }
    private void OnApiEvent(NawaEvent value) => _events.Writer.TryWrite(new(value.Type, value.Data?.DeepClone(), value.ConversationId));
    private async Task ProcessEventsAsync()
    {
        try { await foreach (var value in _events.Reader.ReadAllAsync(_lifetime.Token)) await DispatchSafelyAsync(() => ApplyEventAsync(value)); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
    private async Task DispatchSafelyAsync(Func<Task> action)
    { try { await _dispatcher.InvokeAsync(action, _lifetime.Token); } catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { } catch (Exception error) { await _dispatcher.InvokeAsync(() => { ShowError(error); return Task.CompletedTask; }); } }
    private async Task ApplyEventAsync(NawaEvent value)
    {
        if (value.Type.StartsWith("chat.", StringComparison.Ordinal) || value.Type.StartsWith("approval.", StringComparison.Ordinal))
        {
            foreach (var session in ChatSessions.Where(session => session.Matches(value)).ToArray()) await session.ApplyEventAsync(value);
        }
        switch (value.Type)
        {
            case "settings.changed": await RefreshPreferencesAsync(); Settings.RefreshSavedPreferences(); break;
            case "models.changed": await RefreshModelsAsync(); break;
            case "localModels.changed": await Settings.Models.LocalManager.RefreshAsync(); break;
            case "workspaces.changed": await RefreshWorkspacesAsync(); break;
            case "files.changed": if (IsFilesPanelOpen || IsFilesPage) await Files.RefreshFromExternalAsync(); break;
            case "documents.changed": await RefreshDocumentsAsync(); break;
            case "document.changed":
                var doc = Documents.FirstOrDefault(item => item.Id == value.Data.Text("id", value.Data.Text("documentId")));
                if (doc is not null && !doc.HasLocalDraft) await doc.LoadAsync(); break;
            case "connections.changed": await Settings.Connections.ApplyEventAsync(value); break;
            case "knowledge.settings.changed": Knowledge.Results.Clear(); if (SelectedPageKey == "knowledge") await Knowledge.LoadAsync(); break;
            case "knowledge.changed": case "knowledge.progress": case "knowledge.complete": case "knowledge.completed": await Knowledge.ApplyEventAsync(value); if (value.Type != "knowledge.progress" && IsFilesPage) await Files.RefreshSourceStatusSafelyAsync(); break;
        }
    }
    public async ValueTask DisposeAsync()
    {
        await FlushChatDraftsAsync();
        await StopRecoveryAsync();
        Api.Event -= OnApiEvent; Text.Changed -= LanguageChanged; _events.Writer.TryComplete(); await _lifetime.CancelAsync();
        await _eventPump; if (autoSavePump is not null) await autoSavePump; _lifetime.Dispose(); _initialize.Dispose();
    }
}
