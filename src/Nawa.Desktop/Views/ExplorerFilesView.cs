using System.ComponentModel;
using System.Collections.Specialized;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting.Unicode;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native Explorer contents. The shell owns the address, command and status bars.</summary>
public sealed class ExplorerFilesView : UserControl, IDisposable
{
    private readonly FilesViewModel _vm;
    private readonly Grid _layout, _content;
    private readonly Border _details;
    private readonly StackPanel _detailsBody;
    private readonly ListBox _list;
    private readonly ContentControl _browser;
    private readonly Dictionary<string, TextBlock> _headings = [];
    private readonly Dictionary<string, Button> _pinnedButtons = [];
    private CancellationTokenSource? _previewCancellation;
    private Bitmap? _previewBitmap;
    private bool _syncingSelection, _disposed, _sourceRefreshQueued;

    public ExplorerFilesView(FilesViewModel vm)
    {
        _vm = vm; DataContext = vm; Name = "NawaExplorerFiles";
        _layout = new Grid { ColumnDefinitions = new("*,0"), MinWidth = 0 };
        _layout.Classes.Add("explorer-file-content");
        _content = new Grid { RowDefinitions = new("Auto,*"), MinWidth = 0 };
        _layout.Children.Add(_content);
        _browser = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        Grid.SetRow(_browser, 1); _content.Children.Add(_browser);
        _list = new ListBox
        {
            Name = "ExplorerFileList", ItemsSource = vm.DisplayEntries, Padding = new(0), Margin = new(0), BorderThickness = new(0), Background = Brushes.Transparent, Focusable = true,
            ItemTemplate = new FuncDataTemplate<FileItem>((item, _) => item is null ? new Border() : CreateRow(item))
        };
        _list.Classes.Add("explorer-file-list");
        _list.SelectionChanged += SelectionChanged;
        _list.KeyDown += OnFileKeyDown;
        AutomationProperties.SetName(_list, ExplorerCopy.Get(vm.Text, "files"));
        _detailsBody = new StackPanel { Spacing = 16 };
        _details = new Border { Name = "ExplorerDetailsPane", Child = NativeUi.Scroll(_detailsBody), IsVisible = false, Padding = new(18, 16) };
        _details.Classes.Add("explorer-details"); Grid.SetColumn(_details, 1); _layout.Children.Add(_details);
        Content = _layout;
        vm.PropertyChanged += Changed; vm.Text.Changed += LanguageChanged;
        vm.RenameRequested += RenameAsync; vm.NewFolderRequested += NewFolderAsync;
        vm.DisplayEntries.CollectionChanged += EntriesChanged;
        AttachedToVisualTree += (_, _) => QueueSourceRefresh();
        RebuildBrowser(); UpdateDetailsVisibility(); UpdateSelection();
    }

    /// <summary>Returns keyboard commands to the files surface, including an empty folder.</summary>
    public bool FocusFiles() => _list.Focus();

