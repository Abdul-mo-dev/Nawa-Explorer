using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class MainWindow
{
    private StackPanel _tabStrip = null!, _breadcrumbs = null!, _fileCommands = null!, _statusViews = null!;
    private ScrollViewer _breadcrumbScroller = null!, _tabsScroller = null!;
    private TextBox _addressEditor = null!, _searchBox = null!;
    private ColumnDefinition _searchColumn = null!;
    private Button _maximizeButton = null!, _detailsButton = null!, _saveButton = null!, _sortButton = null!, _viewButton = null!, _chatToggleButton = null!, _indexSourcesButton = null!;
    private Border _addressBorder = null!;
    private readonly List<Control> _locationControls = [];
    private readonly List<MenuItem> _fileMenuItems = [];
    private bool _editingAddress;
    private string L(string key) => ExplorerCopy.Get(_vm.Text, key);
    private Binding ExplorerText(string key) => new(nameof(UiText.Language)) { Source = _vm.Text, Converter = new FuncValueConverter<string, string>(_ => L(key)) };
    private TextBlock ExplorerLabel(string key)
    {
        var label = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        label.Bind(TextBlock.TextProperty, ExplorerText(key)); return label;
    }
    private Button ExplorerButton(string key, string icon, ICommand? command = null, object? parameter = null, bool text = false)
    {
        var button = new Button { Content = text ? NativeUi.Row(ExplorerIcon.Create(icon), ExplorerLabel(key)) : ExplorerIcon.Create(icon), Command = command, CommandParameter = parameter };
        button.Classes.Add(text ? "explorer-command" : "explorer-icon-button");
        button.Bind(AutomationProperties.NameProperty, ExplorerText(key)); ToolTip.SetTip(button, ExplorerLabel(key)); return button;
    }
    private AsyncCommand Action(Func<Task> action) => new(action, onError: _vm.ShowError);
    private MenuItem ExplorerMenu(string key, string icon, ICommand command, object? parameter = null) => new() { Header = ExplorerLabel(key), Icon = ExplorerIcon.Create(icon), Command = command, CommandParameter = parameter };
    private static Border VerticalSeparator() => new() { Width = 1, Height = 20, Margin = new(7, 0), Background = Brush.Parse("#808080"), Opacity = .25 };

    private Control CreateExplorerTitleBar()
    {
        var bar = new Grid { Name = "NawaExplorerTitleBar", ColumnDefinitions = new("34,*,138"), Height = 40, FlowDirection = FlowDirection.LeftToRight };
        bar.Classes.Add("explorer-titlebar"); WindowDecorationProperties.SetElementRole(bar, WindowDecorationsElementRole.TitleBar);
        var brand = new Border { Name = "NawaHeaderBrand", Child = NativeUi.BrandMark(20), Padding = new(8, 9, 6, 9) };
        AutomationProperties.SetName(brand, "Nawa"); ToolTip.SetTip(brand, "Nawa"); bar.Children.Add(brand);
        _tabStrip = new StackPanel { Name = "NawaExplorerTabs", Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 6, 0, 0) };
        var tabsArea = new Grid { ColumnDefinitions = new("Auto,38,*") };
        _tabsScroller = new ScrollViewer { Content = _tabStrip, MaxWidth = 1090, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _tabsScroller.SizeChanged += (_, _) => RevealActiveTab();
        WindowDecorationProperties.SetElementRole(_tabsScroller, WindowDecorationsElementRole.User); tabsArea.Children.Add(_tabsScroller);
        Grid.SetColumn(tabsArea, 1); bar.Children.Add(tabsArea);
        var add = ExplorerButton("newTab", "new", _vm.NewFileTab); add.Name = "NawaExplorerNewTab"; add.Margin = new(3, 4, 3, 4);
        WindowDecorationProperties.SetElementRole(add, WindowDecorationsElementRole.User); Grid.SetColumn(add, 1); tabsArea.Children.Add(add);
        var captions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        captions.Children.Add(Caption("minimize", "minimize", new RelayCommand(() => WindowState = WindowState.Minimized), WindowDecorationsElementRole.MinimizeButton));
        _maximizeButton = Caption("maximize", "maximize", new RelayCommand(() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized), WindowDecorationsElementRole.MaximizeButton);
        captions.Children.Add(_maximizeButton);
        var close = Caption("close", "close", new RelayCommand(() => Close()), WindowDecorationsElementRole.CloseButton); close.Classes.Add("close"); captions.Children.Add(close);
        Grid.SetColumn(captions, 2); bar.Children.Add(captions); return bar;
    }
    private Button Caption(string key, string icon, ICommand command, WindowDecorationsElementRole role)
    {
        var button = ExplorerButton(key, icon, command); button.Classes.Remove("explorer-icon-button"); button.Classes.Add("explorer-caption");
        button.Width = 46; button.Height = 40; button.MinHeight = 40; button.CornerRadius = new(0); WindowDecorationProperties.SetElementRole(button, role); return button;
    }
    private void UpdateCaptionButtons()
    {
        if (_maximizeButton is not null)
        {
            var key = WindowState == WindowState.Maximized ? "restore" : "maximize";
            _maximizeButton.Content = ExplorerIcon.Create(key);
            _maximizeButton.Bind(AutomationProperties.NameProperty, ExplorerText(key)); ToolTip.SetTip(_maximizeButton, ExplorerLabel(key));
        }
    }
    private void RebuildTabs()
    {
        if (_tabStrip is null) return; _tabStrip.Children.Clear();
        foreach (var tab in _vm.FileTabs)
        {
            var container = Tab(tab, nameof(FileLocationTabViewModel.Title), "folder", _vm.SelectFileTab, tab, _vm.CloseFileTab, _vm.IsFilesPage && _vm.SelectedFileTab == tab);
            var context = new ContextMenu();
            context.Items.Add(ExplorerMenu("duplicateTab", "copy", Action(async () => { await _vm.SelectFileTabAsync(tab); await _vm.NewFileTabAsync(true); })));
            context.Items.Add(ExplorerMenu("closeTab", "close", _vm.CloseFileTab, tab)); container.ContextMenu = context;
            _tabStrip.Children.Add(container);
        }
        foreach (var document in _vm.Documents)
            _tabStrip.Children.Add(Tab(document, nameof(DocumentTabViewModel.TabTitle), document.Kind, new RelayCommand(() => _vm.SelectedDocument = document), null, document.Close, _vm.IsDocumentPage && _vm.SelectedDocument == document));
        if (!_vm.IsFilesPage && !_vm.IsDocumentPage)
        {
            var button = ExplorerButton(_vm.SelectedPageKey, _vm.SelectedPageKey switch { "agent" => "chat", "knowledge" => "library", "analytics" => "chart", "guide" => "help", _ => "image" }, _vm.Navigate, _vm.SelectedPageKey, true);
            button.Name = "NawaExplorerToolTab"; button.Classes.Clear(); button.Classes.Add("explorer-tab"); button.Classes.Add("active"); button.Classes.Add("selected-tab"); button.Width = 200;
            _tabStrip.Children.Add(button);
        }
        RevealActiveTab();
    }
    private void RevealActiveTab()
    {
        var activeTab = _tabStrip.Children.OfType<Control>().FirstOrDefault(control => control.Classes.Contains("selected-tab"));
        if (activeTab is not null) Dispatcher.UIThread.Post(() => { if (!_closed && activeTab.Parent is not null) activeTab.BringIntoView(); }, DispatcherPriority.Loaded);
    }
    private Control Tab(object model, string title, string icon, ICommand select, object? parameter, ICommand close, bool active)
    {
        var container = new Grid { ColumnDefinitions = new("*,30"), Width = 205, Height = 34 };
        container.Classes.Set("selected-tab", active);
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 };
        label.Bind(TextBlock.TextProperty, new Binding(title) { Source = model });
        var content = new Grid { ColumnDefinitions = new("20,*"), ColumnSpacing = 6, Margin = new(0, 0, 24, 0) };
        var fileIcon = model is DocumentTabViewModel document
            ? ExplorerFileIcon.Create(string.IsNullOrWhiteSpace(document.Path) ? "NawaDocument." + (document.Kind switch { "docs" => "docx", "sheets" => "xlsx", "slides" => "pptx", "markdown" => "md", "html" => "html", "pdf" => "pdf", "image" => "png", "email" => "eml", "audio" => "wav", "video" => "mp4", _ => "txt" }) : document.Path, document.Kind, false)
            : ExplorerIcon.Create(icon);
        content.Children.Add(fileIcon); Grid.SetColumn(label, 1); content.Children.Add(label);
        var button = new Button { Content = content, Command = select, CommandParameter = parameter, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.Classes.Add("explorer-tab"); button.Classes.Set("active", active); button.Bind(AutomationProperties.NameProperty, new Binding(title) { Source = model });
        Grid.SetColumnSpan(button, 2); container.Children.Add(button);
        var closing = ExplorerButton("closeTab", "close", close, model); closing.Width = 24; closing.Height = 24; closing.MinHeight = 24; closing.Padding = new(7); closing.Margin = new(0, 5, 4, 5);
        Grid.SetColumn(closing, 1); container.Children.Add(closing);
        WindowDecorationProperties.SetElementRole(container, WindowDecorationsElementRole.User);
        return container;
    }

    private Control CreateExplorerAddressRow()
    {
        var row = new Grid { Name = "NawaExplorerAddressRow", ColumnDefinitions = new("Auto,*,280"), ColumnSpacing = 12, Margin = new(12, 6), Height = 36 };
        _searchColumn = row.ColumnDefinitions[2];
        var navigation = NativeUi.Row(); navigation.Spacing = 4;
        foreach (var pair in new[] { ("back", _vm.Files.Back), ("forward", _vm.Files.Forward), ("up", _vm.Files.Up), ("refresh", _vm.Files.Refresh) })
        { var button = ExplorerButton(pair.Item1, pair.Item1, pair.Item2); button.Name = "NawaExplorer" + char.ToUpperInvariant(pair.Item1[0]) + pair.Item1[1..]; navigation.Children.Add(button); }
        _locationControls.Add(navigation); row.Children.Add(navigation);
        var address = new Grid { ColumnDefinitions = new("32,*,30"), Height = 32 };
        address.Children.Add(new Border { Child = ExplorerIcon.Create("folder"), Margin = new(8, 0) });
        _breadcrumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        _breadcrumbScroller = new ScrollViewer { Content = _breadcrumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, FlowDirection = FlowDirection.LeftToRight };
        _breadcrumbScroller.SizeChanged += (_, _) => RevealLastBreadcrumb();
        _breadcrumbScroller.PointerPressed += (_, e) =>
        {
            if (e.Source is Control source && !source.GetVisualAncestors().Prepend(source).OfType<Button>().Any() && e.GetCurrentPoint(_breadcrumbScroller).Properties.IsLeftButtonPressed)
            { FocusAddress(); e.Handled = true; }
        };
        Grid.SetColumn(_breadcrumbScroller, 1); address.Children.Add(_breadcrumbScroller);
        _addressEditor = new TextBox { Name = "NawaExplorerAddress", BorderThickness = new(0), Background = Brushes.Transparent, MinHeight = 30, Height = 30,
            Padding = new(4, 5), FontSize = 13, IsVisible = false, FlowDirection = FlowDirection.LeftToRight };
        _addressEditor.Bind(TextBox.TextProperty, new Binding("Files.AddressText") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        _addressEditor.Bind(AutomationProperties.NameProperty, ExplorerText("address"));
        _addressEditor.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true; var path = _addressEditor.Text ?? "";
                try { await _vm.NavigateFilesAsync(async () => { _vm.Files.AddressText = path; await _vm.Files.NavigateAddressAsync(); }); EndAddressEditing(); FocusFileContents(); }
                catch (Exception error) { _vm.ShowError(error); }
            }
            else if (e.Key == Key.Escape) { EndAddressEditing(); FocusFileContents(); e.Handled = true; }
        };
        _addressEditor.LostFocus += (_, _) => EndAddressEditing(); Grid.SetColumn(_addressEditor, 1); address.Children.Add(_addressEditor);
        var editAddress = ExplorerButton("recentLocations", "chevron-down"); editAddress.Width = 28; editAddress.Padding = new(8);
        var locations = new MenuFlyout(); editAddress.Flyout = locations;
        locations.Opening += (_, _) =>
        {
            locations.Items.Clear();
            locations.Items.Add(ExplorerMenu("home", "home", Action(() => _vm.NavigateFilesAsync(() => _vm.Files.ShowHomeAsync()))));
            locations.Items.Add(ExplorerMenu("thisPc", "computer", Action(() => _vm.NavigateFilesAsync(() => _vm.Files.ShowThisPc.ExecuteAsync()))));
            var paths = _vm.Files.CaptureNavigationState().Back.Reverse().Where(location => location.Collection is "folder" or "tree")
                .Select(location => location.Path).Concat(_vm.FileTabs.Select(tab => tab.State.Path)).Where(path => path.Length > 0)
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Take(12).ToArray();
            if (paths.Length > 0) locations.Items.Add(new Separator());
            foreach (var path in paths)
                locations.Items.Add(new MenuItem { Header = new TextBlock { Text = path, FlowDirection = FlowDirection.LeftToRight }, Icon = ExplorerIcon.Create("folder"),
                    Command = Action(() => _vm.NavigateFilesAsync(() => _vm.Files.NavigateToFolderAsync(path))) });
            locations.Items.Add(new Separator()); locations.Items.Add(ExplorerMenu("editAddress", "rename", new RelayCommand(FocusAddress)));
        };
        Grid.SetColumn(editAddress, 2); address.Children.Add(editAddress);
        _addressBorder = new Border { Name = "NawaExplorerBreadcrumbs", Child = address, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        _addressBorder.Classes.Add("explorer-address"); Grid.SetColumn(_addressBorder, 1); row.Children.Add(_addressBorder);
        var search = new Grid { ColumnDefinitions = new("*,28"), Height = 32 };
        _searchBox = new TextBox { Name = "NawaExplorerSearch", BorderThickness = new(0), Background = Brushes.Transparent, MinHeight = 30, Height = 30, Padding = new(10, 5), FontSize = 13 };
        _searchBox.Bind(TextBox.TextProperty, new Binding("Files.SearchQuery") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        _searchBox.Bind(TextBox.PlaceholderTextProperty, new Binding("Files.SearchPlaceholder"));
        _searchBox.Bind(AutomationProperties.NameProperty, ExplorerText("search"));
        _searchBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await _vm.Files.Search.ExecuteAsync(); } else if (e.Key == Key.Escape) { e.Handled = true; await _vm.Files.ClearFilter.ExecuteAsync(); } };
        search.Children.Add(_searchBox);
        var searchButton = ExplorerButton("search", "search", _vm.Files.Search); searchButton.Width = 26; searchButton.Padding = new(6); Grid.SetColumn(searchButton, 1); search.Children.Add(searchButton);
        var searchBorder = new Border { Child = search, Height = 32, VerticalAlignment = VerticalAlignment.Center }; searchBorder.Classes.Add("explorer-search");
        _locationControls.Add(searchBorder); Grid.SetColumn(searchBorder, 2); row.Children.Add(searchBorder);
        var outer = new Border { Child = row }; outer.Classes.Add("explorer-address-row"); return outer;
    }
    private void FocusAddress()
    {
        if (!_vm.IsFilesPage) _vm.Files.AddressText = _vm.SelectedDocument is { } doc ? System.IO.Path.GetDirectoryName(doc.Path) ?? "" : _vm.Files.CurrentPath;
        _editingAddress = true; _breadcrumbScroller.IsVisible = false; _addressEditor.IsVisible = true; _addressEditor.Focus(); _addressEditor.SelectAll();
    }
    private void EndAddressEditing()
    {
        _editingAddress = false; _addressEditor.IsVisible = false; _breadcrumbScroller.IsVisible = true; UpdateAddress();
    }
    private void FocusFileContents() => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && _vm.IsFilesPage && !_editingAddress && !_vm.IsHistoryOpen && PageFor(_vm.Files) is ExplorerFilesView files) files.FocusFiles();
    }, DispatcherPriority.Loaded);
    private void UpdateAddress()
    {
        if (_breadcrumbs is null || _editingAddress) return;
        _breadcrumbs.Children.Clear();
        if (!_vm.IsFilesPage)
        {
            var text = _vm.IsDocumentPage ? _vm.SelectedDocument?.Path ?? "" : "Nawa  ›  " + L(_vm.SelectedPageKey);
            _breadcrumbs.Children.Add(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(6, 0) });
        }
        else
        {
            foreach (var part in _vm.Files.Breadcrumbs)
            {
                if (_breadcrumbs.Children.Count > 0) _breadcrumbs.Children.Add(ExplorerIcon.Create("chevron-right", 10));
                var button = new Button { Content = part.Label, FontSize = 13, Command = part.Path.Length > 0 ? Action(() => _vm.Files.NavigateToFolderAsync(part.Path)) : _vm.Files.Refresh };
                button.Classes.Add("explorer-breadcrumb"); _breadcrumbs.Children.Add(button);
            }
        }
        RevealLastBreadcrumb();
    }
    private void RevealLastBreadcrumb()
    {
        var last = _breadcrumbs.Children.LastOrDefault();
        if (last is not null) Dispatcher.UIThread.Post(() => { if (!_closed && last.Parent is not null) last.BringIntoView(); }, DispatcherPriority.Loaded);
    }

    private Control CreateExplorerCommandBar()
    {
        var row = new Grid { Name = "NawaExplorerCommandBar", ColumnDefinitions = new("*,Auto"), Margin = new(12, 6), Height = 35 };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var create = ExplorerButton("new", "new", text: true); create.Name = "NawaExplorerNewMenu";
        create.Content = NativeUi.Row(ExplorerIcon.Create("new"), ExplorerLabel("new"), ExplorerIcon.Create("chevron-down", 10));
        var newMenu = new MenuFlyout(); var newFolder = ExplorerMenu("newFolder", "folder", _vm.Files.RequestNewFolder); _fileMenuItems.Add(newFolder); newMenu.Items.Add(newFolder); newMenu.Items.Add(new Separator());
        foreach (var kind in new[] { "docs", "sheets", "slides", "pdf", "markdown", "html", "text" })
        {
            var key = kind switch { "docs" => "kindDocs", "sheets" => "kindSheets", "slides" => "kindSlides", "pdf" => "kindPdf", "markdown" => "kindMarkdown", "html" => "kindHtml", _ => "kindText" };
            newMenu.Items.Add(ExplorerMenu(key, kind, Action(async () => { await _vm.CreateDocumentAsync(kind); })));
        }
        newMenu.Items.Add(new Separator()); newMenu.Items.Add(ExplorerMenu("newChat", "chat", _vm.NewChat)); newMenu.Items.Add(ExplorerMenu("openFile", "folder-open", _vm.OpenFile));
        create.Flyout = newMenu; commands.Children.Add(create); commands.Children.Add(VerticalSeparator());
        _indexSourcesButton = ExplorerButton("indexSelectedSources", "library", _vm.Files.IndexSelectedSources); commands.Children.Add(_indexSourcesButton);
        _fileCommands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _fileCommands.Children.Add(ExplorerButton("cut", "cut", _vm.Files.CutSelection));
        _fileCommands.Children.Add(ExplorerButton("copy", "copy", _vm.Files.CopySelection));
        _fileCommands.Children.Add(ExplorerButton("paste", "paste", _vm.Files.PasteSelection));
        _fileCommands.Children.Add(ExplorerButton("rename", "rename", _vm.Files.RequestRename));
        _fileCommands.Children.Add(ExplorerButton("copyAsPath", "link", _vm.Files.CopyPath));
        _fileCommands.Children.Add(ExplorerButton("delete", "delete", _vm.Files.Delete)); commands.Children.Add(_fileCommands);
        _saveButton = ExplorerButton("save", "save", _vm.SaveDocument); commands.Children.Add(_saveButton);
        commands.Children.Add(VerticalSeparator());
        _sortButton = ExplorerButton("sort", "sort", text: true); _sortButton.Content = NativeUi.Row(ExplorerIcon.Create("sort"), ExplorerLabel("sort"), ExplorerIcon.Create("chevron-down", 10));
        var sorting = new MenuFlyout();
        foreach (var (key, column) in new[] { ("name", "name"), ("modified", "modified"), ("type", "type"), ("size", "size") }) sorting.Items.Add(ExplorerMenu(key, "sort", _vm.Files.SetSort, column));
        sorting.Items.Add(new Separator()); sorting.Items.Add(ExplorerMenu("ascending", "up", new RelayCommand(() => _vm.Files.SortDescending = false))); sorting.Items.Add(ExplorerMenu("descending", "chevron-down", new RelayCommand(() => _vm.Files.SortDescending = true)));
        _sortButton.Flyout = sorting; commands.Children.Add(_sortButton);
        _viewButton = ExplorerButton("view", "view", text: true); _viewButton.Content = NativeUi.Row(ExplorerIcon.Create("view"), ExplorerLabel("view"), ExplorerIcon.Create("chevron-down", 10));
        var views = new MenuFlyout(); views.Items.Add(ExplorerMenu("details", "details", _vm.Files.SetViewMode, "details")); views.Items.Add(ExplorerMenu("largeIcons", "view", _vm.Files.SetViewMode, "icons")); views.Items.Add(new Separator());
        views.Items.Add(ExplorerMenu("navigationPane", "view", _vm.ToggleNavigationPane)); views.Items.Add(ExplorerMenu("detailsPane", "details", _vm.Files.ToggleDetails));
        _viewButton.Flyout = views; commands.Children.Add(_viewButton);
        var more = ExplorerButton("more", "more");
        var menu = new MenuFlyout(); menu.Items.Add(ExplorerMenu("pinFolder", "pin", _vm.Files.BrowseFolder));
        menu.Items.Add(ExplorerMenu("openFile", "folder-open", _vm.OpenFile)); var reveal = ExplorerMenu("reveal", "external", _vm.Files.Reveal); _fileMenuItems.Add(reveal); menu.Items.Add(reveal);
        menu.Items.Add(ExplorerMenu("restoreLastDeleted", "history", _vm.Files.RestoreLastDeleted)); menu.Items.Add(new Separator());
        menu.Items.Add(ExplorerMenu("knowledgeIndexActions", "library", _vm.Navigate, "knowledge"));
        menu.Items.Add(ExplorerMenu("connections", "connections", _vm.OpenSettings, "connections"));
        menu.Items.Add(ExplorerMenu("recoveryTitle", "history", _vm.Recovery.Review)); menu.Items.Add(new Separator());
        menu.Items.Add(ExplorerMenu("settings", "settings", _vm.OpenSettings)); menu.Items.Add(ExplorerMenu("guide", "help", _vm.Navigate, "guide"));
        more.Flyout = menu; commands.Children.Add(more);
        var scroller = new ScrollViewer { Content = commands, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }; row.Children.Add(scroller);
        _detailsButton = ExplorerButton("details", "details", _vm.Files.ToggleDetails, text: true); _detailsButton.Name = "NawaExplorerDetailsToggle"; _detailsButton.Margin = new(8, 0, 0, 0);
        _chatToggleButton = ExplorerButton("showChatSidebar", "chat", _vm.ToggleChatSidebar); _chatToggleButton.Name = "NawaChatSidebarToggle";
        var panelActions = NativeUi.Row(_chatToggleButton, _detailsButton); panelActions.Spacing = 3; Grid.SetColumn(panelActions, 1); row.Children.Add(panelActions);
        var border = new Border { Child = row }; border.Classes.Add("explorer-toolbar"); return border;
    }
    private Control CreateExplorerStatusBar(TextBlock status)
    {
        var row = new Grid { Name = "NawaExplorerStatusBar", ColumnDefinitions = new("*,Auto"), Height = 24 };
        row.Children.Add(status); _statusViews = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Margin = new(4, 0, 8, 0) };
        foreach (var pair in new[] { ("details", "details"), ("largeIcons", "icons") })
        {
            var button = ExplorerButton(pair.Item1, pair.Item2 == "icons" ? "view" : "details", _vm.Files.SetViewMode, pair.Item2); button.Width = 26; button.Height = 22; button.MinHeight = 22; button.Padding = new(5);
            _statusViews.Children.Add(button);
        }
        Grid.SetColumn(_statusViews, 1); row.Children.Add(_statusViews); var border = new Border { Child = row }; border.Classes.Add("explorer-statusbar"); return border;
    }
    private void UpdateChrome()
    {
        if (_fileCommands is null) return;
        _fileCommands.IsVisible = _vm.IsFilesPage; _fileCommands.IsEnabled = !_vm.IsHistoryOpen; _saveButton.IsVisible = _vm.IsDocumentPage;
        _sortButton.IsVisible = _vm.IsFilesPage; _sortButton.IsEnabled = !_vm.IsHistoryOpen; _detailsButton.IsEnabled = _vm.IsFilesPage && !_vm.IsHistoryOpen;
        _detailsButton.Classes.Set("active", _vm.IsFilesPage && _vm.Files.DetailsVisible);
        _statusViews.IsVisible = _vm.IsFilesPage;
        _indexSourcesButton.IsVisible = _vm.IsFilesPage;
        _chatToggleButton.IsVisible = _vm.IsFilesPage || _vm.IsDocumentPage; _chatToggleButton.Classes.Set("active", _vm.IsChatSidebarOpen);
        foreach (var item in _fileMenuItems) item.IsVisible = _vm.IsFilesPage;
        foreach (var control in _locationControls) control.IsEnabled = _vm.IsFilesPage && !_vm.IsHistoryOpen;
        UpdateAddress(); UpdateNavigationSelection(); UpdateStatus();
    }
}
