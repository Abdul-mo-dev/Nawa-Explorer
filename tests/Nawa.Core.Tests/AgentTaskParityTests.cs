using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Connections;
using Nawa.Core.Contracts;
using Nawa.Core.Skills;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class AgentTaskParityTests
{
    [Fact]
    public async Task TaskCapturesOrderedScopedInstructionsAndExplicitSkillsBeforeTheRun()
    {
        using var scope = new AgentTestScope();
        var nested = Path.Combine(scope.Directory, "project", "sub"); Directory.CreateDirectory(nested);
        var root = Path.GetDirectoryName(nested)!; var rootInstruction = Path.Combine(root, "AGENTS.md");
        await File.WriteAllTextAsync(rootInstruction, "Root frozen instruction.");
        await File.WriteAllTextAsync(Path.Combine(root, "CLAUDE.md"), "Do not choose this fallback.");
        await File.WriteAllTextAsync(Path.Combine(nested, "CLAUDE.md"), "Nested scoped fallback.");
        var unrelated = Path.Combine(root, "unrelated"); Directory.CreateDirectory(unrelated);
        await File.WriteAllTextAsync(Path.Combine(unrelated, "AGENTS.md"), "Do not crawl this unrelated scope.");
        var input = Path.Combine(nested, "notes.md"); await File.WriteAllTextAsync(input, "Source text.");
        var skillPath = Path.Combine(scope.Directory, "SKILL.md"); await File.WriteAllTextAsync(skillPath, "Frozen selected skill.");
        var skills = new SkillsService(scope.Environment);
        var skill = (JsonObject)(await skills.InvokeAsync("skills.install", new() { ["path"] = skillPath, ["name"] = "Task skill" }))!;
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("Read the scoped task context."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        var settingsReads = 0;
        await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events);
        agent.HostInvoke = async (method, args, ct) =>
        {
            if (method.StartsWith("skills.", StringComparison.Ordinal)) return await skills.InvokeAsync(method, args, ct);
            if (method == "documents.extract") return new JsonObject { ["text"] = await File.ReadAllTextAsync(args["path"]!.GetValue<string>(), ct) };
            if (method == "settings.get" && Interlocked.Increment(ref settingsReads) == 2) { captured.TrySetResult(); await release.Task.WaitAsync(ct); }
            return new JsonObject();
        };
        await AgentsTests.AddModel(agent, server.Url);
        var completed = AgentsTests.WaitFor(events, "chat.completed");
        var sending = agent.InvokeAsync("chat.send", new()
        {
            ["message"] = "Review this source", ["modelId"] = "test", ["mode"] = "workspace", ["workspacePath"] = root,
            ["attachments"] = new JsonArray(new JsonObject { ["path"] = input }),
            ["options"] = new JsonObject { ["skillIds"] = new JsonArray(skill["id"]!.GetValue<string>()), ["projectInstructions"] = true, ["approvalMode"] = "scoped-read", ["reasoning"] = "low" }
        });
        await captured.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await File.WriteAllTextAsync(rootInstruction, "Changed after acceptance capture.");
        await File.WriteAllTextAsync(skillPath, "Changed selected skill."); release.TrySetResult();
        var started = (JsonObject)(await sending)!; Assert.Equal("completed", (await completed)["status"]!.GetValue<string>());
        var wire = Assert.Single(server.Requests); var prompt = wire["messages"]![0]!["content"]!.GetValue<string>();
        Assert.Contains("Root frozen instruction.", prompt); Assert.Contains("Nested scoped fallback.", prompt); Assert.Contains("Frozen selected skill.", prompt);
        Assert.DoesNotContain("Changed after", prompt); Assert.DoesNotContain("Changed selected", prompt); Assert.DoesNotContain("Do not choose", prompt); Assert.DoesNotContain("Do not crawl", prompt);
        Assert.Equal("low", wire["reasoning_effort"]!.GetValue<string>());
        var context = (JsonObject)(await agent.InvokeAsync("chat.context", new() { ["conversationId"] = started["conversationId"]!.DeepClone() }))!;
        Assert.Equal(2, context["instructions"]!.AsArray().Count);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Root frozen instruction."))).ToLowerInvariant(), context["instructions"]![0]!["sha256"]!.GetValue<string>());
        Assert.DoesNotContain("Root frozen instruction.", context.ToJsonString()); Assert.DoesNotContain("Frozen selected skill.", context.ToJsonString());
        var saved = (JsonObject)(await agent.InvokeAsync("chat.options.get", new() { ["conversationId"] = started["conversationId"]!.DeepClone() }))!;
        Assert.Equal("low", saved["options"]!["reasoning"]!.GetValue<string>()); Assert.Single(saved["options"]!["skillIds"]!.AsArray());
        var reopened = await new ConversationStore(scope.Environment).GetAsync(started["conversationId"]!.GetValue<string>());
        Assert.Equal(root, reopened!["metadata"]!["workspacePath"]!.GetValue<string>());
        Assert.Equal("test", reopened["metadata"]!["modelId"]!.GetValue<string>());
        var persistedRequest = Assert.Single(reopened["messages"]!.AsArray().OfType<JsonObject>(), item => item["role"]!.GetValue<string>() == "user");
        Assert.Equal(persistedRequest["metadata"]!["taskContext"]!["cwd"]!.GetValue<string>(), reopened["metadata"]!["workspacePath"]!.GetValue<string>());
    }

    [Fact]
    public async Task OversizedInstructionsAreRejectedBeforeCreatingAConversation()
    {
        using var scope = new AgentTestScope(); await File.WriteAllTextAsync(Path.Combine(scope.Directory, "AGENTS.md"), new string('x', 24_001));
        await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("Should not be called"));
        var store = new ConversationStore(scope.Environment); await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, new());
        await AgentsTests.AddModel(agent, server.Url);
        await Assert.ThrowsAsync<IOException>(() => agent.InvokeAsync("chat.send", new() { ["message"] = "Read", ["workspacePath"] = scope.Directory }));
        Assert.Empty(await store.ListAsync()); Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task GeneralAgentAskPolicyKeepsWorkspaceReadsBehindApproval()
    {
        using var scope = new AgentTestScope(); await File.WriteAllTextAsync(Path.Combine(scope.Directory, "private.txt"), "Do not read without approval.");
        await using var server = new AgentTestServer((_, index) => index == 1 ? AgentTestServer.SseTool("read_file", new() { ["path"] = "private.txt" }) : AgentTestServer.SseText("The read was declined."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events); await AgentsTests.AddModel(agent, server.Url);
        var approval = AgentsTests.WaitFor(events, "approval.requested"); var complete = AgentsTests.WaitFor(events, "chat.completed");
        var start = await agent.InvokeAsync("chat.send", new() { ["message"] = "Read the file", ["workspacePath"] = scope.Directory });
        await agent.InvokeAsync("approvals.decide", new() { ["id"] = (await approval)["id"]!.DeepClone(), ["approved"] = false }); await complete;
        var conversation = await store.GetAsync(start!["conversationId"]!.GetValue<string>());
        var receipt = Assert.Single(conversation!["messages"]!.AsArray().OfType<JsonObject>(), x => x["role"]!.GetValue<string>() == "tool");
        Assert.Equal("denied", receipt["metadata"]!["status"]!.GetValue<string>());
        Assert.DoesNotContain("Do not read without approval.", receipt["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task OutputChecksAreExplicitAndBecomeStaleWhenFileChanges()
    {
        using var scope = new AgentTestScope(); var path = Path.Combine(scope.Directory, "result.json"); await File.WriteAllTextAsync(path, "{\"value\":42}");
        var store = new ConversationStore(scope.Environment); var conversation = await store.CreateAsync("Output checks", "agent");
        await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, new());
        var args = new JsonObject { ["conversationId"] = conversation["id"]!.DeepClone(), ["path"] = path, ["runId"] = "fixture" };
        var registered = (JsonObject)(await agent.InvokeAsync("chat.results.register", args))!;
        Assert.Equal("not-checked", registered["verificationStatus"]!.GetValue<string>());
        var checkArgs = new JsonObject { ["conversationId"] = conversation["id"]!.DeepClone(), ["artifactId"] = registered["id"]!.DeepClone() };
        var checkedResult = (JsonObject)(await agent.InvokeAsync("chat.results.check", checkArgs))!;
        Assert.Equal("passed", checkedResult["verificationStatus"]!.GetValue<string>());
        Assert.Contains(checkedResult["checks"]!.AsArray(), x => x?["kind"]?.GetValue<string>() == "json-syntax" && x["status"]!.GetValue<string>() == "passed");
        await File.WriteAllTextAsync(path, "{invalid"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        var listed = (JsonArray)(await agent.InvokeAsync("chat.results.list", new() { ["conversationId"] = conversation["id"]!.DeepClone() }))!;
        Assert.Equal("stale", listed[0]!["verificationStatus"]!.GetValue<string>());
        Assert.Equal("changed", listed[0]!["availability"]!.GetValue<string>());
        var failed = (JsonObject)(await agent.InvokeAsync("chat.results.check", checkArgs))!;
        Assert.Equal("failed", failed["verificationStatus"]!.GetValue<string>());
        await File.WriteAllTextAsync(path, "{}");
        var replaced = (JsonObject)(await agent.InvokeAsync("chat.results.register", args))!;
        Assert.Equal(registered["id"]!.GetValue<string>(), replaced["id"]!.GetValue<string>()); Assert.Equal("not-checked", replaced["verificationStatus"]!.GetValue<string>());
        Assert.Empty(replaced["checks"]!.AsArray());
        File.Delete(path); listed = (JsonArray)(await agent.InvokeAsync("chat.results.list", new() { ["conversationId"] = conversation["id"]!.DeepClone() }))!;
        Assert.Equal("missing", listed[0]!["availability"]!.GetValue<string>());
    }

    [Fact]
    public async Task ApprovedFileWritesRecordRealOutputsWithoutClaimingVerification()
    {
        using var scope = new AgentTestScope(); var path = Path.Combine(scope.Directory, "written.json");
        await using var server = new AgentTestServer((_, index) => index == 1 ? AgentTestServer.SseTool("write_file", new() { ["path"] = path, ["content"] = "{\"ok\":true}" }) : AgentTestServer.SseText("The file was written and awaits inspection."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events); await AgentsTests.AddModel(agent, server.Url);
        var approval = AgentsTests.WaitFor(events, "approval.requested"); var complete = AgentsTests.WaitFor(events, "chat.completed");
        var start = await agent.InvokeAsync("chat.send", new() { ["message"] = "Create the output" });
        await agent.InvokeAsync("approvals.decide", new() { ["id"] = (await approval)["id"]!.DeepClone(), ["approved"] = true }); await complete;
        Assert.Equal("{\"ok\":true}", await File.ReadAllTextAsync(path));
        var listed = (JsonArray)(await agent.InvokeAsync("chat.results.list", new() { ["conversationId"] = start!["conversationId"]!.DeepClone() }))!;
        var output = Assert.Single(listed); Assert.Equal("created", output!["operation"]!.GetValue<string>()); Assert.Equal("not-checked", output["verificationStatus"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(16_384)]
    [InlineData(32_768)]
    public async Task LegacyContextImportIsBoundedAndRetainsTheFullVisibleHistory(int contextWindow)
    {
        using var scope = new AgentTestScope(); var store = new ConversationStore(scope.Environment); var conversation = await store.CreateAsync("Long task", "agent"); var id = conversation["id"]!.GetValue<string>();
        for (var i = 0; i < 30; i++) { await store.AppendAsync(id, "user", "Constraint " + i + ": " + new string('u', 2500)); await store.AppendAsync(id, "assistant", "Prior answer " + i + ": " + new string('a', 2500)); }
        await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("Continuing from the preserved context."));
        var events = new NawaEventBus(); await using var agent = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events);
        await agent.InvokeAsync("models.save", new() { ["id"] = "test", ["name"] = "Bounded model", ["baseUrl"] = server.Url, ["model"] = "fixture", ["contextWindow"] = contextWindow, ["maxOutputTokens"] = 2048 });
        var changed = AgentsTests.WaitFor(events, "chat.context"); var complete = AgentsTests.WaitFor(events, "chat.completed");
        await agent.InvokeAsync("chat.send", new() { ["conversationId"] = id, ["message"] = "Continue the existing task." });
        var context = await changed; Assert.True(context["removedMessages"]!.GetValue<int>() > 0); Assert.False(context["generated"]!.GetValue<bool>());
        Assert.Equal("bounded-history-import", context["kind"]!.GetValue<string>());
        Assert.True(context["importedCharacters"]!.GetValue<int>() <= context["characterBudget"]!.GetValue<int>());
        Assert.Equal("completed", (await complete)["status"]!.GetValue<string>());
        Assert.Contains("copilot-history-import", server.Requests.Last()["messages"]!.ToJsonString());
        Assert.Equal(62, (await store.GetAsync(id))!["messages"]!.AsArray().Count);
        Assert.StartsWith("nawa-", (await store.GetAsync(id))!["metadata"]!["copilotSessionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task TeamsChannelThreadsUseReplyEndpointsAndRejectMixedChatTargets()
    {
        using var scope = new AgentTestScope(); var secrets = new AgentTestSecrets(); var handler = new TeamsHandler();
        Directory.CreateDirectory(Path.Combine(scope.Directory, "services"));
        var account = new ConnectedAccount { Id = "teams-fixture", Provider = "microsoft", Services = [new("teams", "read-write")] };
        await File.WriteAllTextAsync(Path.Combine(scope.Directory, "services", "connected-accounts.json"), JsonSerializer.Serialize(new[] { account }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        await secrets.SetAsync("connection:teams-fixture", new JsonObject { ["accessToken"] = "fixture-token", ["refreshToken"] = "fixture-refresh", ["expiresAt"] = JsonSerializer.SerializeToNode(DateTimeOffset.UtcNow.AddHours(1)), ["scopes"] = new JsonArray("Chat.Read", "Team.ReadBasic.All", "Channel.ReadBasic.All", "ChannelMessage.Read.All", "ChatMessage.Send", "ChannelMessage.Send") }.ToJsonString());
        await using var service = new ConnectionsService(scope.Environment, secrets, new(), handler);
        var target = new JsonObject { ["teamId"] = "team one", ["channelId"] = "channel", ["replyToId"] = "message/one" };
        var read = (JsonObject)(await service.ExecuteAsync(account.Id, "teams", "teams.messages", target, true))!;
        Assert.Contains("/teams/team%20one/channels/channel/messages/message%2Fone/replies", handler.Paths[0]); Assert.Equal("reply-one", read["result"]!["value"]![0]!["id"]!.GetValue<string>());
        target["body"] = "A reviewed channel reply";
        await service.ExecuteAsync(account.Id, "teams", "teams.send", target, true);
        Assert.EndsWith("/messages/message%2Fone/replies", handler.Paths[1]); Assert.Equal("A reviewed channel reply", handler.Bodies[1]!["body"]!["content"]!.GetValue<string>());
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(account.Id, "teams", "teams.send", new() { ["chatId"] = "chat", ["replyToId"] = "wrong", ["body"] = "Blocked" }, true));
        Assert.Equal(2, handler.Paths.Count);
    }

    private sealed class TeamsHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public List<JsonNode?> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("graph.microsoft.com", request.RequestUri!.Host); Assert.Equal("fixture-token", request.Headers.Authorization!.Parameter);
            Paths.Add(request.RequestUri.AbsoluteUri); Bodies.Add(request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)));
            return new(HttpStatusCode.OK) { Content = new StringContent(request.Method == HttpMethod.Get ? "{\"value\":[{\"id\":\"reply-one\"}]}" : "{\"id\":\"posted-reply\"}", Encoding.UTF8, "application/json") };
        }
    }
}
