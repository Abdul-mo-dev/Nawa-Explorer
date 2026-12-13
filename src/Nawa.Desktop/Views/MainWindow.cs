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
    private readonly Border _navigation, _historyPanel;
    private readonly GridSplitter _splitter;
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
        var root = new Grid { Name = "NawaExplorerShell", RowDefinitions = new("40,48,48,Auto,*,24") };
        root.Children.Add(CreateExplorerTitleBar());
        var address = CreateExplorerAddressRow(); Grid.SetRow(address, 1); root.Children.Add(address);
        var commands = CreateExplorerCommandBar(); Grid.SetRow(commands, 2); root.Children.Add(commands);
        var error = new Border { Padding = new(12, 6), Child = ErrorBanner() }; error.Classes.Add("error"); NativeUi.Visible(error, "HasError"); Grid.SetRow(error, 3); root.Children.Add(error);
        _body = new Grid { ColumnDefinitions = new("230,1,*"), ClipToBounds = true };
        Grid.SetRow(_body, 4); root.Children.Add(_body);
        _navigation = new Border { Name = "NawaExplorerNavigation", Child = CreateExplorerNavigation(), ClipToBounds = true };
        _navigation.Classes.Add("explorer-navigation"); _body.Children.Add(_navigation);
        _splitter = new GridSplitter { Width = 3, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
        Grid.SetColumn(_splitter, 1); _body.Children.Add(_splitter);
        _splitter.DragCompleted += (_, _) => _navigationWidth = Math.Clamp(_body.ColumnDefinitions[0].ActualWidth, 180, 360);
        _content = new ContentControl { Name = "NawaMainContent", MinWidth = 0, ClipToBounds = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            ContentTemplate = new FuncDataTemplate<object>((value, _) => value is null ? new Border() : PageFor(value)) };
        _content.Bind(ContentControl.ContentProperty, new Binding("CurrentPage")); Grid.SetColumn(_content, 2); _body.Children.Add(_content);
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
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new(238, 8, 8, 8) };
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
            ChatSessionViewModel chat => new ChatView(chat, _vm),
            KnowledgeViewModel knowledge => new KnowledgeView(knowledge),
            AnalyticsViewModel analytics => new AnalyticsView(analytics),
            MediaViewModel media => new MediaView(media),
            GuideViewModel guide => new GuideView(guide),
            DocumentTabViewModel document => new DocumentView(document),
            _ => new Border()
        };
        _pages.Add(page, view); return view;
    }
    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.SelectedPageKey) or nameof(ShellViewModel.SelectedDocument) or nameof(ShellViewModel.SelectedFileTab)) { RebuildTabs(); UpdateChrome(); }
        if (e.PropertyName is nameof(ShellViewModel.IsFilesPanelOpen) or nameof(ShellViewModel.IsHistoryOpen)) { UpdateShellLayout(); UpdateChrome(); }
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
        var shown = _vm.IsFilesPanelOpen;
        _body.ColumnDefinitions[0].MinWidth = shown ? 180 : 0;
        _body.ColumnDefinitions[0].MaxWidth = shown ? 360 : double.PositiveInfinity;
        _body.ColumnDefinitions[0].Width = new GridLength(shown ? Math.Min(_navigationWidth, Bounds.Width > 0 && Bounds.Width < 950 ? 200 : 360) : 0);
        _body.ColumnDefinitions[1].Width = new GridLength(shown ? 1 : 0);
        _navigation.IsVisible = shown; _splitter.IsVisible = shown;
        _historyLayer.IsVisible = _vm.IsHistoryOpen;
        _content.IsEnabled = !_vm.IsHistoryOpen;
        if (_vm.IsHistoryOpen && !_historyShown)
            Dispatcher.UIThread.Post(() => _historyPanel.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(), DispatcherPriority.Loaded);
        _historyShown = _vm.IsHistoryOpen;
        _historyPanel.Margin = new(shown && Bounds.Width >= 950 ? _navigationWidth + 8 : 8, 8, 8, 8);
        _historyPanel.Height = Math.Min(Math.Clamp(_vm.History.Items.Count * 66 + 162, 230, 520), Math.Max(220, Bounds.Height - 180));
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
            if (_pages.Remove(closed, out var view) && view is IDisposable disposable) disposable.Dispose();
        RebuildTabs(); UpdateChrome();
    }
    private void FileTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildTabs();
    private void BreadcrumbsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateAddress();
    private void WorkspacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildNavigation();
    private void HistoryChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateShellLayout();
    private void ChatSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var closed in _pages.Keys.OfType<ChatSessionViewModel>().Where(item => !_vm.ChatSessions.Contains(item)).ToArray())
            if (_pages.Remove(closed, out var view) && view is IDisposable disposable) disposable.Dispose();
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
        foreach (var view in _pages.Values.OfType<IDisposable>()) view.Dispose(); _pages.Clear();
    }
    private void ApplyAppearance()
    {
        FlowDirection = _vm.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        RequestedThemeVariant = _vm.Theme switch { "dark" => ThemeVariant.Dark, "light" => ThemeVariant.Light, _ => ThemeVariant.Default };
        FontSize = _vm.FontSize;
    }
}
