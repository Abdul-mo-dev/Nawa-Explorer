using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Nawa.Cli;
using Nawa.Core.Contracts;

namespace Nawa.Cli.Tests;

public sealed partial class NativeAutomationTests
{
    [Fact]
    public async Task CreateAndApplyAreAtomicAndNative()
    {
        using var scope = new TestScope(); var host = scope.Host(); var path = Path.Combine(scope.Root, "report.docx");
        await Assert.ThrowsAnyAsync<Exception>(() => host.InvokeAsync("create", new JsonObject { ["path"] = path, ["kind"] = "docs", ["content"] = "Original", ["ops"] = JsonNode.Parse("""[{"operation":"append_paragraph","args":{"text":"First edit"}},{"operation":"does_not_exist"}]""") }, default));
        Assert.False(File.Exists(path)); Assert.Empty(Directory.GetFiles(scope.Root, ".nawa-create-*"));
        await host.InvokeAsync("create", new JsonObject { ["path"] = path, ["kind"] = "docs", ["content"] = "Original" }, default);
        var before = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAnyAsync<Exception>(() => host.InvokeAsync("docs_apply", new JsonObject { ["path"] = path, ["ops"] = JsonNode.Parse("""[{"operation":"append_paragraph","args":{"text":"First edit"}},{"operation":"does_not_exist"}]""") }, default));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        await host.InvokeAsync("docs_apply", new JsonObject { ["path"] = path, ["ops"] = JsonNode.Parse("""[{"operation":"append_paragraph","args":{"text":"Saved edit"}}]""") }, default);
        var read = await host.InvokeAsync("docs_read", new JsonObject { ["path"] = path }, default);
        Assert.Contains("Saved edit", read!["text"]!.GetValue<string>());
        Assert.Equal("docs", read["kind"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReadOnlyDryRunCannotWriteOrOverwriteAndStaleReviewIsRejected()
    {
        using var scope = new TestScope(); var path = Path.Combine(scope.Root, "note.md"); await File.WriteAllTextAsync(path, "before");
        var arguments = new JsonObject { ["path"] = path, ["dryRun"] = true, ["ops"] = JsonNode.Parse("""[{"operation":"set_content","args":{"content":"after"}}]""") };
        var preview = await scope.Host(false).InvokeAsync("apply", arguments, default);
        Assert.False(preview!["saved"]!.GetValue<bool>()); Assert.Equal("after", preview["document"]!["text"]!.GetValue<string>()); Assert.Equal("before", await File.ReadAllTextAsync(path));
        arguments["dryRun"] = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.Host(false).InvokeAsync("apply", arguments, default));
        arguments["expectedFileRevision"] = new string('0', 64);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => scope.Host().InvokeAsync("apply", arguments, default));
        Assert.Equal("before", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task CheckReportsRealParserAndHashEvidenceWithoutClaimingVisualProof()
    {
        using var scope = new TestScope(); var path = Path.Combine(scope.Root, "note.md"); await File.WriteAllTextAsync(path, "# verified bytes\n");
        var result = await scope.Host(false).InvokeAsync("check", new JsonObject { ["path"] = path }, default);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path))), result!["sha256"]!.GetValue<string>());
        Assert.Equal("partially-checked", result["status"]!.GetValue<string>());
        Assert.Contains(result["checks"]!.AsArray(), x => x!["kind"]!.GetValue<string>() == "visual-and-semantic" && x["status"]!.GetValue<string>() == "not-checked");
    }

    [Fact]
    public async Task RootGrantRejectsTraversalSymlinkEscapeAndRedirectedRoot()
    {
        using var scope = new TestScope(); var outside = Path.Combine(scope.Directory, "private"); System.IO.Directory.CreateDirectory(outside); var secret = Path.Combine(outside, "secret.txt"); await File.WriteAllTextAsync(secret, "secret");
        var policy = new PathPolicy([scope.Root], true);
        Assert.Throws<UnauthorizedAccessException>(() => policy.Resolve("../private/secret.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Resolve(secret));
        if (!OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateSymbolicLink(Path.Combine(scope.Root, "escape"), outside);
            Assert.Throws<UnauthorizedAccessException>(() => policy.Resolve(Path.Combine(scope.Root, "escape", "secret.txt")));
            System.IO.Directory.Move(scope.Root, Path.Combine(scope.Directory, "old-root")); System.IO.Directory.CreateSymbolicLink(scope.Root, outside);
            Assert.Throws<UnauthorizedAccessException>(() => policy.Resolve(Path.Combine(scope.Root, "secret.txt")));
        }
    }

    [Fact]
    public async Task CommandLineUsesSharedOperationsAndStructuredErrors()
    {
        using var scope = new TestScope(); var path = Path.Combine(scope.Root, "hello.md"); var output = new StringWriter(); var error = new StringWriter();
        var code = await CliRunner.RunAsync(["create", "--type", "markdown", "--out", path, "--content", "hello", "--json"], new StringReader(""), output, error);
        Assert.Equal(0, code); Assert.Equal("hello", await File.ReadAllTextAsync(path)); Assert.Equal("ok", JsonNode.Parse(output.ToString())!["status"]!.GetValue<string>()); Assert.Empty(error.ToString());
        output.GetStringBuilder().Clear();
        code = await CliRunner.RunAsync(["apply", path, "--ops", "-", "--dry-run", "--json"], new StringReader("""[{"operation":"set_content","args":{"content":"preview"}}]"""), output, error);
        Assert.Equal(0, code); Assert.Equal("hello", await File.ReadAllTextAsync(path)); Assert.True(JsonNode.Parse(output.ToString())!["detail"]!["dryRun"]!.GetValue<bool>());
        output.GetStringBuilder().Clear();
        code = await CliRunner.RunAsync(["read", path, "--overwrite=maybe", "--json"], new StringReader(""), output, error);
        Assert.Equal(1, code); Assert.Equal("invalid_arguments", JsonNode.Parse(output.ToString())!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpNegotiatesListsResourcesAndEnforcesStartupWriteGrant()
    {
        using var scope = new TestScope(); await using var wire = new Wire(scope.Host(false));
        await wire.InitializeAsync();
        await wire.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        var listing = await wire.ReadAsync(); Assert.Contains(listing["result"]!["tools"]!.AsArray(), x => x!["name"]!.GetValue<string>() == "docs_apply");
        await wire.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "create", ["arguments"] = new JsonObject { ["path"] = Path.Combine(scope.Root, "blocked.md"), ["kind"] = "markdown" } } }.ToJsonString());
        var refused = await wire.ReadAsync(); Assert.True(refused["result"]!["isError"]!.GetValue<bool>()); Assert.False(File.Exists(Path.Combine(scope.Root, "blocked.md")));
        await wire.SendAsync("""{"jsonrpc":"2.0","id":4,"method":"resources/read","params":{"uri":"nawa://guide/docs"}}""");
        var resource = await wire.ReadAsync(); Assert.Contains("append_paragraph", resource["result"]!["contents"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpPdfObjectQueryReturnsRealGeometryThroughReadonlyStdioTool()
    {
        using var scope = new TestScope(); var path = Path.Combine(scope.Root, "objects.pdf");
        using (var pdf = MiPdf.PdfDocument.Create())
        {
            var page = pdf.AddPage(); using (var canvas = page.GetCanvas()) canvas.DrawText("MCP object evidence", MiPdf.Fonts.PdfStandardFont.Helvetica, 18, 70, 700);
            await File.WriteAllBytesAsync(path, pdf.ToArray());
        }
        await using var wire = new Wire(scope.Host(false)); await wire.InitializeAsync();
        await wire.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "pdf_objects", ["arguments"] = new JsonObject { ["path"] = path, ["page"] = 1 } } }.ToJsonString());
        var reply = await wire.ReadAsync(); Assert.False(reply["result"]!["isError"]!.GetValue<bool>());
        var inventory = reply["result"]!["structuredContent"]!; Assert.Equal(1, inventory["page"]!.GetValue<int>());
        var item = Assert.Single(inventory["objects"]!.AsArray()); Assert.Contains("MCP object evidence", item!["text"]!.GetValue<string>()); Assert.True(item["bounds"]!["width"]!.GetValue<double>() > 20); Assert.Contains(inventory["sourceHash"]!.GetValue<string>(), item["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCancellationInterruptsWorkWhileInputLoopRemainsResponsive()
    {
        var fixture = new WaitingHost(); await using var wire = new Wire(fixture); await wire.InitializeAsync();
        await wire.SendAsync("""{"jsonrpc":"2.0","id":"long","method":"tools/call","params":{"name":"wait","arguments":{}}}""");
        await fixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await wire.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"long"}}""");
        Assert.Equal(-32800, (await wire.ReadAsync())["error"]!["code"]!.GetValue<int>());
        await wire.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"ping"}"""); Assert.NotNull((await wire.ReadAsync())["result"]);
    }

    [Fact]
    public async Task McpRejectsDuplicateKeysAndBoundlessUnterminatedInput()
    {
        using var scope = new TestScope(); await using var wire = new Wire(scope.Host(false));
        await wire.SendAsync("""{"jsonrpc":"2.0","id":1,"id":2,"method":"ping"}"""); Assert.Equal(-32600, (await wire.ReadAsync())["error"]!["code"]!.GetValue<int>());
        await wire.SendRawAsync(new string('x', McpStdioServer.MaximumMessageCharacters + 1)); Assert.Equal(-32600, (await wire.ReadAsync())["error"]!["code"]!.GetValue<int>());
        await wire.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task McpCannotExpandRootsOrPassThroughArbitraryApiCalls()
    {
        using var scope = new TestScope(); await using var wire = new Wire(scope.Host()); await wire.InitializeAsync();
        await wire.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"api","arguments":{"method":"settings.get"}}}"""); Assert.Equal(-32602, (await wire.ReadAsync())["error"]!["code"]!.GetValue<int>());
        await wire.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "read", ["arguments"] = new JsonObject { ["path"] = "ignored.txt", ["root"] = scope.Directory } } }.ToJsonString());
        var rejected = await wire.ReadAsync(); Assert.True(rejected["result"]!["isError"]!.GetValue<bool>()); Assert.Equal("invalid_arguments", rejected["result"]!["structuredContent"]!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnalyticsMcpRejectsSourcesOutsideRootsBeforeInvokingQuery()
    {
        using var scope = new TestScope(); var profile = new FixtureApi(Path.Combine(scope.Directory, "outside.csv")); var host = new NativeToolHost(new PathPolicy([scope.Root], true), profile);
        var result = await host.InvokeAsync("analytics_catalog", new JsonObject(), default); Assert.Empty(result!.AsArray());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InvokeAsync("analytics_query", new JsonObject { ["datasetIds"] = new JsonArray("private") }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => host.InvokeAsync("analytics_query", new JsonObject { ["datasetIds"] = new JsonArray() }, default));
        Assert.False(profile.Queried);
    }

    [Fact]
    public async Task AnalyticalJoinCannotReadAnUnscopedLookupDataset()
    {
        using var scope = new TestScope(); var profile = new FixtureApi(Path.Combine(scope.Directory, "outside.csv"), Path.Combine(scope.Root, "allowed.csv"));
        var host = new NativeToolHost(new PathPolicy([scope.Root], true), profile);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InvokeAsync("analytics_query", new JsonObject { ["datasetIds"] = new JsonArray("public"), ["join"] = new JsonObject { ["datasetId"] = "private", ["leftKeys"] = new JsonArray("c1"), ["rightKeys"] = new JsonArray("c1") } }, default));
        Assert.False(profile.Queried);
    }

    private sealed class FixtureApi(string source, string? publicSource = null) : INawaApi
    {
        public bool Queried { get; private set; }
        public event Action<NawaEvent>? Event { add { } remove { } }
        public Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
        {
            if (method == "analytics.catalog")
            {
                var catalog = new JsonArray(new JsonObject { ["id"] = "private", ["path"] = source });
                if (publicSource is not null) catalog.Add(new JsonObject { ["id"] = "public", ["path"] = publicSource });
                return Task.FromResult<JsonNode?>(catalog);
            }
            Queried = true; return Task.FromResult<JsonNode?>(new JsonObject());
        }
    }
    private sealed class TestScope : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "nawa-cli-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(Directory, "root");
        public TestScope() => System.IO.Directory.CreateDirectory(Root);
        public NativeToolHost Host(bool write = true) => new(new PathPolicy([Root], write, Root));
        public void Dispose() { try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { } }
    }
    private sealed class WaitingHost : INativeToolHost
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<NativeTool> Tools { get; } = [new("wait", "Test cancellation", new JsonObject { ["type"] = "object" })];
        public async Task<JsonNode?> InvokeAsync(string name, JsonObject args, CancellationToken ct) { Started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return new JsonObject(); }
        public JsonArray Resources() => [];
        public Task<JsonObject> ReadResourceAsync(string uri, CancellationToken ct) => throw new KeyNotFoundException();
    }
    private sealed class Wire : IAsyncDisposable
    {
        private readonly InputReader input = new(); private readonly OutputWriter output = new();
        public Task Completion { get; }
        public Wire(INativeToolHost host) => Completion = new McpStdioServer(host).RunAsync(input, output);
        public Task SendAsync(string text) => SendRawAsync(text + "\n");
        public Task SendRawAsync(string text) => input.Chunks.Writer.WriteAsync(text).AsTask();
        public async Task<JsonObject> ReadAsync() => JsonNode.Parse(await output.Lines.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)))!.AsObject();
        public async Task InitializeAsync()
        {
            await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"native-test","version":"1"}}}""");
            Assert.Equal("2025-11-25", (await ReadAsync())["result"]!["protocolVersion"]!.GetValue<string>());
            await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        }
        public async ValueTask DisposeAsync() { input.Chunks.Writer.TryComplete(); await Completion.WaitAsync(TimeSpan.FromSeconds(10)); }
        private sealed class InputReader : TextReader
        {
            public Channel<string> Chunks { get; } = Channel.CreateUnbounded<string>(); private string current = ""; private int offset;
            public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
            {
                if (offset == current.Length) { if (!await Chunks.Reader.WaitToReadAsync(cancellationToken)) return 0; current = await Chunks.Reader.ReadAsync(cancellationToken); offset = 0; }
                var count = Math.Min(buffer.Length, current.Length - offset); current.AsMemory(offset, count).CopyTo(buffer); offset += count; return count;
            }
        }
        private sealed class OutputWriter : TextWriter
        {
            public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>(); public override Encoding Encoding => Encoding.UTF8;
            public override Task WriteLineAsync(string? value) => Lines.Writer.WriteAsync(value ?? "").AsTask();
            public override Task FlushAsync() => Task.CompletedTask;
        }
    }
}
