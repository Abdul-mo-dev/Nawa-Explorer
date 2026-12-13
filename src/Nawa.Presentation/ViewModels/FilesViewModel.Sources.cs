using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed partial class FilesViewModel
{
    private readonly Dictionary<string, FileSourceState> _sourceStates = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private int _sourceRefreshVersion;
    private bool _checkingSources;
    public AsyncCommand IndexSelectedSources { get; private set; } = null!;
    public AsyncCommand RefreshSourceStatus { get; private set; } = null!;
    public AsyncCommand ReviewTableSource { get; private set; } = null!;
    public int SelectedSourceCount => _attachmentOwner.Mode == "workspace" ? _attachmentOwner.Attachments.Count : 0;
    public string SelectedSourceLabel => Text.Format("sourceCount", SelectedSourceCount);
    public bool IsCheckingSources { get => _checkingSources; private set => Set(ref _checkingSources, value); }
    private void InitializeSources()
    {
        IndexSelectedSources = Command(IndexSourcesAsync, () => SelectedSourceCount > 0 && !Knowledge.IsIndexing);
        RefreshSourceStatus = Command(RefreshSourceStatusAsync);
        ReviewTableSource = Command(async (value, _) =>
        {
            if ((value as FileItem ?? SelectedEntry) is not { IsDirectory: false } item) return;
            await Shell.NavigateAsync("analytics"); Shell.Analytics.ImportPath = item.Path;
            await Shell.Analytics.PreviewImport.ExecuteAsync();
        });
        Text.Changed += () => { foreach (var state in _sourceStates.Values) state.RefreshLabels(); Raise(nameof(SelectedSourceLabel)); };
    }
    public void UseSourceSession(ChatSessionViewModel session)
    {
        if (ReferenceEquals(session, _attachmentOwner)) return;
        _attachmentOwner.Attachments.CollectionChanged -= AttachmentsChanged; _attachmentOwner = session;
        _attachmentOwner.Attachments.CollectionChanged += AttachmentsChanged; SyncIncludedFiles();
    }
    public FileSourceState SourceFor(FileItem item)
    {
        if (!_sourceStates.TryGetValue(item.Path, out var state))
        {
            state = new(item, Text, (source, included) =>
            {
                if (_attachmentOwner.Mode != "workspace") UseSourceSession(Shell.WorkspaceChatForCurrentFolder());
                var existing = _attachmentOwner.Attachments.FirstOrDefault(path => PathComparer.Equals(path, source.Path));
                if (included && existing is null) _attachmentOwner.Attachments.Add(source.Path);
                else if (!included && existing is not null) _attachmentOwner.Attachments.Remove(existing);
            });
            _sourceStates[item.Path] = state;
        }
        state.UpdateIncluded(_attachmentOwner.Mode == "workspace" && _attachmentOwner.Attachments.Contains(item.Path, PathComparer));
        return state;
    }
    private async Task IndexSourcesAsync()
    {
        var paths = _attachmentOwner.Attachments.ToArray();
        if (paths.Length == 0) return;
        var workspace = Workspaces.FirstOrDefault(item => item.Id == _attachmentOwner.WorkspaceId)
            ?? Workspaces.FirstOrDefault(item => paths.All(path => IsWithin(path, item.Path)));
        if (workspace is null || paths.Any(path => !IsWithin(path, workspace.Path))) throw new InvalidOperationException(Text["unregisteredSource"]);
        Knowledge.SelectedWorkspace = workspace; await Knowledge.StartIndexAsync(paths);
        foreach (var path in paths) if (_sourceStates.TryGetValue(path, out var state)) state.SetSearch("indexing", "");
    }
    public async Task RefreshSourceStatusSafelyAsync()
    {
        try { await RefreshSourceStatusAsync(); }
        catch (Exception error)
        {
            foreach (var state in _sourceStates.Values.Where(state => Entries.Any(item => PathComparer.Equals(item.Path, state.Path)))) state.SetSearch("unknown", error.Message);
        }
    }
    public async Task RefreshSourceStatusAsync()
    {
        var version = ++_sourceRefreshVersion; var files = Entries.Where(item => !item.IsDirectory).Take(1000).ToArray();
        if (files.Length == 0) { IsCheckingSources = false; return; }
        IsCheckingSources = true;
        try
        {
            foreach (var group in files.GroupBy(item => Workspaces.Where(root => IsWithin(item.Path, root.Path)).OrderByDescending(root => root.Path.Length).FirstOrDefault()?.Id))
            {
                if (version != _sourceRefreshVersion) return;
                if (group.Key is null) { foreach (var item in group) SourceFor(item).SetSearch("unregistered", Text["unregisteredSource"]); continue; }
                foreach (var batch in group.Chunk(100))
                {
                    try
                    {
                        var statuses = await CallAsync("knowledge.status", new() { ["workspaceId"] = group.Key, ["paths"] = batch.Select(item => item.Path).ToJsonArray(), ["limit"] = 100 });
                        if (version != _sourceRefreshVersion) return;
                        var values = statuses.Objects().ToDictionary(item => item.Text("path"), PathComparer);
                        foreach (var item in batch)
                        {
                            var status = values.GetValueOrDefault(item.Path);
                            SourceFor(item).SetSearch(status.Text("status", "not-indexed"), string.Join('\n', new[] { status.Text("error") }.Concat(status?["metadata"]?["warnings"].Strings() ?? []).Where(value => value.Length > 0)));
                        }
                    }
                    catch (Exception error) { if (version == _sourceRefreshVersion) foreach (var item in batch) SourceFor(item).SetSearch("unknown", error.Message); }
                }
            }
            try
            {
                var catalog = (await CallAsync("analytics.catalog")).Objects().GroupBy(value => value.Text("path"), PathComparer).ToDictionary(group => group.Key, group => group.ToArray(), PathComparer);
                if (version != _sourceRefreshVersion) return;
                foreach (var item in files)
                {
                    var tables = catalog.GetValueOrDefault(item.Path) ?? [];
                    var status = tables.Length == 0 ? "not-prepared" : tables.All(table => table.Text("status") == "ready") ? "ready" : tables.Any(table => table.Text("status") == "changed") ? "changed" : "unavailable";
                    SourceFor(item).SetAnalysis(status, tables.Length == 0 ? "" : string.Join('\n', tables.Select(table => table.Text("name") + " · " + table.Int("rows") + " · " + table.Text("status"))));
                }
            }
            catch (Exception error) { if (version == _sourceRefreshVersion) foreach (var item in files) SourceFor(item).SetAnalysis("unknown", error.Message); }
        }
        finally { if (version == _sourceRefreshVersion) IsCheckingSources = false; }
    }
}

