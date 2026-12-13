using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Workspace;

namespace Nawa.Tests;

public sealed class WorkspaceTransferTests
{
    [Fact]
    public async Task FileCopyPublishesExactBytesKeepsSourceAndPreservesTimestamp()
    {
        using var fixture = new TransferFixture();
        var source = fixture.File("source/日本語 العربية.bin", Enumerable.Range(0, 4097).Select(x => (byte)(x % 251)).ToArray());
        File.SetLastWriteTimeUtc(source, new(2026, 12, 12, 10, 20, 30, DateTimeKind.Utc));
        var destination = fixture.Folder("destination");
        var changes = new List<NawaEvent>(); fixture.Events.Published += changes.Add;
        var path = await fixture.Transfer("files.copy", source, destination);
        Assert.Equal(Path.Combine(destination, Path.GetFileName(source)), path);
        Assert.Equal(await File.ReadAllBytesAsync(source), await File.ReadAllBytesAsync(path));
        Assert.Equal(File.GetLastWriteTimeUtc(source), File.GetLastWriteTimeUtc(path));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
        Assert.Contains(changes, e => e.Type == "files.changed" && e.Data?["path"]?.GetValue<string>() == path);
    }

    [Fact]
    public async Task DirectoryCopyRetainsNestedEmptyAndNormallyFilteredFiles()
    {
        using var fixture = new TransferFixture();
        var source = fixture.Folder("source"); fixture.Folder("source/empty");
        fixture.File("source/nested/note.txt", "body"); fixture.File("source/.hidden", "dot"); fixture.File("source/bin/build.txt", "build");
        var destination = fixture.Folder("destination");
        var path = await fixture.Transfer("files.copy", source, destination);
        Assert.Equal("body", await File.ReadAllTextAsync(Path.Combine(path, "nested/note.txt")));
        Assert.Equal("dot", await File.ReadAllTextAsync(Path.Combine(path, ".hidden")));
        Assert.Equal("build", await File.ReadAllTextAsync(Path.Combine(path, "bin/build.txt")));
        Assert.True(Directory.Exists(Path.Combine(path, "empty"))); Assert.True(Directory.Exists(source));
        Assert.Equal(3, Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveRemovesOriginalOnlyAfterDestinationIsComplete(bool directorySource)
    {
        using var fixture = new TransferFixture();
        var source = directorySource ? fixture.Folder("source") : fixture.File("source.txt", "original");
        if (directorySource) fixture.File("source/nested/note.txt", "original");
        var destination = fixture.Folder("destination");
        var path = await fixture.Transfer("files.move", source, destination);
        Assert.False(File.Exists(source)); Assert.False(Directory.Exists(source));
        Assert.Equal("original", await File.ReadAllTextAsync(directorySource ? Path.Combine(path, "nested/note.txt") : path));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
    }

    [Theory]
    [InlineData("files.copy")]
    [InlineData("files.move")]
    public async Task ExistingDestinationNeverOverwritesEitherFile(string operation)
    {
        using var fixture = new TransferFixture();
        var source = fixture.File("source/note.txt", "source"); var target = fixture.File("destination/note.txt", "existing");
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer(operation, source, Path.GetDirectoryName(target)!));
        Assert.Equal("source", await File.ReadAllTextAsync(source)); Assert.Equal("existing", await File.ReadAllTextAsync(target));
        Assert.Single(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileFolderNameCollisionsNeverReplaceExistingItems(bool directorySource)
    {
        using var fixture = new TransferFixture();
        var source = directorySource ? fixture.Folder("source/item") : fixture.File("source/item", "source");
        var target = directorySource ? fixture.File("destination/item", "existing") : fixture.Folder("destination/item");
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer("files.copy", source, Path.GetDirectoryName(target)!));
        Assert.True(File.Exists(source) || Directory.Exists(source)); Assert.True(File.Exists(target) || Directory.Exists(target));
    }

    [Theory]
    [InlineData("files.copy", "parent")]
    [InlineData("files.copy", "self")]
    [InlineData("files.copy", "descendant")]
    [InlineData("files.move", "parent")]
    [InlineData("files.move", "self")]
    [InlineData("files.move", "descendant")]
    public async Task SelfAndDescendantLocationsAreRejectedWithoutChanges(string operation, string target)
    {
        using var fixture = new TransferFixture();
        var source = fixture.Folder("source"); var child = fixture.Folder("source/child"); fixture.File("source/note.txt", "source");
        var destination = target switch { "parent" => fixture.Scope.Directory, "self" => source, _ => child };
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer(operation, source, destination));
        Assert.Equal("source", await File.ReadAllTextAsync(Path.Combine(source, "note.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(child));
    }

    [Fact]
    public async Task FilesystemRootTransferIsRejectedBeforeWalkingIt()
    {
        using var fixture = new TransferFixture(); var destination = fixture.Folder("destination");
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer("files.copy", Path.GetPathRoot(destination)!, destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveProtectsRegisteredWorkspaceAndItsContainingFolder(bool moveParent)
    {
        using var fixture = new TransferFixture();
        var parent = fixture.Folder("parent"); var root = fixture.Folder("parent/workspace"); fixture.File("parent/workspace/note.txt", "registered");
        await fixture.Service.InvokeAsync("workspaces.add", new() { ["path"] = root });
        var destination = fixture.Folder("destination");
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer("files.move", moveParent ? parent : root, destination));
        Assert.True(Directory.Exists(root)); Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task CopyOfRegisteredWorkspaceDoesNotChangeRegistrationOrOriginal()
    {
        using var fixture = new TransferFixture(); var root = fixture.Folder("workspace"); fixture.File("workspace/note.txt", "registered");
        await fixture.Service.InvokeAsync("workspaces.add", new() { ["path"] = root });
        var path = await fixture.Transfer("files.copy", root, fixture.Folder("destination"));
        Assert.Equal("registered", await File.ReadAllTextAsync(Path.Combine(path, "note.txt")));
        Assert.Equal(root, Assert.Single(await fixture.Service.ListRootsAsync())!["path"]!.GetValue<string>());
        Assert.True(Directory.Exists(root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCancelledTransferLeavesSourceAndDestinationUnchanged(bool move)
    {
        using var fixture = new TransferFixture(); var source = fixture.File("note.txt", "source"); var destination = fixture.Folder("destination");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkspaceFileTransfer.TransferAsync(source, destination, move, cancellation.Token));
        Assert.Equal("source", await File.ReadAllTextAsync(source)); Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task CancellationAfterBytesWereCopiedRemovesStagingAndRetainsOriginal()
    {
        using var fixture = new TransferFixture(); var source = fixture.File("note.txt", "source content"); var destination = fixture.Folder("destination");
        using var cancellation = new CancellationTokenSource(); var copied = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkspaceFileTransfer.TransferAsync(source, destination, true, cancellation.Token,
            progress: p => { if (p.CopiedBytes > 0) { copied = true; cancellation.Cancel(); } }));
        Assert.True(copied); Assert.Equal("source content", await File.ReadAllTextAsync(source)); Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Theory]
    [InlineData("entries")]
    [InlineData("depth")]
    [InlineData("bytes")]
    public async Task ResourceBoundsRejectTheWholeSelectionBeforePublication(string limit)
    {
        using var fixture = new TransferFixture(); var source = fixture.Folder("source"); fixture.File("source/one.txt", "123456"); fixture.File("source/child/two.txt", "abcdef");
        var destination = fixture.Folder("destination");
        var bounds = limit switch { "entries" => new WorkspaceFileTransfer.Limits(MaximumEntries: 2), "depth" => new WorkspaceFileTransfer.Limits(MaximumDepth: 1), _ => new WorkspaceFileTransfer.Limits(MaximumBytes: 5) };
        await Assert.ThrowsAsync<IOException>(() => WorkspaceFileTransfer.TransferAsync(source, destination, false, limits: bounds));
        Assert.Equal("123456", await File.ReadAllTextAsync(Path.Combine(source, "one.txt"))); Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task ConcurrentSourceChangeAbandonsStagingAndDoesNotDeleteNewBytes()
    {
        using var fixture = new TransferFixture(); var source = fixture.File("note.txt", "old"); var destination = fixture.Folder("destination");
        await Assert.ThrowsAsync<IOException>(() => WorkspaceFileTransfer.TransferAsync(source, destination, true,
            progress: p => { if (p.CopiedBytes > 0) File.WriteAllText(source, "new contents changed externally"); }));
        Assert.Equal("new contents changed externally", await File.ReadAllTextAsync(source)); Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task DestinationRaceDoesNotOverwriteNewArrivalOrRemoveSource()
    {
        using var fixture = new TransferFixture(); var source = fixture.File("note.txt", "source"); var destination = fixture.Folder("destination");
        var target = Path.Combine(destination, "note.txt");
        await Assert.ThrowsAsync<IOException>(() => WorkspaceFileTransfer.TransferAsync(source, destination, true,
            progress: p => { if (p.CopiedBytes > 0) File.WriteAllText(target, "arrived during copy"); }));
        Assert.Equal("source", await File.ReadAllTextAsync(source)); Assert.Equal("arrived during copy", await File.ReadAllTextAsync(target));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
    }

    [UnixLinkFact]
    public async Task RecursiveCopyRejectsSymbolicLinkInsteadOfTraversingIt()
    {
        using var fixture = new TransferFixture(); var source = fixture.Folder("source"); fixture.File("source/normal.txt", "source");
        var external = fixture.Folder("outside"); fixture.File("outside/private.txt", "outside");
        Directory.CreateSymbolicLink(Path.Combine(source, "linked"), external);
        var destination = fixture.Folder("destination");
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer("files.copy", source, destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination)); Assert.Equal("outside", await File.ReadAllTextAsync(Path.Combine(external, "private.txt")));
    }

    [UnixLinkFact]
    public async Task LinkDestinationAndBrokenExistingTargetAreBothRejected()
    {
        using var fixture = new TransferFixture(); var source = fixture.File("note.txt", "source"); var destination = fixture.Folder("destination");
        var alias = Path.Combine(fixture.Scope.Directory, "alias"); Directory.CreateSymbolicLink(alias, destination);
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer("files.copy", source, alias));
        var target = Path.Combine(destination, "note.txt"); File.CreateSymbolicLink(target, Path.Combine(fixture.Scope.Directory, "missing"));
        await Assert.ThrowsAsync<IOException>(() => fixture.Transfer("files.copy", source, destination));
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint)); Assert.Equal("source", await File.ReadAllTextAsync(source));
    }

    [Fact]
    public async Task FolderSearchUsesRequestedDirectoryAndLegacyWorkspaceSearchStillUsesItsScope()
    {
        using var fixture = new TransferFixture();
        var workspace = fixture.Folder("workspace"); var folder = fixture.Folder("workspace/selected");
        var local = fixture.File("workspace/selected/match-local.txt", "local"); var nested = fixture.File("workspace/selected/nested/match-nested.txt", "nested");
        var sibling = fixture.File("workspace/sibling/match-sibling.txt", "sibling"); var other = fixture.Folder("other"); var outside = fixture.File("other/match-other.txt", "other");
        var id = (await fixture.Service.InvokeAsync("workspaces.add", new() { ["path"] = workspace }))!["id"]!.GetValue<string>();
        await fixture.Service.InvokeAsync("workspaces.add", new() { ["path"] = other });
        async Task<string[]> Search(JsonObject args) => ((JsonArray)(await fixture.Service.InvokeAsync("files.search", args))!).Select(x => x!["path"]!.GetValue<string>()).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { local, nested }.OrderBy(x => x), await Search(new() { ["query"] = "match-", ["path"] = folder, ["workspaceId"] = id }));
        Assert.Equal(new[] { local, nested, sibling }.OrderBy(x => x), await Search(new() { ["query"] = "match-", ["workspaceId"] = id }));
        Assert.Equal(new[] { local, nested, sibling, outside }.OrderBy(x => x), await Search(new() { ["query"] = "match-" }));
    }

    [Fact]
    public async Task MissingFolderSearchDoesNotSilentlyFallBackToAllWorkspaces()
    {
        using var fixture = new TransferFixture(); var workspace = fixture.Folder("workspace"); fixture.File("workspace/match.txt", "content");
        await fixture.Service.InvokeAsync("workspaces.add", new() { ["path"] = workspace });
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => fixture.Service.InvokeAsync("files.search", new() { ["query"] = "match", ["path"] = Path.Combine(workspace, "missing") }));
    }

    private sealed class TransferFixture : IDisposable
    {
        public AgentTestScope Scope { get; } = new();
        public NawaEventBus Events { get; } = new();
        public WorkspaceService Service { get; }
        public TransferFixture() => Service = new(Scope.Environment, Events);
        public string Folder(string relative) { var path = Path.Combine(Scope.Directory, relative); Directory.CreateDirectory(path); return path; }
        public string File(string relative, string text) => File(relative, System.Text.Encoding.UTF8.GetBytes(text));
        public string File(string relative, byte[] bytes) { var path = Path.Combine(Scope.Directory, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); System.IO.File.WriteAllBytes(path, bytes); return path; }
        public async Task<string> Transfer(string method, string source, string destination) => (await Service.InvokeAsync(method, new() { ["path"] = source, ["destinationDirectory"] = destination }))!["path"]!.GetValue<string>();
        public void Dispose() => Scope.Dispose();
    }

    public sealed class UnixLinkFactAttribute : FactAttribute
    {
        public UnixLinkFactAttribute() { if (OperatingSystem.IsWindows()) Skip = "This fixture creates Unix symbolic links; Windows reparse-point creation needs a separately provisioned test account."; }
    }
}
