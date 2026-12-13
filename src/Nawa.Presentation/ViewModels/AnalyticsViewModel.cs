using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.ViewModels;

public sealed record AnalyticsColumnItem(string Id, string Name, string Type, string Unit)
{
    public static AnalyticsColumnItem From(JsonObject data) => new(data.Text("id"), data.Text("name"), data.Text("type"), data.Text("unit"));
    public string Display => Name + " · " + Type + (Unit.Length > 0 ? " · " + Unit : "");
}
public sealed record AnalyticsDatasetItem(string Id, string Name, string Path, string Sheet, int Rows, string Status, string Generation, string SqlTable, string Grain, AnalyticsColumnItem[] Columns)
{
    public static AnalyticsDatasetItem From(JsonObject data) => new(data.Text("id"), data.Text("name"), data.Text("path"), data.Text("sheet"), data.Int("rows"), data.Text("status"), data.Text("generation"), data.Text("sqlTable"), data["policy"].Text("grain"), data["policy"]?["columns"].Objects().Select(AnalyticsColumnItem.From).ToArray() ?? []);
}
public sealed record AnalyticsTable(string[] Headers, string[][] Rows)
{
    public static AnalyticsTable Empty { get; } = new([], []);
    public static AnalyticsTable From(JsonNode? source, string rowKey = "rows") => new(source?["columns"].Objects().Select(column => column.Text("name", column.Text("id"))).ToArray() ?? [], source?[rowKey].Array().OfType<JsonArray>().Select(row => row.Select(value => value?.ToString() ?? "").ToArray()).ToArray() ?? []);
}
public sealed class AnalyticsColumnDraft : ObservableObject
{
    private string _name, _type, _unit; private bool _include = true, _key;
    public AnalyticsColumnDraft(AnalyticsColumnItem source) { Id = source.Id; _name = source.Name; _type = source.Type; _unit = source.Unit; }
    public string Id { get; }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Type { get => _type; set => Set(ref _type, value); }
    public string Unit { get => _unit; set => Set(ref _unit, value); }
    public bool Include { get => _include; set => Set(ref _include, value); }
    public bool IsKey { get => _key; set => Set(ref _key, value); }
    public JsonObject ToJson() => new() { ["id"] = Id, ["name"] = Name, ["type"] = Type, ["unit"] = Unit, ["include"] = Include };
}
public sealed class AnalyticsColumnChoice(AnalyticsColumnItem column) : ObservableObject
{
    private bool _include = true, _group;
    public AnalyticsColumnItem Column { get; } = column;
    public string Name => Column.Name;
    public bool Include { get => _include; set => Set(ref _include, value); }
    public bool Group { get => _group; set => Set(ref _group, value); }
}
public sealed class AnalyticsDatasetChoice(AnalyticsDatasetItem dataset) : ObservableObject
{
    private bool _include;
    public AnalyticsDatasetItem Dataset { get; } = dataset;
    public string Name => Dataset.Name;
    public bool Include { get => _include; set => Set(ref _include, value); }
}
public sealed class AnalyticsFilterDraft(AnalyticsColumnItem[] columns) : ObservableObject
{
    private AnalyticsColumnItem? _column = columns.FirstOrDefault(); private string _operation = "eq", _value = "";
    public AnalyticsColumnItem[] Columns { get; } = columns;
    public AnalyticsColumnItem? Column { get => _column; set => Set(ref _column, value); }
    public string Operation { get => _operation; set => Set(ref _operation, value); }
    public string Value { get => _value; set => Set(ref _value, value); }
    public JsonObject ToJson() => new() { ["column"] = Column?.Id, ["op"] = Operation, ["value"] = Operation is "isNull" or "notNull" ? null : Value };
}
public sealed class AnalyticsMetricDraft(AnalyticsColumnItem[] columns) : ObservableObject
{
    private AnalyticsColumnItem? _column = columns.FirstOrDefault(x => x.Type is "integer" or "decimal" or "real") ?? columns.FirstOrDefault(); private string _operation = "sum", _name = "";
    public AnalyticsColumnItem[] Columns { get; } = columns;
    public AnalyticsColumnItem? Column { get => _column; set => Set(ref _column, value); }
    public string Operation { get => _operation; set => Set(ref _operation, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public JsonObject ToJson()
    {
        var value = new JsonObject { ["column"] = Column?.Id ?? "*", ["op"] = Operation }; if (Name.Trim().Length > 0) value["as"] = Name.Trim(); return value;
    }
}
public sealed record AnalyticsStatisticItem(string Name, string Unit, int Count, int Missing, string Minimum, string Maximum, string Sum, string Average, string Median, string StandardDeviation, (double From, double To, int Count)[] Histogram);

/// <summary>Concrete table review, typed query, statistics, SQL and export workflow.</summary>
public sealed class AnalyticsViewModel : FeatureViewModel
{
    private AnalyticsDatasetItem? _selected, _joinDataset;
    private bool _refreshing, _working, _reviewed, _joinEnabled, _previewStale;
    private int _selectionVersion, _headerRow = 1, _firstDataRow = 2, _limit = 100, _page;
    private string _path = "", _sheet = "", _delimiter = "auto", _culture = "invariant", _name = "", _grain = "", _invalid = "reject", _status = "", _warnings = "", _sql = "", _sortDirection = "asc", _joinKind = "left";
    private AnalyticsColumnItem? _sortColumn, _leftKey, _rightKey;
    private JsonObject? _preview;
    private AnalyticsTable _data = AnalyticsTable.Empty, _previewTable = AnalyticsTable.Empty, _queryResult = AnalyticsTable.Empty, _sqlResult = AnalyticsTable.Empty;
    public AnalyticsViewModel(ShellViewModel shell) : base(shell)
    {
        Refresh = Work(async ct => await LoadAsync(ct));
        ChooseImport = Work(async ct =>
        {
            var paths = await Dialogs.OpenFilesAsync(new(Text["analyticsImport"], Filters: [new(Text["analyticsTables"], ["csv", "tsv", "xlsx", "xlsm", "json", "jsonl", "ndjson"])]), cancellationToken: ct);
            if (paths.Count == 0) return; ImportPath = paths[0]; Sheet = ""; HeaderRow = 1; FirstDataRow = 2; await PreviewAsync(ct);
        });
        PreviewImport = Work(PreviewAsync, () => ImportPath.Trim().Length > 0);
        CommitImport = Work(CommitAsync, () => CanReview && Reviewed && ImportColumns.Any(column => column.Include) && Grain.Trim().Length > 0);
        DiscardImport = new RelayCommand(() => ClearPreview());
        Reimport = Work(async ct => { if (SelectedDataset is not { } dataset) return; ImportPath = dataset.Path; Sheet = dataset.Sheet; await PreviewAsync(ct); Grain = dataset.Grain; }, () => SelectedDataset is not null);
        RunQuery = Work(async ct => { var identity = SelectedDataset?.Id; var result = await CallAsync("analytics.query", QueryArguments(), ct); if (identity != SelectedDataset?.Id) return; QueryResult = AnalyticsTable.From(result); Warnings = string.Join('\n', result?["warnings"].Strings() ?? []); Status = Text["analyticsResultRows"] + " " + result.Int("totalRows") + (result.Bool("truncated") ? " · " + Text["analyticsTruncated"] : ""); }, () => Ready);
        RunStatistics = Work(async ct =>
        {
            var identity = SelectedDataset?.Id; var args = RelationArguments(); args["columns"] = Columns.Where(x => x.Include).Select(x => x.Column.Id).ToJsonArray();
            var result = await CallAsync("analytics.statistics", args, ct); if (identity != SelectedDataset?.Id) return;
            Statistics.ReplaceWith(result?["statistics"].Objects().Select(item => new AnalyticsStatisticItem(item.Text("name"), item.Text("unit"), item.Int("count"), item.Int("missing"), item.Text("min"), item.Text("max"), item.Text("sum"), item.Text("avg"), item.Text("median"), item.Text("stddev"), item["histogram"].Objects().Select(bin => (bin.Number("from"), bin.Number("to"), bin.Int("count"))).ToArray())) ?? []);
            Warnings = string.Join('\n', result?["warnings"].Strings() ?? []); Status = Text["analyticsInputRows"] + " " + result.Int("matchedInputRows");
        }, () => Ready);
        RunSql = Work(async ct => { var identity = SelectedDataset?.Id; var args = new JsonObject { ["datasetIds"] = SelectedIds(), ["expectedGenerations"] = Generations(), ["sql"] = Sql, ["limit"] = Limit }; var result = await CallAsync("analytics.sql", args, ct); if (identity != SelectedDataset?.Id) return; SqlResult = AnalyticsTable.From(result); Warnings = string.Join('\n', result?["warnings"].Strings() ?? []); Status = result.Bool("truncated") ? Text["analyticsTruncated"] : Text["ready"]; }, () => Ready && Sql.Trim().Length > 0);
        ExportSqlite = Work(ct => ExportAsync("sqlite3", ct), () => Ready);
        ExportCsv = Work(ct => ExportAsync("csv", ct), () => Ready);
        RemoveDataset = Work(async ct => { if (SelectedDataset is not { } item || !await Dialogs.ConfirmAsync(Text["analyticsRemove"], Text["analyticsRemoveConfirm"] + "\n" + item.Name, ct)) return; await CallAsync("analytics.remove", new() { ["datasetId"] = item.Id, ["expectedGeneration"] = item.Generation }, ct); await LoadAsync(ct); }, () => SelectedDataset is not null);
        AddFilter = new RelayCommand(() => Filters.Add(new(AllQueryColumns())), () => SelectedDataset is not null);
        RemoveFilter = new RelayCommand(value => { if (value is AnalyticsFilterDraft filter) Filters.Remove(filter); });
        AddMetric = new RelayCommand(() => Metrics.Add(new(AllQueryColumns())), () => SelectedDataset is not null);
        RemoveMetric = new RelayCommand(value => { if (value is AnalyticsMetricDraft metric) Metrics.Remove(metric); });
        NextPage = Work(async ct => { Page++; await LoadDataAsync(SelectedDataset, _selectionVersion, ct); }, () => Ready && SelectedDataset!.Rows > (Page + 1) * Limit);
        PreviousPage = Work(async ct => { Page = Math.Max(0, Page - 1); await LoadDataAsync(SelectedDataset, _selectionVersion, ct); }, () => Ready && Page > 0);
        Stop = new RelayCommand(() => { foreach (var command in Commands()) command.Cancel(); Status = Text["cancelling"]; }, () => IsWorking);
        Text.Changed += () => { Raise(nameof(SelectedSummary)); Raise(nameof(PageLabel)); };
    }
    public ObservableCollection<AnalyticsDatasetItem> Datasets { get; } = [];
    public ObservableCollection<AnalyticsColumnDraft> ImportColumns { get; } = [];
    public ObservableCollection<AnalyticsColumnChoice> Columns { get; } = [];
    public ObservableCollection<AnalyticsDatasetChoice> UnionDatasets { get; } = [];
    public ObservableCollection<AnalyticsFilterDraft> Filters { get; } = [];
    public ObservableCollection<AnalyticsMetricDraft> Metrics { get; } = [];
    public ObservableCollection<AnalyticsStatisticItem> Statistics { get; } = [];
    public ObservableCollection<string> Sheets { get; } = [];
    public AnalyticsDatasetItem? SelectedDataset
    {
        get => _selected;
        set
        {
            if (_refreshing && value is null) return;
            var changed = _selected?.Id != value?.Id || _selected?.Generation != value?.Generation;
            if (!Set(ref _selected, value)) return;
            if (changed)
            {
                _selectionVersion++; Page = 0; Data = QueryResult = SqlResult = AnalyticsTable.Empty; Statistics.Clear(); Filters.Clear(); Metrics.Clear();
                Columns.ReplaceWith(value?.Columns.Select(column => new AnalyticsColumnChoice(column)) ?? []);
                LeftKey = value?.Columns.FirstOrDefault(); SortColumn = null; JoinEnabled = false;
                RefreshUnionChoices();
                Sql = value is null ? "" : "SELECT * FROM \"" + value.SqlTable + "\"";
                _ = LoadSelectionSafelyAsync(value, _selectionVersion);
            }
            Raise(nameof(HasDataset)); Raise(nameof(Ready)); Raise(nameof(SelectedSummary)); Raise(nameof(JoinChoices)); Raise(nameof(DataColumns)); RefreshCommands();
        }
    }
    public AnalyticsDatasetItem? JoinDataset { get => _joinDataset; set { if (Set(ref _joinDataset, value)) { RightKey = value?.Columns.FirstOrDefault(); Raise(nameof(JoinColumns)); RefreshQueryColumns(); } } }
    public IEnumerable<AnalyticsDatasetItem> JoinChoices => Datasets.Where(x => x.Id != SelectedDataset?.Id && x.Status == "ready");
    public AnalyticsColumnItem[] DataColumns => SelectedDataset?.Columns ?? [];
    public AnalyticsColumnItem[] JoinColumns => JoinDataset?.Columns ?? [];
    public bool HasDataset => SelectedDataset is not null;
    public bool Ready => SelectedDataset?.Status == "ready";
    public string SelectedSummary => SelectedDataset is { } dataset ? dataset.Rows.ToString("N0", CultureInfo.CurrentCulture) + " " + Text["analyticsRows"] + " · " + dataset.Columns.Length + " " + Text["analyticsColumns"] + " · " + Text[dataset.Status == "ready" ? "ready" : dataset.Status == "changed" ? "analyticsChanged" : "notAvailable"] + "\n" + dataset.Grain + "\n" + dataset.Path : Text["analyticsChooseDataset"];
    public bool IsWorking { get => _working; private set { if (Set(ref _working, value)) { RefreshCommands(); Stop?.Refresh(); } } }
    public string ImportPath { get => _path; set { if (Set(ref _path, value)) { InvalidatePreview(); PreviewImport.Refresh(); } } }
    public string Sheet { get => _sheet; set { if (Set(ref _sheet, value)) InvalidatePreview(); } }
    public string Delimiter { get => _delimiter; set { if (Set(ref _delimiter, value)) InvalidatePreview(); } }
    public int HeaderRow { get => _headerRow; set { if (Set(ref _headerRow, value)) InvalidatePreview(); } }
    public int FirstDataRow { get => _firstDataRow; set { if (Set(ref _firstDataRow, value)) InvalidatePreview(); } }
    public string Culture { get => _culture; set { if (Set(ref _culture, value)) Reviewed = false; } }
    public string DatasetName { get => _name; set { if (Set(ref _name, value)) Reviewed = false; } }
    public string Grain { get => _grain; set { if (Set(ref _grain, value)) { Reviewed = false; CommitImport.Refresh(); } } }
    public string InvalidValues { get => _invalid; set { if (Set(ref _invalid, value)) Reviewed = false; } }
    public bool Reviewed { get => _reviewed; set { if (Set(ref _reviewed, value)) CommitImport.Refresh(); } }
    public bool HasPreview => _preview is not null;
    public bool CanReview => HasPreview && !_previewStale;
    public string PreviewSummary => _preview is null ? "" : (_previewStale ? Text["analyticsPreviewAgain"] + "\n" : "") + _preview.Int("rows") + " " + Text["analyticsRows"] + " · " + _preview.Text("sheet") + "\n" + string.Join('\n', _preview["warnings"].Strings());
    public AnalyticsTable PreviewTable { get => _previewTable; private set => Set(ref _previewTable, value); }
    public AnalyticsTable Data { get => _data; private set => Set(ref _data, value); }
    public AnalyticsTable QueryResult { get => _queryResult; private set => Set(ref _queryResult, value); }
    public AnalyticsTable SqlResult { get => _sqlResult; private set => Set(ref _sqlResult, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Warnings { get => _warnings; private set => Set(ref _warnings, value); }
    public string Sql { get => _sql; set { if (Set(ref _sql, value)) RunSql?.Refresh(); } }
    public int Limit { get => _limit; set { if (Set(ref _limit, value)) { Page = 0; RefreshCommands(); } } }
    public int Page { get => _page; private set { if (Set(ref _page, value)) { Raise(nameof(PageLabel)); RefreshCommands(); } } }
    public string PageLabel => Text["analyticsPage"] + " " + (Page + 1);
    public AnalyticsColumnItem? SortColumn { get => _sortColumn; set => Set(ref _sortColumn, value); }
    public string SortDirection { get => _sortDirection; set => Set(ref _sortDirection, value); }
    public bool JoinEnabled { get => _joinEnabled; set { if (Set(ref _joinEnabled, value)) RefreshQueryColumns(); } }
    public string JoinKind { get => _joinKind; set => Set(ref _joinKind, value); }
    public AnalyticsColumnItem? LeftKey { get => _leftKey; set => Set(ref _leftKey, value); }
    public AnalyticsColumnItem? RightKey { get => _rightKey; set => Set(ref _rightKey, value); }

    public AsyncCommand Refresh { get; }
    public AsyncCommand ChooseImport { get; }
    public AsyncCommand PreviewImport { get; }
    public AsyncCommand CommitImport { get; }
    public RelayCommand DiscardImport { get; }
    public AsyncCommand Reimport { get; }
    public AsyncCommand RunQuery { get; }
    public AsyncCommand RunStatistics { get; }
    public AsyncCommand RunSql { get; }
    public AsyncCommand ExportSqlite { get; }
    public AsyncCommand ExportCsv { get; }
    public AsyncCommand RemoveDataset { get; }
    public AsyncCommand NextPage { get; }
    public AsyncCommand PreviousPage { get; }
    public RelayCommand AddFilter { get; }
    public RelayCommand RemoveFilter { get; }
    public RelayCommand AddMetric { get; }
    public RelayCommand RemoveMetric { get; }
    public RelayCommand Stop { get; }
    private IEnumerable<AsyncCommand> Commands() => new[] { Refresh, ChooseImport, PreviewImport, CommitImport, Reimport, RunQuery, RunStatistics, RunSql, ExportSqlite, ExportCsv, RemoveDataset, NextPage, PreviousPage }.Where(command => command is not null)!;
    private void RefreshCommands() { foreach (var command in Commands()) command.Refresh(); AddFilter?.Refresh(); AddMetric?.Refresh(); }
    private AsyncCommand Work(Func<CancellationToken, Task> operation, Func<bool>? available = null) => new(async (_, ct) => { IsWorking = true; try { await operation(ct); } finally { IsWorking = false; } }, _ => !IsWorking && (available?.Invoke() ?? true), Shell.ShowError);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var selectedId = SelectedDataset?.Id; var items = (await CallAsync("analytics.catalog", cancellationToken: ct)).Objects().Select(AnalyticsDatasetItem.From).ToArray();
        _refreshing = true; try { Datasets.ReplaceWith(items); SelectedDataset = Datasets.FirstOrDefault(x => x.Id == selectedId) ?? Datasets.FirstOrDefault(); } finally { _refreshing = false; }
        Raise(nameof(JoinChoices)); Raise(nameof(SelectedSummary));
        RefreshUnionChoices();
    }
    private async Task LoadSelectionSafelyAsync(AnalyticsDatasetItem? dataset, int version)
    {
        try { await LoadDataAsync(dataset, version, CancellationToken.None); } catch (Exception error) { if (version == _selectionVersion) Shell.ShowError(error); }
    }
    private async Task LoadDataAsync(AnalyticsDatasetItem? dataset, int version, CancellationToken ct)
    {
        if (dataset?.Status != "ready") return;
        var result = await CallAsync("analytics.dataset", new() { ["datasetId"] = dataset.Id, ["expectedGeneration"] = dataset.Generation, ["limit"] = Limit, ["offset"] = Page * Limit }, ct);
        if (version != _selectionVersion) return; Data = AnalyticsTable.From(result, "sample"); Warnings = string.Join('\n', result?["warnings"].Strings() ?? []); RefreshCommands();
    }
    private async Task PreviewAsync(CancellationToken ct)
    {
        var args = new JsonObject { ["path"] = ImportPath, ["sheet"] = Sheet, ["delimiter"] = Delimiter, ["headerRow"] = HeaderRow, ["firstDataRow"] = FirstDataRow, ["culture"] = Culture };
        var preview = (await CallAsync("analytics.previewImport", args, ct))!.AsObject();
        ClearPreview(); _preview = preview; DatasetName = preview.Text("name"); Sheet = preview.Text("sheet"); Sheets.ReplaceWith(preview["sheets"].Strings());
        ImportColumns.ReplaceWith(preview["columns"].Objects().Select(item => new AnalyticsColumnDraft(AnalyticsColumnItem.From(item))));
        foreach (var column in ImportColumns) column.PropertyChanged += ReviewChanged;
        PreviewTable = AnalyticsTable.From(preview, "sample"); Grain = ""; Reviewed = false; Status = Text["analyticsReviewRequired"];
        _previewStale = false; Raise(nameof(HasPreview)); Raise(nameof(CanReview)); Raise(nameof(PreviewSummary)); CommitImport.Refresh();
    }
    private void ReviewChanged(object? sender, PropertyChangedEventArgs args) { Reviewed = false; CommitImport.Refresh(); }
    private void ClearPreview()
    {
        foreach (var column in ImportColumns) column.PropertyChanged -= ReviewChanged;
        _preview = null; _previewStale = false; ImportColumns.Clear(); PreviewTable = AnalyticsTable.Empty; Reviewed = false; Raise(nameof(HasPreview)); Raise(nameof(CanReview)); Raise(nameof(PreviewSummary)); CommitImport.Refresh();
    }
    private void InvalidatePreview() { Reviewed = false; if (_preview is not null) _previewStale = true; Raise(nameof(CanReview)); Raise(nameof(PreviewSummary)); CommitImport.Refresh(); }
    private async Task CommitAsync(CancellationToken ct)
    {
        if (!CanReview || _preview is not { } preview) return;
        var args = new JsonObject
        {
            ["previewId"] = preview.Text("previewId"), ["sourceHash"] = preview.Text("sourceHash"), ["reviewed"] = Reviewed, ["grain"] = Grain, ["name"] = DatasetName, ["culture"] = Culture, ["invalidValues"] = InvalidValues,
            ["columns"] = new JsonArray(ImportColumns.Select(column => (JsonNode)column.ToJson()).ToArray()), ["key"] = ImportColumns.Where(column => column.Include && column.IsKey).Select(column => column.Id).ToJsonArray(),
            ["replaceDatasetId"] = preview["existingDatasetId"]?.DeepClone(), ["expectedGeneration"] = preview["existingGeneration"]?.DeepClone()
        };
        var result = await CallAsync("analytics.commitImport", args, ct); ClearPreview(); await LoadAsync(ct); SelectedDataset = Datasets.FirstOrDefault(dataset => dataset.Id == result.Text("id")); Status = Text["analyticsImported"];
    }
    private AnalyticsColumnItem[] AllQueryColumns() => DataColumns.Concat(JoinEnabled ? JoinColumns.Select(column => column with { Id = "r." + column.Id, Name = JoinDataset!.Name + " · " + column.Name }) : []).ToArray();
    private void RefreshQueryColumns()
    {
        var prior = Columns.ToDictionary(column => column.Column.Id); Columns.ReplaceWith(AllQueryColumns().Select(column => prior.TryGetValue(column.Id, out var choice) ? choice : new AnalyticsColumnChoice(column)));
        Filters.Clear(); Metrics.Clear();
    }
    private void RefreshUnionChoices()
    {
        var included = UnionDatasets.Where(choice => choice.Include).Select(choice => choice.Dataset.Id).ToHashSet();
        UnionDatasets.ReplaceWith(Datasets.Where(dataset => dataset.Id != SelectedDataset?.Id && dataset.Status == "ready").Select(dataset => new AnalyticsDatasetChoice(dataset) { Include = included.Contains(dataset.Id) }));
    }
    private JsonArray BaseIds() => new(new[] { SelectedDataset?.Id }.Concat(UnionDatasets.Where(choice => choice.Include).Select(choice => choice.Dataset.Id)).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
    private JsonArray SelectedIds() { var ids = BaseIds(); if (JoinEnabled && JoinDataset is not null && !ids.Any(id => id?.GetValue<string>() == JoinDataset.Id)) ids.Add(JoinDataset.Id); return ids; }
    private JsonObject Generations() => new(Datasets.Select(dataset => new KeyValuePair<string, JsonNode?>(dataset.Id, JsonValue.Create(dataset.Generation))));
    private JsonObject RelationArguments()
    {
        if (SelectedDataset is not { } dataset) throw new InvalidOperationException(Text["analyticsChooseDataset"]);
        var args = new JsonObject { ["datasetIds"] = BaseIds(), ["expectedGenerations"] = Generations(), ["filters"] = new JsonArray(Filters.Select(filter => (JsonNode)filter.ToJson()).ToArray()) };
        if (JoinEnabled)
        {
            if (JoinDataset is null || LeftKey is null || RightKey is null) throw new InvalidOperationException(Text["analyticsJoinRequired"]);
            args["join"] = new JsonObject { ["datasetId"] = JoinDataset.Id, ["leftKeys"] = new JsonArray(LeftKey.Id), ["rightKeys"] = new JsonArray(RightKey.Id), ["kind"] = JoinKind };
        }
        return args;
    }
    private JsonObject QueryArguments()
    {
        var args = RelationArguments(); args["select"] = Columns.Where(column => column.Include).Select(column => column.Column.Id).ToJsonArray();
        args["groupBy"] = Columns.Where(column => column.Group).Select(column => column.Column.Id).ToJsonArray(); args["metrics"] = new JsonArray(Metrics.Select(metric => (JsonNode)metric.ToJson()).ToArray());
        if (SortColumn is not null) args["orderBy"] = new JsonArray(new JsonObject { ["column"] = SortColumn.Id, ["direction"] = SortDirection });
        args["limit"] = Limit; return args;
    }
    private async Task ExportAsync(string extension, CancellationToken ct)
    {
        if (SelectedDataset is not { } dataset) return;
        var path = await Dialogs.SaveFileAsync(new(Text["analyticsExport"], "analysis." + extension, Filters: [new(extension == "csv" ? "CSV" : "SQLite", [extension])]), ct); if (path is null) return;
        var receipt = await CallAsync("analytics.export", new() { ["datasetIds"] = extension == "csv" ? new JsonArray(dataset.Id) : SelectedIds(), ["expectedGenerations"] = Generations(), ["path"] = path }, ct);
        Status = Text["analyticsExported"] + " " + receipt.Text("path");
    }
}