public sealed class FileSourceState(FileItem item, Nawa.Presentation.Localization.UiText text, Action<FileSourceState, bool> selected) : ObservableObject
{
    private bool _included;
    private string _search = "unknown", _analysis = "unknown", _searchDetail = "", _analysisDetail = "";
    public string Path => item.Path;
    public bool CanInclude => !item.IsDirectory;
    public bool CanAnalyze => !item.IsDirectory && System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".csv" or ".tsv" or ".xlsx" or ".xlsm" or ".json" or ".jsonl" or ".ndjson";
    public bool IsIncluded { get => _included; set { if (Set(ref _included, value)) selected(this, value); } }
    public string SearchStatus => _search;
    public string AnalysisStatus => _analysis;
    public string SearchIcon => _search == "indexed" ? "library" : _search is "changed" or "failed" or "unavailable" or "needs-refresh" || _searchDetail.Length > 0 ? "warning" : _search == "indexing" ? "history" : "search";
    public bool HasIndexAdvisory => _search == "indexed" && _searchDetail.Length > 0;
    public string SearchLabel => item.IsDirectory ? "" : Label(_search);
    public string AnalysisLabel => item.IsDirectory || !CanAnalyze ? "—" : Label(_analysis);
    public string SearchDetail => SearchLabel + (_searchDetail.Length > 0 ? "\n" + _searchDetail : "");
    public string AnalysisDetail => AnalysisLabel + (_analysisDetail.Length > 0 ? "\n" + _analysisDetail : "");
    public void UpdateIncluded(bool value) => Set(ref _included, value, nameof(IsIncluded));
    public void SetSearch(string state, string detail) { _search = state; _searchDetail = detail; Raise(nameof(SearchStatus)); Raise(nameof(SearchIcon)); Raise(nameof(HasIndexAdvisory)); RefreshLabels(); }
    public void SetAnalysis(string state, string detail) { _analysis = state; _analysisDetail = detail; Raise(nameof(AnalysisStatus)); RefreshLabels(); }
    public void RefreshLabels() { Raise(nameof(SearchLabel)); Raise(nameof(AnalysisLabel)); Raise(nameof(SearchDetail)); Raise(nameof(AnalysisDetail)); }
    private string Label(string status) => text[status switch
    {
        "indexed" or "ready" => "ready", "indexing" => "indexing", "not-indexed" => "knowledgeNotIndexed", "not-prepared" => "notPrepared", "changed" => "analyticsChanged", "needs-refresh" => "knowledgeNeedsRefresh",
        "failed" => "failed", "unavailable" or "detached" => "notAvailable", "unsupported" => "notAvailable", "unregistered" => "notPrepared", _ => "statusUnknown"
    }];
}