    private TextBlock Copy(string key, bool secondary = false)
    {
        var label = new TextBlock { Text = ExplorerCopy.Get(_vm.Text, key), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(secondary ? "ExplorerSecondaryText" : "ExplorerText")); return label;
    }
    private TextBlock Text(string value, bool secondary = false, TextAlignment alignment = TextAlignment.Start)
    {
        var label = new TextBlock { Text = value, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextAlignment = alignment };
        label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(secondary ? "ExplorerSecondaryText" : "ExplorerText")); return label;
    }
    private TextBlock Identifier(string value, bool secondary = false, bool alignEnd = false)
    {
        // The surrounding column still follows the UI language, while filename
        // extensions, paths and size units retain their own stable order.
        var alignRight = _vm.Text.IsRightToLeft != alignEnd;
        var label = Text(value, secondary, alignRight ? TextAlignment.Right : TextAlignment.Left);
        label.FlowDirection = FlowDirection.LeftToRight;
        return label;
    }
    private static FlowDirection PreviewDirection(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            var bidi = new Codepoint((uint)rune.Value).BiDiClass;
            if (bidi == BidiClass.LeftToRight) return FlowDirection.LeftToRight;
            if (bidi is BidiClass.RightToLeft or BidiClass.ArabicLetter) return FlowDirection.RightToLeft;
        }
        return FlowDirection.LeftToRight;
    }
    private void RebuildBrowser()
    {
        // Detach the reused native list before changing its details/icon host.
        _browser.Content = null;
        if (_list.Parent is Panel panel) panel.Children.Remove(_list);
        else if (_list.Parent is Decorator decorator) decorator.Child = null;
        _pinnedButtons.Clear();
        _content.Children.Where(child => Grid.GetRow(child) == 0).ToList().ForEach(child => _content.Children.Remove(child));
        if (_vm.IsHome)
        {
            var home = new StackPanel { Spacing = 12, Margin = new(24, 18, 24, 12) };
            var heading = Copy("quickAccess"); heading.FontSize = 14; heading.FontWeight = FontWeight.SemiBold; home.Children.Add(heading);
            var pins = new ItemsControl { ItemsSource = _vm.PinnedFolders, ItemTemplate = new FuncDataTemplate<FileItem>((item, _) => item is null ? new Border() : CreatePinnedFolder(item)) };
            pins.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }); home.Children.Add(pins);
            var hint = Copy("noPinnedFolders", true); NativeUi.Visible(hint, nameof(FilesViewModel.HasPinnedFolders), true); home.Children.Add(hint);
            var pin = new Button { Content = NativeUi.Row(ExplorerIcon.Create("folder", 16), Copy("pinFolder")), Command = _vm.BrowseFolder, HorizontalAlignment = HorizontalAlignment.Left };
            pin.Classes.Add("explorer-command"); NativeUi.Visible(pin, nameof(FilesViewModel.HasPinnedFolders), true); home.Children.Add(pin);
            var recent = Copy("recent"); recent.FontSize = 14; recent.FontWeight = FontWeight.SemiBold; recent.Margin = new(0, 10, 0, 0); home.Children.Add(recent);
            _content.Children.Add(home);
        }
        _headings.Clear();
        _list.ItemTemplate = new FuncDataTemplate<FileItem>((item, _) => item is null ? new Border() : _vm.IsIconsView ? CreateTile(item) : CreateRow(item));
        _list.ItemsPanel = _vm.IsIconsView
            ? new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal })
            : new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        if (_vm.IsIconsView)
        {
            _list.Margin = new(16, 8); _list.MinWidth = 0;
            _browser.Content = WithEmptyState(_list);
        }
        else
        {
            _list.Margin = new(0); _list.MinWidth = 680;
            var table = new Grid { RowDefinitions = new("34,*"), MinWidth = 680, Margin = new(12, 0, 12, 0) };
            var headers = new Grid { ColumnDefinitions = new("26,3*,84,90,130,100,70"), Margin = new(10, 0, 22, 0) };
            headers.Classes.Add("explorer-column-header");
            var sourcesHeader = ExplorerIcon.Create("check", 14); ToolTip.SetTip(sourcesHeader, _vm.Text["sourcesHint"]); headers.Children.Add(sourcesHeader);
            var columns = new[] { "name", "searchReadiness", "analysisReadiness", "modified", "type", "size" };
            for (var index = 0; index < columns.Length; index++)
            {
                var key = columns[index]; var label = Copy(key, true); _headings[key] = label;
                var button = new Button { Name = "ExplorerSort" + key, Content = label, Command = key is "searchReadiness" or "analysisReadiness" ? _vm.RefreshSourceStatus : _vm.SetSort, CommandParameter = key, Padding = new(4, 4), HorizontalContentAlignment = key == "size" ? HorizontalAlignment.Right : HorizontalAlignment.Left };
                button.Classes.Add("explorer-column-header"); AutomationProperties.SetName(button, ExplorerCopy.Get(_vm.Text, key));
                Grid.SetColumn(button, index + 1); headers.Children.Add(button);
            }
            table.Children.Add(headers); var rows = WithEmptyState(_list); Grid.SetRow(rows, 1); table.Children.Add(rows);
            _browser.Content = new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }
        UpdateSortHeadings(); UpdateSelection();
    }
    private Control WithEmptyState(Control list)
    {
        var layer = new Grid(); layer.Children.Add(list);
        var empty = new TextBlock { Text = _vm.EmptyMessage, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new(24, 28), TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
        empty.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("ExplorerSecondaryText"));
        empty.Bind(TextBlock.TextProperty, new Binding(nameof(FilesViewModel.EmptyMessage)));
        NativeUi.Visible(empty, nameof(FilesViewModel.HasEntries), true); empty.Classes.Add("explorer-empty"); layer.Children.Add(empty); return layer;
    }
    private Control CreatePinnedFolder(FileItem item)
    {
        var button = new Button { Content = NativeUi.Row(ExplorerIcon.Create("folder", 34), Identifier(item.Name)), Width = 220, Height = 64, Margin = new(0, 0, 12, 6), Padding = new(10), Command = new RelayCommand(() => _vm.SelectedEntry = item), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.Classes.Add("explorer-file-tile"); _pinnedButtons[item.Path] = button;
        ConfigureItem(button, item);
        button.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _vm.Open.Execute(item); e.Handled = true; } };
        return button;
    }
    private Control CreateRow(FileItem item)
    {
        var grid = new Grid { Name = "NawaExplorerFileRow", ColumnDefinitions = new("26,3*,84,90,130,100,70"), Height = 28, Margin = new(4, 0, 2, 0) };
        var state = _vm.SourceFor(item);
        if (!item.IsDirectory) grid.Children.Add(SourceCheckbox(state));
        var name = new Grid { ColumnDefinitions = new("20,*,18"), ColumnSpacing = 5 };
        name.Children.Add(ExplorerFileIcon.Create(item.Path, item.Kind, item.IsDirectory, 16));
        var label = Identifier(item.Name); Grid.SetColumn(label, 1); name.Children.Add(label);
        if (item.Starred) { var star = ExplorerIcon.Create("star", 12); Grid.SetColumn(star, 2); name.Children.Add(star); }
        Grid.SetColumn(name, 1); grid.Children.Add(name);
        var search = SourceStatus(state, false); Grid.SetColumn(search, 2); grid.Children.Add(search);
        var analysis = SourceStatus(state, true); Grid.SetColumn(analysis, 3); grid.Children.Add(analysis);
        var modified = Text(_vm.ModifiedLabel(item), true); modified.Margin = new(8, 0); Grid.SetColumn(modified, 4); grid.Children.Add(modified);
        var type = Text(_vm.FileType(item), true); type.Margin = new(8, 0); Grid.SetColumn(type, 5); grid.Children.Add(type);
        var size = Identifier(item.SizeLabel, true, true); size.Margin = new(4, 0, 8, 0); Grid.SetColumn(size, 6); grid.Children.Add(size);
        ConfigureItem(grid, item); return grid;
    }
    private CheckBox SourceCheckbox(FileSourceState state)
    {
        var check = new ExplorerSelectionBox { Name = "NawaFileSourceCheck", DataContext = state };
        check.Classes.Add("file-source-check"); check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FileSourceState.IsIncluded)) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(check, _vm.Text["includeFileInNextMessage"] + " · " + Path.GetFileName(state.Path)); ToolTip.SetTip(check, _vm.Text["includeFileInNextMessage"]);
        check.AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        check.Tapped += (_, e) => e.Handled = true; check.DoubleTapped += (_, e) => e.Handled = true;
        return check;
    }
    private Control SourceStatus(FileSourceState state, bool analysis)
    {
        var panel = new Grid { DataContext = state, ColumnDefinitions = new("18,*"), Margin = new(4, 0), ColumnSpacing = 2 };
        if (state.CanInclude)
        {
            var icon = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
            if (analysis) icon.Content = ExplorerIcon.Create("chart", 13);
            else icon.Bind(ContentControl.ContentProperty, new Binding(nameof(FileSourceState.SearchIcon)) { Converter = new Avalonia.Data.Converters.FuncValueConverter<string, Control>(value => ExplorerIcon.Create(value ?? "search", 13)) });
            if (analysis) panel.Children.Add(icon);
            else
            {
                var iconLayer = new Grid(); iconLayer.Children.Add(icon);
                var advisory = ExplorerIcon.Create("warning", 7); advisory.Name = "NawaIndexAdvisory"; advisory.HorizontalAlignment = HorizontalAlignment.Right; advisory.VerticalAlignment = VerticalAlignment.Bottom;
                advisory.Bind(IsVisibleProperty, new Binding(nameof(FileSourceState.HasIndexAdvisory))); iconLayer.Children.Add(advisory); panel.Children.Add(iconLayer);
            }
            var text = Text("", true); text.FontSize = 11; text.Bind(TextBlock.TextProperty, new Binding(analysis ? nameof(FileSourceState.AnalysisLabel) : nameof(FileSourceState.SearchLabel))); Grid.SetColumn(text, 1); panel.Children.Add(text);
            panel.Bind(ToolTip.TipProperty, new Binding(analysis ? nameof(FileSourceState.AnalysisDetail) : nameof(FileSourceState.SearchDetail)));
        }
        return panel;
    }
    private Control CreateTile(FileItem item)
    {
        var icon = ExplorerFileIcon.Create(item.Path, item.Kind, item.IsDirectory, 48);
        var name = Identifier(item.Name); name.TextWrapping = TextWrapping.Wrap; name.TextAlignment = TextAlignment.Center; name.MaxHeight = 38;
        var panel = new StackPanel { Width = 128, Spacing = 6, Margin = new(5), HorizontalAlignment = HorizontalAlignment.Center };
        var top = new Grid(); icon.HorizontalAlignment = HorizontalAlignment.Center; top.Children.Add(icon);
        if (!item.IsDirectory) { var check = SourceCheckbox(_vm.SourceFor(item)); check.HorizontalAlignment = HorizontalAlignment.Left; check.VerticalAlignment = VerticalAlignment.Top; top.Children.Add(check); }
        panel.Children.Add(top); panel.Children.Add(name);
        if (!item.IsDirectory) panel.Children.Add(SourceStatus(_vm.SourceFor(item), false));
        ConfigureItem(panel, item); return panel;
    }
    private void ConfigureItem(Control control, FileItem item)
    {
        ToolTip.SetTip(control, Identifier(item.Path)); AutomationProperties.SetName(control, item.Name);
        var selectOnly = false;
        static bool IsSourceCheck(object? source) => source is Control child && (child is CheckBox || child.GetVisualAncestors().OfType<CheckBox>().Any());
        control.Tapped += (_, e) => { if (item.IsDirectory || selectOnly || IsSourceCheck(e.Source)) return; _vm.SelectedEntry = item; _vm.Open.Execute(item); e.Handled = true; };
        control.DoubleTapped += (_, e) => { if (!item.IsDirectory || IsSourceCheck(e.Source)) return; _vm.SelectedEntry = item; _vm.Open.Execute(item); e.Handled = true; };
        control.PointerPressed += (_, e) => { selectOnly = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0; if (e.GetCurrentPoint(control).Properties.IsRightButtonPressed) { _vm.SelectedEntry = item; _list.SelectedItem = item; } };
        control.ContextMenu = ItemMenu(item);
    }
    private ContextMenu ItemMenu(FileItem item)
    {
        var menu = new ContextMenu();
        void Add(string key, string icon, System.Windows.Input.ICommand command, object? parameter = null) => menu.Items.Add(new MenuItem { Header = ExplorerCopy.Get(_vm.Text, key), Icon = ExplorerIcon.Create(icon), Command = command, CommandParameter = parameter });
        Add("open", "open", _vm.Open, item);
        if (!item.IsDirectory)
        {
            Add("includeFileInNextMessage", "chat", new RelayCommand(() => { var source = _vm.SourceFor(item); source.IsIncluded = !source.IsIncluded; }));
            if (_vm.SourceFor(item).CanAnalyze) Add("reviewTableSource", "chart", _vm.ReviewTableSource, item);
            Add("refreshSourceStatus", "refresh", _vm.RefreshSourceStatus);
        }
        menu.Items.Add(new Separator());
        Add("cut", "cut", _vm.CutSelection); Add("copy", "copy", _vm.CopySelection); Add("rename", "rename", _vm.RequestRename); Add("delete", "delete", _vm.Delete);
        menu.Items.Add(new Separator()); Add("copyAsPath", "copy", _vm.CopyPath); Add("openFileLocation", "folder", _vm.Reveal);
        Add(item.Starred ? "removeFromFavorites" : "addToFavorites", "star", _vm.Star);
        Add("properties", "details", new RelayCommand(() => { _vm.SelectedEntry = item; _vm.DetailsVisible = true; }));
        return menu;
    }
    private void SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _vm.IsRefreshingDisplay) return;
        if (_list.SelectedItem is FileItem item) _vm.SelectedEntry = item;
        else if (_vm.SelectedEntry is { } previous && _vm.DisplayEntries.Any(item => item.Path == previous.Path)) _vm.SelectedEntry = null;
    }
    private void OnFileKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm.SelectedEntry is not null) { _vm.Open.Execute(_vm.SelectedEntry); e.Handled = true; }
        else if (e.Key == Key.F2) { _vm.RequestRename.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Delete) { _vm.Delete.Execute(null); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C) { _vm.CopySelection.Execute(null); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.X) { _vm.CutSelection.Execute(null); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.V) { _vm.PasteSelection.Execute(null); e.Handled = true; }
    }
    private void UpdateSelection()
    {
        _syncingSelection = true;
        try { _list.SelectedItem = _vm.SelectedEntry is { } selected ? _vm.DisplayEntries.FirstOrDefault(item => item.Path == selected.Path) : null; }
        finally { _syncingSelection = false; }
        foreach (var (path, button) in _pinnedButtons) button.Classes.Set("selected", _vm.SelectedEntry?.Path == path);
        if (_vm.DetailsVisible) _ = UpdateDetailsAsync();
    }
    private void UpdateSortHeadings()
    {
        foreach (var (key, label) in _headings) label.Text = ExplorerCopy.Get(_vm.Text, key) + (_vm.SortColumn == key ? _vm.SortDescending ? "  ↓" : "  ↑" : "");
    }
    private void UpdateDetailsVisibility()
    {
        _layout.ColumnDefinitions[1].Width = new GridLength(_vm.DetailsVisible ? 280 : 0); _details.IsVisible = _vm.DetailsVisible;
        if (_vm.DetailsVisible) _ = UpdateDetailsAsync(); else { _previewCancellation?.Cancel(); _previewBitmap?.Dispose(); _previewBitmap = null; }
    }
    private async Task UpdateDetailsAsync()
    {
        _previewCancellation?.Cancel(); _previewCancellation?.Dispose(); var cancellation = _previewCancellation = new CancellationTokenSource();
        _previewBitmap?.Dispose(); _previewBitmap = null; _detailsBody.Children.Clear();
        var heading = new Grid { ColumnDefinitions = new("*,Auto") }; var title = Copy("details"); title.FontSize = 17; title.FontWeight = FontWeight.SemiBold; heading.Children.Add(title);
        var close = new Button { Content = ExplorerIcon.Create("close", 12), Command = _vm.ToggleDetails, Width = 28, Height = 28, Padding = new(6) }; close.Classes.Add("explorer-icon-button"); AutomationProperties.SetName(close, _vm.Text["close"]); Grid.SetColumn(close, 1); heading.Children.Add(close); _detailsBody.Children.Add(heading);
        if (_vm.SelectedEntry is not { } item) { _detailsBody.Children.Add(Copy("selectForDetails", true)); return; }
        var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 132, MaxHeight = 240, Content = ExplorerFileIcon.Create(item.Path, item.Kind, item.IsDirectory, 64) };
        _detailsBody.Children.Add(preview);
        var name = Identifier(item.Name); name.FontSize = 16; name.FontWeight = FontWeight.SemiBold; name.TextWrapping = TextWrapping.Wrap; _detailsBody.Children.Add(name);
        AddDetail("type", _vm.FileType(item)); if (!item.IsDirectory) AddDetail("size", item.SizeLabel, true);
        if (_vm.ModifiedLabel(item).Length > 0) AddDetail("modified", _vm.ModifiedLabel(item));
        AddDetail("location", item.Path, true);
        var open = new Button { Content = NativeUi.Row(ExplorerIcon.Create("open", 16), Copy("open")), Command = _vm.Open, CommandParameter = item, HorizontalAlignment = HorizontalAlignment.Left }; open.Classes.Add("explorer-command"); _detailsBody.Children.Add(open);
        if (item.IsDirectory || item.Size > 12 * 1024 * 1024) return;
        try
        {
            byte[]? imageBytes = null;
            if (item.Kind == "image" && !System.IO.Path.GetExtension(item.Path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                imageBytes = await ReadPreviewBytesAsync(item.Path, 12 * 1024 * 1024, cancellation.Token);
                using var codec = SkiaSharp.SKCodec.Create(new SkiaSharp.SKMemoryStream(imageBytes));
                if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 40_000_000)
                    throw new InvalidDataException("Image preview dimensions exceed the supported bound.");
            }
            else if (item.Kind == "pdf") imageBytes = await PdfRendering.RenderPageAsync(await ReadPreviewBytesAsync(item.Path, 12 * 1024 * 1024, cancellation.Token), 1, 600, cancellation.Token);
            else if (item.Kind is "text" or "markdown" && item.Size <= 64 * 1024)
            {
                var source = System.Text.Encoding.UTF8.GetString(await ReadPreviewBytesAsync(item.Path, 64 * 1024, cancellation.Token));
                if (source.IndexOf('\0') < 0 && !cancellation.IsCancellationRequested && ReferenceEquals(_previewCancellation, cancellation))
                {
                    preview.Content = new TextBlock { Text = source[..Math.Min(source.Length, 1200)], FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxHeight = 220, ClipToBounds = true, FlowDirection = PreviewDirection(source), TextAlignment = TextAlignment.Start };
                }
            }
            if (imageBytes is not null && !cancellation.IsCancellationRequested && ReferenceEquals(_previewCancellation, cancellation))
            {
                using var bytes = new MemoryStream(imageBytes, false);
                _previewBitmap = Bitmap.DecodeToWidth(bytes, 500);
                preview.Content = new Image { Source = _previewBitmap, Stretch = Stretch.Uniform, MaxHeight = 232, MaxWidth = 244 };
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // Metadata remains useful for unsupported or concurrently removed files.
            if (!cancellation.IsCancellationRequested && ReferenceEquals(_previewCancellation, cancellation))
            {
                ToolTip.SetTip(preview, ExplorerCopy.Get(_vm.Text, "previewUnavailable"));
                _detailsBody.Children.Add(Copy("previewUnavailable", true));
            }
        }
    }
    private static async Task<byte[]> ReadPreviewBytesAsync(string path, int maximumBytes, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length > maximumBytes) throw new IOException("Preview size limit exceeded.");
        using var output = new MemoryStream(); var buffer = new byte[65536];
        int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + count > maximumBytes) throw new IOException("Preview size limit exceeded.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
    private void AddDetail(string key, string value, bool identifier = false)
    {
        var row = new StackPanel { Spacing = 4 }; row.Children.Add(Copy(key, true));
        var text = new SelectableTextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        if (identifier) { text.FlowDirection = FlowDirection.LeftToRight; text.TextAlignment = _vm.Text.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left; }
        row.Children.Add(text); _detailsBody.Children.Add(row);
    }

    private Task RenameAsync() => NameDialogAsync(false);
    private Task NewFolderAsync() => NameDialogAsync(true);
    private async Task NameDialogAsync(bool folder)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || (!folder && _vm.SelectedEntry is null)) return;
        var initial = folder ? ExplorerCopy.Get(_vm.Text, "newFolder") : _vm.SelectedEntry!.Name;
        var input = new TextBox { Name = folder ? "ExplorerNewFolderName" : "ExplorerRenameName", Text = initial, MinWidth = 320, FlowDirection = FlowDirection.LeftToRight, TextAlignment = _vm.Text.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left };
        var accept = new Button { Name = "ExplorerNameAccept", Content = ExplorerCopy.Get(_vm.Text, folder ? "create" : "save"), IsDefault = true };
        var cancel = new Button { Content = ExplorerCopy.Get(_vm.Text, "cancel"), IsCancel = true };
        var buttons = NativeUi.Row(accept, cancel); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var body = NativeUi.Stack(Copy(folder ? "folderName" : "fileName"), input, buttons); body.Margin = new(22);
        var window = new Window { Name = folder ? "ExplorerNewFolderDialog" : "ExplorerRenameDialog", Title = ExplorerCopy.Get(_vm.Text, folder ? "newFolder" : "rename"), Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body, FlowDirection = owner.FlowDirection, RequestedThemeVariant = owner.ActualThemeVariant };
        window.Classes.Add("explorer-window"); NativeUi.Theme(window);
        accept.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) window.Close(true); };
        cancel.Click += (_, _) => window.Close(false);
        window.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        if (!await window.ShowDialog<bool>(owner)) return;
        if (folder) { _vm.NewKind = "folder"; _vm.NewName = input.Text ?? ""; await _vm.Create.ExecuteAsync(); }
        else { _vm.RenameName = input.Text ?? ""; await _vm.Rename.ExecuteAsync(); }
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FilesViewModel.ViewMode) or nameof(FilesViewModel.Collection)) RebuildBrowser();
        if (e.PropertyName is nameof(FilesViewModel.SortColumn) or nameof(FilesViewModel.SortDescending)) UpdateSortHeadings();
        if (e.PropertyName == nameof(FilesViewModel.SelectedEntry)) UpdateSelection();
        if (e.PropertyName == nameof(FilesViewModel.DetailsVisible)) UpdateDetailsVisibility();
    }
    private void EntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueSourceRefresh();
    private void QueueSourceRefresh()
    {
        if (_sourceRefreshQueued || _disposed || TopLevel.GetTopLevel(this) is null) return;
        _sourceRefreshQueued = true;
        Dispatcher.UIThread.Post(async () => { _sourceRefreshQueued = false; if (!_disposed && TopLevel.GetTopLevel(this) is not null) await _vm.RefreshSourceStatusSafelyAsync(); }, DispatcherPriority.Background);
    }
    private void LanguageChanged() { RebuildBrowser(); if (_vm.DetailsVisible) _ = UpdateDetailsAsync(); }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _vm.PropertyChanged -= Changed; _vm.Text.Changed -= LanguageChanged; _vm.RenameRequested -= RenameAsync; _vm.NewFolderRequested -= NewFolderAsync;
        _vm.DisplayEntries.CollectionChanged -= EntriesChanged;
        _list.SelectionChanged -= SelectionChanged; _list.KeyDown -= OnFileKeyDown;
        _previewCancellation?.Cancel(); _previewCancellation?.Dispose(); _previewBitmap?.Dispose();
    }
}
