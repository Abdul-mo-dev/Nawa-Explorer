using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Mcp;

namespace Nawa.Tests;

public sealed class McpTests
{
    [Theory]
    [InlineData("wrong-id")]
    [InlineData("string-id")]
    [InlineData("wrong-version")]
    [InlineData("missing-version")]
    [InlineData("both-result-and-error")]
    [InlineData("no-result")]
    public async Task HttpTransportRejectsAnInvalidOrMismatchedJsonRpcResponse(string corruption)
    {
        await using var server = new AgentTestServer((request,_) =>
        {
            var response = new JsonObject { ["jsonrpc"] = "2.0",["id"] = request["id"]!.DeepClone(),["result"] = new JsonObject { ["protocolVersion"] = "2025-03-26" } };
            switch (corruption)
            {
                case "wrong-id": response["id"] = 99999; break;
                case "string-id": response["id"] = request["id"]!.ToString(); break;
                case "wrong-version": response["jsonrpc"] = "1.0"; break;
                case "missing-version": response.Remove("jsonrpc"); break;
                case "both-result-and-error": response["error"] = new JsonObject { ["code"] = -32603,["message"] = "invalid response" }; break;
                case "no-result": response.Remove("result"); break;
            }
            return (response.ToJsonString(),"application/json",200);
        });
        using var scope = new AgentTestScope(); await using var mcp = new McpService(scope.Environment,new AgentTestSecrets(),new NawaEventBus());
        await mcp.SaveAsync(new JsonObject { ["id"] = "bad-response",["name"] = "Invalid fixture",["transport"] = "http",["url"] = server.Url });
        await Assert.ThrowsAsync<InvalidDataException>(() => mcp.DiscoverAsync("bad-response"));
    }

    [Fact]
    public async Task HttpTransportInitializesDiscoversAndCallsTools()
    {
        await using var server = new AgentTestServer((request,_) =>
        {
            if(request["id"] is null) return("","application/json",202);
            var result = request["method"]!.GetValue<string>() switch
            {
                "initialize" => JsonNode.Parse("""{"protocolVersion":"2025-03-26","capabilities":{"tools":{}},"serverInfo":{"name":"fixture","version":"1"}}"""),
                "tools/list" => JsonNode.Parse("""{"tools":[{"name":"echo","description":"Echo text","inputSchema":{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}}]}"""),
                "tools/call" => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text",["text"] = request["params"]!["arguments"]!["text"]!.GetValue<string>() }) },
                _ => throw new InvalidOperationException("Unexpected MCP method")
            };
            return(new JsonObject { ["jsonrpc"] = "2.0",["id"] = request["id"]!.DeepClone(),["result"] = result }.ToJsonString(),"application/json",200);
        });
        using var scope = new AgentTestScope(); await using var mcp = new McpService(scope.Environment,new AgentTestSecrets(),new NawaEventBus());
        await mcp.SaveAsync(new JsonObject { ["id"] = "fixture",["name"] = "Fixture MCP",["transport"] = "http",["url"] = server.Url,["bearerToken"] = "private-token" });
        var tool = Assert.Single(await mcp.DiscoverAsync("fixture")); Assert.Equal("echo",tool.RemoteName);
        var result = await mcp.CallAsync(tool,new JsonObject { ["text"] = "hello" },CancellationToken.None);
        Assert.Equal("hello",result!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Contains(server.Requests,x => x["method"]?.GetValue<string>() == "notifications/initialized");
        var saved = await mcp.ListAsync(); Assert.DoesNotContain("private-token",saved.ToJsonString()); Assert.True(saved[0]!["hasBearerToken"]!.GetValue<bool>());
    }
    [Fact]
    public async Task StdioTransportHandlesVersionedJsonRpcAndStopsTheProcess()
    {
        using var scope = new AgentTestScope();
        var script = typeof(Nawa.McpFixture.Program).Assembly.Location;
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),"../../..",OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        await using var mcp = new McpService(scope.Environment,new AgentTestSecrets(),new NawaEventBus());
        await mcp.SaveAsync(new JsonObject { ["id"] = "stdio",["name"] = "Stdio fixture",["transport"] = "stdio",["command"] = dotnet,["arguments"] = new JsonArray(script),["environment"] = new JsonObject { ["TEST_PRIVATE"] = "secret-variable" } });
        var tool = Assert.Single(await mcp.DiscoverAsync("stdio")); var result = await mcp.CallAsync(tool,new JsonObject { ["text"] = "stdio works: العربية 日本語" },CancellationToken.None);
        Assert.Equal("stdio works: العربية 日本語",result!["content"]![0]!["text"]!.GetValue<string>());
        Assert.DoesNotContain("secret-variable",await File.ReadAllTextAsync(Path.Combine(scope.Directory,"services","mcp.json")));
        await mcp.DeleteAsync("stdio"); Assert.Empty(await mcp.ListAsync());
    }
}
