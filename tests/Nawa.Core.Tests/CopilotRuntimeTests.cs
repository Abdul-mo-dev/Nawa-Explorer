#pragma warning disable MCPSDK001
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Copilot;
using Nawa.Core.Agents;
using Nawa.Core.Models;

namespace Nawa.Tests;

public sealed class CopilotRuntimeTests
{
    [Theory]
    [InlineData("openai")]
    [InlineData("responses")]
    public void OpenAiGenerationOptionsArePreservedIncludingExplicitOffAndOmitTemperature(string protocol)
    {
        var model = new ModelProfile { Protocol = protocol, Temperature = 0.7, ReasoningEffort = "none", MaxOutputTokens = 1234 };
        var body = new JsonObject { ["temperature"] = 1.0 };
        CopilotModelRequestHandler.ApplyGenerationSettings(model, body);
        Assert.Equal(0.7, body["temperature"]!.GetValue<double>());
        Assert.Equal("none", protocol == "responses" ? body["reasoning"]!["effort"]!.GetValue<string>() : body["reasoning_effort"]!.GetValue<string>());
        Assert.Equal(1234, body[protocol == "responses" ? "max_output_tokens" : "max_tokens"]!.GetValue<int>());
        CopilotModelRequestHandler.ApplyGenerationSettings(model with { OmitTemperature = true }, body); Assert.False(body.ContainsKey("temperature"));
    }

