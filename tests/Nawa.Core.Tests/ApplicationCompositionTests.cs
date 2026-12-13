using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core;
using Nawa.Core.Contracts;

namespace Nawa.Tests;

public sealed class ApplicationCompositionTests
{
    [Fact]
    public async Task IndependentCompositionConnectsExtractionKnowledgeEventsAndNativeDialogs()
    {
        using var scope = new AgentTestScope(); var native = new CompositionNativeHost(); var secrets = new CompositionSecrets();
        var environment = EnvironmentFor(scope); CompositionDocuments? documents = null;
        await using var app = await NawaApplication.CreateAsync(environment,native,secrets,context => documents = new(context));
        var info = (await app.InvokeAsync("system.info"))!.AsObject();
        Assert.Equal("Microsoft.Copilot.SDK 2.0.12",info["agentRuntime"]!.GetValue<string>()); Assert.Equal("C#",info["documentRuntime"]!.GetValue<string>());
        Assert.Equal("SDK-pinned Copilot runtime", Assert.Single(info["externalRuntimes"]!.AsArray())!.GetValue<string>());
        Assert.Equal("Microsoft.Mxc.Sdk 1.2.0", info["containmentSdk"]!.GetValue<string>()); Assert.True(info["desktop"]!.GetValue<bool>());
        var changed = AgentsTests.WaitFor(app.Events,"settings.changed");
        await app.InvokeAsync("settings.update",new JsonObject { ["language"] = "ar" }); Assert.Equal("ar",(await changed)["language"]!.GetValue<string>());
        var root = Path.Combine(scope.Directory,"workspace"); Directory.CreateDirectory(root);
        var file = Path.Combine(root,"sample.docx"); await File.WriteAllTextAsync(file,"fixture bytes; the registered C# module provides extraction");
        documents!.Text = "A uniquelyworded searchable snapshot from the registered document module.";
        var workspace = await app.InvokeAsync("workspaces.add",new JsonObject { ["path"] = root });
        var id = workspace!["id"]!.GetValue<string>(); var indexed = AgentsTests.WaitFor(app.Events,"knowledge.complete");
        await app.InvokeAsync("knowledge.index",new JsonObject { ["workspaceId"] = id }); Assert.Equal("completed",(await indexed)["status"]!.GetValue<string>());
        var search = (await app.InvokeAsync("knowledge.search",new JsonObject { ["query"] = "uniquelyworded",["workspaceId"] = id }))!.AsArray();
        Assert.Single(search); Assert.Contains(documents.Calls,x => x.Method == "documents.extract" && x.Args["path"]!.GetValue<string>() == file);
        await app.InvokeAsync("documents.open",new JsonObject { ["path"] = file }); Assert.Single((await app.InvokeAsync("files.recents"))!.AsArray());
        await app.InvokeAsync("dialogs.folder"); Assert.Equal("dialog.open",native.LastOperation); Assert.Equal("openDirectory",native.LastArgs!["properties"]![0]!.GetValue<string>());
        var printReceipt = await app.InvokeAsync("documents.print",new JsonObject { ["documentId"] = "document-1", ["expectedRevision"] = documents.Revision });
        var printCall = Assert.Single(documents.Calls,x => x.Method == "documents.print");
        Assert.Equal("document-1",printCall.Args["documentId"]!.GetValue<string>());
        Assert.Equal(documents.Revision,printCall.Args["expectedRevision"]!.GetValue<int>());
        Assert.Equal("document.print",native.LastOperation);
        Assert.True(JsonNode.DeepEquals(documents.PreparedPrint,native.LastArgs));
        Assert.True(JsonNode.DeepEquals(native.PrintReceipt,printReceipt));
    }

