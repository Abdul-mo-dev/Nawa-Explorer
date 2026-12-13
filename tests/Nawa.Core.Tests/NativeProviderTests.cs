using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class NativeProviderTests
{
    [Fact]
    public async Task AnthropicStreamsToolsAndPreservesSignedThinkingBlocks()
    {
        await using var server = new AgentTestServer((_,index) => index == 1 ? Sse(
            """{"type":"message_start","message":{"usage":{"input_tokens":10}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"opaque provider context"}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"signed-provider-state"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"tool-anthropic","name":"connections_accounts","input":{}}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{}"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use"}}""",
            """{"type":"message_stop"}""") : ("""{"type":"message","content":[{"type":"text","text":"There are no connected accounts."}],"stop_reason":"end_turn","usage":{"output_tokens":10}}""","application/json",200));
        using var scope = new AgentTestScope(); var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),store,events);
        await SaveNativeModel(module,server.Url,"anthropic"); var finished = AgentsTests.WaitFor(events,"chat.completed");
        var started = await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Which accounts are connected?" });
        Assert.Equal("completed",(await finished)["status"]!.GetValue<string>()); Assert.Equal(2,server.Requests.Count);
        var second = server.Requests.Last(); var assistant = ((JsonArray)second["messages"]!).Single(x => x?["role"]?.GetValue<string>() == "assistant")!;
        Assert.Equal("signed-provider-state",assistant["content"]![0]!["signature"]!.GetValue<string>());
        var result = ((JsonArray)second["messages"]!).Last()!["content"]![0]!;
        Assert.Equal("tool_result",result["type"]!.GetValue<string>()); Assert.Equal("tool-anthropic",result["tool_use_id"]!.GetValue<string>());
        Assert.NotNull(second["tools"]![0]!["input_schema"]);
        var saved = (await store.GetAsync(started!["conversationId"]!.GetValue<string>()))!.ToJsonString(); Assert.Contains("signed-provider-state",saved); Assert.DoesNotContain("private-model-key",saved);
    }

    [Fact]
    public async Task GeminiRoundTripsThoughtSignaturesAndNativeFunctionIds()
    {
        await using var server = new AgentTestServer((_,index) => index == 1 ? Sse("""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"id":"gemini-native-call","name":"connections_accounts","args":{}},"thoughtSignature":"gemini-signed-context"}]},"finishReason":"STOP"}]}""") : Sse("""{"candidates":[{"content":{"role":"model","parts":[{"text":"No connected accounts."}]},"finishReason":"STOP"}],"usageMetadata":{"totalTokenCount":12}}"""));
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),events);
        await SaveNativeModel(module,server.Url,"gemini"); var finished = AgentsTests.WaitFor(events,"chat.completed"); await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "List accounts" });
        Assert.Equal("completed",(await finished)["status"]!.GetValue<string>());
        var second = server.Requests.Last(); var contents = (JsonArray)second["contents"]!;
        Assert.Equal("gemini-signed-context",contents.Single(x => x?["role"]?.GetValue<string>() == "model")!["parts"]![0]!["thoughtSignature"]!.GetValue<string>());
        var functionResult = contents.Last()!["parts"]![0]!["functionResponse"]!;
        Assert.Equal("connections_accounts",functionResult["name"]!.GetValue<string>()); Assert.Equal("gemini-native-call",functionResult["id"]!.GetValue<string>());
        Assert.NotNull(second["tools"]![0]!["functionDeclarations"]![0]!["parametersJsonSchema"]);
    }

    [Fact]
    public async Task ResponsesApiPreservesEncryptedReasoningForStatelessToolContinuation()
    {
        const string first = """{"type":"response.completed","response":{"id":"resp-fixture","status":"completed","output":[{"id":"reasoning-fixture","type":"reasoning","encrypted_content":"opaque-encrypted-context","summary":[]},{"id":"fc-fixture","type":"function_call","call_id":"call-responses","name":"connections_accounts","arguments":"{}","status":"completed"}],"usage":{"total_tokens":10}}}""";
        await using var server = new AgentTestServer((_,index) => index == 1 ? Sse(first) : Sse("""{"type":"response.output_text.delta","delta":"No connected accounts."}""","""{"type":"response.completed","response":{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"No connected accounts.","annotations":[]}]}]}}"""));
        using var scope = new AgentTestScope(); var events = new NawaEventBus();
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),events);
        await SaveNativeModel(module,server.Url,"responses"); var finished = AgentsTests.WaitFor(events,"chat.completed"); await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "List accounts" });
        Assert.Equal("completed",(await finished)["status"]!.GetValue<string>());
        var second = server.Requests.Last(); Assert.False(second["store"]!.GetValue<bool>());
        var input = (JsonArray)second["input"]!;
        Assert.Contains(input,x => x?["type"]?.GetValue<string>() == "reasoning" && x?["encrypted_content"]?.GetValue<string>() == "opaque-encrypted-context");
        Assert.Contains(input,x => x?["type"]?.GetValue<string>() == "function_call_output" && x?["call_id"]?.GetValue<string>() == "call-responses");
        Assert.DoesNotContain("private-model-key",second.ToJsonString());
    }

    [Fact]
    public async Task TruncatedToolTurnDoesNotExecuteEvenWhenArgumentsAreValidJson()
    {
        using var scope = new AgentTestScope(); var path = Path.Combine(scope.Directory,"must-not-exist.txt");
        var call = new JsonObject { ["type"] = "response.incomplete",["response"] = new JsonObject { ["status"] = "incomplete",["output"] = new JsonArray(new JsonObject { ["type"] = "function_call",["call_id"] = "incomplete-call",["name"] = "write_file",["arguments"] = new JsonObject { ["path"] = path,["content"] = "not authorized by complete turn" }.ToJsonString() }) } };
        await using var server = new AgentTestServer((_,_) => Sse(call.ToJsonString())); var events = new NawaEventBus();
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),events);
        await SaveNativeModel(module,server.Url,"responses"); var finished = AgentsTests.WaitFor(events,"chat.completed"); await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Write a file" });
        Assert.Equal("incomplete",(await finished)["status"]!.GetValue<string>()); Assert.False(File.Exists(path)); Assert.Empty((JsonArray)(await module.InvokeAsync("approvals.list",new JsonObject()))!);
    }
    private static Task<JsonNode?> SaveNativeModel(AgentModule module,string url,string protocol) => module.InvokeAsync("models.save",new JsonObject { ["id"] = "native",["name"] = "Native fixture",["baseUrl"] = url,["model"] = "fixture",["protocol"] = protocol,["apiKey"] = "private-model-key" });
    private static (string,string,int) Sse(params string[] messages) => (string.Join("",messages.Select(x => "data: " + x + "\n\n")),"text/event-stream",200);
}
