using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Documents.Tests;

public sealed class DocumentExportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-open-export-" + Guid.NewGuid().ToString("N"));
    public DocumentExportTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static string Id(JsonNode? document) => document!["id"]!.GetValue<string>();

    [Fact]
    public async Task ExportCannotOverwriteAnyOtherOpenSessionEvenWithOverwriteApproved()
    {
        var source = Path.Combine(folder, "source.md"); var destination = Path.Combine(folder, "other.txt");
        await File.WriteAllTextAsync(source, "Source"); await File.WriteAllTextAsync(destination, "Other original");
        await using var module = new DocumentModule(new NoNative(), new());
        var opened = await module.InvokeAsync("documents.open", new() { ["path"] = source });
        var other = await module.InvokeAsync("documents.open", new() { ["path"] = destination });
        await module.InvokeAsync("documents.setText", new() { ["id"] = Id(other), ["content"] = "Other unsaved" });
        await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.export", new() { ["id"] = Id(opened), ["path"] = destination, ["format"] = "txt", ["overwrite"] = true }));
        Assert.Equal("Other original", await File.ReadAllTextAsync(destination));
        Assert.Equal("Other unsaved", (await module.InvokeAsync("documents.read", new() { ["id"] = Id(other) }))!["text"]!.GetValue<string>());
        if (!OperatingSystem.IsWindows())
        {
            var alias = Path.Combine(folder, "alias.txt"); File.CreateSymbolicLink(alias, destination);
            await Assert.ThrowsAsync<IOException>(() => module.InvokeAsync("documents.export", new() { ["id"] = Id(opened), ["path"] = alias, ["format"] = "txt", ["overwrite"] = true }));
        }
    }

    [Fact]
    public async Task ExportRejectsStaleReviewAndRecordsExactCurrentRevisionWithoutSavingSource()
    {
        var source = Path.Combine(folder, "source.md"); var output = Path.Combine(folder, "output.txt"); await File.WriteAllTextAsync(source, "Disk version");
        await using var module = new DocumentModule(new NoNative(), new()); var opened = await module.InvokeAsync("documents.open", new() { ["path"] = source });
        var changed = await module.InvokeAsync("documents.setText", new() { ["id"] = Id(opened), ["content"] = "Current unsaved version" }); var revision = changed!["document"]!["revision"]!.GetValue<long>();
        var args = new JsonObject { ["id"] = Id(opened), ["path"] = output, ["format"] = "txt", ["expectedRevision"] = 0 };
        var error = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.export", args)); Assert.Equal("STALE_REVISION", error.Code); Assert.False(File.Exists(output));
        args["expectedRevision"] = revision; var receipt = await module.InvokeAsync("documents.export", args);
        Assert.Equal(revision, receipt!["documentRevision"]!.GetValue<long>()); Assert.Equal(Id(opened), receipt["documentId"]!.GetValue<string>()); Assert.Equal(64, receipt["sha256"]!.GetValue<string>().Length);
        Assert.Equal("Current unsaved version", await File.ReadAllTextAsync(output)); Assert.Equal("Disk version", await File.ReadAllTextAsync(source));
        Assert.True((await module.InvokeAsync("documents.read", new() { ["id"] = Id(opened) }))!["dirty"]!.GetValue<bool>());
    }
    private sealed class NoNative : INativeHost
    { public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new InvalidOperationException("Export must not need a native file dialog."); }
}