    [Fact]
    public async Task FileChatCapturesCurrentEditorSnapshotsAndUsesConfiguredSkillsAndModel()
    {
        using var scope = new AgentTestScope(); var native = new CompositionNativeHost(); CompositionDocuments? documents = null;
        await using var server = new AgentTestServer((_,_) => AgentTestServer.SseText("I read the current document."));
        await using var app = await NawaApplication.CreateAsync(EnvironmentFor(scope),native,new CompositionSecrets(),context => documents = new(context));
        await app.InvokeAsync("models.save",new JsonObject { ["id"] = "embedding-only",["baseUrl"] = server.Url,["model"] = "embedding-fixture",["capabilities"] = new JsonArray("embedding") });
        await AgentsTests.AddModel(app.Agents,server.Url);
        var skillPath = Path.Combine(scope.Directory,"SKILL.md"); await File.WriteAllTextAsync(skillPath,"# Review instructions\nUse the phrase ORCHID-REVIEW for this installed skill.");
        var skill = await app.InvokeAsync("skills.install",new JsonObject { ["path"] = skillPath });
        await app.InvokeAsync("settings.update",new JsonObject { ["systemPrompt"] = "CUSTOM-INSTRUCTIONS",["defaultModelId"] = "test" });
        var file = Path.Combine(scope.Directory,"draft.docx"); await File.WriteAllTextAsync(file,"stale disk text");
        documents!.Path = file; documents.Text = "first unsaved revision"; documents.Revision = 3;
        var completed = AgentsTests.WaitFor(app.Events,"chat.completed");
        var started = await app.InvokeAsync("chat.send",new JsonObject { ["message"] = "Review this draft",["mode"] = "file",["filePath"] = file,["documentId"] = "document-1", ["options"] = new JsonObject { ["skillIds"] = new JsonArray(skill!["id"]!.DeepClone()) } });
        Assert.Equal("completed",(await completed)["status"]!.GetValue<string>());
        var request = server.Requests.Single(); Assert.Equal("fixture",request["model"]!.GetValue<string>());
        Assert.DoesNotContain(request["tools"]!.AsArray(),tool => tool?["function"]?["name"]?.GetValue<string>() == "print_document");
        var messages = request["messages"]!.AsArray(); var system = messages[0]!["content"]!.GetValue<string>();
        Assert.Contains("CUSTOM-INSTRUCTIONS",system); Assert.Contains("ORCHID-REVIEW",system); Assert.Contains("document-1",system);
        Assert.Contains("first unsaved revision",messages[1]!["content"]!.ToJsonString()); Assert.DoesNotContain("stale disk text",request.ToJsonString());
        var conversationId = started!["conversationId"]!.GetValue<string>(); var history = (await app.InvokeAsync("conversations.get",new JsonObject { ["id"] = conversationId }))!;
        Assert.Equal("file",history["mode"]!.GetValue<string>()); Assert.Equal(file,history["metadata"]!["filePath"]!.GetValue<string>());
        Assert.Equal(3,history["messages"]![0]!["metadata"]!["documentRevision"]!.GetValue<long>());
        documents.Text = "second unsaved revision"; documents.Revision = 4;
        var again = AgentsTests.WaitFor(app.Events,"chat.completed");
        await app.InvokeAsync("chat.send",new JsonObject { ["conversationId"] = conversationId,["message"] = "Review my new edit",["mode"] = "file",["documentId"] = "document-1" }); await again;
        Assert.Contains("second unsaved revision",server.Requests.Last()["messages"]!.AsArray().Last()!["content"]!.ToJsonString());
        Assert.Equal(2,documents.Calls.Count(x => x.Method == "documents.read"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.InvokeAsync("chat.send",new JsonObject { ["message"] = "Must fail before requesting",["modelId"] = "embedding-only" }));
        Assert.Equal(2,server.Requests.Count);
    }

    [Fact]
    public async Task ShutdownCancelsPendingActionsAndDisposesOwnedDocumentsOnlyOnce()
    {
        using var scope = new AgentTestScope(); var native = new CompositionNativeHost(); var secrets = new CompositionSecrets(); CompositionDocuments? documents = null;
        var target = Path.Combine(scope.Directory,"never-written.txt");
        await using var server = new AgentTestServer((_,_) => AgentTestServer.SseTool("write_file",new JsonObject { ["path"] = target,["content"] = "must not run" }));
        var app = await NawaApplication.CreateAsync(EnvironmentFor(scope),native,secrets,context => documents = new(context));
        await AgentsTests.AddModel(app.Agents,server.Url); var pending = AgentsTests.WaitFor(app.Events,"approval.requested"); var finished = AgentsTests.WaitFor(app.Events,"chat.completed");
        await app.InvokeAsync("chat.send",new JsonObject { ["message"] = "Create a file" }); await pending;
        await app.DisposeAsync(); await app.DisposeAsync(); Assert.Equal("cancelled",(await finished)["status"]!.GetValue<string>());
        Assert.False(File.Exists(target)); Assert.Equal(1,documents!.Disposals); Assert.Equal(0,native.Disposals); Assert.Equal(0,secrets.Disposals);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => app.InvokeAsync("settings.get"));
    }

    [Fact]
    public async Task InvalidProfileIsPreservedAndPartiallyCreatedServicesAreClosed()
    {
        using var scope = new AgentTestScope(); var environment = EnvironmentFor(scope); Directory.CreateDirectory(environment.DataDirectory);
        var settings = Path.Combine(environment.DataDirectory,"settings.json"); const string broken = "{ invalid settings - keep for recovery";
        await File.WriteAllTextAsync(settings,broken); CompositionDocuments? documents = null;
        await Assert.ThrowsAnyAsync<JsonException>(() => NawaApplication.CreateAsync(environment,new CompositionNativeHost(),new CompositionSecrets(),context => documents = new(context)));
        Assert.Equal(broken,await File.ReadAllTextAsync(settings)); Assert.Equal(1,documents!.Disposals);
    }

