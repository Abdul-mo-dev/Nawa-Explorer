using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native reviewed-table workflow. Sources, queries and import policy have distinct homes.</summary>
public sealed class AnalyticsView : UserControl
{
    private readonly AnalyticsViewModel _vm;
    public AnalyticsView(AnalyticsViewModel vm)
    {
        _vm = vm; DataContext = vm;
        var catalog = new ListBox { MinWidth = 190, MaxWidth = 250, HorizontalAlignment = HorizontalAlignment.Stretch, ItemTemplate = new FuncDataTemplate<AnalyticsDatasetItem>((item, _) => item is null ? new Border() : DatasetRow(item)) };
        catalog.Bind(ItemsControl.ItemsSourceProperty, new Binding("Datasets")); catalog.Bind(SelectingItemsControl.SelectedItemProperty, new Binding("SelectedDataset") { Mode = BindingMode.TwoWay });
        catalog.Bind(IsEnabledProperty, new Binding("IsWorking") { Converter = NativeUi.Invert }); AutomationProperties.SetName(catalog, vm.Text["analyticsCatalog"]);
        var sourcePanel = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 10 }; sourcePanel.Children.Add(NativeUi.Key(vm.Text, "analyticsCatalog", "label")); Grid.SetRow(catalog, 1); sourcePanel.Children.Add(catalog);
        var tabs = new TabControl
        {
            ItemsSource = new[]
            {
                Tab("analyticsData", DataPage()), Tab("analyticsQuery", QueryPage()), Tab("analyticsStatistics", StatisticsPage()), Tab("analyticsSql", SqlPage()), Tab("analyticsImport", ImportPage())
            }
        };
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.HasPreview) && vm.HasPreview) tabs.SelectedIndex = 4; };
        var summary = NativeUi.Bound("SelectedSummary", "muted"); summary.FontSize = 12; summary.MaxHeight = 78; summary.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(summary, NativeUi.Bound("SelectedSummary"));
        var current = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10 }; current.Children.Add(summary); Grid.SetRow(tabs, 1); current.Children.Add(tabs);
        var status = NativeUi.Stack(NativeUi.Bound("Status", "muted"), new Expander { Header = NativeUi.Key(vm.Text, "analyticsWarnings"), Content = new SelectableTextBlock { [!TextBlock.TextProperty] = new Binding("Warnings"), TextWrapping = TextWrapping.Wrap, MaxHeight = 150 } });
        status.Spacing = 3; Grid.SetRow(status, 2); current.Children.Add(status);
        var body = new Grid { ColumnDefinitions = new("210,*"), ColumnSpacing = 18 }; body.Children.Add(sourcePanel); Grid.SetColumn(current, 1); body.Children.Add(current);
        var stop = NativeUi.Action(vm.Text, "stop", vm.Stop, icon: "stop"); NativeUi.Visible(stop, "IsWorking");
        var actions = NativeUi.Row(NativeUi.Action(vm.Text, "analyticsImport", vm.ChooseImport, css: "primary", icon: "plus"), NativeUi.IconButton(vm.Text, "refresh", "refresh", vm.Refresh), stop);
        Content = NativeUi.Page(vm.Text, "analytics", "analyticsHint", body, actions);
    }
    private TabItem Tab(string key, Control content) => new() { Header = NativeUi.Key(_vm.Text, key), Content = content, Padding = new(10, 7) };
    private Control DatasetRow(AnalyticsDatasetItem item)
    {
        var name = new TextBlock { Text = item.Name, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap };
        var detail = new TextBlock { Text = item.Rows.ToString("N0") + " · " + _vm.Text[item.Status == "ready" ? "ready" : item.Status == "changed" ? "analyticsChanged" : "notAvailable"], FontSize = 11, TextWrapping = TextWrapping.Wrap }; detail.Classes.Add("muted");
        var row = NativeUi.Stack(name, detail); row.Spacing = 4; row.Margin = new(2, 7); ToolTip.SetTip(row, item.Path); return row;
    }
    private Control DataPage()
    {
        var actions = NativeUi.Wrap(NativeUi.Action(_vm.Text, "analyticsReimport", _vm.Reimport, icon: "refresh"), NativeUi.Action(_vm.Text, "analyticsExportCsv", _vm.ExportCsv, icon: "download"), NativeUi.Action(_vm.Text, "analyticsExportSqlite", _vm.ExportSqlite, icon: "database"), NativeUi.IconButton(_vm.Text, "analyticsRemove", "trash", _vm.RemoveDataset));
        var footer = NativeUi.Row(NativeUi.Action(_vm.Text, "previous", _vm.PreviousPage), NativeUi.Bound("PageLabel"), NativeUi.Action(_vm.Text, "next", _vm.NextPage), NativeUi.Field(_vm.Text, "analyticsLimit", NativeUi.Number("Limit", 1, 2000)));
        return Vertical(actions, Table("Data"), footer);
    }
    private Control ImportPage()
    {
        var source = NativeUi.Stack(
            NativeUi.Field(_vm.Text, "analyticsSourcePath", NativeUi.Input("ImportPath")),
            NativeUi.Wrap(NativeUi.Field(_vm.Text, "analyticsSheet", NativeUi.Items("Sheets", "Sheet", ".")), NativeUi.Field(_vm.Text, "analyticsDelimiter", NativeUi.Options(_vm.Text, "Delimiter", ["auto", ",", "\t", ";", "|"], ["analyticsAutomatic", "analyticsComma", "analyticsTab", "analyticsSemicolon", "analyticsPipe"])), NativeUi.Field(_vm.Text, "analyticsHeaderRow", NativeUi.Number("HeaderRow", 0, 100000)), NativeUi.Field(_vm.Text, "analyticsFirstDataRow", NativeUi.Number("FirstDataRow", 1, 100001))),
            NativeUi.Action(_vm.Text, "analyticsPreview", _vm.PreviewImport, icon: "search"));
        source.Bind(IsEnabledProperty, new Binding("IsWorking") { Converter = NativeUi.Invert });
        var columns = NativeUi.Repeater<AnalyticsColumnDraft>("ImportColumns", draft =>
        {
            var type = NativeUi.Options(_vm.Text, "Type", ["text", "integer", "decimal", "real", "boolean", "date", "datetime"], ["analyticsTypeText", "analyticsTypeInteger", "analyticsTypeDecimal", "analyticsTypeReal", "analyticsTypeBoolean", "analyticsTypeDate", "analyticsTypeDateTime"]); type.MinWidth = 120;
            var row = new Grid { DataContext = draft, ColumnDefinitions = new("70,*,140,100,65"), ColumnSpacing = 6, Margin = new(0, 3) };
            Add(row, NativeUi.Check(_vm.Text, "analyticsInclude", "Include"), 0); Add(row, NativeUi.Input("Name"), 1); Add(row, type, 2); Add(row, NativeUi.Input("Unit"), 3); Add(row, NativeUi.Check(_vm.Text, "analyticsKey", "IsKey"), 4); return row;
        });
        var headers = new Grid { ColumnDefinitions = new("70,*,140,100,65"), ColumnSpacing = 6 };
        var keys = new[] { "analyticsInclude", "analyticsColumnName", "analyticsColumnType", "analyticsUnit", "analyticsKey" }; for (var i = 0; i < keys.Length; i++) Add(headers, NativeUi.Key(_vm.Text, keys[i], "label"), i);
        var reviewCheck = NativeUi.Check(_vm.Text, "analyticsReviewed", "Reviewed"); reviewCheck.Bind(IsEnabledProperty, new Binding("CanReview"));
        var review = NativeUi.Stack(NativeUi.Bound("PreviewSummary", "muted"), NativeUi.Field(_vm.Text, "analyticsName", NativeUi.Input("DatasetName")),
            NativeUi.Field(_vm.Text, "analyticsGrain", NativeUi.Input("Grain"), "analyticsGrainHint"),
            NativeUi.Wrap(NativeUi.Field(_vm.Text, "analyticsCulture", NativeUi.Input("Culture")), NativeUi.Field(_vm.Text, "analyticsInvalidValues", NativeUi.Options(_vm.Text, "InvalidValues", ["reject", "null"], ["analyticsRejectInvalid", "analyticsNullInvalid"]))),
            headers, columns, NativeUi.Key(_vm.Text, "analyticsKeyHint", "muted"), reviewCheck,
            NativeUi.Wrap(NativeUi.Action(_vm.Text, "analyticsCommit", _vm.CommitImport, css: "primary", icon: "check"), NativeUi.Action(_vm.Text, "analyticsDiscard", _vm.DiscardImport)), NativeUi.Key(_vm.Text, "analyticsSample", "label"), Table("PreviewTable", 230));
        review.Bind(IsEnabledProperty, new Binding("IsWorking") { Converter = NativeUi.Invert }); NativeUi.Visible(review, "HasPreview");
        var content = NativeUi.Stack(source, review); content.Margin = new(4, 14); return NativeUi.Scroll(content);
    }
    private Control QueryPage()
    {
        var union = NativeUi.Repeater<AnalyticsDatasetChoice>("UnionDatasets", choice => { var check = new CheckBox { DataContext = choice, Content = choice.Name }; check.Bind(ToggleButton.IsCheckedProperty, new Binding("Include") { Mode = BindingMode.TwoWay }); return check; });
        var join = NativeUi.Stack(NativeUi.Check(_vm.Text, "analyticsJoin", "JoinEnabled"), NativeUi.Wrap(
            NativeUi.Field(_vm.Text, "analyticsJoinDataset", NativeUi.Items("JoinChoices", "JoinDataset", "Name")),
            NativeUi.Field(_vm.Text, "analyticsLeftKey", NativeUi.Items("DataColumns", "LeftKey", "Name")),
            NativeUi.Field(_vm.Text, "analyticsRightKey", NativeUi.Items("JoinColumns", "RightKey", "Name")),
            NativeUi.Options(_vm.Text, "JoinKind", ["left", "inner"], ["analyticsLeftJoin", "analyticsInnerJoin"])));
        var projections = NativeUi.Repeater<AnalyticsColumnChoice>("Columns", column =>
        {
            var row = new Grid { DataContext = column, ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 12, Margin = new(0, 3) }; row.Children.Add(NativeUi.Bound("Name")); Add(row, NativeUi.Check(_vm.Text, "analyticsInclude", "Include"), 1); Add(row, NativeUi.Check(_vm.Text, "analyticsGroupBy", "Group"), 2); return row;
        });
        var filters = NativeUi.Repeater<AnalyticsFilterDraft>("Filters", filter =>
        {
            var row = NativeUi.Wrap(NativeUi.Items("Columns", "Column", "Name"), NativeUi.Options(_vm.Text, "Operation", ["eq", "ne", "gt", "gte", "lt", "lte", "contains", "isNull", "notNull"], ["analyticsEqual", "analyticsNotEqual", "analyticsGreater", "analyticsGreaterEqual", "analyticsLess", "analyticsLessEqual", "analyticsContains", "analyticsIsNull", "analyticsNotNull"]), NativeUi.Input("Value"), NativeUi.IconButton(_vm.Text, "remove", "minus", _vm.RemoveFilter, filter)); row.DataContext = filter; return row;
        });
        var metrics = NativeUi.Repeater<AnalyticsMetricDraft>("Metrics", metric =>
        {
            var alias = NativeUi.Input("Name"); NativeUi.Placeholder(alias, _vm.Text, "analyticsMetricName");
            var row = NativeUi.Wrap(NativeUi.Items("Columns", "Column", "Name"), NativeUi.Options(_vm.Text, "Operation", ["count", "countDistinct", "sum", "avg", "min", "max", "median", "stddev", "variance"], ["analyticsCount", "analyticsCountDistinct", "analyticsSum", "analyticsAverage", "analyticsMinimum", "analyticsMaximum", "analyticsMedian", "analyticsStddev", "analyticsVariance"]), alias, NativeUi.IconButton(_vm.Text, "remove", "minus", _vm.RemoveMetric, metric)); row.DataContext = metric; return row;
        });
        var builder = NativeUi.Stack(
            new Expander { Header = NativeUi.Key(_vm.Text, "analyticsCombine"), Content = NativeUi.Stack(NativeUi.Key(_vm.Text, "analyticsCombineHint", "muted"), union, join) },
            new Expander { Header = NativeUi.Key(_vm.Text, "analyticsSelectColumns"), Content = projections },
            NativeUi.Row(NativeUi.Key(_vm.Text, "analyticsFilters", "label"), NativeUi.Action(_vm.Text, "analyticsAddFilter", _vm.AddFilter, icon: "plus")), filters,
            NativeUi.Row(NativeUi.Key(_vm.Text, "analyticsMetrics", "label"), NativeUi.Action(_vm.Text, "analyticsAddMetric", _vm.AddMetric, icon: "plus")), metrics,
            NativeUi.Wrap(NativeUi.Field(_vm.Text, "analyticsSort", NativeUi.Items("DataColumns", "SortColumn", "Name")), NativeUi.Options(_vm.Text, "SortDirection", ["asc", "desc"], ["analyticsAscending", "analyticsDescending"]), NativeUi.Field(_vm.Text, "analyticsLimit", NativeUi.Number("Limit", 1, 2000)), NativeUi.Action(_vm.Text, "analyticsRunQuery", _vm.RunQuery, css: "primary", icon: "search")));
        builder.Bind(IsEnabledProperty, new Binding("IsWorking") { Converter = NativeUi.Invert });
        var scroll = NativeUi.Scroll(builder); scroll.MaxHeight = 330; scroll.Margin = new(4, 12);
        return Vertical(scroll, Table("QueryResult"));
    }
    private Control StatisticsPage()
    {
        var cards = NativeUi.Repeater<AnalyticsStatisticItem>("Statistics", statistic =>
        {
            var heading = new TextBlock { Text = statistic.Name + (statistic.Unit.Length > 0 ? " · " + statistic.Unit : ""), FontWeight = FontWeight.SemiBold };
            var fields = NativeUi.Wrap(Statistic("analyticsCount", statistic.Count.ToString()), Statistic("analyticsMissing", statistic.Missing.ToString()), Statistic("analyticsMinimum", statistic.Minimum), Statistic("analyticsMaximum", statistic.Maximum), Statistic("analyticsSum", statistic.Sum), Statistic("analyticsAverage", statistic.Average), Statistic("analyticsMedian", statistic.Median), Statistic("analyticsStddev", statistic.StandardDeviation));
            var panel = NativeUi.Stack(heading, fields);
            if (statistic.Histogram.Length > 0)
            {
                var chart = new AnalyticsHistogram(statistic.Histogram) { Height = 100, MinWidth = 180 }; AutomationProperties.SetName(chart, _vm.Text["analyticsHistogram"]); panel.Children.Add(chart);
                panel.Children.Add(new TextBlock { Text = statistic.Histogram[0].From.ToString("G6") + " — " + statistic.Histogram[^1].To.ToString("G6"), FontSize = 11 });
            }
            var card = NativeUi.Card(panel); card.Margin = new(0, 0, 0, 10); return card;
        });
        return Vertical(NativeUi.Stack(NativeUi.Key(_vm.Text, "analyticsStatisticsHint", "muted"), NativeUi.Action(_vm.Text, "analyticsRunStatistics", _vm.RunStatistics, css: "primary", icon: "database")), NativeUi.Scroll(cards));
    }
    private Control Statistic(string key, string value) { var content = NativeUi.Stack(NativeUi.Key(_vm.Text, key, "muted"), new TextBlock { Text = value.Length == 0 ? "—" : value, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap }); content.Spacing = 3; content.MinWidth = 95; return content; }
    private Control SqlPage()
    {
        var input = NativeUi.Input("Sql", true); input.MinHeight = 95; input.MaxHeight = 200; input.FontFamily = FontFamily.Parse("Cascadia Code,Consolas,monospace"); input.Bind(IsEnabledProperty, new Binding("IsWorking") { Converter = NativeUi.Invert });
        var editor = NativeUi.Stack(NativeUi.Key(_vm.Text, "analyticsSqlHint", "muted"), input, NativeUi.Action(_vm.Text, "analyticsRunSql", _vm.RunSql, css: "primary", icon: "search")); editor.Margin = new(4, 12);
        return Vertical(editor, Table("SqlResult"));
    }
    private static AnalyticsGrid Table(string path, double? height = null) { var table = new AnalyticsGrid(); table.Bind(AnalyticsGrid.TableProperty, new Binding(path)); if (height is not null) table.Height = height.Value; return table; }
    private static Control Vertical(Control top, Control middle, Control? bottom = null)
    {
        var grid = new Grid { RowDefinitions = new(bottom is null ? "Auto,*" : "Auto,*,Auto"), RowSpacing = 10, Margin = new(0, 8, 0, 0) }; grid.Children.Add(top); Grid.SetRow(middle, 1); grid.Children.Add(middle); if (bottom is not null) { Grid.SetRow(bottom, 2); grid.Children.Add(bottom); } return grid;
    }
    private static void Add(Grid grid, Control child, int column) { Grid.SetColumn(child, column); grid.Children.Add(child); }
}

