using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.Json.Nodes;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

public sealed partial class FilesViewModel : FeatureViewModel
{
    private string _path = "", _folderInput = "", _query = "", _newName = "", _newKind = "text", _rename = "", _trashId = "", _collection = "home";
    private FileItem? _selected;
    private readonly SemaphoreSlim _treeRefresh = new(1, 1);
    private FileTreeNode? _selectedNode;
    private ChatSessionViewModel _attachmentOwner;
    private bool _isMutatingFiles;
    public FilesViewModel(ShellViewModel shell) : base(shell)
    {
        _attachmentOwner = shell.Chat;
        _attachmentOwner.Attachments.CollectionChanged += AttachmentsChanged;
        Refresh = Command(async () => { await RefreshTreeAsync(true); await LoadAsync(); }); Search = Command(SearchAsync, () => SearchQuery.Length > 0);
        Open = Command(async (item, _) => { if ((item as FileItem ?? SelectedEntry) is { } entry) await OpenAsync(entry); });
        AddWorkspace = Command(AddWorkspaceAsync); BrowseFolder = Command(async () => { var path = await Dialogs.PickFolderAsync(Text["addFolder"]); if (path is not null) { FolderInput = path; await AddWorkspaceAsync(); } });
        RemoveWorkspace = Command(async (value, _) => await RemoveWorkspaceAsync(value as WorkspaceItem), value => value is WorkspaceItem || Shell.SelectedWorkspace is not null);
        Up = Command(GoUpAsync, () => IsFileLocation);
        GoToPath = Command(NavigateAddressAsync, () => AddressText.Trim().Length > 0);
        Create = Command(CreateAsync, () => NewName.Trim().Length > 0 && IsFileLocation);
        Rename = Command(RenameAsync, () => CanMutateSelected && RenameName.Trim().Length > 0 && RenameName.Trim() != SelectedEntry!.Name);
        Delete = Command(DeleteAsync, () => CanMutateSelected);
        RestoreLastDeleted = Command(async () => { await CallAsync("files.restore", new() { ["id"] = _trashId }); _trashId = ""; RestoreLastDeleted?.Refresh(); await RefreshTreeAsync(true); await LoadAsync(); }, () => _trashId.Length > 0);
        Reveal = Command(async () => { if (SelectedEntry is not null) await Dialogs.RevealAsync(SelectedEntry.Path); }, () => SelectedEntry is not null);
        Star = Command(async () => { if (SelectedEntry is not null) { await CallAsync("files.star", new() { ["path"] = SelectedEntry.Path, ["starred"] = !SelectedEntry.Starred }); await LoadAsync(); } }, () => SelectedEntry is not null);
        ShowTree = Command(async () => { if (SelectedWorkspace is { } workspace) await NavigateToFolderAsync(workspace.Path); else await ShowHomeAsync(); });
        ShowRecent = Command(() => NavigateCollectionAsync("recent"));
        ShowStarred = Command(() => NavigateCollectionAsync("starred"));
        ClearFilter = Command(ClearSearchAsync);
        SelectNode = Command(async (value, _) => { if (value is FileTreeNode node) await SelectNodeAsync(node); });
        ToggleNode = Command(async (value, _) => { if (value is FileTreeNode node && node.HasChildren) { if (!node.ChildrenLoaded) await LoadChildrenAsync(node); node.IsExpanded = !node.IsExpanded; } });
        Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Pattern)) Raise(nameof(Pattern));
            if (e.PropertyName == nameof(ShellViewModel.SelectedWorkspace))
            {
                // File tabs own their location. Selecting another conversation
                // must not silently move the browser to that conversation's root.
                Raise(nameof(SelectedWorkspace)); RemoveWorkspace.Refresh();
            }
            if (e.PropertyName == nameof(ShellViewModel.Chat))
            {
                _attachmentOwner.Attachments.CollectionChanged -= AttachmentsChanged;
                _attachmentOwner = Shell.Chat; _attachmentOwner.Attachments.CollectionChanged += AttachmentsChanged;
                SyncIncludedFiles();
            }
        };
        Text.Changed += () => Raise(nameof(CollectionLabel));
        Workspaces.CollectionChanged += (_, _) => { RefreshMutationCommands(); RefreshPinnedFolders(); };
        InitializeExplorer();
        InitializeTransfers();
    }
    public string Pattern => Shell.Pattern;
    public KnowledgeViewModel Knowledge => Shell.Knowledge;
    public ObservableCollection<WorkspaceItem> Workspaces => Shell.Workspaces;
    public WorkspaceItem? SelectedWorkspace { get => Shell.SelectedWorkspace; set { Shell.SelectBrowseWorkspace(value); Raise(); RemoveWorkspace.Refresh(); } }
    public ObservableCollection<FileItem> Entries { get; } = [];
    public ObservableCollection<FileTreeNode> TreeRoots { get; } = [];
    public string Collection { get => _collection; private set { if (Set(ref _collection, value)) { Raise(nameof(IsTree)); Raise(nameof(IsRecent)); Raise(nameof(IsStarred)); Raise(nameof(CollectionLabel)); RaiseExplorerLocation(); } } }
    public bool IsTree => Collection == "tree";
    public bool IsRecent => Collection == "recent";
    public bool IsStarred => Collection == "starred";
    public string CollectionLabel => Text[Collection switch { "recent" => "recentFiles", "starred" => "starredFiles", "search" => "searchFiles", _ => "files" }];
    public FileItem? SelectedEntry
    {
        get => _selected;
        set { if (Set(ref _selected, value)) { RenameName = value?.Name ?? ""; RefreshMutationCommands(); Reveal.Refresh(); Star.Refresh(); RaiseExplorerSelection(); } }
    }
    public bool CanMutateSelected => !_isMutatingFiles && SelectedEntry is { } entry && !IsMutationProtected(entry.Path);
    public string CurrentPath { get => _path; set { if (Set(ref _path, value)) { Up.Refresh(); Create.Refresh(); GoToPath.Refresh(); RaiseExplorerLocation(); } } }
    public string FolderInput { get => _folderInput; set => Set(ref _folderInput, value); }
    public string SearchQuery { get => _query; set { if (Set(ref _query, value)) { Search.Refresh(); Raise(nameof(HasQuery)); } } }
    public bool HasQuery => SearchQuery.Length > 0;
    public string NewName { get => _newName; set { if (Set(ref _newName, value)) Create.Refresh(); } }
    public string NewKind { get => _newKind; set => Set(ref _newKind, value); }
    public string RenameName { get => _rename; set { if (Set(ref _rename, value)) Rename.Refresh(); } }
    public IReadOnlyList<string> CreateKinds { get; } = ["docs", "sheets", "slides", "pdf", "markdown", "html", "text", "folder"];
    public AsyncCommand Refresh { get; }
    public AsyncCommand Search { get; }
    public AsyncCommand Open { get; }
    public AsyncCommand AddWorkspace { get; }
    public AsyncCommand BrowseFolder { get; }
    public AsyncCommand RemoveWorkspace { get; }
    public AsyncCommand Up { get; }
    public AsyncCommand GoToPath { get; }
    public AsyncCommand Create { get; }
    public AsyncCommand Rename { get; }
    public AsyncCommand Delete { get; }
    public AsyncCommand RestoreLastDeleted { get; }
    public AsyncCommand Reveal { get; }
    public AsyncCommand Star { get; }
    public AsyncCommand ShowTree { get; }
    public AsyncCommand ShowRecent { get; }
    public AsyncCommand ShowStarred { get; }
    public AsyncCommand ClearFilter { get; }
    public AsyncCommand SelectNode { get; }
    public AsyncCommand ToggleNode { get; }

    public async Task LoadAsync()
    {
        if (_isMutatingFiles) return;
        var revision = ++_loadRevision;
        await RefreshTreeAsync(false);
        if (revision != _loadRevision) return;
        RefreshPinnedFolders();
        var collection = Collection;
        var path = CurrentPath;
        if (collection is "home" or "recent")
        {
            var recent = (await CallAsync("files.recents")).Objects().Select(FileItem.From).Select(RefreshFileMetadata).Where(item => item is not null).Cast<FileItem>().ToArray();
            var starred = (await CallAsync("files.starred")).Array().Select(item => item is JsonValue ? item.ToString() : item.Text("path")).ToHashSet(PathComparer);
            recent = recent.Select(item => item with { Starred = starred.Contains(item.Path) }).ToArray();
            if (revision == _loadRevision && Collection == collection) SetEntries(recent);
            return;
        }
        if (collection == "this-pc")
        {
            var drives = await Task.Run(() => DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => new FileItem(DriveLabel(drive), drive.RootDirectory.FullName, true, "drive", 0, "")).ToArray());
            if (revision == _loadRevision && Collection == collection) SetEntries(drives);
            return;
        }
        if (collection == "starred")
        {
            var items = (await CallAsync("files.starred")).Array().Select(item => item is JsonValue ? item.ToString() : item.Text("path"))
                .Select(item => RefreshFileMetadata(new FileItem(System.IO.Path.GetFileName(item), item, Directory.Exists(item), Nawa.Core.Workspace.WorkspaceService.Kind(item), 0, "", true))).Where(item => item is not null).Cast<FileItem>().ToArray();
            if (revision == _loadRevision && Collection == collection) SetEntries(items);
            return;
        }
        if (collection == "search")
        {
            // A restored search can have an empty draft. Resolve it here
            // without trying to acquire the navigation gate a second time.
            if (SearchQuery.Trim().Length == 0) { SetLocation(SearchOrigin()); await LoadAsync(); }
            else await SearchAsync();
            return;
        }
        if (path.Length == 0) { CurrentPath = SelectedWorkspace?.Path ?? ""; path = CurrentPath; }
        if (path.Length == 0) { SetEntries([]); return; }
        var stars = (await CallAsync("files.starred")).Array().Select(item => item is JsonValue ? item.ToString() : item.Text("path")).ToHashSet(PathComparer);
        var entries = (await CallAsync("files.list", new() { ["path"] = path })).Objects().Select(value => FileItem.From(value) with { Starred = stars.Contains(value.Text("path")) }).ToArray();
        if (revision == _loadRevision && Collection == collection && PathComparer.Equals(path, CurrentPath)) SetEntries(entries);
    }
    public async Task RefreshFromExternalAsync() { if (_isMutatingFiles) return; await RefreshTreeAsync(true); await LoadAsync(); }
    private async Task SearchAsync()
    {
        if (SearchQuery.Trim().Length == 0) { await ClearSearchAsync(); return; }
        var query = SearchQuery.Trim();
        var directory = Collection == "search" ? _searchDirectory : CurrentDirectoryPath;
        var revision = ++_loadRevision;
        var results = (await CallAsync("files.search", new() { ["query"] = query, ["path"] = directory.Length > 0 ? directory : null, ["workspaceId"] = null })).Objects().Select(FileItem.From).ToArray();
        if (revision != _loadRevision || query != SearchQuery.Trim()) return;
        if (Collection != "search") { _searchReturn = CurrentLocation() with { Query = "" }; RememberLocation(_searchReturn); }
        _searchDirectory = directory; CurrentPath = directory; SelectedEntry = null; ClearTreeSelection();
        Collection = "search"; SetEntries(results); RaiseExplorerLocation();
    }

    private async Task RefreshTreeAsync(bool force)
    {
        if (_isMutatingFiles) return;
        await _treeRefresh.WaitAsync();
        try
        {
            if (_isMutatingFiles) return;
            var workspaces = Workspaces.ToArray();
            foreach (var stale in TreeRoots.Where(root => workspaces.All(workspace => workspace.Id != root.Workspace.Id)).ToArray()) TreeRoots.Remove(stale);
            foreach (var workspace in workspaces)
            {
                var node = TreeRoots.FirstOrDefault(root => root.Workspace.Id == workspace.Id);
                if (node is null) { node = new(new(workspace.Name, workspace.Path, true, "folder", 0, ""), workspace, true) { IsExpanded = true }; TreeRoots.Add(node); }
                if (!node.ChildrenLoaded || force)
                {
                    try { await LoadChildrenAsync(node); }
                    catch (IOException) { node.Children.Clear(); node.HasChildren = false; node.ChildrenLoaded = false; }
                    catch (UnauthorizedAccessException) { node.Children.Clear(); node.HasChildren = false; node.ChildrenLoaded = false; }
                }
            }
        }
        finally { _treeRefresh.Release(); }
    }
    private async Task LoadChildrenAsync(FileTreeNode parent)
    {
        var entries = (await CallAsync("files.list", new() { ["path"] = parent.Path })).Objects().Select(FileItem.From).ToArray();
        // Inspect only the immediate directory for a disclosure affordance. An
        // empty folder has no arrow and no synthetic "No subfolders" row.
        var expandable = await Task.Run(() => entries.Where(item => item.IsDirectory).ToDictionary(item => item.Path, item => HasVisibleChildren(item.Path), PathComparer));
        var previous = parent.Children.ToDictionary(node => node.Path, PathComparer);
        var next = entries.Select(item =>
        {
            var node = previous.GetValueOrDefault(item.Path) ?? new FileTreeNode(item, parent.Workspace, false, SetIncluded);
            node.HasChildren = item.IsDirectory && expandable.GetValueOrDefault(item.Path);
            node.UpdateIncluded(_attachmentOwner.Attachments.Any(path => PathComparer.Equals(path, item.Path)));
            return node;
        }).ToArray();
        parent.Children.ReplaceWith(next); parent.HasChildren = next.Length > 0; parent.ChildrenLoaded = true;
        foreach (var expanded in next.Where(node => node.IsExpanded && node.ChildrenLoaded)) await LoadChildrenAsync(expanded);
    }
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static bool IsWithin(string path, string directory) => PathComparer.Equals(path, directory) || path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(directory) + System.IO.Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static bool HasVisibleChildren(string path)
    {
        try { return new DirectoryInfo(path).EnumerateFileSystemInfos().Any(item => !item.Attributes.HasFlag(FileAttributes.Hidden) && item.Name is not ".git" and not "node_modules"); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    private async Task SelectNodeAsync(FileTreeNode node)
    {
        if (_selectedNode is not null) _selectedNode.IsSelected = false;
        _selectedNode = node; node.IsSelected = true;
        SelectedWorkspace = Workspaces.FirstOrDefault(workspace => workspace.Id == node.Workspace.Id);
        SelectedEntry = node.Item;
        if (node.IsDirectory) await NavigateToFolderAsync(node.Path);
        else { CurrentPath = System.IO.Path.GetDirectoryName(node.Path) ?? node.Workspace.Path; await OpenAsync(node.Item); }
    }
    private async Task AddWorkspaceAsync()
    {
        var value = await CallAsync("workspaces.add", new() { ["path"] = FolderInput.Trim() });
        await Shell.RefreshWorkspacesAsync(); SelectedWorkspace = Workspaces.FirstOrDefault(item => item.Id == value.Text("id"));
        await NavigateToFolderAsync(SelectedWorkspace?.Path ?? FolderInput.Trim()); FolderInput = "";
    }
    private async Task RemoveWorkspaceAsync(WorkspaceItem? target)
    {
        target ??= SelectedWorkspace;
        if (target is null) return;
        await CallAsync("workspaces.remove", new() { ["id"] = target.Id });
        await Shell.RefreshWorkspacesAsync(); await LoadAsync();
    }
    public async Task OpenAsync(FileItem item)
    {
        if (item.IsDirectory) { await NavigateToFolderAsync(item.Path); var node = FindNode(item.Path); if (node is not null) { if (!node.ChildrenLoaded) await LoadChildrenAsync(node); node.IsExpanded = true; } }
        else if (item.Kind is "audio" or "video") await Dialogs.OpenMediaAsync(item.Path);
        else await Shell.OpenDocumentAsync(item.Path);
    }
    private async Task CreateAsync()
    {
        var name = NewName.Trim();
        if (name is "." or ".." || name.Contains('/') || name.Contains('\\')) throw new ArgumentException(Text["invalidFileName"]);
        var extension = NewKind switch { "docs" => ".docx", "sheets" => ".xlsx", "slides" => ".pptx", "pdf" => ".pdf", "markdown" => ".md", "html" => ".html", "text" => ".txt", _ => "" };
        if (extension.Length > 0 && System.IO.Path.GetExtension(name).Length == 0) name += extension;
        var path = System.IO.Path.Combine(CurrentPath, name);
        if (NewKind == "folder") await CallAsync("files.create", new() { ["path"] = path, ["kind"] = "folder" });
        else await Shell.CreateDocumentAsync(NewKind, path);
        NewName = ""; await RefreshTreeAsync(true); await LoadAsync();
    }
    private async Task<bool> CloseAffectedDocumentsAsync(string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var document in Shell.Documents.Where(doc => string.Equals(doc.Path, path, comparison) || doc.Path.StartsWith(path.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, comparison)).ToArray())
            if (!await Shell.CloseDocumentAsync(document)) return false;
        return true;
    }
    private async Task RenameAsync()
    {
        if (SelectedEntry is not { } entry || IsMutationProtected(entry.Path)) return;
        var name = RenameName.Trim();
        _isMutatingFiles = true; RefreshMutationCommands();
        try
        {
            if (!await CloseAffectedDocumentsAsync(entry.Path) || IsMutationProtected(entry.Path)) return;
            await _treeRefresh.WaitAsync();
            try
            {
                var result = await CallAsync("files.rename", new() { ["path"] = entry.Path, ["name"] = name });
                var destination = result.Text("path");
                if (entry.IsDirectory && IsWithin(CurrentPath, entry.Path)) CurrentPath = Relocate(CurrentPath, entry.Path, destination);
                if (SelectedEntry is { } selected && (PathComparer.Equals(selected.Path, entry.Path) || entry.IsDirectory && IsWithin(selected.Path, entry.Path)))
                {
                    var path = Relocate(selected.Path, entry.Path, destination);
                    SelectedEntry = selected with { Path = path, Name = System.IO.Path.GetFileName(path), Kind = selected.IsDirectory ? "folder" : Nawa.Core.Workspace.WorkspaceService.Kind(path) };
                }
                ClearTreeSelection();
            }
            finally { _treeRefresh.Release(); }
        }
        finally { _isMutatingFiles = false; RefreshMutationCommands(); }
        await RefreshTreeAsync(true); await LoadAsync();
        if (SelectedEntry is not null && FindNode(SelectedEntry.Path) is { } renamed) { _selectedNode = renamed; renamed.IsSelected = true; }
    }
    private async Task DeleteAsync()
    {
        if (SelectedEntry is not { } entry || IsMutationProtected(entry.Path)) return;
        _isMutatingFiles = true; RefreshMutationCommands();
        try
        {
            if (!await Dialogs.ConfirmAsync(Text["delete"], Text["deleteFileConfirm"] + "\n" + entry.Path) || !await CloseAffectedDocumentsAsync(entry.Path) || IsMutationProtected(entry.Path)) return;
            await _treeRefresh.WaitAsync();
            try
            {
                _trashId = (await CallAsync("files.delete", new() { ["path"] = entry.Path })).Text("trashId");
                if (entry.IsDirectory && IsWithin(CurrentPath, entry.Path)) CurrentPath = Directory.GetParent(entry.Path)?.FullName ?? SelectedWorkspace?.Path ?? "";
                if (SelectedEntry is { } selected && (PathComparer.Equals(selected.Path, entry.Path) || entry.IsDirectory && IsWithin(selected.Path, entry.Path))) SelectedEntry = null;
                ClearTreeSelection(); RestoreLastDeleted.Refresh();
            }
            finally { _treeRefresh.Release(); }
        }
        finally { _isMutatingFiles = false; RefreshMutationCommands(); }
        await RefreshTreeAsync(true); await LoadAsync();
    }
    private bool IsMutationProtected(string path) => IsFileSystemRoot(path) || ContainsRegisteredWorkspace(path);
    private bool IsRegisteredRoot(string path) => Workspaces.Any(root => PathComparer.Equals(System.IO.Path.TrimEndingDirectorySeparator(root.Path), System.IO.Path.TrimEndingDirectorySeparator(path)));
    private static string Relocate(string path, string source, string destination) => PathComparer.Equals(path, source) ? destination : System.IO.Path.Combine(destination, System.IO.Path.GetRelativePath(source, path));
    private void ClearTreeSelection() { if (_selectedNode is not null) _selectedNode.IsSelected = false; _selectedNode = null; }
    private void RefreshMutationCommands() { Raise(nameof(CanMutateSelected)); Rename.Refresh(); Delete.Refresh(); }
    private FileTreeNode? FindNode(string path)
    {
        var pending = new Stack<FileTreeNode>(TreeRoots);
        while (pending.Count > 0) { var node = pending.Pop(); if (PathComparer.Equals(node.Path, path)) return node; foreach (var child in node.Children) pending.Push(child); }
        return null;
    }
    private void SetIncluded(FileTreeNode node, bool included)
    {
        if (node.IsDirectory) return;
        var existing = _attachmentOwner.Attachments.FirstOrDefault(path => PathComparer.Equals(path, node.Path));
        if (included && existing is null) _attachmentOwner.Attachments.Add(node.Path);
        else if (!included && existing is not null) _attachmentOwner.Attachments.Remove(existing);
    }
    private void AttachmentsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncIncludedFiles();
    private void SyncIncludedFiles()
    {
        var paths = _attachmentOwner.Attachments.ToHashSet(PathComparer);
        var pending = new Stack<FileTreeNode>(TreeRoots);
        while (pending.Count > 0) { var node = pending.Pop(); node.UpdateIncluded(!node.IsDirectory && paths.Contains(node.Path)); foreach (var child in node.Children) pending.Push(child); }
    }
}

public sealed class FileTreeNode(FileItem item, WorkspaceItem workspace, bool isWorkspace, Action<FileTreeNode, bool>? setIncluded = null) : ObservableObject
{
    private bool _expanded, _selected, _hasChildren, _included;
    public FileItem Item { get; } = item;
    public WorkspaceItem Workspace { get; } = workspace;
    public string Name => Item.Name;
    public string Path => Item.Path;
    public bool IsDirectory => Item.IsDirectory;
    public bool IsWorkspace { get; } = isWorkspace;
    public ObservableCollection<FileTreeNode> Children { get; } = [];
    public bool ChildrenLoaded { get; set; }
    public bool HasChildren { get => _hasChildren; set => Set(ref _hasChildren, value); }
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public bool IsIncluded { get => _included; set { if (Set(ref _included, value)) setIncluded?.Invoke(this, value); } }
    public void UpdateIncluded(bool value) => Set(ref _included, value, nameof(IsIncluded));
}
