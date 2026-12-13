using System.Collections.ObjectModel;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;

namespace Nawa.Presentation.ViewModels;

/// <summary>Folder tabs own navigation snapshots; the native document/agent sessions remain separate.</summary>
public sealed partial class ShellViewModel
{
    private readonly SemaphoreSlim _fileTabNavigation = new(1, 1);
    private FileLocationTabViewModel? _selectedFileTab;
    private bool _restoringFileTab;
    public ObservableCollection<FileLocationTabViewModel> FileTabs { get; } = [];
    public FileLocationTabViewModel? SelectedFileTab { get => _selectedFileTab; private set => Set(ref _selectedFileTab, value); }
    public bool IsFilesPage => SelectedPageKey == "files";
    public AsyncCommand NewFileTab { get; private set; } = null!;
    public AsyncCommand SelectFileTab { get; private set; } = null!;
    public AsyncCommand CloseFileTab { get; private set; } = null!;
    public RelayCommand ToggleNavigationPane { get; private set; } = null!;
    public event Action? CloseWindowRequested;

    /// <summary>Browsing selects the workspace for file/Knowledge operations without rewriting an existing conversation's scope.</summary>
    public void SelectBrowseWorkspace(WorkspaceItem? workspace)
    {
        if (Set(ref _workspace, workspace, nameof(SelectedWorkspace))) Knowledge.SelectedWorkspace = workspace;
    }

    private void InitializeExplorerShell()
    {
        var initial = new FileLocationTabViewModel(Files.CaptureNavigationState(), Files.LocationTitle);
        FileTabs.Add(initial); SelectedFileTab = initial;
        NewFileTab = new(async (value, _) => await NewFileTabAsync(value?.ToString() == "duplicate"), onError: ShowError);
        SelectFileTab = new(async (value, _) => { if (value is FileLocationTabViewModel tab) await SelectFileTabAsync(tab); }, onError: ShowError);
        CloseFileTab = new(async (value, _) => { if ((value as FileLocationTabViewModel ?? SelectedFileTab) is { } tab) await CloseFileTabAsync(tab); }, onError: ShowError);
        ToggleNavigationPane = new(() => IsFilesPanelOpen = !IsFilesPanelOpen);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedPageKey)) Raise(nameof(IsFilesPage));
        };
        Files.PropertyChanged += (_, e) =>
        {
            if (!_restoringFileTab && e.PropertyName == nameof(FilesViewModel.LocationTitle) && SelectedFileTab is { } tab)
                tab.Title = Files.LocationTitle;
        };
        Text.Changed += () =>
        {
            foreach (var tab in FileTabs)
                tab.Title = tab == SelectedFileTab ? Files.LocationTitle : FileLocationTitle(tab.State);
        };
    }

    private string FileLocationTitle(ExplorerNavigationState state) => state.Collection switch
    {
        "home" => ExplorerCopy.Get(Text, "home"),
        "this-pc" => ExplorerCopy.Get(Text, "thisPc"),
        "recent" => ExplorerCopy.Get(Text, "recent"),
        "starred" => ExplorerCopy.Get(Text, "favorites"),
        "search" => ExplorerCopy.Get(Text, "searchResults"),
        _ => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(state.Path)) is { Length: > 0 } name ? name : state.Path
    };

    public void RememberFileLocation()
    {
        if (_restoringFileTab || SelectedFileTab is not { } current) return;
        current.State = Files.CaptureNavigationState(); current.Title = Files.LocationTitle;
    }

    public async Task ShowFilesAsync()
    {
        await _fileTabNavigation.WaitAsync();
        try
        {
            if (SelectedFileTab is null) await CreateFileTabCoreAsync(false);
            else await Files.LoadAsync();
            IsHistoryOpen = false; SelectedPageKey = "files"; RememberFileLocation();
        }
        finally { _fileTabNavigation.Release(); }
    }

    public async Task NavigateFilesAsync(Func<Task> navigate)
    {
        await _fileTabNavigation.WaitAsync();
        try
        {
            if (SelectedFileTab is null) await CreateFileTabCoreAsync(false);
            await navigate();
            IsHistoryOpen = false; SelectedPageKey = "files"; RememberFileLocation();
        }
        finally { _fileTabNavigation.Release(); }
    }

    public async Task NewFileTabAsync(bool duplicate = false)
    {
        await _fileTabNavigation.WaitAsync();
        try
        {
            await CreateFileTabCoreAsync(duplicate);
            IsHistoryOpen = false; SelectedPageKey = "files";
        }
        finally { _fileTabNavigation.Release(); }
    }

    public async Task SelectFileTabAsync(FileLocationTabViewModel tab)
    {
        await _fileTabNavigation.WaitAsync();
        try
        {
            if (!FileTabs.Contains(tab)) return;
            await SelectFileTabCoreAsync(tab);
            IsHistoryOpen = false; SelectedPageKey = "files";
        }
        finally { _fileTabNavigation.Release(); }
    }

    public async Task CloseFileTabAsync(FileLocationTabViewModel tab)
    {
        await _fileTabNavigation.WaitAsync();
        try
        {
            if (!FileTabs.Contains(tab)) return;
            // Keep the final visible tab until the existing unsaved-work guard accepts closing.
            if (FileTabs.Count == 1 && Documents.Count == 0 && IsFilesPage) { CloseWindowRequested?.Invoke(); return; }
            if (SelectedFileTab == tab)
            {
                var index = FileTabs.IndexOf(tab);
                var next = FileTabs.Where(item => item != tab).ElementAtOrDefault(Math.Max(0, index - 1));
                if (next is not null) await SelectFileTabCoreAsync(next);
                else
                {
                    SelectedFileTab = null;
                    if (IsFilesPage) SelectedDocument = Documents.LastOrDefault();
                }
            }
            FileTabs.Remove(tab);
        }
        finally { _fileTabNavigation.Release(); }
    }

    private async Task CreateFileTabCoreAsync(bool duplicate)
    {
        RememberFileLocation();
        var state = duplicate ? Files.CaptureNavigationState() : new ExplorerNavigationState("home", "", "", "details", "name", false, false, [], [], "", null);
        _restoringFileTab = true;
        try { await Files.RestoreNavigationStateAsync(state); }
        finally { _restoringFileTab = false; }
        var tab = new FileLocationTabViewModel(Files.CaptureNavigationState(), Files.LocationTitle);
        FileTabs.Add(tab); SelectedFileTab = tab;
    }

    private async Task SelectFileTabCoreAsync(FileLocationTabViewModel tab)
    {
        if (SelectedFileTab == tab) { RememberFileLocation(); return; }
        RememberFileLocation();
        _restoringFileTab = true;
        try { await Files.RestoreNavigationStateAsync(tab.State); }
        finally { _restoringFileTab = false; }
        SelectedFileTab = tab; RememberFileLocation();
    }
}

public sealed class FileLocationTabViewModel(ExplorerNavigationState state, string title) : ObservableObject
{
    private string _title = title;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Title { get => _title; internal set => Set(ref _title, value); }
    public ExplorerNavigationState State { get; internal set; } = state;
}
