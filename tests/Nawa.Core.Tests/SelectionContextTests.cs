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
    [Theory]
    [InlineData("sheets")]
    [InlineData("slides")]
    [InlineData("markdown")]
    [InlineData("html")]
    [InlineData("pdf")]
    public async Task EveryEditorSelectionRoutesOnlyItsCapturedScopeToTheModel(string kind)
    {
        using var scope = new AgentTestScope(); await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("Reviewed selection"));
        var events = new NawaEventBus(); await using var module = new AgentModule(scope.Environment, new AgentTestSecrets(), new ConversationStore(scope.Environment), events);
        var snapshot = new JsonObject { ["id"] = "doc", ["kind"] = kind, ["revision"] = 3, ["title"] = "Editor", ["text"] = "PRIVATE_OUTSIDE_SELECTION",
            ["structure"] = new JsonObject { ["sheets"] = new JsonArray(new JsonObject { ["id"] = "1", ["name"] = "Data" }),
                ["slides"] = new JsonArray(new JsonObject { ["id"] = "256", ["shapes"] = new JsonArray(new JsonObject { ["id"] = "2", ["text"] = "PRIVATE_SAVED_SHAPE" }) }),
                ["pages"] = new JsonArray(new JsonObject()) } };
        module.HostInvoke = (method, _, _) => Task.FromResult<JsonNode?>(method == "documents.read" ? snapshot : new JsonObject());
        await AgentsTests.AddModel(module, server.Url);
        var selection = new JsonObject { ["documentId"] = "doc", ["kind"] = kind, ["revision"] = 3, ["draftGeneration"] = 4, ["text"] = "UNSAVED_SELECTED_CONTENT" };
        if (kind == "sheets") { selection["sheetId"] = "1"; selection["sheetName"] = "Data"; selection["range"] = "B2:C4"; }
        else if (kind == "slides") { selection["slideId"] = "256"; selection["shapeIds"] = new JsonArray("2"); selection["scope"] = "objects"; }
        else if (kind == "pdf") { selection["page"] = 1; selection["objectIds"] = new JsonArray("hash-bound-object"); selection["scope"] = "objects"; }
        else { selection["start"] = 15; selection["length"] = 24; selection["scope"] = kind == "html" ? "element" : "block"; }
        var completion = AgentsTests.WaitFor(events, "chat.completed");
        await module.InvokeAsync("chat.send", new JsonObject { ["mode"] = "file", ["message"] = "Explain this selection", ["selection"] = selection });
        Assert.Equal("completed", (await completion)["status"]!.GetValue<string>());
        var request = server.Requests.Single().ToJsonString(); Assert.Contains("UNSAVED_SELECTED_CONTENT", request); Assert.DoesNotContain("PRIVATE_", request);
        Assert.Contains(kind, request);
    }
    [Theory]
    [InlineData("tableCell")]
    [InlineData("group")]
    [InlineData("picture")]
    public async Task SlideSelectionRetainsExactCellScopeAndAllowsNontextObjects(string selectionKind)
    {
        using var scope = new AgentTestScope(); await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("Selection received"));
        var events = new NawaEventBus(); await using var module = new AgentModule(scope.Environment, new AgentTestSecrets(), new ConversationStore(scope.Environment), events);
        var structure = new JsonObject { ["slides"] = new JsonArray(new JsonObject { ["id"] = "256",
            ["shapes"] = new JsonArray(new JsonObject { ["id"] = "2", ["kind"] = selectionKind == "picture" ? "picture" : "table", ["text"] = "PRIVATE_SAVED_TEXT",
                ["tableCells"] = new JsonArray(new JsonArray(new JsonObject { ["text"] = "PRIVATE_ADJACENT_CELL" }, new JsonObject { ["text"] = "PRIVATE_SAVED_CELL" })) }),
            ["groups"] = new JsonArray(new JsonObject { ["id"] = "3", ["text"] = "PRIVATE_GROUP_CONTENT" }) }) };
        module.HostInvoke = (method, _, _) => Task.FromResult<JsonNode?>(method == "documents.read"
            ? new JsonObject { ["id"] = "doc", ["kind"] = "slides", ["revision"] = 3, ["structure"] = structure.DeepClone() } : new JsonObject());
        await AgentsTests.AddModel(module, server.Url);
        var selection = new JsonObject { ["documentId"] = "doc", ["kind"] = "slides", ["revision"] = 3, ["draftGeneration"] = 4,
            ["slideId"] = "256", ["shapeIds"] = new JsonArray(selectionKind == "group" ? "3" : "2"), ["scope"] = selectionKind == "tableCell" ? "tableCell" : "objects",
            ["text"] = selectionKind == "tableCell" ? "UNSAVED_CELL" : "" };
        if (selectionKind == "tableCell") { selection["row"] = 0; selection["column"] = 1; }
        var completion = AgentsTests.WaitFor(events, "chat.completed");
        await module.InvokeAsync("chat.send", new JsonObject { ["mode"] = "file", ["message"] = "Help with this selection", ["selection"] = selection });
        Assert.Equal("completed", (await completion)["status"]!.GetValue<string>());
        var request = server.Requests.Single().ToJsonString(); Assert.DoesNotContain("PRIVATE_", request);
        if (selectionKind == "tableCell") { Assert.Contains("tableCell", request); Assert.Contains("UNSAVED_CELL", request); }
        else Assert.Contains(selectionKind, request);
    }
    [Theory]
    [InlineData("chart", "charts")]
    [InlineData("slicer", "slicers")]
    [InlineData("image", "images")]
    public async Task WorksheetObjectSelectionChecksIdentityAndBoundsAndExcludesPreviousCells(string objectKind, string collection)
    {
        using var scope = new AgentTestScope();
        await using var server = new AgentTestServer((_, _) => AgentTestServer.SseText("Worksheet object received"));
        var events = new NawaEventBus();
        await using var module = new AgentModule(scope.Environment, new AgentTestSecrets(), new ConversationStore(scope.Environment), events);
        var sheet = new JsonObject { ["id"] = "1", ["name"] = "Data", ["cells"] = new JsonArray(new JsonObject { ["address"] = "A1", ["value"] = "PRIVATE_ADJACENT_CELL" }),
            [collection] = new JsonArray(new JsonObject { ["id"] = "object-1", ["title"] = "PRIVATE_SAVED_OBJECT" }) };
        var snapshot = new JsonObject { ["id"] = "doc", ["kind"] = "sheets", ["revision"] = 3, ["text"] = "PRIVATE_FULL_WORKBOOK", ["structure"] = new JsonObject { ["sheets"] = new JsonArray(sheet) } };
        module.HostInvoke = (method, _, _) => Task.FromResult<JsonNode?>(method == "documents.read" ? snapshot.DeepClone() : new JsonObject());
        await AgentsTests.AddModel(module, server.Url);
        var selection = new JsonObject { ["documentId"] = "doc", ["kind"] = "sheets", ["revision"] = 3, ["draftGeneration"] = 4,
            ["sheetId"] = "1", ["sheetName"] = "Data", ["scope"] = "object", ["objectKind"] = objectKind, ["objectId"] = "object-1",
            ["range"] = "A100:B200", ["text"] = objectKind == "image" ? "" : "CAPTURED_OBJECT_DESCRIPTION",
            ["anchor"] = new JsonObject { ["address"] = "C3", ["x"] = 220, ["y"] = 50, ["width"] = 320, ["height"] = 190 } };
        JsonObject Request(JsonObject captured) => new() { ["mode"] = "file", ["message"] = "Describe the selected worksheet object", ["selection"] = captured };

        var missing = (JsonObject)selection.DeepClone(); missing["objectId"] = "removed-object";
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("chat.send", Request(missing)));
        var wrongKind = (JsonObject)selection.DeepClone(); wrongKind["objectKind"] = "unknown";
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("chat.send", Request(wrongKind)));
        var invalidBounds = (JsonObject)selection.DeepClone(); invalidBounds["anchor"]!["width"] = 0;
        await Assert.ThrowsAsync<ArgumentException>(() => module.InvokeAsync("chat.send", Request(invalidBounds)));
        Assert.Empty(server.Requests);

        var completion = AgentsTests.WaitFor(events, "chat.completed");
        await module.InvokeAsync("chat.send", Request(selection));
        Assert.Equal("completed", (await completion)["status"]!.GetValue<string>());
        var request = Assert.Single(server.Requests);
        var user = Assert.Single(request["messages"]!.AsArray().OfType<JsonObject>(), item => item["role"]?.ToString() == "user");
        // The SDK may flatten text-only content into a string on the wire.
        // Inspect the actual transmitted selection in either valid shape.
        var source = user["content"] is JsonArray parts
            ? Assert.Single(parts.OfType<JsonObject>(), item => item["text"]?.ToString().Contains("<document-selection>", StringComparison.Ordinal) == true)["text"]!.GetValue<string>()
            : user["content"]!.GetValue<string>();
        Assert.Contains("<document-selection>\n", source);
        var start = source.IndexOf("<document-selection>\n", StringComparison.Ordinal) + "<document-selection>\n".Length;
        var end = source.IndexOf("\n</document-selection>", start, StringComparison.Ordinal);
        var normalized = JsonNode.Parse(source[start..end])!.AsObject();
        Assert.Equal("object", normalized["scope"]!.GetValue<string>());
        Assert.Equal(objectKind, normalized["objectKind"]!.GetValue<string>());
        Assert.Equal("object-1", normalized["objectId"]!.GetValue<string>());
        Assert.Equal(320d, normalized["anchor"]!["width"]!.GetValue<double>());
        Assert.Null(normalized["range"]);
        Assert.DoesNotContain("PRIVATE_", request.ToJsonString());
        Assert.DoesNotContain("A100:B200", request.ToJsonString());
        if (objectKind == "image") Assert.NotNull(normalized["contentAvailability"]);
        else Assert.Equal("CAPTURED_OBJECT_DESCRIPTION", normalized["text"]!.GetValue<string>());
    }
    private static JsonObject Selection()=>new(){["documentId"]="doc",["kind"]="docs",["revision"]=3,["draftGeneration"]=4,["text"]="The selected passage.",["ranges"]=new JsonArray(new JsonObject{["startParagraph"]=1,["startOffset"]=0,["endParagraph"]=1,["endOffset"]=21})};
    private static JsonObject Snapshot()=>new(){["id"]="doc",["kind"]="docs",["title"]="Report",["revision"]=3,["text"]="PRIVATE_FULL_DOCUMENT",["structure"]=new JsonObject{["paragraphs"]="PRIVATE_STRUCTURE"}};
}
