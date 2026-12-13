using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.McpFixture;

public static class Program
{
    public static async Task Main()
    {
        Console.InputEncoding = new UTF8Encoding(false); Console.OutputEncoding = new UTF8Encoding(false);
        while (await Console.In.ReadLineAsync() is { } line)
        {
            var request = JsonNode.Parse(line)!.AsObject(); if (request["id"] is null) continue;
            JsonNode result = request["method"]?.GetValue<string>() switch
            {
                "initialize" => JsonNode.Parse("""{"protocolVersion":"2025-03-26","capabilities":{"tools":{}},"serverInfo":{"name":"C# fixture","version":"1"}}""")!,
                "tools/list" => JsonNode.Parse("""{"tools":[{"name":"echo","description":"Echo Unicode text","inputSchema":{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}}]}""")!,
                "tools/call" => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text",["text"] = request["params"]!["arguments"]!["text"]!.GetValue<string>() }) },
                _ => throw new InvalidOperationException("Unexpected fixture method.")
            };
            await Console.Out.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0",["id"] = request["id"]!.DeepClone(),["result"] = result }.ToJsonString());
            await Console.Out.FlushAsync();
        }
    }
}
