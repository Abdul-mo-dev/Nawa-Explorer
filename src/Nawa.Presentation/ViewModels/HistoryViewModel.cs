using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed class HistoryViewModel : FeatureViewModel
{
    private ConversationItem[] _all = [];
    private string _query = "", _mode = "all", _title = "";
    private ConversationItem? _selected;
    public HistoryViewModel(ShellViewModel shell) : base(shell)
    {
        Refresh = Command(LoadAsync);
        Open = Command(async (value, _) => { var item = value as ConversationItem ?? Selected; if (item is not null) { if (item.Data.Text("draftId").Length > 0) await Shell.OpenDraftAsync(item.Data.Text("draftId")); else await Shell.OpenConversationAsync(item.Id); } });
        Rename = Command(async () => { if (Selected is not null) { await CallAsync("conversations.update", new() { ["id"] = Selected.Id, ["patch"] = new JsonObject { ["title"] = NewTitle.Trim() } }); await LoadAsync(); } }, () => Selected is not null && Selected.Data.Text("draftId").Length == 0 && NewTitle.Trim().Length > 0);
        Star = Command(async () => { if (Selected is not null) { await CallAsync("conversations.update", new() { ["id"] = Selected.Id, ["patch"] = new JsonObject { ["starred"] = !Selected.Starred } }); await LoadAsync(); } }, () => Selected is not null && Selected.Data.Text("draftId").Length == 0);
        Delete = Command(DeleteAsync, () => Selected is not null);
    }
    public ObservableCollection<ConversationItem> Items { get; } = [];
    public IReadOnlyList<string> Modes { get; } = ["all", "agent", "workspace", "file", "starred"];
    public string Query { get => _query; set { if (Set(ref _query, value)) Filter(); } }
    public string Mode { get => _mode; set { if (Set(ref _mode, value)) Filter(); } }
    public string NewTitle { get => _title; set { if (Set(ref _title, value)) Rename.Refresh(); } }
    public ConversationItem? Selected { get => _selected; set { if (Set(ref _selected, value)) { NewTitle = value?.Title ?? ""; Raise(nameof(SelectedDetails)); Rename.Refresh(); Star.Refresh(); Delete.Refresh(); } } }
    public string SelectedDetails => Selected is null ? "" : Details(Selected);
    public string Details(ConversationItem item) => string.Join("\n", new[] { item.Title, Text[item.Mode switch { "workspace" => "workspaceChat", "file" => "fileChat", _ => "generalAgent" }], item.FilePath,
        item.Data.Text("workingDirectory", item.Data["metadata"].Text("workspacePath", item.Data["metadata"]?["taskContext"].Text("cwd", Shell.Workspaces.FirstOrDefault(root => root.Id == item.WorkspaceId)?.Path ?? item.WorkspaceId) ?? "")),
        DateTimeOffset.TryParse(item.UpdatedAt, out var time) ? time.ToLocalTime().ToString("g") : item.UpdatedAt }.Where(value => value.Length > 0));
    public AsyncCommand Refresh { get; }
    public AsyncCommand Open { get; }
    public AsyncCommand Rename { get; }
    public AsyncCommand Star { get; }
    public AsyncCommand Delete { get; }
    public async Task LoadAsync()
    {
        await Shell.FlushChatDraftsAsync();
        var conversations = (await CallAsync("conversations.list")).Objects().Select(ConversationItem.From).ToList();
        foreach (var record in (await CallAsync("drafts.list")).Objects())
        {
            var state = record["state"].Object();
            if (state.Text("conversationId") is { Length: > 0 } conversationId)
            {
                var saved = conversations.FirstOrDefault(item => item.Id == conversationId);
                if (saved is not null && !saved.Data.ContainsKey("workingDirectory")) saved.Data["workingDirectory"] = state.Text("workingDirectory");
                continue;
            }
            if (state.Text("text").Length == 0 && state["attachments"].Array().Count == 0) continue;
            var title = state.Text("text", Text["newChat"]).ReplaceLineEndings(" "); if (title.Length > 80) title = title[..80];
            if (title.Length == 0) title = Text["newChat"];
            conversations.Add(new(record.Text("id"), title, state.Text("mode", "agent"), state.Text("workspaceId"), state.Text("filePath"), record.Text("updatedAt"), false, new() { ["draftId"] = record.Text("id"), ["revision"] = record.Long("revision"), ["workingDirectory"] = state.Text("workingDirectory") }));
        }
        _all = conversations.OrderByDescending(item => item.UpdatedAt, StringComparer.Ordinal).ToArray(); Filter();
    }
    private void Filter() => Items.ReplaceWith(_all.Where(item => (Mode == "all" || Mode == "starred" && item.Starred || item.Mode == Mode) && (Query.Length == 0 || item.Title.Contains(Query, StringComparison.CurrentCultureIgnoreCase) || item.FilePath.Contains(Query, StringComparison.CurrentCultureIgnoreCase))));
    private async Task DeleteAsync()
    {
        if (Selected is not { } item || !await Dialogs.ConfirmAsync(Text["delete"], Text["deleteChatConfirm"])) return;
        var draftId = item.Data.Text("draftId");
        var sessions = Shell.ChatSessions.Where(value => draftId.Length > 0 ? value.DraftId == draftId : value.ConversationId == item.Id).ToArray();
        if (sessions.Any(session => session.IsRunning)) throw new InvalidOperationException(Text["stopConversationFirst"]);
        foreach (var session in sessions) await session.DeleteDraftAsync();
        if (draftId.Length > 0)
        {
            if (sessions.Length == 0) await CallAsync("drafts.delete", new() { ["id"] = draftId, ["expectedRevision"] = item.Data.Long("revision") });
        }
        else
        {
            foreach (var record in (await CallAsync("drafts.list")).Objects().Where(record => record["state"].Text("conversationId") == item.Id))
                await CallAsync("drafts.delete", new() { ["id"] = record.Text("id"), ["expectedRevision"] = record.Long("revision") });
            await CallAsync("conversations.delete", new() { ["id"] = item.Id });
        }
        foreach (var session in sessions) Shell.ForgetChatSession(session);
        await LoadAsync();
    }
}