    [Fact]
    public void AnthropicExplicitBudgetAndAdaptiveEffortUseTheirNativeGenerationFields()
    {
        var body = new JsonObject { ["temperature"] = 0.2 };
        CopilotModelRequestHandler.ApplyGenerationSettings(new() { Protocol = "anthropic", ThinkingBudgetTokens = 2048 }, body);
        Assert.Equal("enabled", body["thinking"]!["type"]!.GetValue<string>()); Assert.Equal(2048, body["thinking"]!["budget_tokens"]!.GetValue<int>()); Assert.False(body.ContainsKey("temperature"));
        CopilotModelRequestHandler.ApplyGenerationSettings(new() { Protocol = "anthropic", ReasoningEffort = "high" }, body);
        Assert.Equal("adaptive", body["thinking"]!["type"]!.GetValue<string>()); Assert.Equal("high", body["output_config"]!["effort"]!.GetValue<string>());
        CopilotModelRequestHandler.ApplyGenerationSettings(new() { Protocol = "anthropic", ReasoningEffort = "none" }, body);
        Assert.Equal("disabled", body["thinking"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void ExistingGeminiProfilesRequireExplicitMigrationAndUnsupportedOptionsFailClearly()
    {
        var model = new ModelProfile { Protocol = "gemini" };
        var error = Assert.Throws<InvalidOperationException>(() => CopilotAgentRuntime.ValidateModel(model)); Assert.Contains("GenerateContent", error.Message);
        model = model with { CopilotGeminiInteractionsConfirmed = true, ReasoningEffort = "low" };
        var body = new JsonObject(); CopilotModelRequestHandler.ApplyGenerationSettings(model, body);
        Assert.Equal("low", body["generation_config"]!["thinking_level"]!.GetValue<string>());
        Assert.Equal(model.MaxOutputTokens, body["generation_config"]!["max_output_tokens"]!.GetValue<int>());
        Assert.Throws<InvalidOperationException>(() => CopilotAgentRuntime.ValidateModel(model with { ReasoningEffort = "none" }));
        Assert.Throws<InvalidOperationException>(() => CopilotAgentRuntime.ValidateModel(model with { ThinkingBudgetTokens = 1024 }));
        Assert.Throws<InvalidOperationException>(() => CopilotAgentRuntime.ValidateModel(new() { ThinkingBudgetTokens = 1024 }));
    }

    [Theory]
    [InlineData("https://example.com/v1/chat/completions", true)]
    [InlineData("https://example.com/v10/chat/completions", false)]
    [InlineData("https://evil.example/v1/chat/completions", false)]
    [InlineData("http://example.com/v1/chat/completions", false)]
    [InlineData("https://example.com:444/v1/chat/completions", false)]
    [InlineData("https://name:secret@example.com/v1/chat/completions", false)]
    public void ConfiguredModelConnectionCannotBeRetargeted(string target, bool allowed)
    {
        var model = new ModelProfile { BaseUrl = "https://example.com/v1" };
        if (allowed) CopilotModelRequestHandler.ValidateEndpoint(model, new(target));
        else Assert.Throws<UnauthorizedAccessException>(() => CopilotModelRequestHandler.ValidateEndpoint(model, new(target)));
    }

    [Fact]
    public async Task OfficialSdkHttpHookPreservesSettingsAndKeepsRealKeysOutOfSdkConfiguration()
    {
        using var scope = new AgentTestScope(); await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("host transport works"));
        await using var runtime = new CopilotAgentRuntime(scope.Directory);
        var model = new ModelProfile { Model = "fixture", BaseUrl = server.Url, Temperature = 0.63, ReasoningEffort = "none", Capabilities = ["chat"] };
        const string key = "private-sdk-transport-test-key";
        var configuration = CopilotAgentRuntime.CreateInference(model, key);
        Assert.NotEqual(key, configuration.Providers![0].ApiKey);
        var events = new ConcurrentQueue<AgentRuntimeEvent>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await runtime.RunAsync(Request(model, "transport-fixture", false, "Hello"), [], (_, _, _, _) => throw new InvalidOperationException("No tool may run."), value => { events.Enqueue(value); return Task.CompletedTask; }, cancellation.Token);
        var sent = Assert.Single(server.Requests); Assert.Equal(0.63, sent["temperature"]!.GetValue<double>()); Assert.Equal("none", sent["reasoning_effort"]!.GetValue<string>());
        Assert.Contains("Bearer " + key, Assert.Single(server.RequestHeaders));
        Assert.True(sent["tools"] is null || sent["tools"]!.AsArray().Count == 0);
        Assert.Contains(events, item => item.Kind == "message" && item.Text == "host transport works");
        Assert.DoesNotContain(key, string.Join('\n', events.Select(x => x.ToString())));
    }

    [Fact]
    public async Task BuiltInShellCannotBypassRegisteredNawaTools()
    {
        using var scope = new AgentTestScope(); var marker = Path.Combine(scope.Directory, "must-not-run.txt");
        var command = OperatingSystem.IsWindows() ? $"Set-Content -LiteralPath '{marker}' -Value unsafe" : $"touch '{marker}'";
        await using var server = new AgentTestServer((_, index) => index == 1 ? AgentTestServer.SseTool("bash", new() { ["command"] = command }) : AgentTestServer.SseText("The built-in action was unavailable."));
        await using var runtime = new CopilotAgentRuntime(scope.Directory); var model = new ModelProfile { Model = "fixture", BaseUrl = server.Url };
        var calls = 0; using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await runtime.RunAsync(Request(model, "builtin-denied", false, "Use only the Nawa host tool."),
            [new("nawa_echo", "Echo a harmless string", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() })],
            (_, _, _, _) => { calls++; return Task.FromResult<JsonNode?>(new JsonObject()); }, _ => Task.CompletedTask, cancellation.Token);
        Assert.Equal(0, calls); Assert.False(File.Exists(marker));
        var names = server.Requests.First()["tools"]!.AsArray().Select(x => x!["function"]!["name"]!.GetValue<string>()).ToArray();
        Assert.Equal(new[] { "nawa_echo" }, names);
    }

    [Fact]
    public async Task OfficialSdkCompactsAndResumesUsingItsOwnCheckpointEvents()
    {
        using var scope = new AgentTestScope();
        await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("<overview>The dragon is Vessaryn.</overview><history>The user is writing about Vessaryn's castle.</history><checkpoint_title>Dragon story</checkpoint_title>" + new string(' ', 1200)));
        await using var runtime = new CopilotAgentRuntime(scope.Directory) { CompactionConfiguration = new() { Enabled = true, BackgroundCompactionThreshold = 0.005, BufferExhaustionThreshold = 0.01 } };
        var model = new ModelProfile { Model = "fixture", BaseUrl = server.Url, Capabilities = ["chat"], ContextWindow = 16_384, MaxOutputTokens = 2048 };
        var compacted = new TaskCompletionSource<AgentRuntimeEvent>(TaskCreationOptions.RunContinuationsAsynchronously); var events = new ConcurrentQueue<AgentRuntimeEvent>();
        Task Observe(AgentRuntimeEvent value) { events.Enqueue(value); if (value.Kind == "compaction" && value.Metadata?["success"]?.GetValue<bool>() == true) compacted.TrySetResult(value); return Task.CompletedTask; }
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await runtime.RunAsync(Request(model, "sdk-compaction", false, "Tell a detailed dragon story. " + new string('x', 1000)), [], NoTools, Observe, cancellation.Token);
        await runtime.RunAsync(Request(model, "sdk-compaction", true, "Continue describing Vessaryn's castle."), [], NoTools, Observe, cancellation.Token);
        var checkpoint = await compacted.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation.Token);
        Assert.Equal("Microsoft.Copilot.SDK", checkpoint.Metadata!["runtime"]!.GetValue<string>());
        Assert.Contains(events, value => value.Kind == "session" && value.Metadata?["resumed"]?.GetValue<bool>() == true);
        Assert.True(server.Requests.Count >= 3, "The SDK must issue a real compaction model call as well as the two turns.");
    }

    [Fact]
    public async Task ObserverPersistenceFailureIsNotHiddenByCancellationOfQueuedToolDispatch()
    {
        using var scope = new AgentTestScope();
        await using var server = new AgentTestServer((_, _) =>
        {
            var prefix = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0,
                ["delta"] = new JsonObject { ["role"] = "assistant", ["content"] = "Preparing the requested tool." } }) };
            var response = AgentTestServer.SseTool("fixture_tool", new JsonObject());
            return ("data: " + prefix.ToJsonString() + "\n\n" + response.Item1, response.Item2, response.Item3);
        });
        await using var runtime = new CopilotAgentRuntime(scope.Directory);
        var model = new ModelProfile { Model = "fixture", BaseUrl = server.Url, Capabilities = ["chat", "tools"] };
        var observing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var persistenceFailure = new IOException("The assistant receipt could not be persisted."); var executions = 0;
        async Task Observe(AgentRuntimeEvent value)
        {
            if (value.Kind != "message") return;
            observing.TrySetResult(); await release.Task; throw persistenceFailure;
        }
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var run = runtime.RunAsync(Request(model, "observer-receipt-failure", false, "Use fixture_tool."),
            [new("fixture_tool", "Fixture tool", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() })],
            (_, _, _, _) => { Interlocked.Increment(ref executions); return Task.FromResult<JsonNode?>(new JsonObject()); }, Observe, cancellation.Token);
        try
        {
            await observing.Task.WaitAsync(cancellation.Token);
            // Hold the prior receipt while the SDK dispatches its tool RPC. That
            // callback waits on the event barrier and is cancelled when persistence fails.
            await Task.Delay(250, cancellation.Token);
        }
        finally { release.TrySetResult(); }
        var error = await Assert.ThrowsAsync<IOException>(() => run);
        Assert.Same(persistenceFailure, error); Assert.Equal(0, executions);
    }

    private static Task<JsonNode?> NoTools(string _, string __, JsonObject ___, CancellationToken ____) => throw new InvalidOperationException("No tool is available.");
    private static AgentRuntimeRequest Request(ModelProfile model, string id, bool resume, string text) => new(model, "private-sdk-transport-test-key", id, resume, "You are a helpful Nawa host assistant. Use only registered tools.", new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }), 4);
}
