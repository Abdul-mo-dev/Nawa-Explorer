using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Connections;
using Nawa.Core.Contracts;
using Nawa.Core.Mcp;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class MailMergeAgentTests
{
    [Fact]
    public async Task ExplicitToolsPinRevisionKeepRecordsLiteralAndRequireWriteApproval()
    {
        using var scope = new AgentTestScope(); var secrets = new AgentTestSecrets(); var events = new NawaEventBus();
        await using var connections = new ConnectionsService(scope.Environment, secrets, events); await using var mcp = new McpService(scope.Environment, secrets, events);
        var calls = new List<(string Method, JsonObject Arguments)>();
        using var registry = new AgentTools(connections, mcp, scope.Directory, (method, args, _) => { calls.Add((method, (JsonObject)args.DeepClone())); return Task.FromResult<JsonNode?>(new JsonObject { ["records"] = new JsonArray() }); });
        var tools = await registry.BuildAsync(default); var read = tools["read_mail_merge_data"]; var preview = tools["preview_mail_merge"]; var export = tools["export_mail_merge"];
        var path = Path.Combine(scope.Directory, "people.csv"); var data = "Name,path\n日本語,/literal/value\n"; await File.WriteAllTextAsync(path, data);
        Assert.False(read.RequiresApproval(new() { ["path"] = path })); Assert.True(read.RequiresApproval(new() { ["path"] = Path.Combine(Path.GetTempPath(), "outside.csv") }));
        var imported = (await read.Execute(new() { ["path"] = path, ["delimiter"] = "," }, default))!;
        Assert.Equal("documents.mailmerge.import", calls[0].Method); Assert.Equal(Encoding.UTF8.GetBytes(data), Convert.FromBase64String(calls[0].Arguments["base64"]!.GetValue<string>()));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data))), imported["sourceHash"]!.GetValue<string>()); Assert.True(imported["untrustedContent"]!.GetValue<bool>());
        var record = new JsonObject { ["Name"] = "Recipient", ["path"] = "../../literal-recipient-data" };
        var request = new JsonObject { ["documentId"] = "open-template", ["expectedRevision"] = 7L, ["record"] = record };
        Assert.False(preview.RequiresApproval(request)); await preview.Execute(request, default);
        Assert.Equal("documents.mailmerge.preview", calls[1].Method); Assert.Equal("open-template", calls[1].Arguments["id"]!.GetValue<string>()); Assert.Equal(7L, calls[1].Arguments["expectedRevision"]!.GetValue<long>()); Assert.Equal(record.ToJsonString(), calls[1].Arguments["record"]!.ToJsonString());
        await Assert.ThrowsAsync<ArgumentException>(() => preview.Execute(new() { ["documentId"] = "open-template", ["record"] = record.DeepClone() }, default));
        var output = new JsonObject { ["documentId"] = "open-template", ["expectedRevision"] = 7L, ["records"] = new JsonArray(record.DeepClone()), ["path"] = "letters.docx", ["mode"] = "combined" };
        Assert.True(export.RequiresApproval(output)); await export.Execute(output, default);
        Assert.Equal("documents.mailmerge.export", calls[2].Method); Assert.False(calls[2].Arguments["overwrite"]!.GetValue<bool>()); Assert.Equal(Path.Combine(scope.Directory, "letters.docx"), calls[2].Arguments["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task DeclinedMailMergeExportNeverReachesTheDocumentHost()
    {
        using var scope = new AgentTestScope();
        await using var server = new AgentTestServer((_, index) => index == 1 ? AgentTestServer.SseTool("export_mail_merge", new() { ["documentId"] = "template", ["expectedRevision"] = 0, ["path"] = Path.Combine(scope.Directory, "letters.docx"), ["mode"] = "combined", ["records"] = new JsonArray(new JsonObject { ["Name"] = "Recipient" }) }) : AgentTestServer.SseText("The export was declined."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment); var exports = 0;
        await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events);
        agent.HostInvoke = (method, _, _) => { if (method == "documents.mailmerge.export") exports++; return Task.FromResult<JsonNode?>(new JsonObject()); };
        await AgentsTests.AddModel(agent, server.Url); var approval = AgentsTests.WaitFor(events, "approval.requested"); var complete = AgentsTests.WaitFor(events, "chat.completed");
        var started = await agent.InvokeAsync("chat.send", new() { ["message"] = "Prepare letters" });
        await agent.InvokeAsync("approvals.decide", new() { ["id"] = (await approval)["id"]!.DeepClone(), ["approved"] = false }); await complete;
        Assert.Equal(0, exports); Assert.False(File.Exists(Path.Combine(scope.Directory, "letters.docx")));
        var conversation = await store.GetAsync(started!["conversationId"]!.GetValue<string>()); var receipt = Assert.Single(conversation!["messages"]!.AsArray().OfType<JsonObject>(), message => message["role"]!.GetValue<string>() == "tool");
        Assert.Equal("denied", receipt["metadata"]!["status"]!.GetValue<string>());
    }
}
