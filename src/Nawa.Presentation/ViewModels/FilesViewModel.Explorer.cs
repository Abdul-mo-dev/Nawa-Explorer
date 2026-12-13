using System.Collections.ObjectModel;
using System.Globalization;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed record ExplorerBreadcrumb(string Label, string Path);
public sealed record ExplorerLocation(string Collection, string Path, string Query);
public sealed record ExplorerNavigationState(string Collection, string Path, string Query, string ViewMode, string SortColumn,
    bool SortDescending, bool DetailsVisible, IReadOnlyList<ExplorerLocation> Back, IReadOnlyList<ExplorerLocation> Forward,
    string SearchDirectory, ExplorerLocation? SearchReturn, string? SelectedPath = null);

/// <summary>Native Explorer navigation. Changing a location never opens, edits or closes a document.</summary>
public sealed partial class FilesViewModel
{
    private readonly List<ExplorerLocation> _back = [], _forward = [];
    private readonly SemaphoreSlim _navigationGate = new(1, 1);
    private string _addressText = "", _viewMode = "details", _sortColumn = "name", _searchDirectory = "";
    private bool _sortDescending, _detailsVisible, _updatingEntries;
    private long _loadRevision;
    private ExplorerLocation? _searchReturn;
    public ObservableCollection<FileItem> DisplayEntries { get; } = [];
    public ObservableCollection<FileItem> PinnedFolders { get; } = [];
    public ObservableCollection<ExplorerBreadcrumb> Breadcrumbs { get; } = [];
    public AsyncCommand Back { get; private set; } = null!;
    public AsyncCommand Forward { get; private set; } = null!;
    public AsyncCommand ShowHome { get; private set; } = null!;
    public AsyncCommand ShowThisPc { get; private set; } = null!;
    public AsyncCommand CopyPath { get; private set; } = null!;
    public AsyncCommand RequestRename { get; private set; } = null!;
    public AsyncCommand RequestNewFolder { get; private set; } = null!;
    public RelayCommand SetViewMode { get; private set; } = null!;
    public RelayCommand SetSort { get; private set; } = null!;
    public RelayCommand ToggleSortDirection { get; private set; } = null!;
    public RelayCommand ToggleDetails { get; private set; } = null!;
    public event Func<Task>? RenameRequested;
    public event Func<Task>? NewFolderRequested;

