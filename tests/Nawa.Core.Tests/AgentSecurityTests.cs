using System.Text.Json.Nodes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Mxc.Sdk.V1;
using Nawa.Core.Security;
using Nawa.Core.Mcp;
using Nawa.Core.Contracts;
using Xunit.Abstractions;

namespace Nawa.Tests;

public sealed class AgentSecurityTests(ITestOutputHelper output)
{
    [Fact]
    public void WorkspaceAndSelectedFilesGrantReadsWhileWritesNeedExplicitGrants()
    {
        using var files = new SecurityFiles();
        var selected = Path.Combine(files.Outside, "selected.txt"); File.WriteAllText(selected, "selected");
        var policy = new AgentSecurityPolicy { Enabled = true, ReadWritePaths = [files.Output] };
        var scope = files.Scope(policy, [selected]);
        Assert.Equal(Path.Combine(files.Workspace, "source.txt"), scope.RequirePath("source.txt"));
        Assert.Equal(selected, scope.RequirePath(selected));
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath("new.txt", true));
        Assert.Equal(Path.Combine(files.Output, "result.txt"), scope.RequirePath(Path.Combine(files.Output, "result.txt"), true));
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath(Path.Combine(files.Outside, "other.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath(files.Outside));
    }

    [Fact]
    public void DeniedRootsAndHostCredentialsOverrideBroadExplicitGrants()
    {
        using var files = new SecurityFiles(); var denied = Path.Combine(files.Workspace, "private");
        var scope = files.Scope(new() { Enabled = true, ReadWritePaths = [files.Root], DeniedPaths = [denied] });
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath(Path.Combine(denied, "not-created.txt"), true));
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath(Path.Combine(files.Data, "credentials.json")));
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath(Path.Combine(files.Data, "copilot-runtime", "events.jsonl"), true));
        Assert.False(scope.CanRead(Path.Combine(denied, "nested.txt")));
    }

    [UnixBoundaryFact]
    public void SymlinkEscapesAndRetargetedWorkspaceGrantsAreRejected()
    {
        using var files = new SecurityFiles(); var link = Path.Combine(files.Workspace, "escape"); Directory.CreateSymbolicLink(link, files.Outside);
        var scope = files.Scope(new() { Enabled = true });
        Assert.Throws<UnauthorizedAccessException>(() => scope.RequirePath(Path.Combine(link, "private.txt")));
        var chosen = Path.Combine(files.Root, "chosen"); Directory.CreateSymbolicLink(chosen, files.Workspace);
        var captured = new AgentSecurityScope(new() { Enabled = true }, files.Data, files.Root, chosen);
        Directory.Delete(chosen); Directory.CreateSymbolicLink(chosen, files.Outside);
        Assert.Throws<UnauthorizedAccessException>(() => captured.RequirePath(Path.Combine(chosen, "private.txt")));
    }

    [Fact]
    public void NativeRequestCarriesDenyNetworkUiAndFilesystemPolicyWithoutAmbientCredentials()
    {
        using var files = new SecurityFiles(); var denied = Path.Combine(files.Workspace, "future-private");
        var scope = files.Scope(new() { Enabled = true, ReadWritePaths = [files.Output], DeniedPaths = [denied], MaxCommandSeconds = 9 });
        var request = MxcExecutionService.BuildRequest(scope, MxcExecutionService.ShellExecutable(), MxcExecutionService.ShellArguments("echo ok"), files.Workspace, files.Temporary, 500);
        Assert.Equal(NetworkAction.Deny, request.Network!.Egress!.Default);
        Assert.Equal(NetworkAction.Deny, request.Network.Ingress!.Default);
        Assert.Equal(NetworkAction.Deny, request.Network.Ingress.HostLoopback);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        { Assert.Equal(ClipboardPolicy.None, request.Ui!.Clipboard); Assert.True(request.Ui.Disable); Assert.False(request.Ui.AllowInputInjection); }
        else { Assert.Null(request.Ui); Assert.False(scope.Policy.Json()["uiPolicySupported"]!.GetValue<bool>()); }
        Assert.False(request.InheritDefaultEnvironment); Assert.Equal((uint)9000, request.TimeoutMs);
        Assert.Contains(files.Workspace, request.Filesystem!.ReadonlyPaths!);
        Assert.Contains(files.Output, request.Filesystem.ReadwritePaths!); Assert.DoesNotContain(files.Workspace, request.Filesystem.ReadwritePaths!);
        Assert.Contains(denied, request.Filesystem.DeniedPaths!); Assert.Contains(files.Data, request.Filesystem.DeniedPaths!);
        Assert.Equal(files.Temporary, request.Environment!["HOME"]);
        Assert.DoesNotContain(request.Environment.Keys, key => key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) || key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentException>(() => MxcExecutionService.MinimalEnvironment(files.Temporary, new Dictionary<string,string> { ["HOME"] = files.Outside }));
    }

    [Fact]
    public void SettingsRejectUnknownNetworkModesAndOutOfRangeLimits()
    {
        Assert.False(AgentSecurityPolicy.FromSettings(new()).Enabled);
        Assert.Throws<ArgumentException>(() => AgentSecurityPolicy.FromSettings(new() { ["mxcNetworkAccess"] = "public-only" }));
        Assert.Throws<ArgumentException>(() => AgentSecurityPolicy.FromSettings(new() { ["mxcMaxCommandSeconds"] = 0 }));
        Assert.Throws<ArgumentException>(() => AgentSecurityPolicy.FromSettings(new() { ["mxcMaxOutputKiB"] = 4096 }));
        Assert.Throws<ArgumentException>(() => AgentSecurityPolicy.FromSettings(new() { ["mxcReadWritePaths"] = new JsonArray("relative") }));
    }

    [Theory]
    [InlineData("日本語", 1)]
    [InlineData("العربية", 2)]
    [InlineData("🙂🚀", 1)]
    [InlineData("日本語 العربية 🙂", 3)]
    public async Task CapturedCommandOutputLimitsUtf8BytesIncludingItsNoticeAndPreservesUnicode(string repeated, int chunkSize)
    {
        var content = string.Concat(Enumerable.Repeat(repeated, 4096));
        using var reader = new ChunkedTextReader(content, chunkSize);
        var captured = await MxcExecutionService.DrainAsync(reader, 4096);
        const string notice = "\n[Output truncated by the configured resource limit]";
        Assert.EndsWith(notice, captured);
        Assert.InRange(new UTF8Encoding(false, true).GetByteCount(captured), 4093, 4096);
        Assert.StartsWith(captured[..^notice.Length], content);
        Assert.DoesNotContain('\uFFFD', captured);
        Assert.Equal(content.Length, reader.Position); // All bytes must be drained even after truncation.
    }

    [Fact]
    public async Task CapturedCommandOutputExactlyAtTheUtf8LimitRetainsSplitSurrogatePairsWithoutANotice()
    {
        var content = new string('x', 4095) + "🙂日本語 العربية🚀";
        using var reader = new ChunkedTextReader(content, 4096);
        var captured = await MxcExecutionService.DrainAsync(reader, Encoding.UTF8.GetByteCount(content));
        Assert.Equal(content, captured);
    }

    [Fact]
    public async Task BrokerRejectsUnscopedImportsAndFiltersNestedKnowledgeEvidence()
    {
        using var files = new SecurityFiles(); var allowed = Path.Combine(files.Workspace, "source.csv");
        var broker = new AgentSecurityBroker(files.Scope(new() { Enabled = true }), (method, args, _) =>
        {
            Assert.Equal("analytics.catalog", method); Assert.False(args["verifySources"]!.GetValue<bool>());
            return Task.FromResult<JsonNode?>(new JsonArray());
        });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => broker.AuthorizeAsync("analytics_commit_import", new() { ["previewId"] = "old-ui-preview" }, default));
        broker.FilterResult("analytics_preview_import", new JsonObject { ["previewId"] = "current", ["path"] = allowed });
        await broker.AuthorizeAsync("analytics_commit_import", new() { ["previewId"] = "current" }, default);
        var filtered = broker.FilterResult("knowledge_search", new JsonObject { ["results"] = new JsonArray(
            new JsonObject { ["path"] = allowed, ["text"] = "allowed evidence" },
            new JsonObject { ["path"] = Path.Combine(files.Outside, "secret.txt"), ["text"] = "must not reach model" }) });
        Assert.Single(filtered!["results"]!.AsArray()); Assert.DoesNotContain("must not reach", filtered.ToJsonString());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => broker.AuthorizeAsync("write_file", new() { ["path"] = allowed }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => broker.AuthorizeAsync("web_fetch", new() { ["url"] = "https://example.com" }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => broker.AuthorizeAsync("unknown_host_tool", new(), default));
    }

    [Fact]
    public async Task HttpMcpCannotMakeARequestWhenCapturedNetworkPolicyIsNone()
    {
        using var files = new AgentTestScope();
        await using var server = new AgentTestServer((_, _) => ("{}", "application/json", 200));
        await using var configured = new McpService(files.Environment, new AgentTestSecrets(), new NawaEventBus());
        await configured.SaveAsync(new() { ["id"] = "network-test", ["name"] = "Network test", ["transport"] = "http", ["url"] = server.Url });
        await using var protectedMcp = configured.CreateScoped(new AgentSecurityScope(new() { Enabled = true }, files.Directory, files.Directory));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => protectedMcp.DiscoverAsync("network-test"));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(false, "日", 1800)]
    [InlineData(false, "ع", 2200)]
    [InlineData(true, "日", 1800)]
    [InlineData(true, "ع", 2200)]
    public async Task HttpMcpEnforcesTheConfiguredOutputLimitOnActualResponseBytes(bool eventStream, string repeated, int count)
    {
        using var files = new AgentTestScope();
        await using var server = new AgentTestServer((request, _) =>
        {
            if (request["id"] is null) return ("", "text/plain", 202);
            var result = request["method"]!.GetValue<string>() switch
            {
                "initialize" => new JsonObject { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = new JsonObject { ["name"] = "bounded", ["version"] = "1" } },
                "tools/list" => new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "large", ["description"] = "A bounded fixture", ["inputSchema"] = new JsonObject { ["type"] = "object" } }) },
                _ => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = string.Concat(Enumerable.Repeat(repeated, count)) }) }
            };
            var json = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = result }
                .ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (request["method"]!.GetValue<string>() == "tools/call")
            { Assert.True(json.Length < 4096); Assert.True(Encoding.UTF8.GetByteCount(json) > 4096); }
            return eventStream ? ("data: " + json + "\n\n", "text/event-stream", 200) : (json, "application/json", 200);
        });
        await using var configured = new McpService(files.Environment, new AgentTestSecrets(), new NawaEventBus());
        await configured.SaveAsync(new() { ["id"] = "bounded", ["name"] = "Bounded", ["transport"] = "http", ["url"] = server.Url });
        await using var protectedMcp = configured.CreateScoped(new AgentSecurityScope(new() { Enabled = true, NetworkAccess = "allowed", MaxOutputKiB = 4 }, files.Directory, files.Directory));
        var tool = Assert.Single(await protectedMcp.DiscoverAsync("bounded"));
        await Assert.ThrowsAsync<InvalidDataException>(() => protectedMcp.CallAsync(tool, new(), default));
        Assert.Contains(server.Requests, value => value["method"]?.GetValue<string>() == "tools/call");
    }

    [Fact]
    public async Task RealNativeProbeReportsItsEffectiveStateAndUnavailableHostNeverFallsBack()
    {
        using var files = new SecurityFiles(); var scope = files.Scope(new() { Enabled = true, ReadWritePaths = [files.Output] });
        var status = MxcExecutionService.Status(scope.Policy);
        output.WriteLine("Actual MXC status: " + status.ToJsonString());
        Assert.Equal("1.2.0", status["sdkVersion"]!.GetValue<string>()); Assert.True(status["failClosed"]!.GetValue<bool>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var probe = await new MxcExecutionService().ProbeAsync(scope, timeout.Token);
        output.WriteLine("Actual MXC probe: " + probe.ToJsonString());
        Assert.True(probe["probeIsExecution"]!.GetValue<bool>());
        Assert.Contains(probe["effective"]!.GetValue<string>(), new[] { "verified-launch", "blocked" });
        if (probe["effective"]!.GetValue<string>() == "verified-launch") Assert.Contains("NAWA_MXC_PROBE_OK", probe["stdout"]!.GetValue<string>());
        else Assert.False(string.IsNullOrWhiteSpace(probe["reason"]?.GetValue<string>() ?? probe["stderr"]?.GetValue<string>()));
        if (probe["effective"]!.GetValue<string>() == "blocked")
            await Assert.ThrowsAsync<InvalidOperationException>(() => new MxcExecutionService().EnsureEffectiveAsync(scope, timeout.Token));
        if (status["supported"]!.GetValue<bool>()) return; // Native enforcement is tested separately on a provisioned backend.
        var sentinel = Path.Combine(files.Output, "unsafe-fallback.txt");
        var command = OperatingSystem.IsWindows() ? $"Set-Content -LiteralPath '{sentinel}' -Value unsafe" : $"printf unsafe > '{sentinel}'";
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MxcExecutionService().RunCommandAsync(scope, command, files.Workspace, 5, [sentinel], default));
        Assert.False(File.Exists(sentinel));
    }

    [MxcBoundaryFact]
    public async Task RealContainedCommandCannotReadDeniedFilesOrWriteOutsideItsGrant()
    {
        using var files = new SecurityFiles(); var secret = Path.Combine(files.Outside, "secret.txt"); File.WriteAllText(secret, "DO_NOT_EXPOSE_81");
        var deniedWrite = Path.Combine(files.Outside, "unsafe.txt"); var allowed = Path.Combine(files.Output, "allowed.txt");
        var scope = files.Scope(new() { Enabled = true, ReadWritePaths = [files.Output], DeniedPaths = [files.Outside] });
        var command = OperatingSystem.IsWindows()
            ? $"$ErrorActionPreference='Continue'; Get-Content -LiteralPath '{secret}'; Set-Content -LiteralPath '{deniedWrite}' -Value unsafe; Set-Content -LiteralPath '{allowed}' -Value contained"
            : $"cat '{secret}'; printf unsafe > '{deniedWrite}'; printf contained > '{allowed}'";
        var receipt = await new MxcExecutionService().RunCommandAsync(scope, command, files.Workspace, 10, [allowed], default);
        Assert.DoesNotContain("DO_NOT_EXPOSE_81", receipt.ToJsonString()); Assert.False(File.Exists(deniedWrite)); Assert.True(File.Exists(allowed));
        Assert.Equal(MxcExecutionService.BackendName, receipt["containment"]!.GetValue<string>());
    }

    [MxcBoundaryFact]
    public async Task RealContainedNetworkPolicyBlocksAndThenExplicitlyAllowsHostLoopback()
    {
        using var files = new SecurityFiles(); using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var command = OperatingSystem.IsWindows()
            ? $"try {{ $c = New-Object Net.Sockets.TcpClient; $c.Connect('127.0.0.1',{port}); $c.Dispose(); exit 0 }} catch {{ exit 13 }}"
            : $"/bin/bash -c 'echo probe > /dev/tcp/127.0.0.1/{port}'";
        var denied = await new MxcExecutionService().RunCommandAsync(files.Scope(new() { Enabled = true }), command, files.Workspace, 5, [], default);
        Assert.NotEqual(0, denied["exitCode"]?.GetValue<int>()); Assert.False(listener.Pending());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var connection = listener.AcceptTcpClientAsync(timeout.Token).AsTask();
        var allowed = await new MxcExecutionService().RunCommandAsync(files.Scope(new() { Enabled = true, NetworkAccess = "allowed" }), command, files.Workspace, 5, [], timeout.Token);
        Assert.Equal(0, allowed["exitCode"]!.GetValue<int>()); using var accepted = await connection;
    }

    [MxcBoundaryFact]
    public async Task NativeCancellationKillsTheContainedChildTree()
    {
        using var files = new SecurityFiles(); var marker = Path.Combine(files.Output, "orphan.txt"); var started = Path.Combine(files.Output, "started.txt");
        var worker = $"Set-Content -LiteralPath '{started}' -Value started; Start-Sleep -Seconds 3; Set-Content -LiteralPath '{marker}' -Value orphan";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(worker));
        var command = OperatingSystem.IsWindows()
            ? $"Start-Process -FilePath '{MxcExecutionService.ShellExecutable()}' -ArgumentList @('-NoLogo','-NoProfile','-EncodedCommand','{encoded}') -Wait"
            : $"(printf started > '{started}'; /bin/sleep 3; printf orphan > '{marker}') & wait";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var running = new MxcExecutionService().RunCommandAsync(files.Scope(new() { Enabled = true, ReadWritePaths = [files.Output] }), command, files.Workspace, 10, [marker], stop.Token);
        while (!File.Exists(started) && !running.IsCompleted) await Task.Delay(50, stop.Token);
        Assert.True(File.Exists(started), "The native contained child must start before cancellation is tested."); stop.Cancel();
        var receipt = await running;
        Assert.Equal("cancelled", receipt["status"]!.GetValue<string>());
        await Task.Delay(TimeSpan.FromSeconds(4)); Assert.False(File.Exists(marker));
    }

    private sealed class UnixBoundaryFactAttribute : FactAttribute
    { public UnixBoundaryFactAttribute() { if (OperatingSystem.IsWindows()) Skip = "This fixture uses Unix symbolic links; Windows requires a provisioned reparse-point test account."; } }
    private sealed class MxcBoundaryFactAttribute : FactAttribute
    { public MxcBoundaryFactAttribute() { if (Environment.GetEnvironmentVariable("NAWA_RUN_MXC_BOUNDARY_TESTS") != "1") Skip = "Requires a provisioned MXC backend. Set NAWA_RUN_MXC_BOUNDARY_TESTS=1 to execute real native filesystem containment assertions."; } }
    private sealed class ChunkedTextReader(string content, int chunkSize) : TextReader
    {
        public int Position { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(Math.Min(chunkSize, buffer.Length), content.Length - Position);
            content.AsMemory(Position, count).CopyTo(buffer); Position += count;
            return ValueTask.FromResult(count);
        }
    }
    private sealed class SecurityFiles : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "nawa-security-" + Guid.NewGuid().ToString("N"));
        public string Data => Path.Combine(Root, "profile"); public string Workspace => Path.Combine(Root, "workspace");
        public string Outside => Path.Combine(Root, "outside"); public string Output => Path.Combine(Root, "output"); public string Temporary => Path.Combine(Root, "temporary");
        public SecurityFiles() { foreach (var path in new[] { Data, Workspace, Outside, Output, Temporary }) Directory.CreateDirectory(path); }
        public AgentSecurityScope Scope(AgentSecurityPolicy policy, string[]? selected = null) => new(policy, Data, Root, Workspace, selected);
        public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
    }
}