    [Theory]
    [InlineData("en","Getting started")]
    [InlineData("ja","はじめに")]
    [InlineData("ar","البدء")]
    public async Task GuideUsesOnlyPackagedIndependentContent(string language,string title)
    {
        using var scope = new AgentTestScope(); var environment = EnvironmentFor(scope); var folder = Path.Combine(environment.AssetsDirectory,"Guide"); Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder,$"getting-started.{language}.md"),"# " + title + "\n\nIndependent native guide.");
        await using var app = await NawaApplication.CreateAsync(environment,new CompositionNativeHost(),new CompositionSecrets(),context => new CompositionDocuments(context));
        var topics = (await app.InvokeAsync("guide.topics",new JsonObject { ["language"] = language }))!.AsArray(); Assert.Single(topics);
        Assert.Equal(title,topics[0]!["title"]!.GetValue<string>());
        var topic = await app.InvokeAsync("guide.get",new JsonObject { ["topic"] = "getting-started",["language"] = language }); Assert.Equal(language,topic!["language"]!.GetValue<string>());
        await Assert.ThrowsAsync<ArgumentException>(() => app.InvokeAsync("guide.get",new JsonObject { ["topic"] = "../settings",["language"] = language }));
    }

    private static NawaEnvironment EnvironmentFor(AgentTestScope scope) => new(Path.Combine(scope.Directory,"profile"),Path.Combine(scope.Directory,"installation"),Path.Combine(scope.Directory,"assets"));
}

internal sealed class CompositionDocuments(NawaModuleContext context) : INawaModule,IAsyncDisposable
{
    public int Disposals { get; private set; }
    public string Text { get; set; } = "Current document text";
    public string? Path { get; set; }
    public int Revision { get; set; } = 1;
    // This fixture checks the composition boundary, not PDF rendering. The real
    // module's PDF content and print receipts are covered in DocumentPrintTests.
    public JsonObject PreparedPrint { get; } = new() { ["id"] = "document-1", ["kind"] = "pdf", ["mime"] = "application/pdf", ["base64"] = "Y29tcG9zaXRpb24tZml4dHVyZQ==" };
    public ConcurrentQueue<(string Method,JsonObject Args)> Calls { get; } = new();
    public bool CanHandle(string method) => method.StartsWith("documents.",StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method,JsonObject args,CancellationToken ct = default)
    {
        Calls.Enqueue((method,(JsonObject)args.DeepClone()));
        if (method == "documents.print") return await context.NativeHost.InvokeAsync("document.print",(JsonObject)PreparedPrint.DeepClone(),ct);
        if (method == "documents.open") await context.Workspace.RecordRecentAsync(args["path"]!.GetValue<string>(),ct);
        return new JsonObject { ["id"] = "document-1",["path"] = Path ?? args["path"]?.GetValue<string>(),["title"] = "Fixture document",["kind"] = "docs",["revision"] = Revision,["dirty"] = true,["text"] = Text,["structure"] = new JsonArray(new JsonObject { ["text"] = Text }),["warnings"] = new JsonArray() };
    }
    public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
}

internal sealed class CompositionNativeHost : INativeHost,IDisposable
{
    public bool IsDesktop => true;
    public int Disposals { get; private set; }
    public string? LastOperation { get; private set; }
    public JsonObject? LastArgs { get; private set; }
    public JsonObject PrintReceipt { get; } = new() { ["submitted"] = true, ["cancelled"] = false, ["jobId"] = "composition-print-job", ["pages"] = 1 };
    public Task<JsonNode?> InvokeAsync(string operation,JsonObject args,CancellationToken ct = default)
    { LastOperation = operation; LastArgs = (JsonObject)args.DeepClone(); return Task.FromResult<JsonNode?>(operation == "document.print" ? PrintReceipt.DeepClone() : new JsonObject { ["ok"] = true }); }
    public void Dispose() => Disposals++;
}

internal sealed class CompositionSecrets : ISecretStore,IDisposable
{
    private readonly AgentTestSecrets secrets = new();
    public int Disposals { get; private set; }
    public Task<string?> GetAsync(string key,CancellationToken ct = default) => secrets.GetAsync(key,ct);
    public Task SetAsync(string key,string value,CancellationToken ct = default) => secrets.SetAsync(key,value,ct);
    public Task RemoveAsync(string key,CancellationToken ct = default) => secrets.RemoveAsync(key,ct);
    public void Dispose() => Disposals++;
}
