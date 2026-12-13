using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using NawaEvent = Nawa.Core.Contracts.NawaEvent;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed class KnowledgeViewModel : FeatureViewModel
{
    private WorkspaceItem? _workspace;
    private string _query = "", _job = "", _progress = "", _filter = "", _backend = "native";
    private bool _searchSelected;
    private int _offset, _total, _nextOffset = -1, _loadVersion;
    private readonly HashSet<string> selectedPaths = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    public KnowledgeViewModel(ShellViewModel shell) : base(shell)
    {
        Refresh = Command(LoadAsync); FilterSources = Command(async () => { _offset = 0; await LoadAsync(); });
        Index = Command(() => StartIndexAsync(null), () => SelectedWorkspace is not null && !IsIndexing);
        IndexSelected = Command(() => StartIndexAsync(selectedPaths.ToArray()), () => SelectedWorkspace is not null && !IsIndexing && selectedPaths.Count > 0);
        IndexFiles = Command(async () => { var files = await Dialogs.OpenFilesAsync(new FileDialogRequest(Text["knowledgeChooseFiles"], InitialDirectory: SelectedWorkspace!.Path), true); if (files.Count > 0) await StartIndexAsync(files.ToArray()); }, () => SelectedWorkspace is not null && !IsIndexing);
        Stop = Command(async () => { await CallAsync("knowledge.cancel", new() { ["jobId"] = JobId }); Progress = Text["cancelling"]; }, () => IsIndexing);
        Search = Command(SearchAsync, () => Query.Trim().Length > 0 && SelectedWorkspace is not null && (!SearchSelected || selectedPaths.Count > 0));
        RemoveIndex = Command(async () => { if (SelectedWorkspace is not null && await Dialogs.ConfirmAsync(Text["knowledge"], Text["removeIndexConfirm"])) { await CallAsync("knowledge.remove", new() { ["workspaceId"] = SelectedWorkspace.Id }); Results.Clear(); await LoadAsync(); } }, () => SelectedWorkspace is not null && !IsIndexing);
        RemoveSelected = Command(async () => { if (SelectedWorkspace is not null && await Dialogs.ConfirmAsync(Text["knowledge"], Text.Format("knowledgeRemoveSelectedConfirm", selectedPaths.Count))) { await CallAsync("knowledge.remove", new() { ["workspaceId"] = SelectedWorkspace.Id, ["paths"] = selectedPaths.ToJsonArray() }); Results.Clear(); await LoadAsync(); } }, () => SelectedWorkspace is not null && !IsIndexing && selectedPaths.Count > 0);
        OpenResult = Command(async (value, _) => { if (value is KnowledgeHitItem result && result.CanOpen) { await VerifyHitAsync(result); if (result.CanOpen) await Shell.OpenDocumentAsync(result.Path); } });
        OpenSource = Command(async (value, _) => { if (value is KnowledgeSourceItem source && source.CanOpen) await Shell.OpenDocumentAsync(source.Path); });
        VerifyResult = Command(async (value, _) => { if (value is KnowledgeHitItem hit) await VerifyHitAsync(hit); });
        PreviousPage = Command(async () => { _offset = Math.Max(0, _offset - 250); await LoadAsync(); }, () => _offset > 0);
        NextPage = Command(async () => { _offset = _nextOffset; await LoadAsync(); }, () => _nextOffset >= 0);
        ClearSelection = new(() => { selectedPaths.Clear(); foreach (var item in Sources) item.Selected = false; SelectionChanged(); }, () => selectedPaths.Count > 0);
        OpenSettings = Command(() => Shell.OpenSettingsAsync("knowledge"));
        Text.Changed += () => { foreach (var source in Sources) source.NotifyLanguageChanged(); foreach (var hit in Results) hit.NotifyLanguageChanged(); Raise(nameof(SelectionLabel)); Raise(nameof(PageLabel)); Raise(nameof(BackendLabel)); };
    }
    public ObservableCollection<WorkspaceItem> Workspaces => Shell.Workspaces;
    public WorkspaceItem? SelectedWorkspace
    {
        get => _workspace;
        set { if (Set(ref _workspace, value)) { ++_loadVersion; _offset = 0; selectedPaths.Clear(); Sources.Clear(); Results.Clear(); JobId = ""; Progress = ""; SelectionChanged(); Index.Refresh(); IndexFiles.Refresh(); RemoveIndex.Refresh(); Search.Refresh(); } }
    }
    public ObservableCollection<KnowledgeSourceItem> Sources { get; } = [];
    public ObservableCollection<KnowledgeHitItem> Results { get; } = [];
    public string Query { get => _query; set { if (Set(ref _query, value ?? "")) Search.Refresh(); } }
    public string SourceFilter { get => _filter; set => Set(ref _filter, value ?? ""); }
    public bool SearchSelected { get => _searchSelected; set { if (Set(ref _searchSelected, value)) Search.Refresh(); } }
    public string JobId { get => _job; private set { if (Set(ref _job, value)) { Raise(nameof(IsIndexing)); Index.Refresh(); IndexSelected.Refresh(); IndexFiles.Refresh(); Stop.Refresh(); RemoveIndex.Refresh(); RemoveSelected.Refresh(); } } }
    public bool IsIndexing => JobId.Length > 0;
    public string Progress { get => _progress; private set => Set(ref _progress, value); }
    public string SelectionLabel => Text.Format("knowledgeSelectionCount", selectedPaths.Count);
    public string PageLabel => Text.Format("knowledgeSourcePage", _total == 0 ? 0 : _offset + 1, Math.Min(_offset + 250, _total), _total);
    public string BackendLabel => _backend == "myagent" ? "MyAgent" : Text["knowledgeNative"];
    public AsyncCommand Refresh { get; }
    public AsyncCommand FilterSources { get; }
    public AsyncCommand Index { get; }
    public AsyncCommand IndexSelected { get; }
    public AsyncCommand IndexFiles { get; }
    public AsyncCommand Stop { get; }
    public AsyncCommand Search { get; }
    public AsyncCommand RemoveIndex { get; }
    public AsyncCommand RemoveSelected { get; }
    public AsyncCommand OpenResult { get; }
    public AsyncCommand OpenSource { get; }
    public AsyncCommand VerifyResult { get; }
    public AsyncCommand PreviousPage { get; }
    public AsyncCommand NextPage { get; }
    public RelayCommand ClearSelection { get; }
    public AsyncCommand OpenSettings { get; }
    private void SelectSource(KnowledgeSourceItem item)
    {
        if (item.Selected) { if (selectedPaths.Count >= 256 && !selectedPaths.Contains(item.Path)) { item.Selected = false; Progress = Text["knowledgeSelectionLimit"]; return; } selectedPaths.Add(item.Path); }
        else selectedPaths.Remove(item.Path); SelectionChanged();
    }
    private void SelectionChanged() { Raise(nameof(SelectionLabel)); IndexSelected.Refresh(); RemoveSelected.Refresh(); ClearSelection?.Refresh(); Search.Refresh(); }
    public async Task StartIndexAsync(string[]? paths)
    {
        var selected = SelectedWorkspace ?? throw new InvalidOperationException(Text["chooseWorkspace"]); if (paths is { Length: > 256 }) throw new ArgumentException(Text["knowledgeSelectionLimit"]);
        var args = new JsonObject { ["workspaceId"] = selected.Id }; if (paths is not null) args["paths"] = paths.ToJsonArray();
        var result = await CallAsync("knowledge.index", args); if (SelectedWorkspace?.Id == selected.Id) { JobId = result.Text("jobId"); Progress = Text["indexing"]; }
    }
    private async Task SearchAsync()
    {
        var id = SelectedWorkspace!.Id; var args = new JsonObject { ["query"] = Query, ["workspaceId"] = id }; if (SearchSelected) args["paths"] = selectedPaths.ToJsonArray();
        var result = await CallAsync("knowledge.search", args); if (SelectedWorkspace?.Id != id) return; Results.ReplaceWith(result.Objects().Select(x => new KnowledgeHitItem(x, Text))); Progress = Results.Count == 0 ? Text["knowledgeNoResults"] : Text.Format("knowledgeResultCount", Results.Count);
    }
    private async Task VerifyHitAsync(KnowledgeHitItem hit)
    {
        var result = (await CallAsync("knowledge.verify", new() { ["sources"] = new JsonArray(hit.Snapshot()) })).Objects().Single(); hit.ApplyVerification(result);
    }
    public async Task LoadAsync()
    {
        var id = SelectedWorkspace?.Id; if (id is null) { Sources.Clear(); return; } var version = ++_loadVersion;
        var settings = await CallAsync("knowledge.settings"); var inventory = (await CallAsync("knowledge.inventory", new() { ["workspaceId"] = id, ["query"] = SourceFilter, ["offset"] = _offset, ["limit"] = 250 })).Object();
        var statuses = await CallAsync("knowledge.status", new() { ["workspaceId"] = id, ["limit"] = 1000 }); var jobs = await CallAsync("knowledge.jobs");
        if (version != _loadVersion || SelectedWorkspace?.Id != id) return;
        _backend = settings.Text("backend", "native"); _total = inventory.Int("total"); _nextOffset = inventory["nextOffset"] is null ? -1 : inventory.Int("nextOffset");
        var values = inventory["items"].Objects().ToList();
        // Keep unavailable indexed sources visible so users can understand and remove their stale records.
        if (_offset == 0) values.AddRange(statuses.Objects().Where(x => x.Text("status") is "unavailable" or "detached" && (SourceFilter.Length == 0 || x.Text("path").Contains(SourceFilter, StringComparison.OrdinalIgnoreCase))).Where(x => !values.Any(y => y.Text("path") == x.Text("path"))));
        Sources.ReplaceWith(values.Select(value => { var item = new KnowledgeSourceItem(value, Text, SelectSource); item.Selected = selectedPaths.Contains(item.Path); return item; }));
        JobId = jobs.Objects().FirstOrDefault(item => item.Text("workspaceId") == id).Text("jobId"); Raise(nameof(PageLabel)); Raise(nameof(BackendLabel)); PreviousPage.Refresh(); NextPage.Refresh();
    }
    public async Task ApplyEventAsync(NawaEvent value)
    {
        if (value.Data.Text("workspaceId") != SelectedWorkspace?.Id) return;
        if (value.Type == "knowledge.progress") Progress = Text.Format("knowledgeProgress", value.Data.Int("completed"), value.Data.Int("total")) + " · " + System.IO.Path.GetFileName(value.Data.Text("path"));
        else { JobId = ""; Progress = value.Data.Text("error", Text[value.Data.Text("status") switch { "cancelled" => "knowledgeCancelled", "failed" => "knowledgeFailed", _ => "knowledgeIndexComplete" }]); await LoadAsync(); }
    }
}
