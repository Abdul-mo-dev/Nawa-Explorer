using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Presentation.ViewModels;

public sealed partial class ShellViewModel
{
    private readonly Dictionary<string, ChatSessionViewModel> _workspaceChats = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<string, ChatSessionViewModel> _fileChats = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private bool _chatSidebarOpen = true;
    private ChatSessionViewModel? _selectedWorkspaceChat;
    private string _beforeSettings = "files";
    public bool IsSettingsPage => SelectedPageKey == "settings";
    public bool IsChatSidebarOpen => _chatSidebarOpen && (IsFilesPage || IsDocumentPage);
    public bool IsNavigationCollapsed => Preferences.Bool("navigationCollapsed");
    public double NavigationWidth => Math.Clamp(Preferences.Number("navigationWidth", 230), 180, 360);
    public double ChatSidebarWidth => Math.Clamp(Preferences.Number("chatSidebarWidth", 420), 300, 720);
    public ChatSessionViewModel? SidebarChat => IsDocumentPage && SelectedDocument is { } document
        ? FileChatFor(document)
        : IsFilesPage ? WorkspaceChatForCurrentFolder() : null;
    public RelayCommand ToggleChatSidebar { get; private set; } = null!;
    public RelayCommand HideChatSidebar { get; private set; } = null!;
    public AsyncCommand CloseSettings { get; private set; } = null!;

