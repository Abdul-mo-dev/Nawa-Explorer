using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Workspace;
using Nawa.Presentation.Localization;
using Nawa.Presentation.Services;
using Nawa.Presentation.ViewModels;

namespace Nawa.Presentation.Tests;

public sealed class ExplorerShellTabsTests
{
    [Fact]
    public async Task InitialShellOpensOneHomeTabWithoutChangingItsAgentSession()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell;
        var tab = Assert.Single(shell.FileTabs);
        Assert.Same(tab, shell.SelectedFileTab); Assert.True(shell.IsFilesPage); Assert.Same(shell.Files, shell.CurrentPage);
        Assert.True(shell.Files.IsHome); Assert.Equal("home", tab.State.Collection);
        Assert.Equal(ExplorerCopy.Get(shell.Text, "home"), tab.Title);
        Assert.Empty(tab.State.Back); Assert.Empty(tab.State.Forward);
        Assert.Single(shell.ChatSessions); Assert.Equal("agent", shell.Chat.Mode);
    }

    [Fact]
    public async Task NewHomeTabDoesNotRenamePreviousFolderOrInheritItsHistory()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        await shell.Files.NavigateToFolderAsync(fixture.FirstChild);
        await shell.NewFileTabAsync();
        var second = shell.SelectedFileTab!;
        Assert.NotSame(first, second); Assert.Equal(2, shell.FileTabs.Count);
        Assert.Equal(Path.GetFileName(fixture.FirstChild), first.Title);
        Assert.Equal(fixture.FirstChild, first.State.Path);
        Assert.True(shell.Files.IsHome); Assert.Equal(ExplorerCopy.Get(shell.Text, "home"), second.Title);
        Assert.Empty(shell.Files.CaptureNavigationState().Back); Assert.Empty(shell.Files.CaptureNavigationState().Forward);
        Assert.False(shell.Files.Back.CanExecute(null)); Assert.False(shell.Files.Forward.CanExecute(null));
    }

    [Fact]
    public async Task FolderTabsRestoreIndependentHistorySortViewAndDetailsState()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        await shell.Files.NavigateToFolderAsync(fixture.FirstChild);
        await shell.Files.Back.ExecuteAsync();
        shell.Files.ViewMode = "icons"; shell.Files.SortColumn = "size"; shell.Files.SortDescending = true; shell.Files.DetailsVisible = true;
        await shell.NewFileTabAsync(); var second = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.SecondFolder);
        await shell.Files.NavigateToFolderAsync(fixture.SecondChild);
        shell.Files.ViewMode = "details"; shell.Files.SortColumn = "name"; shell.Files.SortDescending = false; shell.Files.DetailsVisible = false;

        await shell.SelectFileTabAsync(first);
        Assert.Equal(fixture.FirstFolder, shell.Files.CurrentPath);
        Assert.True(shell.Files.IsIconsView); Assert.Equal("size", shell.Files.SortColumn); Assert.True(shell.Files.SortDescending); Assert.True(shell.Files.DetailsVisible);
        Assert.True(shell.Files.Forward.CanExecute(null));
        await shell.Files.Forward.ExecuteAsync(); Assert.Equal(fixture.FirstChild, shell.Files.CurrentPath);

        await shell.SelectFileTabAsync(second);
        Assert.Equal(fixture.SecondChild, shell.Files.CurrentPath);
        Assert.True(shell.Files.IsDetailsView); Assert.Equal("name", shell.Files.SortColumn); Assert.False(shell.Files.SortDescending); Assert.False(shell.Files.DetailsVisible);
        Assert.False(shell.Files.Forward.CanExecute(null));
        await shell.Files.Back.ExecuteAsync(); Assert.Equal(fixture.SecondFolder, shell.Files.CurrentPath);
        await shell.SelectFileTabAsync(first); Assert.Equal(fixture.FirstChild, shell.Files.CurrentPath);
        Assert.False(shell.HasError, shell.Error);
    }

    [Fact]
    public async Task DuplicateTabStartsWithSameLocationButOwnsItsNavigationHistory()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder); await shell.Files.NavigateToFolderAsync(fixture.FirstChild);
        shell.Files.ViewMode = "icons";
        await shell.NewFileTabAsync(duplicate: true); var duplicate = shell.SelectedFileTab!;
        Assert.NotEqual(first.Id, duplicate.Id); Assert.Equal(first.Title, duplicate.Title);
        Assert.Equal(fixture.FirstChild, shell.Files.CurrentPath); Assert.True(shell.Files.IsIconsView);
        await shell.Files.Back.ExecuteAsync(); Assert.Equal(fixture.FirstFolder, shell.Files.CurrentPath);
        await shell.SelectFileTabAsync(first); Assert.Equal(fixture.FirstChild, shell.Files.CurrentPath);
        Assert.False(shell.Files.Forward.CanExecute(null));
        await shell.SelectFileTabAsync(duplicate); Assert.Equal(fixture.FirstFolder, shell.Files.CurrentPath); Assert.True(shell.Files.Forward.CanExecute(null));
    }

    [Fact]
    public async Task SwitchingFileTabsPreservesCurrentChatDraftAttachmentsAndIdentity()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        var chat = shell.CreateChat(); chat.Draft = "Unsent 日本語 العربية draft"; chat.ModelId = "chat"; chat.Attachments.Add(fixture.NotePath);
        var sessions = shell.ChatSessions.ToArray();
        await shell.NewFileTabAsync(); var second = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.SecondFolder);
        await shell.SelectFileTabAsync(first); await shell.SelectFileTabAsync(second);
        Assert.Same(chat, shell.Chat); Assert.Equal(sessions, shell.ChatSessions.ToArray());
        Assert.Equal("Unsent 日本語 العربية draft", chat.Draft); Assert.Equal("chat", chat.ModelId); Assert.Equal(new[] { fixture.NotePath }, chat.Attachments);
        shell.SelectChat(chat);
        Assert.Equal("agent", shell.SelectedPageKey); Assert.Same(chat, shell.CurrentPage);
        Assert.Equal("Unsent 日本語 العربية draft", chat.Draft);
    }

    [Fact]
    public async Task ClosingNonSelectedFolderTabLeavesVisibleTabAndLocationAlone()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        await shell.NewFileTabAsync(); var second = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.SecondFolder);
        var before = shell.Files.CaptureNavigationState();
        await shell.CloseFileTabAsync(first);
        Assert.Same(second, Assert.Single(shell.FileTabs)); Assert.Same(second, shell.SelectedFileTab); Assert.True(shell.IsFilesPage);
        Assert.Equal(fixture.SecondFolder, shell.Files.CurrentPath); Assert.Equal(before.Back, shell.Files.CaptureNavigationState().Back);
    }

    [Fact]
    public async Task ClosingLastUsedFolderTabInBackgroundDoesNotActivateFilesOverDocument()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        await shell.NewFileTabAsync(); var background = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.SecondFolder);
        var document = await shell.OpenDocumentAsync(fixture.NotePath); document.Content = "unsaved document";
        await shell.CloseFileTabAsync(background);
        Assert.True(shell.IsDocumentPage); Assert.Same(document, shell.SelectedDocument); Assert.Same(document, shell.CurrentPage);
        Assert.True(document.IsDirty); Assert.Equal("unsaved document", document.Content); Assert.Single(shell.FileTabs);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("agent")]
    public async Task ClosingBackgroundDocumentDoesNotActivateAnotherEditorOverFilesOrChat(string activePage)
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell;
        var remaining = await shell.OpenDocumentAsync(fixture.NotePath);
        var background = await shell.OpenDocumentAsync(Path.Combine(fixture.SecondFolder, "other.txt"));
        if (activePage == "files") await shell.ShowFilesAsync(); else await shell.NavigateAsync("agent");
        var visible = shell.CurrentPage;
        Assert.True(await shell.CloseDocumentAsync(background));
        Assert.Equal(activePage, shell.SelectedPageKey); Assert.Same(visible, shell.CurrentPage);
        Assert.Same(remaining, Assert.Single(shell.Documents)); Assert.DoesNotContain(background, shell.Documents);
    }

    [Fact]
    public async Task LastFolderTabRequestsWindowCloseWithoutRemovingItWhenGuardCancels()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var tab = Assert.Single(shell.FileTabs); var closeRequests = 0;
        shell.CloseWindowRequested += () => closeRequests++;
        shell.Settings.General.AgentInstructions = "unsaved settings draft";
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Cancel);
        await shell.CloseFileTabAsync(tab);
        Assert.Equal(1, closeRequests); Assert.Same(tab, Assert.Single(shell.FileTabs)); Assert.Same(tab, shell.SelectedFileTab);
        Assert.False(await shell.CanCloseAsync());
        Assert.Same(tab, Assert.Single(shell.FileTabs)); Assert.Equal("unsaved settings draft", shell.Settings.General.AgentInstructions);
    }

    [Fact]
    public async Task DirtyDocumentCloseStillHonorsCancelAfterSwitchingThroughFileTabs()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell;
        var document = await shell.OpenDocumentAsync(fixture.NotePath); document.Content = "retain this unsaved draft";
        await shell.NewFileTabAsync(); await shell.SelectFileTabAsync(shell.FileTabs[0]);
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Cancel);
        Assert.False(await shell.CloseDocumentAsync(document));
        Assert.Contains(document, shell.Documents); Assert.True(document.IsDirty); Assert.Equal("retain this unsaved draft", document.Content);
        Assert.Equal("saved note", await File.ReadAllTextAsync(fixture.NotePath));
        Assert.True(shell.IsFilesPage);
    }

    [Fact]
    public async Task ClosingLastFolderTabWithOpenDocumentKeepsTheEditorAndDoesNotRequestWindowClose()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var tab = Assert.Single(shell.FileTabs); var requests = 0;
        shell.CloseWindowRequested += () => requests++;
        var document = await shell.OpenDocumentAsync(fixture.NotePath); document.Content = "unsaved";
        await shell.SelectFileTabAsync(tab); await shell.CloseFileTabAsync(tab);
        Assert.Equal(0, requests); Assert.Empty(shell.FileTabs);
        Assert.Same(document, shell.CurrentPage); Assert.Contains(document, shell.Documents); Assert.True(document.IsDirty);
        Assert.Equal("saved note", await File.ReadAllTextAsync(fixture.NotePath));
    }

    [Fact]
    public async Task FailedTabRestoreKeepsPreviousSelectionLocationAndViewState()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        shell.Files.ViewMode = "icons"; shell.Files.DetailsVisible = true;
        await shell.NewFileTabAsync(); var second = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.SecondFolder);
        shell.Files.ViewMode = "details"; shell.Files.DetailsVisible = false;
        await shell.SelectFileTabAsync(first);
        var before = shell.Files.CaptureNavigationState(); var items = shell.Files.DisplayEntries.Select(item => item.Path).ToArray();
        fixture.Api.DeniedDirectory = fixture.SecondFolder;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => shell.SelectFileTabAsync(second));
        Assert.Same(first, shell.SelectedFileTab); Assert.True(shell.IsFilesPage);
        Assert.Equal(fixture.FirstFolder, shell.Files.CurrentPath); Assert.True(shell.Files.IsIconsView); Assert.True(shell.Files.DetailsVisible);
        Assert.Equal(before.Back, shell.Files.CaptureNavigationState().Back); Assert.Equal(before.Forward, shell.Files.CaptureNavigationState().Forward);
        Assert.Equal(items, shell.Files.DisplayEntries.Select(item => item.Path)); Assert.Equal(Path.GetFileName(fixture.FirstFolder), first.Title);
    }

    [Fact]
    public async Task MissingInactiveFolderFallsBackToHomeAndUpdatesItsSavedTabState()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstChild);
        await shell.NewFileTabAsync(); Directory.Delete(fixture.FirstChild);
        await shell.SelectFileTabAsync(first);
        Assert.Same(first, shell.SelectedFileTab); Assert.True(shell.Files.IsHome);
        Assert.Equal("home", first.State.Collection); Assert.Equal(ExplorerCopy.Get(shell.Text, "home"), first.Title);
        Assert.Equal("", first.State.Path);
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("ar")]
    public async Task LanguageChangeUsesLiveFolderTitleAndLocalizesInactiveThisPcTab(string language)
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        shell.Text.Language = language;
        Assert.Equal(Path.GetFileName(fixture.FirstFolder), first.Title);
        await shell.Files.ShowThisPc.ExecuteAsync(); await shell.NewFileTabAsync();
        shell.Text.Language = "en"; shell.Text.Language = language;
        Assert.Equal(ExplorerCopy.Get(shell.Text, "thisPc"), first.Title);
        Assert.Equal(ExplorerCopy.Get(shell.Text, "home"), shell.SelectedFileTab!.Title);
    }

    [Fact]
    public async Task ConcurrentTabClosesCannotRemoveTheFinalTabBeforeWindowGuard()
    {
        await using var fixture = await TabsFixture.CreateAsync();
        var shell = fixture.Shell; var first = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.FirstFolder);
        await shell.NewFileTabAsync(); var second = shell.SelectedFileTab!;
        await shell.Files.NavigateToFolderAsync(fixture.SecondFolder); await shell.SelectFileTabAsync(first);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Api.BeforeFileCall = async (method, args) =>
        {
            if (method == "files.list" && args["path"]?.GetValue<string>() == fixture.SecondFolder)
            { started.TrySetResult(); await release.Task; }
        };
        var requests = 0; shell.CloseWindowRequested += () => requests++;
        Task? firstClose = null, secondClose = null;
        try
        {
            firstClose = shell.CloseFileTabAsync(first);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            secondClose = shell.CloseFileTabAsync(second);
            release.TrySetResult();
            await Task.WhenAll(firstClose, secondClose).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, requests); Assert.Same(second, Assert.Single(shell.FileTabs)); Assert.Same(second, shell.SelectedFileTab);
            Assert.Equal(fixture.SecondFolder, shell.Files.CurrentPath);
        }
        finally { fixture.Api.BeforeFileCall = null; release.TrySetResult(); }
    }

    private sealed class TabsFixture : IAsyncDisposable
    {
        private TabsFixture(string directory, TabsApi api, TestInteraction dialogs, ShellViewModel shell)
        { DirectoryPath = directory; Api = api; Dialogs = dialogs; Shell = shell; }
        public string DirectoryPath { get; }
        public string FirstFolder => Path.Combine(DirectoryPath, "first");
        public string SecondFolder => Path.Combine(DirectoryPath, "second");
        public string FirstChild => Path.Combine(FirstFolder, "child-a");
        public string SecondChild => Path.Combine(SecondFolder, "child-b");
        public string NotePath => Path.Combine(FirstFolder, "note.txt");
        public TabsApi Api { get; }
        public TestInteraction Dialogs { get; }
        public ShellViewModel Shell { get; }
        public static async Task<TabsFixture> CreateAsync()
        {
            var directory = Path.Combine(Path.GetTempPath(), "nawa-explorer-tabs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(directory, "first/child-a")); Directory.CreateDirectory(Path.Combine(directory, "second/child-b"));
            await File.WriteAllTextAsync(Path.Combine(directory, "first/note.txt"), "saved note");
            await File.WriteAllTextAsync(Path.Combine(directory, "second/other.txt"), "other note");
            var api = new TabsApi(Path.Combine(directory, "profile"));
            await api.InvokeAsync("workspaces.add", new() { ["path"] = Path.Combine(directory, "first") });
            await api.InvokeAsync("workspaces.add", new() { ["path"] = Path.Combine(directory, "second") });
            var dialogs = new TestInteraction(); var shell = new ShellViewModel(api, dialogs, new ImmediateDispatcher());
            await shell.InitializeAsync(); Assert.False(shell.HasError, shell.Error);
            return new(directory, api, dialogs, shell);
        }
        public async ValueTask DisposeAsync() { await Shell.DisposeAsync(); await Api.DisposeAsync(); Directory.Delete(DirectoryPath, true); }
    }

    private sealed class TabsApi(string profile) : INawaApi, IAsyncDisposable
    {
        private readonly TestApi fallback = new();
        private readonly WorkspaceService files = new(new NawaEnvironment(profile, profile, profile), new NawaEventBus());
        public string? DeniedDirectory { get; set; }
        public Func<string, JsonObject, Task>? BeforeFileCall { get; set; }
        public event Action<NawaEvent>? Event { add => fallback.Event += value; remove => fallback.Event -= value; }
        public async Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
        {
            args ??= new();
            if (!files.CanHandle(method)) return await fallback.InvokeAsync(method, args, ct);
            if (BeforeFileCall is not null) await BeforeFileCall(method, args);
            if (method == "files.list" && DeniedDirectory is not null && args["path"]?.GetValue<string>() == DeniedDirectory)
                throw new UnauthorizedAccessException("Injected inaccessible folder for tab transaction test.");
            return await files.InvokeAsync(method, args, ct);
        }
        public ValueTask DisposeAsync() => fallback.DisposeAsync();
    }
}
