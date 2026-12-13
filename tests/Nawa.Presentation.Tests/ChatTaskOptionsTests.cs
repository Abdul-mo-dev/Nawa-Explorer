using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Localization;

namespace Nawa.Presentation.Tests;

public sealed class ChatTaskOptionsTests
{
    [Fact]
    public async Task TaskChoicesPersistPerConversationAndAreSentWithTheNextMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = fixture.Api.AddConversation("workspace", new JsonObject { ["agentOptions"] = new JsonObject { ["reasoning"] = "low", ["projectInstructions"] = false, ["approvalMode"] = "ask", ["skillIds"] = new JsonArray("skill-2") } });
        for (var index = 1; index <= 5; index++) fixture.Api.SkillEntries.Add(new JsonObject { ["id"] = "skill-" + index, ["name"] = "Skill " + index, ["enabled"] = true });
        await fixture.Shell.OpenConversationAsync(id); var chat = fixture.Shell.Chat; await chat.RefreshTaskOptionsAsync();
        Assert.Equal("low", chat.Reasoning); Assert.False(chat.ProjectInstructions); Assert.Equal("ask", chat.ReadApproval); Assert.True(chat.TaskSkills.Single(item => item.Id == "skill-2").Selected);
        chat.Reasoning = "high"; chat.ProjectInstructions = true;
        chat.TaskSkills.Single(item => item.Id == "skill-1").Selected = true;
        chat.TaskSkills.Single(item => item.Id == "skill-3").Selected = true;
        chat.TaskSkills.Single(item => item.Id == "skill-4").Selected = true;
        chat.TaskSkills.Single(item => item.Id == "skill-5").Selected = true;
        await chat.FlushTaskOptionsAsync();
        Assert.False(chat.TaskSkills.Single(item => item.Id == "skill-5").Selected); Assert.NotEmpty(chat.TaskOptionsError);
        var saved = await fixture.Api.InvokeAsync("chat.options.get", new JsonObject { ["conversationId"] = id });
        Assert.Equal("high", saved!["options"]!["reasoning"]!.GetValue<string>());
        Assert.Equal(["skill-2", "skill-1", "skill-3", "skill-4"], saved["options"]!["skillIds"]!.AsArray().Select(item => item!.GetValue<string>()));
        // General-agent mode makes this fixture independent of a workspace provider.
        chat.Mode = "agent"; chat.Draft = "Use these explicit task options"; await chat.SendAsync();
        var request = fixture.Api.Calls.Last(call => call.Method == "chat.send").Arguments;
        Assert.Equal("high", request["options"]!["reasoning"]!.GetValue<string>()); Assert.True(request["options"]!["projectInstructions"]!.GetValue<bool>());
        Assert.Equal(4, request["options"]!["skillIds"]!.AsArray().Count);
    }

    [Fact]
    public async Task RemovedOrDisabledSelectedSkillCanBeRemovedWithoutLosingOtherChoices()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = fixture.Api.AddConversation("agent", new JsonObject { ["agentOptions"] = new JsonObject { ["skillIds"] = new JsonArray("missing", "enabled") } });
        fixture.Api.SkillEntries.Add(new JsonObject { ["id"] = "enabled", ["name"] = "Available skill", ["enabled"] = true });
        await fixture.Shell.OpenConversationAsync(id); var chat = fixture.Shell.Chat; await chat.RefreshTaskOptionsAsync();
        var missing = chat.TaskSkills.Single(item => item.Id == "missing"); Assert.False(missing.Available); Assert.True(missing.CanChoose); Assert.True(missing.Selected);
        missing.Selected = false; await chat.FlushTaskOptionsAsync();
        Assert.False(missing.CanChoose); Assert.Equal(["enabled"], chat.TaskOptionsSnapshot()["skillIds"]!.AsArray().Select(item => item!.GetValue<string>()));
    }

    [Fact]
    public async Task CapturedTaskContextStaysFixedAndExcludesBodiesAndCredentials()
    {
        await using var fixture = await Fixture.CreateAsync(); var chat = fixture.Shell.Chat;
        var context = JsonNode.Parse("""{"taskId":"run","instructions":[{"name":"AGENTS.md","path":"/work/AGENTS.md","scope":"/work","sha256":"hash-one","content":"PRIVATE BODY"}],"skills":[{"name":"Planning","sha256":"hash-two","body":"PRIVATE SKILL"}],"model":{"name":"Model","apiKey":"PRIVATE KEY"},"reasoning":{"requested":"low","effective":"low"},"accessToken":"PRIVATE TOKEN"}""");
        await chat.ApplyEventAsync(new NawaEvent("chat.started", new JsonObject { ["runId"] = "run", ["taskContext"] = context }));
        chat.Reasoning = "high"; chat.ProjectInstructions = false;
        Assert.True(chat.HasTaskContext); Assert.Contains("hash-one", chat.TaskContextDetails); Assert.Contains("/work/AGENTS.md", chat.TaskContextDetails); Assert.Contains("\"low\"", chat.TaskContextDetails);
        Assert.DoesNotContain("PRIVATE", chat.TaskContextDetails); Assert.DoesNotContain("high", chat.TaskContextDetails);
        await chat.ApplyEventAsync(new NawaEvent("chat.context", new JsonObject { ["runId"] = "run", ["generated"] = true })); Assert.True(chat.ContextWasCondensed);
    }

    [Fact]
    public async Task ArtifactsStayWithTheirTurnsAndChecksRequireAnExplicitAction()
    {
        await using var fixture = await Fixture.CreateAsync(); var id = fixture.Api.AddConversation("agent");
        await fixture.Api.InvokeAsync("conversations.update", new JsonObject { ["id"] = id, ["patch"] = new JsonObject { ["messages"] = JsonNode.Parse("""[{"id":"u1","role":"user","content":"Make file one","metadata":{"runId":"r1"}},{"id":"a1","role":"assistant","content":"Made file one."},{"id":"u2","role":"user","content":"Make file two","metadata":{"runId":"r2"}},{"id":"a2","role":"assistant","content":"Made file two."}]""") } });
        fixture.Api.ArtifactEntries.Add(Artifact("f1", "r1", fixture.File("first.json")));
        fixture.Api.ArtifactEntries.Add(Artifact("f2", "r2", fixture.File("second.json")));
        await fixture.Shell.OpenConversationAsync(id); var chat = fixture.Shell.Chat;
        Assert.Equal("f1", Assert.Single(chat.SavedArtifacts["a1"]).Id); var latest = Assert.Single(chat.CurrentArtifacts); Assert.Equal("f2", latest.Id);
        Assert.Equal("not-checked", latest.VerificationStatus); Assert.DoesNotContain(fixture.Api.Calls, call => call.Method == "chat.results.check");
        await chat.CheckArtifact.ExecuteAsync(latest);
        Assert.Equal("passed", latest.VerificationStatus); Assert.Single(fixture.Api.Calls, call => call.Method == "chat.results.check");
        var saved = fixture.Api.ArtifactEntries.OfType<JsonObject>().Single(item => item.Text("id") == "f2"); saved["availability"] = "missing"; saved["canOpen"] = false; saved["verificationStatus"] = "stale";
        await chat.ApplyEventAsync(new NawaEvent("chat.artifacts", new JsonObject { ["runId"] = "r2", ["artifactId"] = "f2" }, id));
        Assert.False(latest.CanOpen); Assert.Equal("stale", latest.VerificationStatus); Assert.False(chat.OpenArtifact.CanExecute(latest)); Assert.False(chat.CheckArtifact.CanExecute(latest));
        Assert.Single(chat.SavedArtifacts);
    }

    [Fact]
    public void AgentCopyHasAllThreeLanguageVariants()
    {
        foreach (var copy in AgentCopy.Entries)
        {
            Assert.Equal(3, copy.Value.Length);
            Assert.All(copy.Value, value => Assert.False(string.IsNullOrWhiteSpace(value), copy.Key));
        }
    }

    private static JsonObject Artifact(string id, string run, string path) => new()
    {
        ["id"] = id, ["runId"] = run, ["path"] = path, ["name"] = Path.GetFileName(path), ["size"] = 12,
        ["operation"] = "created", ["canOpen"] = true, ["availability"] = "available", ["verificationStatus"] = "not-checked", ["checks"] = new JsonArray()
    };
}