    private void InitializeExplorer()
    {
        Back = Command(() => NavigateHistoryAsync(false), () => _back.Count > 0);
        Forward = Command(() => NavigateHistoryAsync(true), () => _forward.Count > 0);
        ShowHome = Command(ShowHomeAsync);
        ShowThisPc = Command(() => NavigateCollectionAsync("this-pc"));
        CopyPath = Command(() => Dialogs.CopyTextAsync(SelectedEntry?.Path ?? CurrentDirectoryPath), () => SelectedEntry is not null || IsFileLocation);
        RequestRename = Command(async () => { if (RenameRequested is { } requested) await requested(); }, () => CanMutateSelected);
        RequestNewFolder = Command(async () => { if (NewFolderRequested is { } requested) await requested(); }, () => IsFileLocation);
        SetViewMode = new(value => ViewMode = value?.ToString() ?? "details");
        SetSort = new(value => { var key = value?.ToString() ?? "name"; if (SortColumn == key) SortDescending = !SortDescending; else { _sortDescending = false; SortColumn = key; Raise(nameof(SortDescending)); } });
        ToggleSortDirection = new(() => SortDescending = !SortDescending);
        ToggleDetails = new(() => DetailsVisible = !DetailsVisible);
        Entries.CollectionChanged += (_, _) => { if (!_updatingEntries) RefreshDisplayEntries(); };
        Text.Changed += () => { RefreshDisplayEntries(); RaiseExplorerLocation(); RaiseExplorerSelection(); };
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CanMutateSelected)) RequestRename.Refresh(); };
        RaiseExplorerLocation();
    }

    public bool IsHome => Collection == "home";
    public bool HasPinnedFolders => PinnedFolders.Count > 0;
    public bool IsThisPc => Collection == "this-pc";
    public bool IsSearchResults => Collection == "search";
    public bool IsFileLocation => (Collection is "folder" or "tree") && CurrentPath.Length > 0;
    public string CurrentDirectoryPath => IsFileLocation ? CurrentPath : "";
    public string AddressText { get => _addressText; set { if (Set(ref _addressText, value)) GoToPath.Refresh(); } }
    public string LocationTitle => Collection switch
    {
        "home" => ExplorerCopy.Get(Text, "home"), "this-pc" => ExplorerCopy.Get(Text, "thisPc"),
        "recent" => ExplorerCopy.Get(Text, "recent"), "starred" => ExplorerCopy.Get(Text, "favorites"),
        "search" => ExplorerCopy.Get(Text, "searchResults"),
        _ => CurrentPath.Length == 0 ? ExplorerCopy.Get(Text, "home") : FolderName(CurrentPath)
    };
    public string SearchPlaceholder => ExplorerCopy.Format(Text, "searchLocation", LocationTitle);
    public string StatusText => ExplorerCopy.Format(Text, "itemCount", DisplayEntries.Count) + (SelectedSourceCount > 0 ? "  ·  " + SelectedSourceLabel : "") + (SelectedEntry is { } selected ? "  |  " + ExplorerCopy.Get(Text, "oneSelected") + (selected.IsDirectory ? "" : "  " + (Text.IsRightToLeft ? "\u2066" + selected.SizeLabel + "\u2069" : selected.SizeLabel)) : "");
    public string ViewMode { get => _viewMode; set { var normalized = value == "icons" ? "icons" : "details"; if (Set(ref _viewMode, normalized)) { Raise(nameof(IsDetailsView)); Raise(nameof(IsIconsView)); } } }
    public bool IsDetailsView => ViewMode == "details";
    public bool IsIconsView => ViewMode == "icons";
    public string SortColumn { get => _sortColumn; set { var normalized = value is "modified" or "type" or "size" ? value : "name"; if (Set(ref _sortColumn, normalized)) RefreshDisplayEntries(); } }
    public bool SortDescending { get => _sortDescending; set { if (Set(ref _sortDescending, value)) RefreshDisplayEntries(); } }
    public bool DetailsVisible { get => _detailsVisible; set => Set(ref _detailsVisible, value); }
    public bool IsRefreshingDisplay { get; private set; }
    public bool HasEntries => DisplayEntries.Count > 0;
    public string EmptyMessage => ExplorerCopy.Get(Text, Collection switch { "home" or "recent" => "noRecent", "starred" => "noFavorites", "search" => "noSearchResults", _ => "emptyFolder" });

    public async Task NavigateToFolderAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathRooted(path)) throw new ArgumentException(Text["absolutePathRequired"]);
        var canonical = System.IO.Path.GetFullPath(path);
        if (!Directory.Exists(canonical)) throw new DirectoryNotFoundException(ExplorerCopy.Get(Text, "folderUnavailable") + "\n" + canonical);
        await NavigateLocationAsync(new("folder", canonical, ""));
    }
    public Task ShowHomeAsync() => NavigateCollectionAsync("home");
    private Task NavigateCollectionAsync(string collection) => NavigateLocationAsync(new(collection, "", ""));
    public async Task NavigateAddressAsync()
    {
        var value = AddressText.Trim().Trim('"');
        if (string.Equals(value, ExplorerCopy.Get(Text, "home"), StringComparison.CurrentCultureIgnoreCase) || value.Equals("home", StringComparison.OrdinalIgnoreCase)) { await ShowHomeAsync(); return; }
        if (string.Equals(value, ExplorerCopy.Get(Text, "thisPc"), StringComparison.CurrentCultureIgnoreCase) || value.Equals("this pc", StringComparison.OrdinalIgnoreCase)) { await NavigateCollectionAsync("this-pc"); return; }
        var path = Environment.ExpandEnvironmentVariables(value);
        if (path == "~") path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        else if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)) path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        await NavigateToFolderAsync(path);
    }
    private async Task GoUpAsync()
    {
        if (!IsFileLocation) return;
        var parent = Directory.GetParent(CurrentPath)?.FullName;
        if (parent is null) await NavigateCollectionAsync("this-pc"); else await NavigateToFolderAsync(parent);
    }
    private ExplorerLocation CurrentLocation() => new(Collection, CurrentPath, SearchQuery);
    private void RememberLocation(ExplorerLocation? location = null)
    {
        var current = location ?? CurrentLocation();
        if (_back.Count == 0 || _back[^1] != current) _back.Add(current);
        if (_back.Count > 100) _back.RemoveAt(0);
        _forward.Clear(); Back.Refresh(); Forward.Refresh();
    }
    private async Task NavigateLocationAsync(ExplorerLocation location)
    {
        await _navigationGate.WaitAsync();
        try
        {
            var checkpoint = CaptureCheckpoint();
            var previous = CurrentLocation();
            try { await ApplyLocationAsync(location); }
            catch { RollbackCheckpoint(checkpoint); throw; }
            if (location != previous) { _back.Add(previous); if (_back.Count > 100) _back.RemoveAt(0); _forward.Clear(); }
            Back.Refresh(); Forward.Refresh();
        }
        finally { _navigationGate.Release(); }
    }
    private void SetLocation(ExplorerLocation location)
    {
        if (location.Collection is "folder" or "tree")
        {
            var workspace = Workspaces.OrderByDescending(item => item.Path.Length).FirstOrDefault(item => IsWithin(location.Path, item.Path));
            Shell.SelectBrowseWorkspace(workspace);
        }
        if (location.Collection == "search") _searchDirectory = location.Path;
        Collection = location.Collection; CurrentPath = location.Path; SearchQuery = location.Query;
        SelectedEntry = null; ClearTreeSelection(); RaiseExplorerLocation();
    }
    private async Task ApplyLocationAsync(ExplorerLocation location) { SetLocation(location); await LoadAsync(); }
    private async Task NavigateHistoryAsync(bool forward)
    {
        await _navigationGate.WaitAsync();
        try
        {
            var source = forward ? _forward : _back; var destination = forward ? _back : _forward;
            if (source.Count == 0) return;
            var checkpoint = CaptureCheckpoint();
            var target = source[^1]; var previous = CurrentLocation();
            try { await ApplyLocationAsync(target); }
            catch { RollbackCheckpoint(checkpoint); throw; }
            source.RemoveAt(source.Count - 1); destination.Add(previous); Back.Refresh(); Forward.Refresh();
        }
        finally { _navigationGate.Release(); }
    }
    private async Task ClearSearchAsync()
    {
        // Keep the completed query in the Back history before the destination
        // clears it. Otherwise Back would restore an empty search.
        if (Collection == "search") await NavigateLocationAsync(SearchOrigin());
        else { SearchQuery = ""; await LoadAsync(); }
    }
    private ExplorerLocation SearchOrigin() => _searchReturn is { Collection: not "search" } origin ? origin with { Query = "" } : new("home", "", "");

    public ExplorerNavigationState CaptureNavigationState() => new(Collection, CurrentPath, SearchQuery, ViewMode, SortColumn, SortDescending, DetailsVisible, _back.ToArray(), _forward.ToArray(), _searchDirectory, _searchReturn, SelectedEntry?.Path);
    public async Task RestoreNavigationStateAsync(ExplorerNavigationState state)
    {
        await _navigationGate.WaitAsync();
        var checkpoint = CaptureCheckpoint();
        try
        {
            var collection = state.Collection is "home" or "this-pc" or "recent" or "starred" or "search" or "tree" or "folder" ? state.Collection : "home";
            RestoreStateFields(state);
            try { await ApplyLocationAsync(new(collection, state.Path, state.Query)); }
            catch (DirectoryNotFoundException) { await ApplyLocationAsync(new("home", "", "")); }
            if (state.SelectedPath is { } selectedPath) SelectedEntry = DisplayEntries.Concat(PinnedFolders).FirstOrDefault(item => PathComparer.Equals(item.Path, selectedPath));
            Back.Refresh(); Forward.Refresh();
        }
        catch
        {
            RollbackCheckpoint(checkpoint);
            throw;
        }
        finally { _navigationGate.Release(); }
    }
    private sealed record ExplorerCheckpoint(ExplorerNavigationState State, FileItem[] Entries, FileItem? Selection, FileTreeNode? Node, WorkspaceItem? Workspace);
    private ExplorerCheckpoint CaptureCheckpoint() => new(CaptureNavigationState(), Entries.ToArray(), SelectedEntry, _selectedNode, SelectedWorkspace);
    private void RollbackCheckpoint(ExplorerCheckpoint checkpoint)
    {
        // Preserve the original navigation failure even if an observer throws
        // while restoring the previously usable view and selection.
        try
        {
            ++_loadRevision;
            var state = checkpoint.State;
            RestoreStateFields(state);
            Shell.SelectBrowseWorkspace(Workspaces.FirstOrDefault(item => item.Id == checkpoint.Workspace?.Id));
            SetLocation(new(state.Collection, state.Path, state.Query));
            SetEntries(checkpoint.Entries); SelectedEntry = checkpoint.Selection;
            if (checkpoint.Node is { } node) { _selectedNode = node; node.IsSelected = true; }
            RaiseExplorerLocation(); Back.Refresh(); Forward.Refresh();
        }
        catch { }
    }
    private void RestoreStateFields(ExplorerNavigationState state)
    {
        _searchDirectory = state.SearchDirectory; _searchReturn = state.SearchReturn;
        _back.Clear(); _back.AddRange(state.Back.TakeLast(100)); _forward.Clear(); _forward.AddRange(state.Forward.TakeLast(100));
        ViewMode = state.ViewMode; SortColumn = state.SortColumn; SortDescending = state.SortDescending; DetailsVisible = state.DetailsVisible;
    }
    private void RaiseExplorerLocation()
    {
        foreach (var name in new[] { nameof(IsHome), nameof(IsThisPc), nameof(IsSearchResults), nameof(IsFileLocation), nameof(CurrentDirectoryPath), nameof(LocationTitle), nameof(SearchPlaceholder), nameof(EmptyMessage), nameof(StatusText) }) Raise(name);
        AddressText = IsFileLocation ? CurrentPath : LocationTitle;
        var parts = new List<ExplorerBreadcrumb>();
        if (IsFileLocation)
        {
            var root = System.IO.Path.GetPathRoot(CurrentPath) ?? "";
            if (root.Length > 0) parts.Add(new(OperatingSystem.IsWindows() ? root.TrimEnd('\\', '/') : root, root));
            var path = root;
            foreach (var segment in CurrentPath[root.Length..].Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)) { path = System.IO.Path.Combine(path, segment); parts.Add(new(segment, path)); }
        }
        else parts.Add(new(LocationTitle, ""));
        Breadcrumbs.ReplaceWith(parts);
        RequestNewFolder?.Refresh(); CopyPath?.Refresh(); Up?.Refresh(); Create?.Refresh();
    }
    private void RaiseExplorerSelection() { Raise(nameof(StatusText)); RequestRename?.Refresh(); CopyPath?.Refresh(); }
    private void RefreshPinnedFolders()
    {
        PinnedFolders.ReplaceWith(Workspaces.Where(root => Directory.Exists(root.Path)).Select(root => new FileItem(root.Name, root.Path, true, "folder", 0, "", true)));
        Raise(nameof(HasPinnedFolders));
    }
    private void SetEntries(IEnumerable<FileItem> entries)
    {
        _updatingEntries = true;
        try { Entries.ReplaceWith(entries); }
        finally { _updatingEntries = false; }
        if (SelectedEntry is { } selected)
        {
            if (Entries.FirstOrDefault(item => PathComparer.Equals(item.Path, selected.Path)) is { } refreshed) SelectedEntry = refreshed;
            else if (Collection is not ("tree" or "folder") && !(IsHome && PinnedFolders.Any(item => PathComparer.Equals(item.Path, selected.Path)))) SelectedEntry = null;
            else if (!File.Exists(selected.Path) && !Directory.Exists(selected.Path)) SelectedEntry = null;
        }
        RefreshDisplayEntries();
    }
    private void RefreshDisplayEntries()
    {
        var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(Text.Language), true);
        var sorted = Entries.OrderByDescending(item => item.IsDirectory);
        IOrderedEnumerable<FileItem> result = SortColumn switch
        {
            "modified" => SortDescending ? sorted.ThenByDescending(ModifiedValue) : sorted.ThenBy(ModifiedValue),
            "size" => SortDescending ? sorted.ThenByDescending(item => item.Size) : sorted.ThenBy(item => item.Size),
            "type" => SortDescending ? sorted.ThenByDescending(item => FileType(item), comparer) : sorted.ThenBy(item => FileType(item), comparer),
            _ => SortDescending ? sorted.ThenByDescending(item => item.Name, comparer) : sorted.ThenBy(item => item.Name, comparer)
        };
        IsRefreshingDisplay = true;
        try { DisplayEntries.ReplaceWith(result.ThenBy(item => item.Name, comparer)); }
        finally { IsRefreshingDisplay = false; }
        Raise(nameof(SelectedEntry)); Raise(nameof(StatusText)); Raise(nameof(HasEntries)); Raise(nameof(EmptyMessage));
    }
    public string FileType(FileItem item)
    {
        if (item.Kind == "drive") return ExplorerCopy.Get(Text, "localDisk");
        if (item.IsDirectory) return ExplorerCopy.Get(Text, "fileFolder");
        var key = item.Kind switch { "docs" => "wordDocument", "sheets" => "workbook", "slides" => "presentation", "pdf" => "pdfDocument", "image" => "imageFile", "audio" => "audioFile", "video" => "videoFile", "markdown" => "markdownFile", "html" => "htmlFile", _ => "" };
        if (key.Length > 0) return ExplorerCopy.Get(Text, key);
        var extension = System.IO.Path.GetExtension(item.Path).TrimStart('.');
        if (extension.Equals("txt", StringComparison.OrdinalIgnoreCase) || extension.Equals("text", StringComparison.OrdinalIgnoreCase) || extension.Equals("log", StringComparison.OrdinalIgnoreCase)) return ExplorerCopy.Get(Text, "textFile");
        return extension.Length > 0 ? ExplorerCopy.Format(Text, "extensionFile", extension.ToUpperInvariant()) : ExplorerCopy.Get(Text, "genericFile");
    }
    public string ModifiedLabel(FileItem item) => DateTimeOffset.TryParse(item.ModifiedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo(Text.Language)) : "";
    private static DateTimeOffset ModifiedValue(FileItem item) => DateTimeOffset.TryParse(item.ModifiedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : DateTimeOffset.MinValue;
    private static string FolderName(string path) { var trimmed = System.IO.Path.TrimEndingDirectorySeparator(path); var name = System.IO.Path.GetFileName(trimmed); return name.Length == 0 ? path : name; }
    private string DriveLabel(DriveInfo drive)
    {
        var name = drive.Name.TrimEnd('\\', '/'); if (name.Length == 0) name = drive.Name;
        try { return drive.VolumeLabel.Length > 0 ? drive.VolumeLabel + " (" + name + ")" : ExplorerCopy.Get(Text, "localDisk") + " (" + name + ")"; }
        catch (IOException) { return drive.Name; }
        catch (UnauthorizedAccessException) { return drive.Name; }
    }
    private static FileItem? RefreshFileMetadata(FileItem item)
    {
        try
        {
            if (Directory.Exists(item.Path)) { var info = new DirectoryInfo(item.Path); return item with { IsDirectory = true, Kind = "folder", ModifiedAt = info.LastWriteTimeUtc.ToString("O") }; }
            if (File.Exists(item.Path)) { var info = new FileInfo(item.Path); return item with { Size = info.Length, ModifiedAt = info.LastWriteTimeUtc.ToString("O") }; }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
