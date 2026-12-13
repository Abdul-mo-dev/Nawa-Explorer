using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using System.Runtime.InteropServices;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class MainWindow
{
    private StackPanel _navigationItems = null!;
    private readonly List<(Button Button, string Kind, string Value)> _navigationRows = [];
    private bool _drivesExpanded = true;

    private Control CreateExplorerNavigation()
    {
        _navigationItems = new StackPanel { Name = "NawaExplorerNavigationItems", Spacing = 0, Margin = new(4, 8, 4, 8) };
        AutomationProperties.SetName(_navigationItems, L("navigationPane"));
        RebuildNavigation();
        var scroll = new ScrollViewer { Content = _navigationItems, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return scroll;
    }
    private void RebuildNavigation()
    {
        if (_navigationItems is null || _closed) return;
        _navigationItems.Children.Clear(); _navigationRows.Clear();
        var collapse = ExplorerButton(_vm.IsNavigationCollapsed ? "expandNavigation" : "collapseNavigation", _vm.IsNavigationCollapsed ? "chevron-right" : "back", _vm.ToggleNavigationPane, text: !_vm.IsNavigationCollapsed);
        collapse.Name = "NawaNavigationCollapse"; collapse.HorizontalAlignment = HorizontalAlignment.Stretch; collapse.MinHeight = 36;
        _navigationItems.Children.Add(collapse);
        if (_vm.IsNavigationCollapsed)
        {
            foreach (var (page, icon) in new[] { ("agent", "chat"), ("files", "folder"), ("history", "history"), ("knowledge", "library"), ("analytics", "chart"), ("media", "image"), ("settings", "settings"), ("guide", "help") })
            {
                var button = ExplorerButton(page, icon, page == "settings" ? _vm.OpenSettings : _vm.Navigate, page == "settings" ? "general" : page);
                button.Name = "NawaExplorerNav" + char.ToUpperInvariant(page[0]) + page[1..]; button.Width = 40; button.Height = 40; button.Padding = new(10);
                button.HorizontalAlignment = HorizontalAlignment.Center; _navigationRows.Add((button, "page", page)); _navigationItems.Children.Add(button);
            }
            UpdateNavigationSelection(); return;
        }
        _navigationItems.Children.Add(NavigationDestination("home", "home", "home", () => _vm.Files.ShowHomeAsync()));
        _navigationItems.Children.Add(NavigationDestination("recent", "history", "recent", () => _vm.Files.ShowRecent.ExecuteAsync()));
        _navigationItems.Children.Add(NavigationDestination("favorites", "star", "starred", () => _vm.Files.ShowStarred.ExecuteAsync()));
        NavigationSeparator();
        var used = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var (key, path) in KnownFolders())
        {
            if (path.Length == 0 || !Directory.Exists(path) || !used.Add(path)) continue;
            _navigationItems.Children.Add(FolderNavigation(path, L(key), key, 0, pinned: false));
        }
        foreach (var root in _vm.Files.TreeRoots)
        {
            if (!used.Add(root.Path)) continue;
            AddTreeFolder(root, 0);
        }
        var pin = ExplorerButton("pinFolder", "folder-plus", _vm.Files.BrowseFolder, text: true);
        pin.Classes.Remove("explorer-command"); pin.Classes.Add("explorer-nav-item"); _navigationItems.Children.Add(pin);
        NavigationSeparator();
        var pcRow = new Grid { ColumnDefinitions = new("24,*") };
        var disclosure = ExplorerButton("thisPc", _drivesExpanded ? "chevron-down" : "chevron-right", new RelayCommand(() => { _drivesExpanded = !_drivesExpanded; RebuildNavigation(); }));
        disclosure.Width = 24; disclosure.Padding = new(7); pcRow.Children.Add(disclosure);
        var pc = NavigationDestination("thisPc", "computer", "this-pc", () => _vm.Files.ShowThisPc.ExecuteAsync()); pc.Margin = new(0, 1, 4, 1); Grid.SetColumn(pc, 1); pcRow.Children.Add(pc); _navigationItems.Children.Add(pcRow);
        if (_drivesExpanded)
        {
            foreach (var drive in DriveInfo.GetDrives().Where(IsReadyDrive).Take(24))
            {
                var label = drive.Name;
                try
                {
                    var root = drive.Name.TrimEnd('\\', '/'); if (root.Length == 0) root = drive.Name;
                    if (drive.VolumeLabel.Length > 0 && drive.VolumeLabel != drive.Name) label = drive.VolumeLabel + " (" + root + ")";
                    else if (OperatingSystem.IsWindows()) label = L("localDisk") + " (" + root + ")";
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                _navigationItems.Children.Add(FolderNavigation(drive.RootDirectory.FullName, label, "drive", 1));
            }
        }
        var connections = ExplorerButton("connections", "cloud", _vm.OpenSettings, "connections", true); connections.Classes.Remove("explorer-command"); connections.Classes.Add("explorer-nav-item"); _navigationItems.Children.Add(connections);
        NavigationSeparator();
        _navigationItems.Children.Add(new TextBlock { Text = "Nawa", FontSize = 12, FontWeight = FontWeight.SemiBold, Opacity = .65, Margin = new(12, 8, 8, 5) });
        foreach (var (page, icon) in new[] { ("agent", "chat"), ("history", "history"), ("knowledge", "library"), ("analytics", "chart"), ("media", "image") })
        {
            var button = ExplorerButton(page, icon, _vm.Navigate, page, true); button.Classes.Remove("explorer-command"); button.Classes.Add("explorer-nav-item");
            button.Name = "NawaExplorerNav" + char.ToUpperInvariant(page[0]) + page[1..]; _navigationRows.Add((button, "page", page)); _navigationItems.Children.Add(button);
        }
        NavigationSeparator();
        var settings = ExplorerButton("settings", "settings", _vm.OpenSettings, text: true); settings.Classes.Remove("explorer-command"); settings.Classes.Add("explorer-nav-item"); _navigationRows.Add((settings, "page", "settings")); _navigationItems.Children.Add(settings);
        var guide = ExplorerButton("guide", "help", _vm.Navigate, "guide", true); guide.Classes.Remove("explorer-command"); guide.Classes.Add("explorer-nav-item"); _navigationRows.Add((guide, "page", "guide")); _navigationItems.Children.Add(guide);
        UpdateNavigationSelection();
    }
    private static bool IsReadyDrive(DriveInfo drive)
    {
        try { return drive.IsReady && (OperatingSystem.IsWindows() || drive.Name == "/"); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    private static IEnumerable<(string Key, string Path)> KnownFolders()
    {
        yield return ("desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        yield return ("downloads", DownloadsFolder());
        yield return ("documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        yield return ("pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        yield return ("music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        yield return ("videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
    }
    private static string DownloadsFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            nint path = 0;
            try
            {
                if (SHGetKnownFolderPath(ref id, 0, 0, out path) == 0 && path != 0)
                    return Marshal.PtrToStringUni(path) ?? "";
            }
            finally { if (path != 0) Marshal.FreeCoTaskMem(path); }
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length == 0 ? "" : Path.Combine(profile, "Downloads");
    }
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, nint token, out nint path);
    private Control NavigationDestination(string key, string icon, string collection, Func<Task> navigate)
    {
        var button = ExplorerButton(key, icon, Action(() => _vm.NavigateFilesAsync(navigate)), text: true);
        button.Classes.Remove("explorer-command"); button.Classes.Add("explorer-nav-item"); button.Name = "NawaExplorerNav" + char.ToUpperInvariant(key[0]) + key[1..];
        _navigationRows.Add((button, "collection", collection)); return button;
    }
    private Button FolderNavigation(string path, string name, string icon, int depth, bool pinned = false)
    {
        var row = new Grid { ColumnDefinitions = new("20,*,16"), ColumnSpacing = 7 };
        row.Children.Add(ExplorerIcon.Create(icon));
        var label = new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 1); row.Children.Add(label);
        if (pinned) { var mark = ExplorerIcon.Create("pin", 11); mark.Opacity = .65; Grid.SetColumn(mark, 2); row.Children.Add(mark); }
        var button = new Button { Content = row, Command = Action(() => _vm.NavigateFilesAsync(() => _vm.Files.NavigateToFolderAsync(path))), Margin = new(4 + depth * 16, 1, 4, 1) };
        button.Classes.Add("explorer-nav-item"); AutomationProperties.SetName(button, name); ToolTip.SetTip(button, path);
        _navigationRows.Add((button, "path", path)); return button;
    }
    private void AddTreeFolder(FileTreeNode node, int depth)
    {
        if (depth > 8) return;
        var row = new Grid { ColumnDefinitions = new("24,*"), Margin = new(depth * 14, 0, 0, 0) };
        if (node.HasChildren)
        {
            var toggle = ExplorerButton(node.Name, node.IsExpanded ? "chevron-down" : "chevron-right", Action(async () => { await _vm.Files.ToggleNode.ExecuteAsync(node); RebuildNavigation(); }));
            toggle.Width = 24; toggle.Padding = new(7); row.Children.Add(toggle);
        }
        var folder = FolderNavigation(node.Path, node.Name, "folder", 0, depth == 0); folder.Margin = new(0, 1, 4, 1);
        if (depth == 0)
        {
            var menu = new ContextMenu(); menu.Items.Add(ExplorerMenu("unpinFolder", "pin", _vm.Files.RemoveWorkspace, node.Workspace)); folder.ContextMenu = menu;
        }
        Grid.SetColumn(folder, 1); row.Children.Add(folder); _navigationItems.Children.Add(row);
        if (node.IsExpanded) foreach (var child in node.Children.Where(child => child.IsDirectory)) AddTreeFolder(child, depth + 1);
    }
    private void NavigationSeparator() => _navigationItems.Children.Add(new Separator { Margin = new(10, 8) });
    private void UpdateNavigationSelection()
    {
        foreach (var (button, kind, value) in _navigationRows)
        {
            var selected = kind switch
            {
                "page" => value == "history" ? _vm.IsHistoryOpen : _vm.SelectedPageKey == value,
                "collection" => _vm.IsFilesPage && _vm.Files.Collection == value,
                "path" => _vm.IsFilesPage && _vm.Files.IsFileLocation && string.Equals(_vm.Files.CurrentPath, value, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
                _ => false
            };
            button.Classes.Set("active", selected);
        }
    }
}
