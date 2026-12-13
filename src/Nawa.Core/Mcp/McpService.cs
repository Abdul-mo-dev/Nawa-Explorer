using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Infrastructure;
using Nawa.Core.Models;
using Nawa.Core.Security;

namespace Nawa.Core.Mcp;

public sealed record McpServerConfiguration
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "MCP server";
    public string Transport { get; init; } = "stdio";
    public string Command { get; init; } = "";
    public string[] Arguments { get; init; } = [];
    public string Url { get; init; } = "";
    public Dictionary<string, string> Environment { get; init; } = new();
    public bool Enabled { get; init; } = true;
    public int TimeoutSeconds { get; init; } = 60;
}

public sealed record McpTool(string Name, string Description, JsonObject InputSchema, string ServerId, string RemoteName);

public sealed class McpService : IAsyncDisposable
{
    private int disposalStarted;
    private readonly ServicePersistence storage;
    private readonly NawaEnvironment environment;
    private readonly AgentSecurityScope? security;
    private readonly ISecretStore secrets;
    private readonly NawaEventBus events;
    private readonly ConcurrentDictionary<string, McpSession> sessions = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    public McpService(NawaEnvironment environment, ISecretStore secrets, NawaEventBus events, AgentSecurityScope? security = null)
    {
        this.environment = environment; this.security = security; storage = new(environment.DataDirectory); this.secrets = secrets; this.events = events;
    }
    public McpService CreateScoped(AgentSecurityScope scope) => new(environment, secrets, events, scope);
    private Task<List<McpServerConfiguration>> ReadAsync(CancellationToken ct) => storage.ReadAsync("mcp", () => new List<McpServerConfiguration>(), ct);
    public async Task<JsonArray> ListAsync(CancellationToken ct = default)
    {
        var list = new JsonArray();
        foreach (var server in await ReadAsync(ct))
        {
            var item = (JsonObject)JsonValues.Node(server)!;
            item["hasBearerToken"] = !string.IsNullOrEmpty(await secrets.GetAsync("mcp-token:" + server.Id, ct));
            var environment = await secrets.GetAsync("mcp-env:" + server.Id, ct);
            item["environment"] = new JsonObject();
            item["environmentKeys"] = environment is null ? new JsonArray() : new JsonArray((JsonNode.Parse(environment) as JsonObject ?? []).Select(x => (JsonNode?)JsonValue.Create(x.Key)).ToArray());
            item["connected"] = sessions.ContainsKey(server.Id);
            list.Add(item);
        }
        return list;
    }
    public async Task<JsonObject> SaveAsync(JsonObject input, CancellationToken ct = default)
    {
        var server = input.Deserialize<McpServerConfiguration>(JsonValues.Options) ?? throw new ArgumentException("Invalid MCP configuration.");
        if (string.IsNullOrWhiteSpace(server.Id)) server = server with { Id = Guid.NewGuid().ToString("N") };
        if (server.Id.Length > 80 || !server.Id.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_') || string.IsNullOrWhiteSpace(server.Name) || server.Name.Length > 200) throw new ArgumentException("Invalid MCP server ID or name.");
        if (server.TimeoutSeconds is < 5 or > 600 || server.Arguments.Length > 100 || server.Arguments.Any(x => x.Length > 8192 || x.Contains('\0'))) throw new ArgumentException("Invalid MCP limits or arguments.");
        if (server.Transport == "stdio") { if (string.IsNullOrWhiteSpace(server.Command) || server.Command.Contains('\0')) throw new ArgumentException("Enter an MCP executable."); }
        else if (server.Transport == "http") { if (!Uri.TryCreate(server.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)) throw new ArgumentException("Enter a valid HTTP(S) MCP endpoint."); }
        else throw new ArgumentException("MCP transport must be stdio or http.");
        await gate.WaitAsync(ct);
        try
        {
            if (sessions.TryRemove(server.Id, out var session)) await session.DisposeAsync();
            if (input.ReadFlag("clearEnvironment")) await secrets.RemoveAsync("mcp-env:" + server.Id,ct);
            else if (input.ContainsKey("environment") && (server.Environment.Count > 0 || input.ReadFlag("replaceEnvironment"))) await secrets.SetAsync("mcp-env:" + server.Id, JsonSerializer.Serialize(server.Environment, JsonValues.Options), ct);
            if (input.ReadFlag("clearBearerToken")) await secrets.RemoveAsync("mcp-token:" + server.Id, ct);
            else if (!string.IsNullOrEmpty(input.ReadText("bearerToken"))) await secrets.SetAsync("mcp-token:" + server.Id, input.ReadText("bearerToken"), ct);
            server = server with { Environment = new() };
            var servers = await ReadAsync(ct); servers.RemoveAll(x => x.Id == server.Id); servers.Add(server);
            await storage.WriteAsync("mcp", servers, ct);
        }
        finally { gate.Release(); }
        events.Publish("mcp.changed", new JsonObject { ["id"] = server.Id });
        return (JsonObject)JsonValues.Node(server)!;
    }
    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (sessions.TryRemove(id, out var session)) await session.DisposeAsync();
            var servers = await ReadAsync(ct); servers.RemoveAll(x => x.Id == id); await storage.WriteAsync("mcp", servers, ct);
            await secrets.RemoveAsync("mcp-token:" + id, ct); await secrets.RemoveAsync("mcp-env:" + id, ct);
        }
        finally { gate.Release(); }
        events.Publish("mcp.changed", new JsonObject { ["id"] = id });
    }
    private async Task<McpSession> SessionAsync(McpServerConfiguration config, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (sessions.TryGetValue(config.Id, out var existing) && !existing.IsClosed) return existing;
            if (sessions.TryRemove(config.Id, out existing)) await existing.DisposeAsync();
            var secretEnvironment = await secrets.GetAsync("mcp-env:" + config.Id, ct);
            var environment = secretEnvironment is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(secretEnvironment, JsonValues.Options) ?? new();
            var session = new McpSession(config with { Environment = environment }, await secrets.GetAsync("mcp-token:" + config.Id, ct), security);
            try { await session.InitializeAsync(ct); sessions[config.Id] = session; return session; }
            catch { await session.DisposeAsync(); throw; }
        }
        finally { gate.Release(); }
    }
    public async Task<List<McpTool>> DiscoverAsync(string? serverId = null, CancellationToken ct = default)
    {
        var result = new List<McpTool>();
        foreach (var config in (await ReadAsync(ct)).Where(x => x.Enabled && (serverId is null || x.Id == serverId)))
        {
            try
            {
                var session = await SessionAsync(config, ct);
                string? cursor = null;
                for (var page = 0; page < 20; page++)
                {
                    var tools = await session.RequestAsync("tools/list", cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor }, ct);
                    foreach (var item in tools?["tools"] as JsonArray ?? [])
                    {
                        if (item is not JsonObject tool) continue;
                        var remote = tool.RequireText("name", 500);
                        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.Id + ":" + remote))).ToLowerInvariant()[..16];
                        result.Add(new("mcp_" + suffix, $"{config.Name}: {tool.ReadText("description", remote)}", tool["inputSchema"] as JsonObject ?? new JsonObject { ["type"] = "object" }, config.Id, remote));
                    }
                    cursor = tools?["nextCursor"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(cursor)) break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                events.Publish("mcp.error", new JsonObject { ["id"] = config.Id, ["error"] = JsonValues.Truncate(ex.Message, 1000) });
                if (serverId is not null) throw;
            }
        }
        return result;
    }
    public async Task<JsonNode?> CallAsync(McpTool tool, JsonObject arguments, CancellationToken ct)
    {
        var config = (await ReadAsync(ct)).FirstOrDefault(x => x.Id == tool.ServerId && x.Enabled) ?? throw new InvalidOperationException("This MCP server is disabled or removed.");
        return await (await SessionAsync(config, ct)).RequestAsync("tools/call", new JsonObject { ["name"] = tool.RemoteName, ["arguments"] = arguments.DeepClone() }, ct);
    }
    public async ValueTask DisposeAsync() { if (Interlocked.Exchange(ref disposalStarted,1) != 0) return; foreach (var session in sessions.Values) await session.DisposeAsync(); sessions.Clear(); gate.Dispose(); }
}

