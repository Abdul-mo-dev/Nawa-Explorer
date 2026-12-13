using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;

namespace Nawa.Presentation.ViewModels;

public sealed class RecoveryEntryViewModel(JsonObject data, UiText text, Action changed) : ObservableObject
{
    private bool _selected;
    public string Id => data.Text("id");
    public string Generation => data.Text("generation");
    public string Title => data.Text("status") == "corrupt" ? text["recoveryCorruptTitle"] : data.Text("title");
    public string Path => data.Text("path");
    public string Kind => data.Text("kind");
    public string CapturedAt => DateTimeOffset.TryParse(data.Text("capturedAt"), out var date) ? date.ToLocalTime().ToString("g") : "";
    public string Size => JsonValues.Bytes(data.Long("bytes"));
    public bool CanRestore => data.Bool("canRestore") && !IsOpen;
    public bool IsOpen => data.Bool("isOpen");
    public bool CanSelect => !IsOpen;
    public bool RequiresSaveAs => data.Bool("requiresSaveAs");
    public string Status => text[IsOpen ? "recoveryAlreadyOpen" : data.Text("status") switch { "source-changed" => "recoverySourceChanged", "source-missing" => "recoverySourceMissing", "source-unavailable" => "recoverySourceUnavailable", "corrupt" => "recoveryCorrupt", _ => RequiresSaveAs ? "recoveryNeedsCopy" : "recoveryAvailable" }];
    public bool Selected { get => _selected; set { if (Set(ref _selected, value)) changed(); } }
}
public sealed class DocumentRecoveryViewModel : FeatureViewModel
{
    private string _status = "", _checkpointStatus = "";
    public DocumentRecoveryViewModel(ShellViewModel shell) : base(shell)
    {
        Refresh = new AsyncCommand(() => RefreshAsync(), onError: error => Status = error.Message);
        RestoreSelected = Command(async () =>
        {
            var selected = Entries.Where(item => item.Selected && item.CanRestore).ToArray(); var restored = 0;
            foreach (var entry in selected)
            {
                try { await Shell.RestoreRecoveryAsync(entry); restored++; }
                catch (Exception error) { Status = entry.Title + ": " + error.Message; await RefreshAsync(); return; }
            }
            Status = Text.Format("recoveryRestored", restored); await RefreshAsync();
        }, () => Entries.Any(item => item.Selected && item.CanRestore));
        DiscardSelected = new AsyncCommand(async () =>
        {
            var selected = Entries.Where(item => item.Selected && item.CanSelect).ToArray();
            if (!await Dialogs.ConfirmAsync(Text["recoveryTitle"], Text.Format("recoveryDiscardConfirm", selected.Length))) return;
            await CallAsync("documents.recovery.discard", new() { ["entries"] = new JsonArray(selected.Select(item => (JsonNode)new JsonObject { ["id"] = item.Id, ["generation"] = item.Generation }).ToArray()) });
            Status = Text.Format("recoveryDiscarded", selected.Length); await RefreshAsync();
        }, () => Entries.Any(item => item.Selected && item.CanSelect), error => Status = error.Message);
        Review = Command(Shell.ReviewRecoveryAsync);
    }
    public bool Enabled { get; private set; }
    public ObservableCollection<RecoveryEntryViewModel> Entries { get; } = [];
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string CheckpointStatus { get => _checkpointStatus; internal set => Set(ref _checkpointStatus, value); }
    public AsyncCommand Refresh { get; }
    public AsyncCommand RestoreSelected { get; }
    public AsyncCommand DiscardSelected { get; }
    public AsyncCommand Review { get; }
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var result = await CallAsync("documents.recovery.list", cancellationToken: ct); Enabled = result.Bool("enabled"); var selected = Entries.Where(item => item.Selected).Select(item => item.Id).ToHashSet();
        Entries.ReplaceWith(result?["entries"].Objects().Select(item => { var entry = new RecoveryEntryViewModel(item, Text, SelectionChanged); entry.Selected = selected.Contains(entry.Id) && entry.CanSelect; return entry; }) ?? []);
        SelectionChanged(); Raise(nameof(Enabled));
    }
    private void SelectionChanged() { RestoreSelected?.Refresh(); DiscardSelected?.Refresh(); }
}