/// <summary>Virtualized native readonly table with a shared horizontally scrolling header.</summary>
public sealed class AnalyticsGrid : UserControl
{
    public static readonly StyledProperty<AnalyticsTable> TableProperty = AvaloniaProperty.Register<AnalyticsGrid, AnalyticsTable>(nameof(Table), AnalyticsTable.Empty);
    public AnalyticsTable Table { get => GetValue(TableProperty); set => SetValue(TableProperty, value); }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) { base.OnPropertyChanged(change); if (change.Property == TableProperty) RenderTable(); }
    private void RenderTable()
    {
        var table = Table; if (table.Headers.Length == 0) { Content = new Border(); return; }
        const double width = 168;
        Control Row(string[] cells, bool header)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = header ? 36 : 32 };
            for (var i = 0; i < table.Headers.Length; i++)
            {
                var value = i < cells.Length ? cells[i] : ""; var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal };
                var cell = new Border { Width = width, Padding = new(8, 5), Child = text, BorderThickness = new(0, 0, 1, 1), BorderBrush = new SolidColorBrush(Color.FromArgb(28, 128, 128, 128)) };
                ToolTip.SetTip(cell, new TextBlock { Text = value, MaxWidth = 500, MaxHeight = 250, TextWrapping = TextWrapping.Wrap }); row.Children.Add(cell);
            }
            return row;
        }
        var rows = new ListBox { ItemsSource = table.Rows, BorderThickness = new(0), Padding = new(0), ItemTemplate = new FuncDataTemplate<string[]>((values, _) => Row(values ?? [], false)) };
        var grid = new Grid { RowDefinitions = new("Auto,*"), Width = width * table.Headers.Length }; grid.Children.Add(Row(table.Headers, true)); Grid.SetRow(rows, 1); grid.Children.Add(rows);
        Content = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}

internal sealed class AnalyticsHistogram((double From, double To, int Count)[] bins) : Control
{
    public override void Render(DrawingContext context)
    {
        base.Render(context); if (bins.Length == 0 || Bounds.Width <= 0) return;
        var max = Math.Max(1, bins.Max(bin => bin.Count)); var step = Bounds.Width / bins.Length; var brush = new SolidColorBrush(Color.Parse("#557CA9"));
        for (var i = 0; i < bins.Length; i++) { var height = (Bounds.Height - 3) * bins[i].Count / max; context.FillRectangle(brush, new Rect(i * step + 1, Bounds.Height - height, Math.Max(1, step - 2), height)); }
    }
}