internal sealed class McpSession : IAsyncDisposable
{
    private int MessageLimit => security?.Policy.Enabled == true ? security.Policy.MaxOutputKiB * 1024 : 4_194_304;
    private int disposalStarted;
    private readonly McpServerConfiguration config;
    private readonly string? bearer;
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> pending = new();
    private readonly SemaphoreSlim writer = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private AgentProcess? process;
    private readonly AgentSecurityScope? security;
    private Task? reader;
    private Task? stderr;
    private long counter;
    private string? sessionId;
    private string protocolVersion = "2025-03-26";
    public bool IsClosed => lifetime.IsCancellationRequested || reader?.IsCompleted == true || (process is not null && process.HasExited);
    public McpSession(McpServerConfiguration config, string? bearer, AgentSecurityScope? security = null) { this.config = config; this.bearer = bearer; this.security = security; }
    public async Task InitializeAsync(CancellationToken ct)
    {
        if (config.Transport == "stdio")
        {
            var start = StartInfo(config.Command,config.Arguments);
            foreach (var name in start.Environment.Keys.Where(x => x.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) || x.Contains("SECRET", StringComparison.OrdinalIgnoreCase) || x.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(name);
            foreach (var item in config.Environment) { if (item.Key.Contains('=') || item.Key.Contains('\0') || item.Value.Contains('\0')) throw new ArgumentException("Invalid MCP environment variable."); start.Environment[item.Key] = item.Value; }
            if (security is not null)
            {
                var executable = ResolveExecutable(start.FileName);
                process = await new MxcExecutionService().SpawnAsync(security, executable, start.ArgumentList,
                    security.Workspace ?? (security.Policy.Enabled ? "" : Environment.CurrentDirectory), config.TimeoutSeconds, config.Environment, ct);
            }
            else
            {
                var native = new Process { StartInfo = start };
                try { if (!native.Start()) throw new InvalidOperationException("MCP server did not start."); process = new AgentProcess(native); }
                catch { native.Dispose(); throw; }
            }
            reader = ReadLoopAsync();
            stderr = DrainErrorsAsync();
        }
        if (config.Transport == "http") security?.RequireNetwork();
        var result = await RequestAsync("initialize", new JsonObject { ["protocolVersion"] = protocolVersion, ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "Nawa.NET", ["version"] = "0.1.0" } }, ct);
        protocolVersion = result?["protocolVersion"]?.GetValue<string>() ?? protocolVersion;
        await NotifyAsync("notifications/initialized", new JsonObject(), ct);
    }
    private static string ResolveExecutable(string command)
    {
        if (Path.IsPathFullyQualified(command)) return command;
        var extensions = OperatingSystem.IsWindows() ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';') : [""];
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var extension in new[] { "" }.Concat(extensions))
            {
                var candidate = Path.Combine(directory, command + extension.ToLowerInvariant());
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        throw new FileNotFoundException("The configured MCP executable was not found on PATH.", command);
    }
    private static ProcessStartInfo StartInfo(string command,string[] arguments)
    {
        var extension = Path.GetExtension(command).ToLowerInvariant();
        var npmShim = command is "npx" or "npm" or "pnpm" or "yarn";
        var needsWindowsScriptHost = OperatingSystem.IsWindows() && (npmShim || extension is ".cmd" or ".bat" or ".ps1");
        var start = new ProcessStartInfo(needsWindowsScriptHost ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe") : command) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false) };
        if (needsWindowsScriptHost)
        {
            // CreateProcess cannot run npm's .cmd shims directly. A literal, encoded
            // PowerShell invocation avoids interpreting configured arguments as code.
            static string Literal(string value) => "'" + value.Replace("'","''",StringComparison.Ordinal) + "'";
            var script = "$OutputEncoding = [Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); & " + Literal(npmShim ? command + ".cmd" : command) + " " + string.Join(' ',arguments.Select(Literal)) + "; exit $LASTEXITCODE";
            start.ArgumentList.Add("-NoLogo"); start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-EncodedCommand"); start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        }
        else foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }
    private async Task DrainErrorsAsync()
    {
        try { var buffer = new char[4096]; while (process is not null && await process.Error.ReadAsync(buffer.AsMemory(),lifetime.Token) > 0) { } }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
    private async Task ReadLoopAsync()
    {
        try
        {
            var lines = new BoundedLineReader(process!.Output, MessageLimit);
            while (await lines.ReadLineAsync(lifetime.Token) is { } line)
            {
                if (Encoding.UTF8.GetByteCount(line) > MessageLimit) throw new InvalidDataException("MCP response exceeds the configured output limit.");
                JsonNode? message;
                try { message = JsonNode.Parse(line); } catch (JsonException) { continue; }
                if (message is not JsonObject envelope) continue;
                if (envelope.ContainsKey("method") && envelope.ContainsKey("id"))
                {
                    var response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = envelope["id"]?.DeepClone() };
                    if (envelope.ReadText("method") == "ping") response["result"] = new JsonObject();
                    else response["error"] = new JsonObject { ["code"] = -32601, ["message"] = "This client does not support server-initiated requests." };
                    await WriteAsync(response, lifetime.Token); continue;
                }
                if (envelope["id"] is JsonValue idValue && idValue.TryGetValue<long>(out var id) && pending.TryRemove(id, out var completion))
                {
                    if (envelope["error"] is JsonObject error) completion.TrySetException(new InvalidOperationException("MCP error: " + JsonValues.Truncate(error.ReadText("message"), 1000)));
                    else completion.TrySetResult(envelope["result"]?.DeepClone());
                }
            }
            throw new EndOfStreamException("The MCP server stopped.");
        }
        catch (Exception ex)
        {
            if (security?.Policy.Enabled == true)
            {
                lifetime.Cancel();
                try { process?.Kill(); } catch (Exception cleanup) when (cleanup is not OutOfMemoryException) { ex = new AggregateException(ex, cleanup); }
            }
            foreach (var completion in pending.Values) completion.TrySetException(ex);
            pending.Clear();
        }
    }
    private async Task WriteAsync(JsonObject envelope, CancellationToken ct)
    {
        await writer.WaitAsync(ct);
        try { await process!.Input.WriteLineAsync(envelope.ToJsonString().AsMemory(), ct); await process.Input.FlushAsync(ct); }
        finally { writer.Release(); }
    }
    public async Task<JsonNode?> RequestAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref counter);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(config.TimeoutSeconds, security?.Policy.Enabled == true ? security.Policy.MaxCommandSeconds : 600)));
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
        if (config.Transport == "http") return await HttpAsync(request, id, timeout.Token);
        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        try
        {
            await WriteAsync(request, timeout.Token);
            return await completion.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (security?.Policy.Enabled == true) process?.Kill();
            try { await NotifyAsync("notifications/cancelled", new JsonObject { ["requestId"] = id, ["reason"] = "Nawa cancelled this operation." }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            throw;
        }
        finally { pending.TryRemove(id, out _); }
    }
    private async Task NotifyAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters };
        if (config.Transport == "stdio") await WriteAsync(message, ct);
        else await HttpAsync(message, null, ct);
    }
    private async Task<JsonNode?> HttpAsync(JsonObject envelope, long? id, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, config.Url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrEmpty(bearer)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (sessionId is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocolVersion);
        request.Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"MCP endpoint returned HTTP {(int)response.StatusCode}.");
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var values)) sessionId = values.FirstOrDefault();
        if (id is null) return null;
        if (response.StatusCode is System.Net.HttpStatusCode.Accepted or System.Net.HttpStatusCode.NoContent) throw new InvalidDataException("MCP endpoint acknowledged a request without returning its result.");
        JsonObject? result = null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var text = new StreamReader(stream);
            var lines = new BoundedLineReader(text, MessageLimit);
            var data = new StringBuilder();
            while (await lines.ReadLineAsync(ct) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var payload = line[5..].TrimStart();
                    if (data.Length + payload.Length + Environment.NewLine.Length > MessageLimit) throw new InvalidDataException("MCP response exceeds the message limit.");
                    data.AppendLine(payload);
                }
                if (line.Length != 0 || data.Length == 0) continue;
                var serialized = data.ToString(); if (Encoding.UTF8.GetByteCount(serialized) > MessageLimit) throw new InvalidDataException("MCP response exceeds the configured output limit.");
                var candidate = JsonNode.Parse(serialized) as JsonObject; data.Clear();
                if (candidate?["id"] is JsonValue candidateId && candidateId.TryGetValue<long>(out var candidateNumber) && candidateNumber == id.Value) { result = candidate; break; }
            }
        }
        else
        {
            if (response.Content.Headers.ContentLength > MessageLimit) throw new InvalidDataException("MCP response exceeds the message limit.");
            using var memory = new MemoryStream();
            var buffer = new byte[16_384]; int count;
            while ((count = await stream.ReadAsync(buffer, ct)) > 0) { if (memory.Length + count > MessageLimit) throw new InvalidDataException("MCP response exceeds the message limit."); await memory.WriteAsync(buffer.AsMemory(0, count), ct); }
            result = JsonNode.Parse(memory.ToArray()) as JsonObject;
        }
        if (result is null) throw new InvalidDataException("MCP response did not contain the requested result.");
        if (result["jsonrpc"] is not JsonValue version || !version.TryGetValue<string>(out var versionText) || versionText != "2.0"
            || result["id"] is not JsonValue responseId || !responseId.TryGetValue<long>(out var responseNumber) || responseNumber != id.Value)
            throw new InvalidDataException("MCP response has an invalid JSON-RPC version or does not match the requested id.");
        if (result.ContainsKey("result") == result.ContainsKey("error") || result.ContainsKey("method") || result.ContainsKey("error") && result["error"] is not JsonObject)
            throw new InvalidDataException("MCP response must contain exactly one result or error.");
        if (result["error"] is JsonObject error) throw new InvalidOperationException("MCP error: " + JsonValues.Truncate(error.ReadText("message"), 1000));
        return result["result"]?.DeepClone();
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposalStarted,1) != 0) return;
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        foreach (var completion in pending.Values) completion.TrySetCanceled();
        try { if (process is not null && !process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        if (reader is not null) { try { await reader.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        process?.Dispose(); http.Dispose(); writer.Dispose(); lifetime.Dispose();
    }
}
