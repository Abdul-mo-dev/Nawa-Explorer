using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Documents.Tests;

public sealed class DocumentPrintTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-print-contract-" + Guid.NewGuid().ToString("N"));
    public DocumentPrintTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrintingRendersCurrentUnsavedWordSnapshotAndPreservesNativeReceipt(bool cancelled)
    {
        var source = Path.Combine(folder, "current.docx");
        var native = new PrintHost(cancelled);
        await using var module = new DocumentModule(native, new());
        var created = await module.InvokeAsync("documents.new", new() { ["path"] = source, ["kind"] = "docs", ["content"] = "Saved original paragraph" });
        var id = created!["id"]!.GetValue<string>();
        var original = await File.ReadAllBytesAsync(source);
        await module.InvokeAsync("documents.execute", new()
        {
            ["id"] = id, ["expectedRevision"] = 0, ["operation"] = "append_paragraph",
            ["args"] = new JsonObject { ["text"] = "Current unsaved print paragraph" }
        });
        var current = await module.InvokeAsync("documents.read", new() { ["id"] = id });
        var revision = current!["revision"]!.GetValue<long>();
        var args = new JsonObject { ["documentId"] = id, ["expectedRevision"] = 0 };
        var stale = await Assert.ThrowsAsync<DocumentOperationException>(() => module.InvokeAsync("documents.print", args));
        Assert.Equal("STALE_REVISION", stale.Code);
        Assert.Empty(native.Calls);

        args["expectedRevision"] = revision;
        var receipt = await module.InvokeAsync("documents.print", args);
        Assert.True(JsonNode.DeepEquals(native.Receipt, receipt));
        var sent = Assert.Single(native.Calls);
        Assert.Equal("document.print", sent.Operation);
        Assert.Equal(id, sent.Args["id"]!.GetValue<string>());
        Assert.Equal(source, sent.Args["path"]!.GetValue<string>());
        Assert.Equal("pdf", sent.Args["kind"]!.GetValue<string>());
        Assert.Equal("application/pdf", sent.Args["mime"]!.GetValue<string>());
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(Convert.FromBase64String(sent.Args["base64"]!.GetValue<string>()));
        var text = string.Join('\n', pdf.GetPages().Select(page => page.Text));
        Assert.Contains("Saved original paragraph", text);
        Assert.Contains("Current unsaved print paragraph", text);
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
        var after = await module.InvokeAsync("documents.read", new() { ["id"] = id });
        Assert.True(after!["dirty"]!.GetValue<bool>());
        Assert.Equal(revision, after["revision"]!.GetValue<long>());
    }

    private sealed class PrintHost(bool cancelled) : INativeHost
    {
        public List<(string Operation, JsonObject Args)> Calls { get; } = [];
        public JsonObject Receipt { get; } = new() { ["submitted"] = !cancelled, ["cancelled"] = cancelled, ["jobId"] = cancelled ? null : "fixture-print-job-42", ["pages"] = 1 };
        public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal("document.print", operation);
            Calls.Add((operation, (JsonObject)args.DeepClone()));
            return Task.FromResult<JsonNode?>(Receipt.DeepClone());
        }
    }
}
