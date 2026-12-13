using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Workspace;
using Nawa.Presentation.Models;
using Nawa.Presentation.Services;
using Nawa.Presentation.ViewModels;

namespace Nawa.Presentation.Tests;

public sealed class FilesNavigationTests
{
    [Fact]
    public async Task DirectoryRenameAndDeleteKeepLocationValidAndRegisteredRootsProtected()
    {
        await using var fixture = await FilesFixture.CreateAsync();
        var files = fixture.Shell.Files;
        files.SelectedEntry = files.TreeRoots.Single().Item;
        files.RenameName = "should-not-rename-workspace";
        Assert.False(files.Rename.CanExecute(null)); Assert.False(files.Delete.CanExecute(null));
        await files.Rename.ExecuteAsync(); await files.Delete.ExecuteAsync();
        Assert.True(Directory.Exists(fixture.Workspace)); Assert.Equal(0, fixture.Api.Mutations);

        files.SelectedEntry = files.TreeRoots.Single().Children.Single(node => node.Path == fixture.Folder).Item;
        files.CurrentPath = Path.Combine(fixture.Folder, "nested"); files.RenameName = "renamed";
        // Force the external refresh path to run after the disk mutation but
        // before its response returns. It must not list the vanished old path.
        fixture.Api.AfterMutation = files.RefreshFromExternalAsync;
        await files.Rename.ExecuteAsync();
        var renamed = Path.Combine(fixture.Workspace, "renamed");
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
        Assert.False(Directory.Exists(fixture.Folder)); Assert.True(Directory.Exists(renamed));
        Assert.Equal(Path.Combine(renamed, "nested"), files.CurrentPath);
        Assert.Equal(renamed, files.SelectedEntry?.Path);
        Assert.Equal("saved", await File.ReadAllTextAsync(Path.Combine(renamed, "nested", "note.txt")));
        Assert.False(files.Rename.CanExecute(null));

        await files.Delete.ExecuteAsync();
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
        Assert.False(Directory.Exists(renamed)); Assert.Equal(fixture.Workspace, files.CurrentPath); Assert.Null(files.SelectedEntry);
        Assert.False(files.Delete.CanExecute(null)); Assert.True(files.RestoreLastDeleted.CanExecute(null));
        await files.RestoreLastDeleted.ExecuteAsync();
        Assert.True(Directory.Exists(renamed));
        Assert.Contains(files.TreeRoots.Single().Children, node => node.Path == renamed);
        Assert.Equal(2, fixture.Api.Mutations);
    }

    [Fact]
    public async Task CancelledFolderRenamePreservesOpenDocumentDraftAndBrowsingLocation()
    {
        await using var fixture = await FilesFixture.CreateAsync();
        var path = Path.Combine(fixture.Folder, "nested", "note.txt");
        var document = await fixture.Shell.OpenDocumentAsync(path); document.Content = "unsaved 日本語 العربية";
        var files = fixture.Shell.Files;
        files.SelectedEntry = files.TreeRoots.Single().Children.Single(node => node.Path == fixture.Folder).Item;
        files.CurrentPath = Path.GetDirectoryName(path)!; files.RenameName = "renamed";
        fixture.Dialogs.Decisions.Enqueue(SaveChangesDecision.Cancel);
        await files.Rename.ExecuteAsync();
        Assert.False(fixture.Shell.HasError, fixture.Shell.Error);
        Assert.Equal(0, fixture.Api.Mutations); Assert.True(Directory.Exists(fixture.Folder));
        Assert.Equal(Path.GetDirectoryName(path), files.CurrentPath); Assert.Equal(fixture.Folder, files.SelectedEntry?.Path);
        Assert.Contains(document, fixture.Shell.Documents); Assert.True(document.IsDirty);
        Assert.Equal("unsaved 日本語 العربية", document.Content); Assert.Equal("saved", await File.ReadAllTextAsync(path));
    }
}

internal sealed class FilesFixture : IAsyncDisposable
{
    private FilesFixture(string directory, string workspace, string folder, FilesApi api, TestInteraction dialogs, ShellViewModel shell)
    { DirectoryPath = directory; Workspace = workspace; Folder = folder; Api = api; Dialogs = dialogs; Shell = shell; }
    public string DirectoryPath { get; }
    public string Workspace { get; }
    public string Folder { get; }
    public FilesApi Api { get; }
    public TestInteraction Dialogs { get; }
    public ShellViewModel Shell { get; }
    public static async Task<FilesFixture> CreateAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nawa-files-navigation-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(directory, "workspace"); var folder = Path.Combine(workspace, "before");
        Directory.CreateDirectory(Path.Combine(folder, "nested")); await File.WriteAllTextAsync(Path.Combine(folder, "nested", "note.txt"), "saved");
        var api = new FilesApi(Path.Combine(directory, "profile")); await api.InvokeAsync("workspaces.add", new() { ["path"] = workspace });
        var dialogs = new TestInteraction(); var shell = new ShellViewModel(api, dialogs, new ImmediateDispatcher());
        await shell.InitializeAsync(); await shell.NavigateAsync("files"); await shell.Files.NavigateToFolderAsync(workspace); Assert.False(shell.HasError, shell.Error);
        return new(directory, workspace, folder, api, dialogs, shell);
    }
    public async ValueTask DisposeAsync() { await Shell.DisposeAsync(); await Api.DisposeAsync(); Directory.Delete(DirectoryPath, true); }
}

internal sealed class FilesApi : INawaApi, IAsyncDisposable
{
    private readonly TestApi fallback = new();
    private readonly WorkspaceService files;
    public FilesApi(string profile) { files = new(new NawaEnvironment(profile, profile, profile), new NawaEventBus()); }
    public event Action<NawaEvent>? Event { add => fallback.Event += value; remove => fallback.Event -= value; }
    public Func<Task>? AfterMutation { get; set; }
    public Action<string, JsonObject>? BeforeFileCall { get; set; }
    public int Mutations { get; private set; }
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
    {
        if (!files.CanHandle(method)) return await fallback.InvokeAsync(method, args, ct);
        BeforeFileCall?.Invoke(method, args ?? new());
        var result = await files.InvokeAsync(method, args ?? new(), ct);
        if (method is "files.rename" or "files.delete") { Mutations++; if (AfterMutation is not null) await AfterMutation(); }
        return result;
    }
    public ValueTask DisposeAsync() => fallback.DisposeAsync();
}
