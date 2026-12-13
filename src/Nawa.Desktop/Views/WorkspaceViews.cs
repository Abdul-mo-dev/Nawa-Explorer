using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed class FilesView : UserControl
{
    private readonly FilesViewModel _vm;
    public FilesView(FilesViewModel vm, RelayCommand? closePanel = null)
    {
        _vm = vm; DataContext = vm;
        var body = new Grid { RowDefinitions = new("58,Auto,*,28") };
        var header = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(18, 8, 10, 8), ColumnSpacing = 4 };
        header.Children.Add(NativeUi.Key(vm.Text, "files", "label"));
        var indexMenu = NativeUi.IconButton(vm.Text, "knowledgeIndexActions", "library", vm.Knowledge.Index);
        indexMenu.Command = null;
        indexMenu.Flyout = new Flyout { Content = NativeUi.Stack(NativeUi.Action(vm.Text, "indexWorkspace", vm.Knowledge.Index), NativeUi.Action(vm.Text, "knowledgeChooseFiles", vm.Knowledge.IndexFiles)) };
        var actions = NativeUi.Row(
            NativeUi.IconButton(vm.Text, "addFolder", "folder-plus", vm.BrowseFolder),
            indexMenu,
            NativeUi.IconButton(vm.Text, "recentFiles", "history", vm.ShowRecent),
            NativeUi.IconButton(vm.Text, "starredFiles", "star", vm.ShowStarred));
        actions.Spacing = 2;
        if (closePanel is not null) actions.Children.Add(NativeUi.IconButton(vm.Text, "closePanel", "close", closePanel, size: 16));
        Grid.SetColumn(actions, 1); header.Children.Add(actions); body.Children.Add(header);
        var filterRow = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(12, 0, 10, 10), ColumnSpacing = 3 };
        var filter = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 2 };
        filter.Children.Add(NativeUi.IconButton(vm.Text, "searchFiles", "search", vm.Search, size: 15));
        var query = NativeUi.Input("SearchQuery"); query.MinWidth = 0; query.MinHeight = 30; query.BorderThickness = new(0); query.Background = Brushes.Transparent; query.Padding = new(0, 6); NativeUi.Placeholder(query, vm.Text, "filterFiles");
        query.KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Enter), Command = vm.Search }); Grid.SetColumn(query, 1); filter.Children.Add(query);
        var clear = NativeUi.IconButton(vm.Text, "close", "close", vm.ClearFilter, size: 12); NativeUi.Visible(clear, "HasQuery"); Grid.SetColumn(clear, 2); filter.Children.Add(clear);
        var filterBorder = new Border { Child = filter, CornerRadius = new(8), BorderThickness = new(1) }; filterBorder.Classes.Add("file-filter"); filterRow.Children.Add(filterBorder);
        var more = NativeUi.IconButton(vm.Text, "fileActions", "more", new RelayCommand(() => { })); more.Flyout = new Flyout { Content = FileActions() }; Grid.SetColumn(more, 1); filterRow.Children.Add(more); Grid.SetRow(filterRow, 1); body.Children.Add(filterRow);

        var navigation = new Grid(); Grid.SetRow(navigation, 2); body.Children.Add(navigation);
        var ornament = NativeUi.Pattern(); ornament.Bind(NawaPattern.PatternProperty, new Binding("Pattern")); ornament.Width = 250; ornament.Height = 210; ornament.HorizontalAlignment = HorizontalAlignment.Right; ornament.VerticalAlignment = VerticalAlignment.Bottom; ornament.IsHitTestVisible = false; ornament.Opacity = 0.12;
        navigation.Children.Add(ornament);
        var tree = new ItemsControl { ItemsSource = vm.TreeRoots, ItemTemplate = new FuncDataTemplate<FileTreeNode>((node, _) => node is null ? new Border() : TreeRow(node)) };
        var treeScroll = NativeUi.Scroll(tree); treeScroll.Margin = new(9, 0); NativeUi.Visible(treeScroll, "IsTree"); navigation.Children.Add(treeScroll);
        void UpdatePattern()
        {
            // Extent can be stretched to the viewport even for a short tree.
            // Desired content height measures the actual rows, so the ornament
            // occupies only the remaining blank area and never sits behind them.
            var free = Math.Max(0, treeScroll.Viewport.Height - tree.DesiredSize.Height - 12);
            ornament.Height = Math.Min(210, free);
            ornament.IsVisible = vm.IsTree && free > 140;
        }
        treeScroll.PropertyChanged += (_, e) => { if (e.Property == ScrollViewer.ViewportProperty || e.Property == ScrollViewer.ExtentProperty) UpdatePattern(); };
        tree.LayoutUpdated += (_, _) => UpdatePattern();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FilesViewModel.IsTree)) UpdatePattern(); };
        var collections = new Grid { RowDefinitions = new("Auto,*") };
        var collectionHeader = NativeUi.Row(NativeUi.IconButton(vm.Text, "files", "back", vm.ShowTree, size: 15), NativeUi.Bound("CollectionLabel", "label")); collectionHeader.Margin = new(10, 0, 10, 8); collections.Children.Add(collectionHeader);
        var entries = NativeUi.Repeater<FileItem>("Entries", entry => CollectionRow(entry)); var list = NativeUi.Scroll(entries); list.Margin = new(9, 0); Grid.SetRow(list, 1); collections.Children.Add(list); NativeUi.Visible(collections, "IsTree", true); navigation.Children.Add(collections);
        var empty = NativeUi.Key(vm.Text, "chooseWorkspace", "muted"); empty.Margin = new(18, 16); empty.FontSize = 12;
        void UpdateEmpty() => empty.IsVisible = vm.IsTree && vm.TreeRoots.Count == 0;
        vm.TreeRoots.CollectionChanged += (_, _) => UpdateEmpty(); vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FilesViewModel.IsTree)) UpdateEmpty(); }; UpdateEmpty(); navigation.Children.Add(empty);
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(12, 0, 8, 0) };
        var location = NativeUi.Bound("CurrentPath", "muted"); location.TextWrapping = TextWrapping.NoWrap; location.TextTrimming = TextTrimming.CharacterEllipsis; location.FontSize = 10; ToolTip.SetTip(location, NativeUi.Bound("CurrentPath")); footer.Children.Add(location);
        var refresh = NativeUi.IconButton(vm.Text, "refresh", "refresh", vm.Refresh, size: 13); refresh.Width = 24; refresh.Height = 24; refresh.MinHeight = 24; Grid.SetColumn(refresh, 1); footer.Children.Add(refresh);
        var footerBorder = new Border { Child = footer, BorderThickness = new(0, 1, 0, 0) }; footerBorder.Classes.Add("file-footer"); Grid.SetRow(footerBorder, 3); body.Children.Add(footerBorder);
        Content = body;
    }
    private Control TreeRow(FileTreeNode node)
    {
        var row = new Grid { DataContext = node, ColumnDefinitions = new("20,20,*,28"), MinHeight = 32 };
        var disclosure = NativeUi.IconButton(_vm.Text, "open", "chevron-right", _vm.ToggleNode, node, "tree-disclosure", 11); disclosure.Width = 20; disclosure.Padding = new(4); disclosure.MinHeight = 28;
        disclosure.Bind(ContentControl.ContentProperty, new Binding("IsExpanded") { Converter = new FuncValueConverter<bool, Control>(value => NativeUi.Icon(value ? "chevron-down" : "chevron-right", 11)) }); NativeUi.Visible(disclosure, "HasChildren"); row.Children.Add(disclosure);
        if (!node.IsDirectory)
        {
            var source = new CheckBox { IsVisible = true, MinWidth = 16, MinHeight = 24, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Padding = new(0) };
            source.Classes.Add("file-source-check"); source.Bind(ToggleButton.IsCheckedProperty, new Binding("IsIncluded") { Mode = BindingMode.TwoWay }); source.Bind(AutomationProperties.NameProperty, NativeUi.Localize(_vm.Text, "includeFileInNextMessage")); ToolTip.SetTip(source, NativeUi.Key(_vm.Text, "includeFileInNextMessage")); Grid.SetColumn(source, 1); row.Children.Add(source);
        }
        var title = NativeUi.Bound("Name"); title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.FontSize = 12;
        var label = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 6 }; label.Children.Add(NativeUi.Icon(node.IsDirectory ? "folder-color" : node.Item.Kind, 17)); Grid.SetColumn(title, 1); label.Children.Add(title);
        var select = new Button { Content = label, Command = _vm.SelectNode, CommandParameter = node, MinHeight = 32, Padding = new(0, 3), HorizontalAlignment = HorizontalAlignment.Stretch }; select.Classes.Add("tree-row"); ToolTip.SetTip(select, node.Path); Grid.SetColumn(select, 2); row.Children.Add(select);
        System.ComponentModel.PropertyChangedEventHandler selectionChanged = (_, e) => { if (e.PropertyName == nameof(FileTreeNode.IsSelected)) select.Classes.Set("active", node.IsSelected); };
        select.Classes.Set("active", node.IsSelected);
        select.AttachedToVisualTree += (_, _) => { select.Classes.Set("active", node.IsSelected); node.PropertyChanged += selectionChanged; };
        select.DetachedFromVisualTree += (_, _) => node.PropertyChanged -= selectionChanged;
        if (node.IsDirectory) select.DoubleTapped += (_, _) => _vm.ToggleNode.Execute(node);
        if (node.IsWorkspace)
        {
            var remove = NativeUi.IconButton(_vm.Text, "removeFolder", "minus", _vm.RemoveWorkspace, node.Workspace, size: 13); remove.Width = 28; remove.Padding = new(6); Grid.SetColumn(remove, 3); row.Children.Add(remove);
        }
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = NativeUi.Key(_vm.Text, "open"), Icon = NativeUi.Icon("external"), Command = _vm.Open, CommandParameter = node.Item });
        menu.Items.Add(new MenuItem { Header = NativeUi.Key(_vm.Text, "reveal"), Icon = NativeUi.Icon("folder"), Command = new RelayCommand(() => { _vm.SelectedEntry = node.Item; _vm.Reveal.Execute(null); }) });
        menu.Items.Add(new MenuItem { Header = NativeUi.Key(_vm.Text, "star"), Icon = NativeUi.Icon("star"), Command = new RelayCommand(() => { _vm.SelectedEntry = node.Item; _vm.Star.Execute(null); }) });
        if (!node.IsWorkspace)
        {
            menu.Items.Add(new MenuItem { Header = NativeUi.Key(_vm.Text, "rename"), Command = new RelayCommand(() => { _vm.SelectedEntry = node.Item; new Flyout { Content = RenameForm() }.ShowAt(select); }) });
            menu.Items.Add(new MenuItem { Header = NativeUi.Key(_vm.Text, "delete"), Icon = NativeUi.Icon("trash"), Command = new RelayCommand(() => { _vm.SelectedEntry = node.Item; _vm.Delete.Execute(null); }) });
        }
        row.ContextMenu = menu;
        var children = new ItemsControl { ItemsSource = node.Children, ItemTemplate = new FuncDataTemplate<FileTreeNode>((child, _) => child is null ? new Border() : TreeRow(child)), Margin = new(16, 0, 0, 0), DataContext = node }; NativeUi.Visible(children, "IsExpanded");
        return new StackPanel { Children = { row, children } };
    }
    private Control CollectionRow(FileItem entry)
    {
        var name = new TextBlock { Text = entry.Name, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
        var title = new Button { Content = NativeUi.Row(NativeUi.Icon(entry.IsDirectory ? "folder-color" : entry.Kind, 17), name), Command = _vm.Open, CommandParameter = entry, HorizontalAlignment = HorizontalAlignment.Stretch }; title.Classes.Add("tree-row"); ToolTip.SetTip(title, entry.Path);
        title.PointerPressed += (_, _) => _vm.SelectedEntry = entry;
        return title;
    }
    private Control RenameForm()
    {
        var panel = NativeUi.Stack(NativeUi.Key(_vm.Text, "rename", "label"), NativeUi.Input("RenameName"), NativeUi.Action(_vm.Text, "rename", _vm.Rename, css: "primary")); panel.Width = 280; panel.DataContext = _vm; return panel;
    }
    private Control FileActions()
    {
        var kind = NativeUi.Options(_vm.Text, "NewKind", _vm.CreateKinds.ToArray(), ["kindDocs", "kindSheets", "kindSlides", "kindPdf", "kindMarkdown", "kindHtml", "kindText", "kindFolder"]);
        var create = new Expander { Header = NativeUi.Key(_vm.Text, "newDocument"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(kind, NativeUi.Input("NewName"), NativeUi.Action(_vm.Text, "create", _vm.Create, css: "primary")) };
        var rename = new Expander { Header = NativeUi.Key(_vm.Text, "rename"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = RenameForm() };
        rename.Bind(IsEnabledProperty, new Binding("CanMutateSelected"));
        var location = new Expander { Header = NativeUi.Key(_vm.Text, "open"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(NativeUi.Input("CurrentPath"), NativeUi.Row(NativeUi.Action(_vm.Text, "up", _vm.Up, icon: "back"), NativeUi.Action(_vm.Text, "open", _vm.GoToPath))) };
        var panel = NativeUi.Stack(create, rename, location, new Separator(), NativeUi.Action(_vm.Text, "reveal", _vm.Reveal, css: "quiet", icon: "folder"), NativeUi.Action(_vm.Text, "star", _vm.Star, css: "quiet", icon: "star"), NativeUi.Action(_vm.Text, "delete", _vm.Delete, css: "quiet", icon: "trash"), NativeUi.Action(_vm.Text, "restore", _vm.RestoreLastDeleted, css: "quiet"));
        panel.Spacing = 4; panel.Width = 300; panel.DataContext = _vm; return panel;
    }
}

public sealed class HistoryView : UserControl
{
    public HistoryView(HistoryViewModel vm)
    {
        DataContext = vm;
        var body = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10, Margin = new(16, 10, 16, 12) };
        var queryRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        var query = NativeUi.Input("Query"); NativeUi.Placeholder(query, vm.Text, "search"); query.MinWidth = 0; queryRow.Children.Add(query);
        var modes = NativeUi.Options(vm.Text, "Mode", vm.Modes.ToArray(), ["allConversations", "generalAgent", "workspaceChat", "fileChat", "starredConversations"]); modes.Width = 136; modes.MinWidth = 100; Grid.SetColumn(modes, 1); queryRow.Children.Add(modes); body.Children.Add(queryRow);
        var entries = NativeUi.Repeater<ConversationItem>("Items", item =>
        {
            var title = new TextBlock { Text = item.Title, FontSize = 13, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var iconKind = item.Mode == "workspace" ? "folder" : item.Mode == "file" ? Nawa.Core.Workspace.WorkspaceService.Kind(item.FilePath) : "chat";
            var label = new Grid { ColumnDefinitions = new("22,*"), ColumnSpacing = 8 };
            label.Children.Add(item.Mode == "file" ? ExplorerFileIcon.Create(item.FilePath, iconKind, false, 18) : ExplorerIcon.Create(iconKind, 18)); Grid.SetColumn(title, 1); label.Children.Add(title);
            var row = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 40, ColumnSpacing = 3 };
            var open = new Button { Content = label, Command = vm.Open, CommandParameter = item, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new(8, 8) };
            open.Classes.Add("tree-row"); ToolTip.SetTip(open, vm.Details(item)); row.Children.Add(open);
            var more = NativeUi.IconButton(vm.Text, "conversationActions", "more", new RelayCommand(() => vm.Selected = item), size: 14); more.Width = 28; more.VerticalAlignment = VerticalAlignment.Center;
            var details = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }; details.Bind(TextBlock.TextProperty, new Binding("SelectedDetails"));
            var detailsMenu = new Expander { Header = NativeUi.Key(vm.Text, "conversationDetails"), Content = details, HorizontalAlignment = HorizontalAlignment.Stretch };
            var actions = NativeUi.Stack(detailsMenu, new Separator(), NativeUi.Key(vm.Text, "rename", "label"), NativeUi.Input("NewTitle"), NativeUi.Action(vm.Text, "rename", vm.Rename), new Separator(), NativeUi.Action(vm.Text, "star", vm.Star, css: "quiet", icon: "star"), NativeUi.Action(vm.Text, "delete", vm.Delete, css: "quiet", icon: "trash")); actions.DataContext = vm; actions.Width = 270; actions.Spacing = 6;
            more.Flyout = new Flyout { Content = actions }; Grid.SetColumn(more, 1); row.Children.Add(more); return row;
        });
        var list = NativeUi.Scroll(entries); Grid.SetRow(list, 1); body.Children.Add(list);
        var refresh = NativeUi.IconButton(vm.Text, "refresh", "refresh", vm.Refresh, size: 13); refresh.MinHeight = 24; refresh.Height = 24;
        var count = NativeUi.Bound("Items.Count", "muted"); count.FontSize = 10;
        var footer = new Grid { ColumnDefinitions = new("*,Auto") }; footer.Children.Add(count); Grid.SetColumn(refresh, 1); footer.Children.Add(refresh); Grid.SetRow(footer, 2); body.Children.Add(footer);
        Content = body;
    }
}

public sealed class KnowledgeView : UserControl
{
    public KnowledgeView(KnowledgeViewModel vm)
    {
        DataContext = vm;
        var body = new Grid { RowDefinitions = new("Auto,Auto,*"), RowSpacing = 12 };
        var workspaces = NativeUi.Items("Workspaces", "SelectedWorkspace", "Name"); workspaces.MaxWidth = 280; workspaces.SelectionChanged += (_, _) => vm.Refresh.Execute(null);
        var index = NativeUi.Action(vm.Text, "knowledgeIndexActions", vm.Index, css: "primary", icon: "library"); index.Command = null;
        index.Flyout = new Flyout { Content = NativeUi.Stack(NativeUi.Action(vm.Text, "indexWorkspace", vm.Index), NativeUi.Action(vm.Text, "knowledgeChooseFiles", vm.IndexFiles)) };
        var more = NativeUi.IconButton(vm.Text, "moreTools", "more", vm.RemoveIndex); more.Command = null;
        more.Flyout = new Flyout { Content = NativeUi.Stack(NativeUi.Action(vm.Text, "removeIndex", vm.RemoveIndex, icon: "trash")) };
        body.Children.Add(NativeUi.Wrap(workspaces, index, NativeUi.Action(vm.Text, "stop", vm.Stop), NativeUi.IconButton(vm.Text, "refresh", "refresh", vm.Refresh), more, NativeUi.Bound("BackendLabel", "muted")));
        var query = NativeUi.Input("Query"); NativeUi.Placeholder(query, vm.Text, "searchKnowledge"); query.MinWidth = 280; query.KeyDown += (_, e) => { if (e.Key == Key.Enter) vm.Search.Execute(null); };
        var queryRow = NativeUi.Stack(NativeUi.Wrap(query, NativeUi.Action(vm.Text, "search", vm.Search, icon: "search"), NativeUi.Check(vm.Text, "knowledgeSearchSelected", "SearchSelected")), NativeUi.Bound("Progress", "muted")); Grid.SetRow(queryRow, 1); body.Children.Add(queryRow);
        var content = new Grid { ColumnDefinitions = new("300,*"), ColumnSpacing = 20 };
        var sources = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10 };
        var filter = NativeUi.Input("SourceFilter"); NativeUi.Placeholder(filter, vm.Text, "knowledgeFilterSources"); filter.KeyDown += (_, e) => { if (e.Key == Key.Enter) vm.FilterSources.Execute(null); };
        var filterRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 4 }; filterRow.Children.Add(filter); var filterButton = NativeUi.IconButton(vm.Text, "search", "search", vm.FilterSources); Grid.SetColumn(filterButton, 1); filterRow.Children.Add(filterButton);
        sources.Children.Add(NativeUi.Stack(NativeUi.Key(vm.Text, "knowledgeSources", "subtitle"), filterRow, NativeUi.Key(vm.Text, "knowledgeScopeHint", "muted")));
        var sourceItems = NativeUi.Repeater<KnowledgeSourceItem>("Sources", item =>
        {
            var selection = new CheckBox { Content = NativeUi.Bound("Name", "label"), HorizontalAlignment = HorizontalAlignment.Stretch }; selection.Bind(ToggleButton.IsCheckedProperty, new Binding("Selected") { Mode = BindingMode.TwoWay }); selection.Bind(IsEnabledProperty, new Binding("CanSelect")); selection.Bind(AutomationProperties.NameProperty, new Binding("Path"));
            var details = new Expander { Header = NativeUi.Key(vm.Text, "knowledgeEvidenceDetails"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(NativeUi.Bound("Path", "muted"), NativeUi.Bound("Warnings", "muted")) };
            var open = NativeUi.IconButton(vm.Text, "openFile", "external", vm.OpenSource, item); open.Bind(IsEnabledProperty, new Binding("CanOpen"));
            var row = new Grid { ColumnDefinitions = new("*,Auto") }; row.Children.Add(selection); Grid.SetColumn(open, 1); row.Children.Add(open);
            var card = NativeUi.Card(NativeUi.Stack(row, NativeUi.Bound("Details", "muted"), NativeUi.Bound("Error"), details)); card.Margin = new(0, 0, 0, 8); return card;
        });
        var sourceScroll = NativeUi.Scroll(sourceItems); Grid.SetRow(sourceScroll, 1); sources.Children.Add(sourceScroll);
        var selectionTools = new Expander { Header = NativeUi.Bound("SelectionLabel"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(NativeUi.Action(vm.Text, "knowledgeIndexSelected", vm.IndexSelected, css: "primary"), NativeUi.Action(vm.Text, "knowledgeRemoveSelected", vm.RemoveSelected), NativeUi.Action(vm.Text, "knowledgeClearSelection", vm.ClearSelection)) };
        var pagination = NativeUi.Wrap(NativeUi.IconButton(vm.Text, "previous", "back", vm.PreviousPage), NativeUi.Bound("PageLabel", "muted"), NativeUi.IconButton(vm.Text, "next", "chevron-right", vm.NextPage));
        var sourceFooter = NativeUi.Stack(selectionTools, pagination); Grid.SetRow(sourceFooter, 2); sources.Children.Add(sourceFooter); content.Children.Add(sources);
        var results = NativeUi.Repeater<KnowledgeHitItem>("Results", result =>
        {
            var open = NativeUi.Action(vm.Text, "openFile", vm.OpenResult, result); open.Bind(IsEnabledProperty, new Binding("CanOpen"));
            var neighbors = NativeUi.Stack(NativeUi.Key(vm.Text, "knowledgeNeighborContext", "label"), NativeUi.Bound("NeighborText")); neighbors.Bind(IsVisibleProperty, new Binding("HasNeighbors"));
            var details = new Expander { Header = NativeUi.Key(vm.Text, "knowledgeEvidenceDetails"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(NativeUi.Bound("Path", "muted"), NativeUi.Bound("Fingerprint", "muted"), NativeUi.Bound("Warnings", "muted"), neighbors) };
            var card = NativeUi.Card(NativeUi.Stack(NativeUi.Bound("Name", "label"), NativeUi.Bound("Citation", "muted"), NativeUi.Bound("Text"), NativeUi.Wrap(open, NativeUi.Action(vm.Text, "knowledgeVerify", vm.VerifyResult, result)), NativeUi.Bound("Verification", "muted"), details)); card.Margin = new(0, 0, 0, 12); return card;
        });
        var scroller = NativeUi.Scroll(results); Grid.SetColumn(scroller, 1); content.Children.Add(scroller); Grid.SetRow(content, 2); body.Children.Add(content);
        Content = NativeUi.Page(vm.Text, "knowledge", "knowledgeHint", body, NativeUi.IconButton(vm.Text, "settings", "settings", vm.OpenSettings));
    }
}
