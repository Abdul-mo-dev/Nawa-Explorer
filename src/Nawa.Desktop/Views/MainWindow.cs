using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native Explorer shell. File locations, Office editors and agent sessions keep independent state.</summary>
public sealed partial class MainWindow : Window
{
    private readonly ShellViewModel _vm;
    private readonly Dictionary<object, Control> _pages = [];
    private readonly Grid _body;
    private readonly Grid _root;
    private readonly Control _addressRow, _commandRow;
    private readonly Border _navigation, _historyPanel;
    private readonly GridSplitter _splitter, _chatSplitter;
    private readonly ContentControl _chatSidebar;
    private readonly Grid _mainSurface;
    private readonly Grid _historyLayer;
    private readonly ContentControl _content;
    private readonly TextBlock _status;
    private double _navigationWidth = 230;
    private bool _closed;
    private bool _historyShown;

    public MainWindow(ShellViewModel vm)
    {
        _vm = vm; DataContext = vm; Title = "Nawa";
        Width = 1320; Height = 860; MinWidth = 760; MinHeight = 560;
        NativeUi.Theme(this); Classes.Add("explorer-window");
        ExtendClientAreaToDecorationsHint = true;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaTitleBarHeightHint = 40;
        TransparencyLevelHint = [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
        this.Bind(TransparencyBackgroundFallbackProperty, new DynamicResourceExtension("ExplorerChrome"));
        var root = _root = new Grid { Name = "NawaExplorerShell", RowDefinitions = new("40,48,48,Auto,*,24") };
        root.Children.Add(CreateExplorerTitleBar());
        _addressRow = CreateExplorerAddressRow(); Grid.SetRow(_addressRow, 1); root.Children.Add(_addressRow);
        _commandRow = CreateExplorerCommandBar(); Grid.SetRow(_commandRow, 2); root.Children.Add(_commandRow);
        var error = new Border { Padding = new(12, 6), Child = ErrorBanner() }; error.Classes.Add("error"); NativeUi.Visible(error, "HasError"); Grid.SetRow(error, 3); root.Children.Add(error);
        _body = new Grid { ColumnDefinitions = new("230,1,*"), ClipToBounds = true };
        _navigationWidth = vm.NavigationWidth;
        Grid.SetRow(_body, 4); root.Children.Add(_body);
        _navigation = new Border { Name = "NawaExplorerNavigation", Child = CreateExplorerNavigation(), ClipToBounds = true };
        _navigation.Classes.Add("explorer-navigation"); _body.Children.Add(_navigation);
        _splitter = new GridSplitter { Width = 3, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
        Grid.SetColumn(_splitter, 1); _body.Children.Add(_splitter);
        _splitter.DragCompleted += async (_, _) => { _navigationWidth = Math.Clamp(_body.ColumnDefinitions[0].ActualWidth, 180, 360); try { await vm.SaveNavigationWidthAsync(_navigationWidth); } catch (Exception error) { vm.ShowError(error); } };
        _content = new ContentControl { Name = "NawaMainContent", MinWidth = 0, ClipToBounds = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        _mainSurface = new Grid { Name = "NawaWorkspaceSurface", FlowDirection = FlowDirection.LeftToRight, ColumnDefinitions = new("*,4,420"), MinWidth = 0, ClipToBounds = true };
        _mainSurface.Children.Add(_content); Grid.SetColumn(_mainSurface, 2); _body.Children.Add(_mainSurface);
        _chatSplitter = new GridSplitter { Name = "NawaChatSplitter", Width = 4, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
        Grid.SetColumn(_chatSplitter, 1); _mainSurface.Children.Add(_chatSplitter);
        _chatSidebar = new ContentControl { Name = "NawaChatSidebar", MinWidth = 0, ClipToBounds = true, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        _chatSidebar.Classes.Add("chat-sidebar"); Grid.SetColumn(_chatSidebar, 2); _mainSurface.Children.Add(_chatSidebar);
        _chatSplitter.DragCompleted += async (_, _) => { try { await vm.SaveChatSidebarWidthAsync(_mainSurface.ColumnDefinitions[2].ActualWidth); } catch (Exception error) { vm.ShowError(error); } };
        _historyLayer = new Grid { IsVisible = false }; Grid.SetColumnSpan(_historyLayer, 3); _historyLayer.ZIndex = 40; _body.Children.Add(_historyLayer);
        var dismissHistory = new Button { Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Command = vm.CloseHistory };
        dismissHistory.Classes.Add("quiet"); _historyLayer.Children.Add(dismissHistory);
        var history = new Grid { RowDefinitions = new("Auto,*") };
        var heading = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(16, 8, 8, 0) };
        heading.Children.Add(NativeUi.Key(vm.Text, "history", "label"));
        var closeHistory = ExplorerButton("close", "close", vm.CloseHistory); Grid.SetColumn(closeHistory, 1); heading.Children.Add(closeHistory); history.Children.Add(heading);
        var historyView = new HistoryView(vm.History); Grid.SetRow(historyView, 1); history.Children.Add(historyView);
        _historyPanel = new Border { Name = "NawaHistoryPanel", Child = history, Width = 420, MaxWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, Margin = new(238, 0, 0, 0) };
        _historyPanel.Classes.Add("history-popup"); _historyLayer.Children.Add(_historyPanel);
        KeyboardNavigation.SetTabNavigation(_historyPanel, KeyboardNavigationMode.Cycle);
        _status = new TextBlock { Name = "NawaExplorerStatusText", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(12, 0) };
        var status = CreateExplorerStatusBar(_status); Grid.SetRow(status, 5); root.Children.Add(status);
        Content = root;
        vm.PropertyChanged += OnShellChanged; vm.Files.PropertyChanged += OnFilesChanged; vm.Text.Changed += LanguageChanged;
        vm.Documents.CollectionChanged += DocumentsChanged; vm.FileTabs.CollectionChanged += FileTabsChanged;
        vm.ChatSessions.CollectionChanged += ChatSessionsChanged; vm.Workspaces.CollectionChanged += WorkspacesChanged;
        vm.Files.TreeRoots.CollectionChanged += WorkspacesChanged;
        vm.Files.Breadcrumbs.CollectionChanged += BreadcrumbsChanged;
        vm.History.Items.CollectionChanged += HistoryChanged; vm.CloseWindowRequested += CloseRequested;
        SizeChanged += (_, _) => UpdateShellLayout();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty) Classes.Set("mica", ActualTransparencyLevel == WindowTransparencyLevel.Mica);
            if (e.Property == WindowStateProperty) UpdateCaptionButtons();
        };
        Closed += (_, _) => DisposeShell();
        ConfigureExplorerShortcuts();
        ApplyAppearance(); RebuildTabs(); UpdateChrome(); UpdateShellLayout();
    }
    private Control ErrorBanner()
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        row.Children.Add(NativeUi.Bound("Error")); var dismiss = ExplorerButton("close", "close", _vm.DismissError); Grid.SetColumn(dismiss, 1); row.Children.Add(dismiss); return row;
    }
    private Control PageFor(object page)
    {
        if (_pages.TryGetValue(page, out var view)) return view;
        view = page switch
        {
            FilesViewModel files => new ExplorerFilesView(files),
            ChatSessionViewModel chat => new ChatView(chat, _vm, sidebar: chat.Mode != "agent"),
            KnowledgeViewModel knowledge => new KnowledgeView(knowledge),
            AnalyticsViewModel analytics => new AnalyticsView(analytics),
            MediaViewModel media => new MediaView(media),
            GuideViewModel guide => new GuideView(guide),
            DocumentTabViewModel document => new DocumentView(document, _vm),
            SettingsViewModel settings => new SettingsView(settings, _vm.CloseSettings),
            _ => new Border()
        };
        _pages.Add(page, view); return view;
    }
    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.SelectedPageKey) or nameof(ShellViewModel.SelectedDocument) or nameof(ShellViewModel.SelectedFileTab)) { RebuildTabs(); UpdateChrome(); UpdateShellLayout(); }
        if (e.PropertyName == nameof(ShellViewModel.CurrentPage)) UpdateShellLayout();
        if (e.PropertyName is nameof(ShellViewModel.IsFilesPanelOpen) or nameof(ShellViewModel.IsHistoryOpen) or nameof(ShellViewModel.SidebarChat) or nameof(ShellViewModel.IsChatSidebarOpen) or nameof(ShellViewModel.ChatSidebarWidth)) { UpdateShellLayout(); UpdateChrome(); }
        if (e.PropertyName is nameof(ShellViewModel.IsNavigationCollapsed) or nameof(ShellViewModel.NavigationWidth)) { _navigationWidth = _vm.NavigationWidth; RebuildNavigation(); UpdateShellLayout(); }
        if (e.PropertyName is nameof(ShellViewModel.Theme) or nameof(ShellViewModel.FontSize) or nameof(ShellViewModel.IsRightToLeft)) ApplyAppearance();
        if (e.PropertyName is nameof(ShellViewModel.Notice) or nameof(ShellViewModel.RecoveryStatus)) UpdateStatus();
    }
    private void OnFilesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FilesViewModel.LocationTitle) or nameof(FilesViewModel.CurrentPath) or nameof(FilesViewModel.Collection)) { UpdateAddress(); UpdateNavigationSelection(); }
        if (e.PropertyName is nameof(FilesViewModel.DetailsVisible) or nameof(FilesViewModel.ViewMode) or nameof(FilesViewModel.IsFileLocation)) UpdateChrome();
        if (e.PropertyName is nameof(FilesViewModel.StatusText) or nameof(FilesViewModel.TransferStatus)) UpdateStatus();
    }
    private void LanguageChanged() { ApplyAppearance(); RebuildNavigation(); RebuildTabs(); UpdateChrome(); }
    private void UpdateShellLayout()
    {
        // Folder address/search and file-operation commands belong to the file browser.
        // An editor has a single compact File/quick-access strip directly above its ribbon.
        _addressRow.IsVisible = _commandRow.IsVisible = !_vm.IsDocumentPage;
        _root.RowDefinitions[1].Height = new GridLength(_vm.IsDocumentPage ? 0 : 48);
        _root.RowDefinitions[2].Height = new GridLength(_vm.IsDocumentPage ? 0 : 48);
        var collapsed = _vm.IsNavigationCollapsed;
        var navigationWidth = collapsed ? 52 : Math.Min(_navigationWidth, Bounds.Width > 0 && Bounds.Width < 950 ? 200 : 360);
        _body.ColumnDefinitions[0].MinWidth = collapsed ? 52 : 180;
        _body.ColumnDefinitions[0].MaxWidth = collapsed ? 52 : 360;
        _body.ColumnDefinitions[0].Width = new GridLength(navigationWidth);
        _body.ColumnDefinitions[1].Width = new GridLength(collapsed ? 0 : 1);
        _navigation.IsVisible = true; _splitter.IsVisible = !collapsed;
        var sidebar = _vm.IsChatSidebarOpen;
        var available = Math.Max(0, (Bounds.Width > 0 ? Bounds.Width : Width) - navigationWidth - 1);
        var chatWidth = Math.Min(_vm.ChatSidebarWidth, Math.Max(300, available * .55));
        _mainSurface.ColumnDefinitions[0].MinWidth = sidebar ? Math.Min(260, Math.Max(180, available - 304)) : 0;
        _mainSurface.ColumnDefinitions[1].Width = new GridLength(sidebar ? 4 : 0);
        _mainSurface.ColumnDefinitions[2].Width = new GridLength(sidebar ? chatWidth : 0);
        _mainSurface.ColumnDefinitions[2].MinWidth = sidebar ? 280 : 0;
        _mainSurface.ColumnDefinitions[2].MaxWidth = sidebar ? Math.Max(280, available - _mainSurface.ColumnDefinitions[0].MinWidth - 4) : double.PositiveInfinity;
        _chatSplitter.IsVisible = _chatSidebar.IsVisible = sidebar;
        var mainPage = PageFor(_vm.CurrentPage);
        var session = sidebar ? _vm.SidebarChat : null;
        var sidePage = session is null ? null : PageFor(session);
        // Mode and page notifications can arrive separately. Detach both old hosts
        // before moving a cached conversation control between the main panel and sidebar.
        if (!ReferenceEquals(_content.Content, mainPage)) _content.Content = null;
        if (!ReferenceEquals(_chatSidebar.Content, sidePage)) _chatSidebar.Content = null;
        _content.Content = mainPage;
        _chatSidebar.DataContext = session; _chatSidebar.Content = sidePage;
        _historyLayer.IsVisible = _vm.IsHistoryOpen;
        _mainSurface.IsEnabled = !_vm.IsHistoryOpen;
        if (_vm.IsHistoryOpen && !_historyShown)
            Dispatcher.UIThread.Post(() => _historyPanel.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(), DispatcherPriority.Loaded);
        _historyShown = _vm.IsHistoryOpen;
        _historyPanel.Margin = new(navigationWidth + 1, 0, 0, 0);
        _historyPanel.Height = double.NaN;
        _searchColumn.Width = new GridLength(Bounds.Width > 0 && Bounds.Width < 1000 ? 210 : 280);
        _tabsScroller.MaxWidth = Math.Max(180, (Bounds.Width > 0 ? Bounds.Width : Width) - 34 - 138 - 38);
        _detailsButton.Content = Bounds.Width > 0 && Bounds.Width < 930 ? Controls.ExplorerIcon.Create("details") : NativeUi.Row(Controls.ExplorerIcon.Create("details"), ExplorerLabel("details"));
    }
    private void UpdateStatus()
    {
        var primary = _vm.IsFilesPage ? _vm.Files.StatusText : _vm.IsDocumentPage ? _vm.SelectedDocument?.Path ?? "" : _vm.Text[_vm.SelectedPageKey];
        var feedback = _vm.IsFilesPage && _vm.Files.TransferStatus.Length > 0 ? _vm.Files.TransferStatus : _vm.Notice;
        _status.Text = primary + (feedback.Length > 0 ? "   ·   " + feedback : "") + (_vm.RecoveryStatus.Length > 0 ? "   ·   " + _vm.RecoveryStatus : "");
    }
    private void DocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var closed in _pages.Keys.OfType<DocumentTabViewModel>().Where(item => !_vm.Documents.Contains(item)).ToArray())
            if (_pages.Remove(closed, out var view)) ReleasePage(view);
        RebuildTabs(); UpdateChrome();
    }
    private void FileTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildTabs();
    private void BreadcrumbsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateAddress();
    private void WorkspacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildNavigation();
    private void HistoryChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateShellLayout();
    private void ChatSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var closed in _pages.Keys.OfType<ChatSessionViewModel>().Where(item => !_vm.ChatSessions.Contains(item)).ToArray())
            if (_pages.Remove(closed, out var view)) ReleasePage(view);
    }
    private void ReleasePage(Control view)
    {
        // Native editor detach handlers cancel live work before their disposal releases tokens.
        if (ReferenceEquals(_content.Content, view)) _content.Content = null;
        if (ReferenceEquals(_chatSidebar.Content, view)) { _chatSidebar.Content = null; _chatSidebar.DataContext = null; }
        if (view is IDisposable disposable) disposable.Dispose();
    }
    private void CloseRequested() => Close();
    private void DisposeShell()
    {
        if (_closed) return; _closed = true;
        _vm.PropertyChanged -= OnShellChanged; _vm.Files.PropertyChanged -= OnFilesChanged; _vm.Text.Changed -= LanguageChanged;
        _vm.Documents.CollectionChanged -= DocumentsChanged; _vm.FileTabs.CollectionChanged -= FileTabsChanged;
        _vm.ChatSessions.CollectionChanged -= ChatSessionsChanged; _vm.Workspaces.CollectionChanged -= WorkspacesChanged;
        _vm.Files.TreeRoots.CollectionChanged -= WorkspacesChanged; _vm.History.Items.CollectionChanged -= HistoryChanged;
        _vm.Files.Breadcrumbs.CollectionChanged -= BreadcrumbsChanged;
        _vm.CloseWindowRequested -= CloseRequested;
        foreach (var view in _pages.Values) ReleasePage(view); _pages.Clear();
    }
    private void ApplyAppearance()
    {
        FlowDirection = _vm.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _content.FlowDirection = _chatSidebar.FlowDirection = FlowDirection;
        RequestedThemeVariant = _vm.Theme switch { "dark" => ThemeVariant.Dark, "light" => ThemeVariant.Light, _ => ThemeVariant.Default };
        FontSize = _vm.FontSize;
    }
}
