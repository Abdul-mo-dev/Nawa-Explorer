using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Presentation.Tests;

public sealed class ChatTranscriptTests
{
    [Fact]
    public async Task SavedToolReceiptsStayInActivityInsteadOfBecomingAssistantBubbles()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = fixture.Api.AddConversation("agent");
        await SetMessages(fixture, id, """
            [
              {"id":"system","role":"system","content":"Internal protocol context"},
              {"id":"u1","role":"user","content":"Read the report."},
              {"id":"empty","role":"assistant","content":""},
              {"id":"t1","role":"tool","content":"{\"text\":\"Revenue increased\"}","metadata":{"toolCallId":"call1","tool":"files_read","status":"completed"}},
              {"id":"a1","role":"assistant","content":"Revenue increased in the report."}
            ]
            """);
        await fixture.Shell.OpenConversationAsync(id);
        var chat = fixture.Shell.Chat;
        Assert.Equal(["u1", "a1"], chat.Messages.Select(message => message.Id));
        Assert.Equal(["user", "assistant"], chat.Messages.Select(message => message.Role));
        var step = Assert.Single(chat.SavedActivity["a1"]);
        Assert.Equal("call1", step.Id); Assert.Equal("files_read", step.Tool); Assert.Equal("completed", step.Status);
        Assert.Contains("Revenue increased", step.Details);
        Assert.Equal("call1", Assert.Single(chat.Activity).Id);
        Assert.DoesNotContain("Internal protocol context", chat.ExportText());
        Assert.DoesNotContain("\"text\"", chat.ExportText());
    }

    [Fact]
    public async Task MultipleTurnsKeepSeparateSavedActivityAndLatestLiveSummary()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = fixture.Api.AddConversation("agent");
        await SetMessages(fixture, id, """
            [
              {"id":"u1","role":"user","content":"Inspect the files."},
              {"id":"a1","role":"assistant","content":"I will inspect them."},
              {"id":"t1","role":"tool","content":"[\"report.txt\"]","metadata":{"toolCallId":"c1","tool":"files_list","status":"completed"}},
              {"id":"t2","role":"tool","content":"{\"text\":\"Report body\"}","metadata":{"toolCallId":"c2","tool":"files_read","status":"completed"}},
              {"id":"a1final","role":"assistant","content":"The report contains these results."},
              {"id":"u2","role":"user","content":"Upload the report."},
              {"id":"t3","role":"tool","content":"Access was denied by the user.","metadata":{"toolCallId":"c3","tool":"connections_upload","status":"denied"}},
              {"id":"a2","role":"assistant","content":"The upload was declined."}
            ]
            """);
        await fixture.Shell.OpenConversationAsync(id);
        var chat = fixture.Shell.Chat;
        Assert.Equal(5, chat.Messages.Count);
        Assert.Equal(2, chat.SavedActivity.Count);
        Assert.Equal(["c1", "c2"], chat.SavedActivity["a1"].Select(step => step.Id));
        Assert.False(chat.SavedActivity.ContainsKey("a1final"));
        var latest = Assert.Single(chat.SavedActivity["a2"]);
        Assert.Equal("denied", latest.Status); Assert.Contains("Access was denied", latest.Details);
        Assert.Equal("c3", Assert.Single(chat.Activity).Id);
        await chat.ApplyEventAsync(new NawaEvent("chat.completed", new JsonObject { ["runId"] = "reload", ["status"] = "completed" }, id));
        Assert.Equal(5, chat.Messages.Count); Assert.Equal(2, chat.SavedActivity.Count); Assert.Single(chat.Activity);
    }

    [Fact]
    public async Task InterruptedTurnRetainsToolResultWithoutInventingAnAssistantReply()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = fixture.Api.AddConversation("workspace");
        await SetMessages(fixture, id, """
            [
              {"id":"u1","role":"user","content":"Read the selected file."},
              {"id":"t1","role":"tool","content":"{\"error\":\"Cancelled after the file was read\"}","metadata":{"toolCallId":"c1","tool":"files_read","status":"cancelled"}}
            ]
            """);
        await fixture.Shell.OpenConversationAsync(id);
        var chat = fixture.Shell.Chat;
        Assert.Equal("user", Assert.Single(chat.Messages).Role);
        Assert.Empty(chat.SavedActivity);
        var step = Assert.Single(chat.Activity);
        Assert.Equal("cancelled", step.Status); Assert.Contains("Cancelled after the file was read", step.Details);
    }

    private static Task<JsonNode?> SetMessages(Fixture fixture, string id, string json) => fixture.Api.InvokeAsync("conversations.update", new JsonObject
    {
        ["id"] = id, ["patch"] = new JsonObject { ["messages"] = JsonNode.Parse(json) }
    });
}
