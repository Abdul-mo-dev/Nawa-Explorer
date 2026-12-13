using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Agents;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class AgentsTests
{
    [Fact]
    public async Task StreamsAndResumesARealSqliteConversation()
    {
        await using var server = new AgentTestServer((_,index) => AgentTestServer.SseText(index == 1 ? "Hello " : "Resumed ", index == 1 ? "world" : "conversation"));
        using var scope = new AgentTestScope(); var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),store,events);
        module.HostInvoke = (_,_,_) => Task.FromResult<JsonNode?>(new JsonObject());
        await AddModel(module,server.Url);
        var deltas = new ConcurrentQueue<string>(); var errors = new ConcurrentQueue<string>();
        events.Published += item => { if(item.Type == "chat.delta") deltas.Enqueue(item.Data!["text"]!.GetValue<string>()); if(item.Type == "chat.error") errors.Enqueue(item.Data!.ToJsonString()); };
        var finished = WaitFor(events,"chat.completed");
        var first = await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Hello" });
        var completion = await finished;
        Assert.True(completion["status"]!.GetValue<string>() == "completed", completion.ToJsonString() + string.Join("\n",errors));
        Assert.Equal("Hello world",string.Concat(deltas));
        var conversationId = first!["conversationId"]!.GetValue<string>();
        var saved = await store.GetAsync(conversationId); Assert.Equal(2,((JsonArray)saved!["messages"]!).Count);
        var resumed = WaitFor(events,"chat.completed");
        var attachment = Path.Combine(scope.Directory, "new-context.txt"); await File.WriteAllTextAsync(attachment, "Additional selected context");
        await module.InvokeAsync("chat.send",new JsonObject { ["conversationId"] = conversationId,["message"] = "Continue", ["attachments"] = new JsonArray(new JsonObject { ["path"] = attachment }) });
        await resumed;
        Assert.Equal(2,server.Requests.Count);
        var context = (JsonArray)server.Requests.Last()["messages"]!;
        Assert.Contains(context,x => x?["role"]?.GetValue<string>() == "assistant" && x?["content"]?.GetValue<string>() == "Hello world");
        Assert.Equal(4,((JsonArray)(await store.GetAsync(conversationId))!["messages"]!).Count);
    }

    [Fact]
    public async Task ADeclinedWriteNeverRunsAndTheToolDecisionIsPersisted()
    {
        using var scope = new AgentTestScope(); var path = Path.Combine(scope.Directory,"denied.txt");
        await using var server = new AgentTestServer((_,index) => index == 1 ? AgentTestServer.SseTool("write_file",new JsonObject { ["path"] = path,["content"] = "must not exist" }) : AgentTestServer.SseText("The write was denied."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),store,events); await AddModel(module,server.Url);
        var approval = WaitFor(events,"approval.requested"); var finished = WaitFor(events,"chat.completed");
        var started = await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Write the file" });
        var pending = await approval; Assert.False(File.Exists(path));
        await module.InvokeAsync("approvals.decide",new JsonObject { ["id"] = pending["id"]!.GetValue<string>(),["approved"] = false });
        await finished; Assert.False(File.Exists(path));
        var history = (JsonArray)(await store.GetAsync(started!["conversationId"]!.GetValue<string>()))!["messages"]!;
        Assert.Contains(history,x => x?["role"]?.GetValue<string>() == "tool" && x?["metadata"]?["status"]?.GetValue<string>() == "denied");
        Assert.Contains((JsonArray)server.Requests.Last()["messages"]!,x => x?["role"]?.GetValue<string>() == "tool" && x?["content"]?.GetValue<string>().Contains("denied",StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task ApprovalExecutesOnlyTheCapturedArgumentsAndRejectsLateDecisions()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus(); var approvals = new ApprovalService(scope.Environment,events);
        var args = new JsonObject { ["path"] = "approved.txt",["content"] = "reviewed" };
        var published = WaitFor(events,"approval.requested"); var pending = approvals.RequireAsync("run","conversation","write_file",args,"Review",CancellationToken.None);
        var request = await published; args["content"] = "changed after review";
        var id = request["id"]!.GetValue<string>(); await approvals.DecideAsync(id,true);
        Assert.Equal("reviewed",(await pending)["content"]!.GetValue<string>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => approvals.DecideAsync(id,true));
        var audit = await approvals.ListAsync(true); Assert.Equal("approved",audit.Single()!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task CancellationInvalidatesPendingApproval()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus(); var approvals = new ApprovalService(scope.Environment,events); using var cancel = new CancellationTokenSource();
        var published = WaitFor(events,"approval.requested"); var pending = approvals.RequireAsync("run",null,"run_command",new JsonObject { ["command"] = "echo never" },"Review",cancel.Token);
        var request = await published; cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<InvalidOperationException>(() => approvals.DecideAsync(request["id"]!.GetValue<string>(),true));
        Assert.Empty(await approvals.ListAsync());
    }

    [Fact]
    public async Task RetrySaveStoresTheCompletedWriteWithoutRunningItAgain()
    {
        using var scope = new AgentTestScope(); var path = Path.Combine(scope.Directory,"written.txt");
        await using var server = new AgentTestServer((_,_) => AgentTestServer.SseTool("write_file",new JsonObject { ["path"] = path,["content"] = "one execution" }));
        var events = new NawaEventBus(); var store = new AgentFailingStore(new ConversationStore(scope.Environment));
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),store,events); await AddModel(module,server.Url);
        var approval = WaitFor(events,"approval.requested"); var finished = WaitFor(events,"chat.completed");
        var started = await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Write a file" });
        var request = await approval; await module.InvokeAsync("approvals.decide",new JsonObject { ["id"] = request["id"]!.GetValue<string>(),["approved"] = true });
        var completed = await finished; Assert.Equal("save-failed",completed["status"]!.GetValue<string>()); Assert.Equal("one execution",await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(path,"changed by the user after execution");
        var result = await module.InvokeAsync("chat.retrySave",new JsonObject { ["runId"] = started!["runId"]!.GetValue<string>() });
        Assert.Equal(1,result!["saved"]!.GetValue<int>());
        Assert.Equal("changed by the user after execution",await File.ReadAllTextAsync(path)); Assert.Single(server.Requests);
        var again = await module.InvokeAsync("chat.retrySave",new JsonObject { ["runId"] = started["runId"]!.GetValue<string>() }); Assert.Equal(0,again!["saved"]!.GetValue<int>());
    }

    [Fact]
    public async Task ImageAttachmentsRequireVisionAndSendActualImageData()
    {
        using var scope = new AgentTestScope(); var file = Path.Combine(scope.Directory,"pixel.png");
        await File.WriteAllBytesAsync(file,Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a3S8AAAAASUVORK5CYII="));
        await using var server = new AgentTestServer((_,_) => AgentTestServer.SseText("Image received."));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),store,events); await AddModel(module,server.Url);
        var input = new JsonObject { ["message"] = "Describe it",["attachments"] = new JsonArray(new JsonObject { ["path"] = file }) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => module.InvokeAsync("chat.send",input));
        await module.InvokeAsync("models.save",new JsonObject { ["id"] = "test",["name"] = "Vision test",["baseUrl"] = server.Url,["model"] = "fixture",["capabilities"] = new JsonArray("chat","tools","vision") });
        var finished = WaitFor(events,"chat.completed"); await module.InvokeAsync("chat.send",input); await finished;
        var image = server.Requests.Single()["messages"]!.AsArray().OfType<JsonObject>()
            .SelectMany(x => x["content"] as JsonArray ?? []).OfType<JsonObject>().Single(x => x["type"]?.GetValue<string>() == "image_url");
        Assert.StartsWith("data:image/png;base64,",image["image_url"]!["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task WorkspaceDocumentReadsAndKnowledgeSearchStayInTheSelectedWorkspace()
    {
        using var scope = new AgentTestScope(); var document = Path.Combine(scope.Directory,"report.md"); await File.WriteAllTextAsync(document,"Workspace report");
        await using var server = new AgentTestServer((_,index) => index switch
        {
            1 => AgentTestServer.SseTool("read_document",new JsonObject { ["path"] = "report.md" }),
            2 => AgentTestServer.SseTool("knowledge_search",new JsonObject { ["query"] = "report" }),
            _ => AgentTestServer.SseText("Read the selected workspace.")
        });
        var events = new NawaEventBus(); await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),new ConversationStore(scope.Environment),events);
        var calls = new ConcurrentQueue<(string Method,JsonObject Args)>();
        module.HostInvoke = (method,args,_) =>
        {
            calls.Enqueue((method,(JsonObject)args.DeepClone()));
            return Task.FromResult<JsonNode?>(method == "documents.extract" ? new JsonObject { ["text"] = "Workspace report" } : new JsonObject());
        };
        await AddModel(module,server.Url); var finished = WaitFor(events,"chat.completed");
        await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Read the report",["mode"] = "workspace",["workspacePath"] = scope.Directory,["workspaceId"] = "workspace-1" });
        var completion = await finished; Assert.True(completion["status"]!.GetValue<string>() == "completed", completion.ToJsonString());
        Assert.Equal(document,calls.Single(x => x.Method == "documents.extract").Args["path"]!.GetValue<string>());
        Assert.Equal("workspace-1",calls.Single(x => x.Method == "knowledge.search").Args["workspaceId"]!.GetValue<string>());
        Assert.Empty((JsonArray)(await module.InvokeAsync("approvals.list",new JsonObject()))!);
    }

    [Fact]
    public async Task StoppingAnApprovedShellCommandPersistsItsCancelledOutcome()
    {
        using var scope = new AgentTestScope();
        await using var server = new AgentTestServer((_,_) => AgentTestServer.SseTool("run_command",new JsonObject { ["command"] = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 30" : "sleep 30",["workingDirectory"] = scope.Directory,["timeoutSeconds"] = 60 }));
        var events = new NawaEventBus(); var store = new ConversationStore(scope.Environment);
        await using var module = new AgentModule(scope.Environment,new AgentTestSecrets(),store,events); await AddModel(module,server.Url);
        var approval = WaitFor(events,"approval.requested"); var running = WaitFor(events,"chat.tool",x => x["status"]?.GetValue<string>() == "running"); var finished = WaitFor(events,"chat.completed");
        var started = await module.InvokeAsync("chat.send",new JsonObject { ["message"] = "Run a command" });
        var pending = await approval; await module.InvokeAsync("approvals.decide",new JsonObject { ["id"] = pending["id"]!.GetValue<string>(),["approved"] = true });
        await running; await module.InvokeAsync("chat.cancel",new JsonObject { ["runId"] = started!["runId"]!.GetValue<string>() });
        Assert.Equal("cancelled",(await finished)["status"]!.GetValue<string>());
        var messages = (JsonArray)(await store.GetAsync(started["conversationId"]!.GetValue<string>()))!["messages"]!;
        var result = Assert.Single(messages,x => x?["role"]?.GetValue<string>() == "tool"); Assert.Equal("cancelled",result!["metadata"]!["status"]!.GetValue<string>());
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CancellationCompletionWaitsForTheToolReceiptAndPreservesSaveFailure(bool failReceipt, bool disposeWhileSaving)
    {
        using var scope = new AgentTestScope();
        await using var server = new AgentTestServer((_, _) => AgentTestServer.SseTool("run_command", new JsonObject
        { ["command"] = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 30" : "sleep 30", ["workingDirectory"] = scope.Directory, ["timeoutSeconds"] = 60 }));
        var events = new NawaEventBus(); var stored = new ConversationStore(scope.Environment); var store = new AgentGatedToolStore(stored, failReceipt);
        await using var module = new AgentModule(scope.Environment, new AgentTestSecrets(), store, events); await AddModel(module, server.Url);
        var approval = WaitFor(events, "approval.requested"); var running = WaitFor(events, "chat.tool", value => value["status"]?.GetValue<string>() == "running");
        var finished = WaitFor(events, "chat.completed");
        var prematureCompletion = false; Task? disposing = null;
        events.Published += item => { if (item.Type == "chat.completed" && !store.Released) prematureCompletion = true; };
        var started = (await module.InvokeAsync("chat.send", new JsonObject { ["message"] = "Run, then stop the approved command" }))!;
        try
        {
            var pending = await approval;
            await module.InvokeAsync("approvals.decide", new JsonObject { ["id"] = pending["id"]!.GetValue<string>(), ["approved"] = true });
            await running; await module.InvokeAsync("chat.cancel", new JsonObject { ["runId"] = started["runId"]!.GetValue<string>() });
            // This is the actual SDK callback's durable receipt, deliberately held
            // after the child is stopped. The completion event must not bypass it.
            await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(store.ReceiptTokenCanBeCancelled);
            if (disposeWhileSaving) disposing = module.DisposeAsync().AsTask();
            await Task.WhenAny(finished, Task.Delay(250));
            Assert.False(finished.IsCompleted, "chat.completed was published while the cancelled tool receipt was still blocked in storage.");
            Assert.False(disposing?.IsCompleted == true, "Shutdown disposed tool resources before their receipt completed.");
        }
        finally { store.Release(); }
        var completion = await finished;
        if (disposing is not null) await disposing;
        Assert.False(prematureCompletion);
        Assert.Equal(failReceipt ? "save-failed" : "cancelled", completion["status"]!.GetValue<string>());
        if (failReceipt)
        {
            var recovered = await module.InvokeAsync("chat.retrySave", new JsonObject { ["runId"] = started["runId"]!.GetValue<string>() });
            Assert.Equal(1, recovered!["saved"]!.GetValue<int>());
        }
        var history = (JsonArray)(await stored.GetAsync(started["conversationId"]!.GetValue<string>()))!["messages"]!;
        var receipt = Assert.Single(history, message => message?["role"]?.GetValue<string>() == "tool");
        Assert.Equal("cancelled", receipt!["metadata"]!["status"]!.GetValue<string>());
        Assert.Single(server.Requests); // Recovery persists the outcome; it never reruns the command.
    }

    internal static Task<JsonNode?> AddModel(AgentModule module,string url) => module.InvokeAsync("models.save",new JsonObject { ["id"] = "test",["name"] = "Fixture model",["baseUrl"] = url,["model"] = "fixture",["apiKey"] = "secret-never-in-model-metadata" });
    internal static async Task<JsonObject> WaitFor(NawaEventBus events,string type,Func<JsonObject,bool>? predicate = null)
    {
        var completion = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? error = null;
        void Handler(NawaEvent item)
        {
            if (item.Type == "chat.error")
            {
                error = item.Data?.ToJsonString();
                if (type is not ("chat.completed" or "chat.error")) completion.TrySetException(new InvalidOperationException(error));
            }
            if(item.Type == type && item.Data is JsonObject data && (predicate is null || predicate(data)))
            {
                var captured = (JsonObject)data.DeepClone(); if (error is not null) captured["testRuntimeError"] = error; completion.TrySetResult(captured);
            }
        }
        events.Published += Handler;
        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { events.Published -= Handler; }
    }
}

internal sealed class AgentTestScope : IDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(),"nawa-dotnet-services-" + Guid.NewGuid().ToString("N"));
    public NawaEnvironment Environment { get; }
    public AgentTestScope() { System.IO.Directory.CreateDirectory(Directory); Environment = new(Directory,Directory,Directory); }
    public void Dispose() { SqliteConnection.ClearAllPools(); try { System.IO.Directory.Delete(Directory,true); } catch(IOException) { } }
}
internal sealed class AgentTestSecrets : ISecretStore
{
    private readonly ConcurrentDictionary<string,string> values = new();
    public Task<string?> GetAsync(string key,CancellationToken ct = default) => Task.FromResult(values.TryGetValue(key,out var value) ? value : null);
    public Task SetAsync(string key,string value,CancellationToken ct = default) { values[key] = value; return Task.CompletedTask; }
    public Task RemoveAsync(string key,CancellationToken ct = default) { values.TryRemove(key,out _); return Task.CompletedTask; }
}
internal sealed class AgentGatedToolStore(IConversationStore inner, bool failReceipt) : IConversationStore
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int entered;
    public bool Released => released.Task.IsCompleted;
    public bool ReceiptTokenCanBeCancelled { get; private set; }
    public void Release() => released.TrySetResult();
    public Task<JsonArray> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
    public Task<JsonObject> CreateAsync(string title, string mode, string? workspaceId = null, CancellationToken ct = default) => inner.CreateAsync(title, mode, workspaceId, ct);
    public Task<JsonObject?> GetAsync(string id, CancellationToken ct = default) => inner.GetAsync(id, ct);
    public async Task<JsonObject> AppendAsync(string id, string role, string content, JsonNode? metadata = null, CancellationToken ct = default)
    {
        if (role == "tool" && Interlocked.Exchange(ref entered, 1) == 0)
        {
            ReceiptTokenCanBeCancelled = ct.CanBeCanceled; Entered.TrySetResult(); await released.Task;
            if (failReceipt) throw new IOException("Injected receipt outage after cancellation.");
        }
        return await inner.AppendAsync(id, role, content, metadata, ct);
    }
    public Task UpdateAsync(string id, JsonObject patch, CancellationToken ct = default) => inner.UpdateAsync(id, patch, ct);
    public Task DeleteAsync(string id, CancellationToken ct = default) => inner.DeleteAsync(id, ct);
}
internal sealed class AgentFailingStore(IConversationStore inner) : IConversationStore
{
    private bool fail = true;
    public Task<JsonArray> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
    public Task<JsonObject> CreateAsync(string title,string mode,string? workspaceId = null,CancellationToken ct = default) => inner.CreateAsync(title,mode,workspaceId,ct);
    public Task<JsonObject?> GetAsync(string id,CancellationToken ct = default) => inner.GetAsync(id,ct);
    public Task<JsonObject> AppendAsync(string id,string role,string content,JsonNode? metadata = null,CancellationToken ct = default)
    {
        if(role == "tool" && fail) { fail = false; throw new IOException("Injected persistence outage."); }
        return inner.AppendAsync(id,role,content,metadata,ct);
    }
    public Task UpdateAsync(string id,JsonObject patch,CancellationToken ct = default) => inner.UpdateAsync(id,patch,ct);
    public Task DeleteAsync(string id,CancellationToken ct = default) => inner.DeleteAsync(id,ct);
}
internal sealed class AgentTestServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback,0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<JsonObject,int,(string Body,string Mime,int Status)> respond;
    private readonly Task accepting;
    public ConcurrentQueue<JsonObject> Requests { get; } = new();
    public ConcurrentQueue<string> RequestHeaders { get; } = new();
    public string Url { get; }
    public AgentTestServer(Func<JsonObject,int,(string Body,string Mime,int Status)> respond)
    {
        this.respond = respond; listener.Start(); Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/v1"; accepting = AcceptAsync();
    }
    private async Task AcceptAsync()
    {
        try { while(!lifetime.IsCancellationRequested) { var client = await listener.AcceptTcpClientAsync(lifetime.Token); _ = ServeAsync(client); } }
        catch(OperationCanceledException) { }
    }
    private async Task ServeAsync(TcpClient client)
    {
        using(client)
        {
            try
            {
                var stream = client.GetStream(); using var headers = new MemoryStream(); var one = new byte[1];
                while(headers.Length < 65536 && await stream.ReadAsync(one,lifetime.Token) > 0)
                {
                    headers.WriteByte(one[0]); if(headers.Length >= 4 && Encoding.ASCII.GetString(headers.GetBuffer(),(int)headers.Length-4,4) == "\r\n\r\n") break;
                }
                var headerText = Encoding.ASCII.GetString(headers.ToArray());
                RequestHeaders.Enqueue(headerText);
                var lengthLine = headerText.Split("\r\n").FirstOrDefault(x => x.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase));
                var length = lengthLine is null ? 0 : int.Parse(lengthLine[(lengthLine.IndexOf(':')+1)..].Trim());
                var body = new byte[length]; await stream.ReadExactlyAsync(body,lifetime.Token);
                var request = length == 0 ? new JsonObject() : (JsonObject)JsonNode.Parse(body)!; Requests.Enqueue(request);
                var reply = respond(request,Requests.Count); var bytes = Encoding.UTF8.GetBytes(reply.Body);
                var prefix = Encoding.ASCII.GetBytes($"HTTP/1.1 {reply.Status} OK\r\nContent-Type: {reply.Mime}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(prefix,lifetime.Token); await stream.WriteAsync(bytes,lifetime.Token); await stream.FlushAsync(lifetime.Token);
            }
            catch(Exception ex) when(ex is OperationCanceledException or IOException or SocketException) { }
        }
    }
    public static (string,string,int) SseText(params string[] parts)
    {
        var text = new StringBuilder(); foreach(var part in parts) text.Append("data: ").Append(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = part } }) }.ToJsonString()).Append("\n\n");
        text.Append("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: {\"choices\":[],\"usage\":{\"total_tokens\":10}}\n\ndata: [DONE]\n\n");
        return(text.ToString(),"text/event-stream",200);
    }
    public static (string,string,int) SseTool(string name,JsonObject arguments)
    {
        var value = new JsonObject { ["id"] = "chatcmpl_fixture", ["object"] = "chat.completion.chunk", ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject { ["role"] = "assistant", ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = 0,["id"] = "call_" + Guid.NewGuid().ToString("N"),["type"] = "function",["function"] = new JsonObject { ["name"] = name,["arguments"] = arguments.ToJsonString() } }) },["finish_reason"] = "tool_calls" }) };
        return("data: " + value.ToJsonString() + "\n\ndata: [DONE]\n\n","text/event-stream",200);
    }
    public async ValueTask DisposeAsync() { lifetime.Cancel(); listener.Stop(); try { await accepting; } catch(SocketException) { } lifetime.Dispose(); }
}
