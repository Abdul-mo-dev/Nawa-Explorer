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
        Open = Command(async (value, _) => { var item = value as ConversationItem ?? Selected; if (item is not null) await Shell.OpenConversationAsync(item.Id); });
        Rename = Command(async () => { if (Selected is not null) { await CallAsync("conversations.update", new() { ["id"] = Selected.Id, ["patch"] = new JsonObject { ["title"] = NewTitle.Trim() } }); await LoadAsync(); } }, () => Selected is not null && NewTitle.Trim().Length > 0);
        Star = Command(async () => { if (Selected is not null) { await CallAsync("conversations.update", new() { ["id"] = Selected.Id, ["patch"] = new JsonObject { ["starred"] = !Selected.Starred } }); await LoadAsync(); } }, () => Selected is not null);
        Delete = Command(DeleteAsync, () => Selected is not null);
    }
    public ObservableCollection<ConversationItem> Items { get; } = [];
    public IReadOnlyList<string> Modes { get; } = ["all", "agent", "workspace", "file", "starred"];
    public string Query { get => _query; set { if (Set(ref _query, value)) Filter(); } }
    public string Mode { get => _mode; set { if (Set(ref _mode, value)) Filter(); } }
    public string NewTitle { get => _title; set { if (Set(ref _title, value)) Rename.Refresh(); } }
    public ConversationItem? Selected { get => _selected; set { if (Set(ref _selected, value)) { NewTitle = value?.Title ?? ""; Rename.Refresh(); Star.Refresh(); Delete.Refresh(); } } }
    public AsyncCommand Refresh { get; }
    public AsyncCommand Open { get; }
    public AsyncCommand Rename { get; }
    public AsyncCommand Star { get; }
    public AsyncCommand Delete { get; }
    public async Task LoadAsync() { _all = (await CallAsync("conversations.list")).Objects().Select(ConversationItem.From).OrderByDescending(item => item.UpdatedAt, StringComparer.Ordinal).ToArray(); Filter(); }
    private void Filter() => Items.ReplaceWith(_all.Where(item => (Mode == "all" || Mode == "starred" && item.Starred || item.Mode == Mode) && (Query.Length == 0 || item.Title.Contains(Query, StringComparison.CurrentCultureIgnoreCase) || item.FilePath.Contains(Query, StringComparison.CurrentCultureIgnoreCase))));
    private async Task DeleteAsync()
    {
        if (Selected is not { } item || !await Dialogs.ConfirmAsync(Text["delete"], Text["deleteChatConfirm"])) return;
        var session = Shell.ChatSessions.FirstOrDefault(value => value.ConversationId == item.Id);
        if (session?.IsRunning == true) throw new InvalidOperationException(Text["stopConversationFirst"]);
        await CallAsync("conversations.delete", new() { ["id"] = item.Id });
        if (session is not null) { Shell.ChatSessions.Remove(session); if (Shell.Chat == session) Shell.CreateChat(); }
        await LoadAsync();
    }
}