    private void InitializeChatLayout()
    {
        ToggleChatSidebar = new(() => { _chatSidebarOpen = !_chatSidebarOpen; Raise(nameof(IsChatSidebarOpen)); });
        HideChatSidebar = new(() => { _chatSidebarOpen = false; Raise(nameof(IsChatSidebarOpen)); });
        CloseSettings = new(async () => await NavigateAsync(_beforeSettings == "settings" ? "files" : _beforeSettings), onError: ShowError);
        Knowledge.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(KnowledgeViewModel.IsIndexing)) Files.IndexSelectedSources.Refresh();
        };
        Files.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(FilesViewModel.CurrentPath) or nameof(FilesViewModel.Collection))
            {
                _selectedWorkspaceChat = null;
                Raise(nameof(SidebarChat));
            }
        };
    }
    private void NotifyChatLayout()
    {
        Raise(nameof(IsSettingsPage)); Raise(nameof(IsChatSidebarOpen)); Raise(nameof(SidebarChat));
    }
    private void NotifySavedLayout()
    {
        Raise(nameof(IsNavigationCollapsed)); Raise(nameof(NavigationWidth)); Raise(nameof(ChatSidebarWidth));
    }
    public Task SaveChatSidebarWidthAsync(double width) => UpdatePreferencesAsync(new() { ["chatSidebarWidth"] = Math.Clamp(width, 300, 720) });
    public Task SaveNavigationWidthAsync(double width) => UpdatePreferencesAsync(new() { ["navigationWidth"] = Math.Clamp(width, 180, 360) });
    public async Task ToggleNavigationAsync()
    {
        var value = !IsNavigationCollapsed;
        // Reflect the choice immediately; the settings write reports a failure instead of silently discarding it.
        _preferences["navigationCollapsed"] = value; NotifySavedLayout();
        try { await UpdatePreferencesAsync(new() { ["navigationCollapsed"] = value }); }
        catch (Exception error) { ShowError(error); }
    }
    public ChatSessionViewModel WorkspaceChatForCurrentFolder()
    {
        if (_selectedWorkspaceChat is { } selected && ChatSessions.Contains(selected))
        { Files.UseSourceSession(selected); return selected; }
        var root = Workspaces.Where(item => Files.CurrentDirectoryPath.Length > 0 && Within(Files.CurrentDirectoryPath, item.Path))
            .OrderByDescending(item => item.Path.Length).FirstOrDefault() ?? (Files.CurrentDirectoryPath.Length == 0 ? SelectedWorkspace : null);
        var directory = Files.CurrentDirectoryPath.Length > 0 ? Files.CurrentDirectoryPath : root?.Path ?? "";
        var key = WorkspaceChatKey(root?.Id ?? "", directory);
        if (!_workspaceChats.TryGetValue(key, out var session) || !ChatSessions.Contains(session))
        {
            session = new(this) { Mode = "workspace", WorkspaceId = root?.Id ?? "", ModelId = PreferredChatModelId(), WorkingDirectory = directory };
            _workspaceChats[key] = session; _modeSessions["workspace"] = session; ChatSessions.Add(session);
        }
        Files.UseSourceSession(session); return session;
    }
    public ChatSessionViewModel FileChatFor(DocumentTabViewModel document)
    {
        var key = document.Path.Length > 0 ? document.Path : document.Id;
        // Save As gives an unsaved session its first path. Keep that document's active
        // conversation and composer while moving its lookup key to the saved file.
        if (!_fileChats.ContainsKey(key))
        {
            var previous = _fileChats.FirstOrDefault(pair => pair.Value.DocumentId == document.Id && ChatSessions.Contains(pair.Value));
            if (previous.Value is not null) { _fileChats.Remove(previous.Key); _fileChats[key] = previous.Value; }
        }
        if (!_fileChats.TryGetValue(key, out var session) || !ChatSessions.Contains(session))
        {
            var root = Workspaces.Where(item => document.Path.Length > 0 && Within(document.Path, item.Path)).OrderByDescending(item => item.Path.Length).FirstOrDefault();
            session = new(this) { Mode = "file", WorkspaceId = root?.Id ?? "", DocumentId = document.Id, FilePath = document.Path,
                WorkingDirectory = document.Path.Length > 0 ? System.IO.Path.GetDirectoryName(document.Path) ?? root?.Path ?? "" : Files.CurrentDirectoryPath, ModelId = PreferredChatModelId() };
            _fileChats[key] = session; ChatSessions.Add(session);
        }
        session.DocumentId = document.Id; session.FilePath = document.Path; return session;
    }
    public ChatSessionViewModel ShowFileChat(DocumentTabViewModel document, bool newConversation = false)
    {
        var key = document.Path.Length > 0 ? document.Path : document.Id;
        if (newConversation)
            foreach (var previous in _fileChats.Where(pair => pair.Key == key || pair.Value.DocumentId == document.Id).Select(pair => pair.Key).ToArray()) _fileChats.Remove(previous);
        var session = FileChatFor(document); Chat = session; _chatSidebarOpen = true; SelectedDocument = document; NotifyChatLayout(); return session;
    }
    public ChatSessionViewModel NewConversationFor(ChatSessionViewModel previous)
    {
        if (previous.Mode == "file" && Documents.FirstOrDefault(item => item.Id == previous.DocumentId || previous.FilePath.Length > 0 && item.Path == previous.FilePath) is { } document)
            return ShowFileChat(document, true);
        var next = CreateChat(previous.Mode, previous.WorkspaceId, previous.FilePath);
        next.WorkingDirectory = previous.WorkingDirectory; return next;
    }
    internal void ForgetChatSession(ChatSessionViewModel session)
    {
        ChatSessions.Remove(session);
        if (ReferenceEquals(Chat, session)) NewConversationFor(session);
        NotifyChatLayout();
    }
    internal void WorkspaceChatContextChanged(ChatSessionViewModel session)
    {
        if (session.Mode != "workspace" || !ChatSessions.Contains(session)) return;
        _selectedWorkspaceChat = session; RegisterSidebarSession(session);
        if (IsFilesPage) Raise(nameof(SidebarChat));
    }
    private void RegisterSidebarSession(ChatSessionViewModel session)
    {
        if (session.Mode == "workspace")
        {
            var key = WorkspaceChatKey(session.WorkspaceId, session.WorkingDirectory);
            foreach (var previous in _workspaceChats.Where(pair => ReferenceEquals(pair.Value, session) && pair.Key != key).Select(pair => pair.Key).ToArray()) _workspaceChats.Remove(previous);
            _workspaceChats[key] = session;
        }
        if (session.Mode == "file") _fileChats[session.FilePath.Length > 0 ? session.FilePath : session.DocumentId] = session;
    }
    public async Task RestoreChatDraftsAsync()
    {
        var records = (await Api.InvokeAsync("drafts.list")).Objects().Reverse().ToArray();
        foreach (var record in records)
        {
            if (record["state"] is not JsonObject) continue;
            var session = new ChatSessionViewModel(this); session.RestoreDraft(record); ChatSessions.Add(session); RegisterSidebarSession(session);
            if (session.Mode is "agent" or "workspace") _modeSessions[session.Mode] = session;
        }
        if (_modeSessions.TryGetValue("agent", out var agent)) Chat = agent;
        NotifyChatLayout();
    }
    public async Task OpenDraftAsync(string id)
    {
        var session = ChatSessions.FirstOrDefault(item => item.DraftId == id);
        if (session is null)
        {
            var record = await Api.InvokeAsync("drafts.get", new() { ["id"] = id });
            if (record is not JsonObject state || state.Bool("deleted")) throw new KeyNotFoundException(Text["notFound"]);
            session = new(this); session.RestoreDraft(state); ChatSessions.Add(session);
        }
        await session.EnsureRestoredHistoryAsync();
        if (session.Mode == "file" && session.FilePath.Length > 0 && !Documents.Any(item => item.Path == session.FilePath) && File.Exists(session.FilePath)) await OpenDocumentAsync(session.FilePath);
        SelectChat(session);
    }
    public async Task FlushChatDraftsAsync()
    {
        foreach (var session in ChatSessions.ToArray()) await session.FlushDraftAsync();
    }
    private static string WorkspaceChatKey(string workspace, string directory) => workspace + "\n" + (directory.Length == 0 ? "" : System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(directory)));
    internal static bool Within(string path, string root)
    {
        if (path.Length == 0 || root.Length == 0) return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normalized = System.IO.Path.TrimEndingDirectorySeparator(root);
        var prefix = System.IO.Path.EndsInDirectorySeparator(normalized) ? normalized : normalized + System.IO.Path.DirectorySeparatorChar;
        return string.Equals(path, normalized, comparison) || path.StartsWith(prefix, comparison);
    }
}
