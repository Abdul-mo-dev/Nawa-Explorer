using Nawa.Presentation.Localization;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;

namespace Nawa.Presentation.Tests;

public sealed class ExplorerFilesTests
{
    [Fact]
    public async Task FolderBackForwardUpAndAddressKeepRealLocationAndDoNotOpenDocuments()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        await files.ShowHomeAsync(); Assert.True(files.IsHome); Assert.Empty(files.CurrentDirectoryPath);
        Assert.Contains(files.PinnedFolders, item => item.Path == fixture.Workspace);
        await files.NavigateToFolderAsync(fixture.Workspace);
        Assert.True(files.IsFileLocation); Assert.Equal(fixture.Workspace, files.AddressText);
        await files.OpenAsync(files.DisplayEntries.Single(item => item.Path == fixture.Folder));
        Assert.Equal(fixture.Folder, files.CurrentDirectoryPath); Assert.Empty(fixture.Shell.Documents);
        await files.Back.ExecuteAsync(); Assert.Equal(fixture.Workspace, files.CurrentDirectoryPath);
        await files.Forward.ExecuteAsync(); Assert.Equal(fixture.Folder, files.CurrentDirectoryPath);
        await files.Up.ExecuteAsync(); Assert.Equal(fixture.Workspace, files.CurrentDirectoryPath);
        files.AddressText = Path.Combine(fixture.Folder, "nested"); await files.GoToPath.ExecuteAsync();
        Assert.Equal(Path.Combine(fixture.Folder, "nested"), files.CurrentDirectoryPath);
        Assert.Equal("note.txt", Assert.Single(files.DisplayEntries).Name);
        Assert.Equal(files.CurrentDirectoryPath, files.Breadcrumbs.Last().Path);
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
    }

    [Fact]
    public async Task IndependentTabSnapshotsPreserveViewSortAndHistory()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        await files.ShowHomeAsync(); await files.NavigateToFolderAsync(fixture.Workspace); await files.NavigateToFolderAsync(fixture.Folder);
        files.ViewMode = "icons"; files.SortColumn = "modified"; files.SortDescending = true;
        var first = files.CaptureNavigationState();
        await files.ShowHomeAsync(); files.ViewMode = "details"; files.SortColumn = "name"; files.SortDescending = false;
        var second = files.CaptureNavigationState();
        await files.RestoreNavigationStateAsync(first);
        Assert.Equal(fixture.Folder, files.CurrentDirectoryPath); Assert.Equal("icons", files.ViewMode); Assert.Equal("modified", files.SortColumn); Assert.True(files.SortDescending);
        await files.Back.ExecuteAsync(); Assert.Equal(fixture.Workspace, files.CurrentDirectoryPath);
        await files.RestoreNavigationStateAsync(second);
        Assert.True(files.IsHome); Assert.Equal("details", files.ViewMode); Assert.Equal("name", files.SortColumn);
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
    }

    [Fact]
    public async Task BrowsingAcrossWorkspacesAndSelectingChatsKeepTheirIndependentScopesAndDrafts()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var shell = fixture.Shell; var files = shell.Files;
        var first = Assert.Single(shell.Workspaces);
        var otherPath = Path.Combine(fixture.DirectoryPath, "other-workspace"); Directory.CreateDirectory(otherPath);
        await fixture.Api.InvokeAsync("workspaces.add", new() { ["path"] = otherPath }); await shell.RefreshWorkspacesAsync();
        var second = shell.Workspaces.Single(item => item.Path == otherPath);
        var chat = shell.CreateChat("workspace", first.Id); chat.Draft = "Unsent question 日本語 العربية";
        await files.NavigateToFolderAsync(second.Path);
        Assert.Equal(second.Id, shell.SelectedWorkspace?.Id); Assert.Equal(first.Id, chat.WorkspaceId); Assert.Equal("Unsent question 日本語 العربية", chat.Draft);
        shell.SelectChat(chat);
        Assert.Equal(second.Path, files.CurrentDirectoryPath); Assert.Equal(first.Id, shell.SelectedWorkspace?.Id); Assert.Equal(first.Id, chat.WorkspaceId);
        var secondState = files.CaptureNavigationState(); await files.NavigateToFolderAsync(first.Path); await files.RestoreNavigationStateAsync(secondState);
        Assert.Equal(second.Path, files.CurrentDirectoryPath); Assert.Equal(first.Id, chat.WorkspaceId); Assert.Equal("Unsent question 日本語 العربية", chat.Draft);
        var document = await shell.OpenDocumentAsync(Path.Combine(fixture.Folder, "nested", "note.txt")); document.Content = "unsaved file";
        await files.NavigateToFolderAsync(first.Path);
        Assert.Same(document, shell.SelectedDocument); Assert.True(document.IsDirty); Assert.Equal("unsaved file", document.Content); Assert.Equal(first.Id, chat.WorkspaceId);
    }

    [Fact]
    public async Task FailedAddressDoesNotDiscardDirectoryOrAppendHistory()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        await files.NavigateToFolderAsync(fixture.Workspace); var before = files.CaptureNavigationState();
        files.AddressText = Path.Combine(fixture.Workspace, "missing"); await files.GoToPath.ExecuteAsync();
        Assert.True(fixture.Shell.HasError); Assert.Equal(fixture.Workspace, files.CurrentDirectoryPath);
        Assert.Equal(before.Back, files.CaptureNavigationState().Back);
        Assert.Contains(files.DisplayEntries, item => item.Path == fixture.Folder);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeniedFolderAndTabNavigationRollBackContentsSelectionViewsAndHistory(bool restoreTab)
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        await files.NavigateToFolderAsync(Path.Combine(fixture.Folder, "nested"));
        files.SelectedEntry = Assert.Single(files.DisplayEntries); files.ViewMode = "icons"; files.SortColumn = "size"; files.SortDescending = true; files.DetailsVisible = true;
        var before = files.CaptureNavigationState(); var entries = files.DisplayEntries.ToArray();
        var denied = Path.Combine(fixture.Workspace, "denied"); Directory.CreateDirectory(denied);
        var expected = new UnauthorizedAccessException("Test denied folder");
        fixture.Api.BeforeFileCall = (method, arguments) => { if (method == "files.list" && arguments["path"]?.ToString() == denied) throw expected; };
        var target = before with { Path = denied, ViewMode = "details", SortColumn = "name", SortDescending = false, DetailsVisible = false, Back = [], Forward = [] };
        var observed = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restoreTab ? files.RestoreNavigationStateAsync(target) : files.NavigateToFolderAsync(denied));
        Assert.Same(expected, observed); Assert.Equal(before.Path, files.CurrentPath); Assert.Equal(before.Collection, files.Collection);
        Assert.Equal(before.ViewMode, files.ViewMode); Assert.Equal(before.SortColumn, files.SortColumn); Assert.Equal(before.SortDescending, files.SortDescending); Assert.Equal(before.DetailsVisible, files.DetailsVisible);
        Assert.Equal(before.SelectedPath, files.SelectedEntry?.Path); Assert.Equal(entries, files.DisplayEntries);
        Assert.Equal(before.Back, files.CaptureNavigationState().Back); Assert.Equal(before.Forward, files.CaptureNavigationState().Forward);
    }

    [Fact]
    public async Task SortKeepsFoldersFirstAndSearchIsScopedToCurrentFolder()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(fixture.Folder, "z.txt"), "123456789");
        await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "outside.txt"), "do not find in nested search");
        await files.NavigateToFolderAsync(fixture.Folder); files.SortColumn = "size"; files.SortDescending = true;
        Assert.True(files.DisplayEntries[0].IsDirectory); Assert.Equal("z.txt", files.DisplayEntries[1].Name); Assert.Equal("a.txt", files.DisplayEntries[2].Name);
        files.SearchQuery = ".txt"; await files.Search.ExecuteAsync();
        Assert.True(files.IsSearchResults); Assert.Contains(files.DisplayEntries, item => item.Name == "note.txt");
        Assert.DoesNotContain(files.DisplayEntries, item => item.Name == "outside.txt");
        await files.ClearFilter.ExecuteAsync(); Assert.Equal(fixture.Folder, files.CurrentDirectoryPath); Assert.False(files.HasQuery);
        await files.Back.ExecuteAsync(); Assert.True(files.IsSearchResults); Assert.Equal(".txt", files.SearchQuery);
        Assert.DoesNotContain(files.DisplayEntries, item => item.Name == "outside.txt");
        await files.Forward.ExecuteAsync(); Assert.Equal(fixture.Folder, files.CurrentDirectoryPath); Assert.False(files.HasQuery);
        await files.RestoreNavigationStateAsync(files.CaptureNavigationState() with { Collection = "search", Query = "" });
        Assert.Equal(fixture.Folder, files.CurrentDirectoryPath); Assert.False(files.HasQuery);
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
    }

    [Theory]
    [InlineData("en", "Home")]
    [InlineData("ja", "ホーム")]
    [InlineData("ar", "الصفحة الرئيسية")]
    public async Task ExplorerLanguageUpdatesLocationsAndStatus(string language, string home)
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        fixture.Shell.Text.Language = language; await files.ShowHomeAsync();
        Assert.Equal(home, files.LocationTitle); Assert.Equal(home, files.AddressText);
        Assert.Contains(home, files.SearchPlaceholder);
        Assert.NotEqual("itemCount", files.StatusText); Assert.NotEqual("fileFolder", ExplorerCopy.Get(fixture.Shell.Text, "fileFolder"));
    }

    [Fact]
    public async Task FilesystemAndWorkspaceRootsCannotBeRenamedDeletedOrCut()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        files.SelectedEntry = files.TreeRoots.Single().Item; files.RenameName = "renamed";
        Assert.False(files.CanMutateSelected); Assert.False(files.RequestRename.CanExecute(null)); Assert.False(files.CutSelection.CanExecute(null));
        var root = Path.GetPathRoot(fixture.Workspace)!;
        files.SelectedEntry = new FileItem(root, root, true, "drive", 0, "");
        Assert.False(files.Delete.CanExecute(null)); Assert.False(files.Rename.CanExecute(null)); Assert.False(files.CutSelection.CanExecute(null)); Assert.False(files.CopySelection.CanExecute(null));
        files.SelectedEntry = new FileItem("parent", fixture.DirectoryPath, true, "folder", 0, "");
        Assert.False(files.Delete.CanExecute(null)); Assert.False(files.CutSelection.CanExecute(null));
    }

    [Fact]
    public async Task CopyPasteUsesRealBytesAndRefusesOverwrite()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        var source = Path.Combine(fixture.Folder, "nested", "note.txt");
        var destination = Path.Combine(fixture.Workspace, "destination"); Directory.CreateDirectory(destination);
        await files.NavigateToFolderAsync(Path.GetDirectoryName(source)!); files.SelectedEntry = Assert.Single(files.DisplayEntries);
        await files.CopySelection.ExecuteAsync(); Assert.Equal(source, files.TransferSourcePath); Assert.False(files.IsCutTransfer);
        await files.NavigateToFolderAsync(destination); await files.PasteSelection.ExecuteAsync();
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
        Assert.Equal("saved", await File.ReadAllTextAsync(Path.Combine(destination, "note.txt"))); Assert.True(File.Exists(source));
        await File.WriteAllTextAsync(Path.Combine(destination, "note.txt"), "new destination content");
        await files.PasteSelection.ExecuteAsync(); Assert.True(fixture.Shell.HasError);
        Assert.Equal("new destination content", await File.ReadAllTextAsync(Path.Combine(destination, "note.txt"))); Assert.Equal(source, files.TransferSourcePath);
    }

    [Fact]
    public async Task CancelledCutPastePreservesDirtyDocumentAndClipboard()
    {
        await using var fixture = await FilesFixture.CreateAsync(); var files = fixture.Shell.Files;
        var source = Path.Combine(fixture.Folder, "nested", "note.txt");
        var document = await fixture.Shell.OpenDocumentAsync(source); document.Content = "unsaved draft 日本語 العربية";
        var destination = Path.Combine(fixture.Workspace, "destination"); Directory.CreateDirectory(destination);
        await files.NavigateToFolderAsync(Path.GetDirectoryName(source)!); files.SelectedEntry = Assert.Single(files.DisplayEntries);
        await files.CutSelection.ExecuteAsync(); await files.NavigateToFolderAsync(destination);
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Cancel); await files.PasteSelection.ExecuteAsync();
        Assert.True(File.Exists(source)); Assert.False(File.Exists(Path.Combine(destination, "note.txt")));
        Assert.Contains(document, fixture.Shell.Documents); Assert.True(document.IsDirty); Assert.Equal(source, files.TransferSourcePath); Assert.True(files.IsCutTransfer);
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Save); await files.PasteSelection.ExecuteAsync();
        Assert.False(File.Exists(source)); Assert.Equal("unsaved draft 日本語 العربية", await File.ReadAllTextAsync(Path.Combine(destination, "note.txt")));
        Assert.Empty(files.TransferSourcePath); Assert.False(files.IsCutTransfer);
    }
}
