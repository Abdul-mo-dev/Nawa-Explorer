using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class SelectionContextTests
{
    [Fact]
    public async Task SelectionRequestExcludesWholeDocumentPriorHistoryProjectInstructionsAndTools()
    {
        using var scope = new AgentTestScope(); await File.WriteAllTextAsync(Path.Combine(scope.Directory,"AGENTS.md"),"PRIVATE_PROJECT_INSTRUCTIONS");
        await using var server = new AgentTestServer((_,_) => AgentTestServer.SseText("Rewritten selected text."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var module = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events);
        module.HostInvoke = (method,_,_) => Task.FromResult<JsonNode?>(method == "documents.read" ? Snapshot() : new JsonObject());
        await AgentsTests.AddModel(module,server.Url);
        var conversation = await store.CreateAsync("Earlier document", "file"); var id=conversation["id"]!.GetValue<string>();
        await store.AppendAsync(id,"user","PRIVATE_EARLIER_HISTORY"); await store.AppendAsync(id,"assistant","PRIVATE_EARLIER_RESPONSE");
        var completion=AgentsTests.WaitFor(events,"chat.completed");
        await module.InvokeAsync("chat.send", new JsonObject { ["conversationId"]=id,["mode"]="file",["message"]="Rewrite this selection",["workspacePath"]=scope.Directory,["selection"]=Selection() });
        Assert.Equal("completed",(await completion)["status"]!.GetValue<string>());
        var request=server.Requests.Single(); var outgoing=request.ToJsonString();
        Assert.Contains("The selected passage.",outgoing); Assert.DoesNotContain("PRIVATE_",outgoing);
        Assert.True(request["tools"] is null || request["tools"]!.AsArray().Count==0);
        Assert.Equal(2,request["messages"]!.AsArray().Count);
        Assert.True((await store.GetAsync(id))!["metadata"]!["selectionOnly"]!.GetValue<bool>());
    }
    [Fact]
    public async Task ChangedSelectionRevisionAndUnrequestedAttachmentsFailBeforeModelCall()
    {
        using var scope = new AgentTestScope(); await using var server=new AgentTestServer((_,_)=>AgentTestServer.SseText("Must not run"));
        await using var module=new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),new NawaEventBus());
        module.HostInvoke=(_,_,_)=>Task.FromResult<JsonNode?>(Snapshot()); await AgentsTests.AddModel(module,server.Url);
        var selected=Selection();selected["revision"]=2;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>module.InvokeAsync("chat.send",new JsonObject{["mode"]="file",["message"]="Rewrite",["selection"]=selected}));
        await Assert.ThrowsAsync<ArgumentException>(()=>module.InvokeAsync("chat.send",new JsonObject{["mode"]="file",["message"]="Rewrite",["selection"]=Selection(),["attachments"]=new JsonArray(new JsonObject{["path"]="other-file"})}));
        Assert.Empty(server.Requests);
    }
    [Fact]
    public async Task SparsePdfRegionRequiresVisionAndSendsOnlyCroppedImage()
    {
        using var scope=new AgentTestScope();await using var server=new AgentTestServer((_,_)=>AgentTestServer.SseText("Region received"));
        var events=new NawaEventBus();await using var module=new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),events);
        module.HostInvoke=(method,_,_)=>Task.FromResult<JsonNode?>(method=="documents.read"?new JsonObject{["id"]="doc",["kind"]="pdf",["revision"]=3,["text"]="PRIVATE_PDF_OUTSIDE_REGION",["structure"]=new JsonObject{["pages"]=new JsonArray(new JsonObject())}}:new JsonObject());
        await AgentsTests.AddModel(module,server.Url);
        var selected=new JsonObject{["documentId"]="doc",["kind"]="pdf",["revision"]=3,["draftGeneration"]=0,["page"]=1,["text"]="",["rect"]=new JsonObject{["x"]=0,["y"]=0,["width"]=40,["height"]=40},["image"]=new JsonObject{["mimeType"]="image/png",["base64"]="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a3S8AAAAASUVORK5CYII="}};
        var input=new JsonObject{["mode"]="file",["message"]="Describe this area",["selection"]=selected};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>module.InvokeAsync("chat.send",input));
        await module.InvokeAsync("models.save",new JsonObject{["id"]="test",["name"]="Vision",["baseUrl"]=server.Url,["model"]="fixture",["capabilities"]=new JsonArray("chat","vision")});
        var finished=AgentsTests.WaitFor(events,"chat.completed");await module.InvokeAsync("chat.send",input);await finished;
        var request=server.Requests.Single().ToJsonString();Assert.Contains("image/png;base64",request);Assert.DoesNotContain("PRIVATE_",request);
    }
    private static JsonObject Selection()=>new(){["documentId"]="doc",["kind"]="docs",["revision"]=3,["draftGeneration"]=4,["text"]="The selected passage.",["ranges"]=new JsonArray(new JsonObject{["startParagraph"]=1,["startOffset"]=0,["endParagraph"]=1,["endOffset"]=21})};
    private static JsonObject Snapshot()=>new(){["id"]="doc",["kind"]="docs",["title"]="Report",["revision"]=3,["text"]="PRIVATE_FULL_DOCUMENT",["structure"]=new JsonObject{["paragraphs"]="PRIVATE_STRUCTURE"}};
}
