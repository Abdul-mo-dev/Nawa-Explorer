using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Knowledge;
using Nawa.Core.Storage;
using Nawa.Core.Workspace;

namespace Nawa.Tests;

public sealed class KnowledgeParityTests
{
    [Fact]
    public async Task SelectedFileRefreshRetainsOtherSourcesAndSearchRejectsChangedDeletedAndDetachedBytes()
    {
        await using var fixture = new Fixture(); var first = await fixture.File("one.txt", "nebula one"); var second = await fixture.File("two.txt", "nebula two");
        await fixture.Index(); await File.WriteAllTextAsync(first, "nebula revised");
        Assert.Single(await fixture.Search("nebula")); Assert.Equal("changed", (await fixture.Status(first))["status"]!.GetValue<string>());
        await fixture.Index(first); Assert.Equal(2, (await fixture.Search("nebula")).Count);
        File.Delete(second); Assert.Single(await fixture.Search("nebula")); Assert.Equal("unavailable", (await fixture.Status(second))["status"]!.GetValue<string>());
        await fixture.Workspace.InvokeAsync("workspaces.remove", new() { ["id"] = fixture.Id }); Assert.Empty(await fixture.Search("nebula"));
        Assert.Equal("detached", (await fixture.Status(first))["status"]!.GetValue<string>());
    }
    [Fact]
    public async Task FullSelectionIsValidatedBeforeAnyIndexingAndDirectoriesAreNotExpanded()
    {
        await using var fixture = new Fixture(); var file = await fixture.File("allowed.txt", "authorized source"); var outside = Path.Combine(fixture.Scope.Directory, "outside.txt"); await File.WriteAllTextAsync(outside, "outside");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.InvokeAsync("knowledge.index", new() { ["workspaceId"] = fixture.Id, ["paths"] = new JsonArray(file, outside) }));
        Assert.Empty((JsonArray)(await fixture.Service.InvokeAsync("knowledge.jobs", new()))!);
        Assert.Empty((JsonArray)(await fixture.Service.InvokeAsync("knowledge.status", new()))!);
        await Assert.ThrowsAsync<FileNotFoundException>(() => fixture.Service.InvokeAsync("knowledge.index", new() { ["workspaceId"] = fixture.Id, ["paths"] = new JsonArray(fixture.Root) }));
    }
    [Fact]
    public async Task SymlinkEscapesAndRedirectedIndexedFilesCannotBecomeEvidence()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var fixture = new Fixture(); var file = await fixture.File("source.txt", "local approved nebula"); var outside = Path.Combine(fixture.Scope.Directory, "outside.txt"); await File.WriteAllTextAsync(outside, "local approved nebula"); await fixture.Index();
        File.Delete(file); File.CreateSymbolicLink(file, outside);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.InvokeAsync("knowledge.index", new() { ["workspaceId"] = fixture.Id, ["paths"] = new JsonArray(file) }));
        Assert.Empty(await fixture.Search("nebula")); Assert.Equal("detached", (await fixture.Status(file))["status"]!.GetValue<string>());
    }
    [Fact]
    public async Task ExtractedPageAndOcrMetadataSurviveIndexSearchReadAndVerification()
    {
        await using var fixture = new Fixture(); var file = await fixture.File("scan.pdf", "fixture bytes");
        fixture.Service.HostInvoke = (method, args, _) =>
        {
            Assert.Equal("documents.extract", method); Assert.Equal("ja", args["language"]!.GetValue<string>());
            return Task.FromResult<JsonNode?>(JsonNode.Parse("""{"text":"Invoice nebula","blocks":[{"text":"Invoice nebula","page":3,"type":"ocr","confidence":null,"language":"ja","provider":"windows-media-ocr"}],"metadata":{"title":"Scanned invoice","format":"pdf","partial":true,"warnings":["One page was not readable."]}}"""));
        };
        await fixture.Service.InvokeAsync("knowledge.configure", new() { ["ocrLanguage"] = "ja" }); await fixture.Index(file);
        var hit = Assert.Single(await fixture.Search("nebula"))!; Assert.Equal(3, hit["citation"]!["pageNumber"]!.GetValue<int>()); Assert.Equal("ocr", hit["citation"]!["type"]!.GetValue<string>()); Assert.True(hit["partial"]!.GetValue<bool>()); Assert.Single(hit["warnings"]!.AsArray());
        Assert.Equal("ja", hit["citation"]!["language"]!.GetValue<string>()); Assert.Equal("windows-media-ocr", hit["citation"]!["provider"]!.GetValue<string>()); Assert.Null(hit["citation"]!["confidence"]);
        var read = await fixture.Service.InvokeAsync("knowledge.read", new() { ["workspaceId"] = fixture.Id, ["path"] = file, ["sourceHash"] = hit["sourceHash"]!.DeepClone() }); Assert.Equal(3, read!["chunks"]![0]!["citation"]!["pageNumber"]!.GetValue<int>());
        var evidence = new JsonObject { ["workspaceId"] = fixture.Id, ["path"] = file, ["sourceHash"] = hit["sourceHash"]!.DeepClone(), ["profile"] = hit["profile"]!.DeepClone() };
        var verified = (JsonArray)(await fixture.Service.InvokeAsync("knowledge.verify", new() { ["sources"] = new JsonArray(evidence) }))!; Assert.True(verified[0]!["verified"]!.GetValue<bool>());
        await File.WriteAllTextAsync(file, "different"); var changed = (JsonArray)(await fixture.Service.InvokeAsync("knowledge.verify", new() { ["sources"] = new JsonArray(evidence.DeepClone()) }))!; Assert.False(changed[0]!["verified"]!.GetValue<bool>());
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.InvokeAsync("knowledge.read", new() { ["workspaceId"] = fixture.Id, ["path"] = file, ["sourceHash"] = hit["sourceHash"]!.DeepClone() }));
    }
    [Fact]
    public async Task KnowledgeOcrConfigurationAcceptsWindowsTagsAndRejectsCombinedLanguagesWithoutChangingSavedSelection()
    {
        await using var fixture = new Fixture();
        await fixture.Service.InvokeAsync("knowledge.configure", new() { ["ocrLanguage"] = "en-US" });
        var initial = await fixture.Service.InvokeAsync("knowledge.settings", new()); Assert.Equal("en-US", initial!["ocrLanguage"]!.GetValue<string>());
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.InvokeAsync("knowledge.configure", new() { ["ocrLanguage"] = "eng+jpn" }));
        var unchanged = await fixture.Service.InvokeAsync("knowledge.settings", new()); Assert.Equal("en-US", unchanged!["ocrLanguage"]!.GetValue<string>());
        await fixture.Service.InvokeAsync("knowledge.configure", new() { ["ocrLanguage"] = "auto" });
        var automatic = await fixture.Service.InvokeAsync("knowledge.settings", new()); Assert.Equal("auto", automatic!["ocrLanguage"]!.GetValue<string>());
    }
    [Fact]
    public async Task SourceSnapshotChangingDuringEmbeddingDoesNotPublishAnIndex()
    {
        await using var fixture = new Fixture(); var file = await fixture.File("source.txt", "nebula before"); await fixture.Settings.InvokeAsync("settings.update", new() { ["embeddingModelId"] = "fixture" });
        var calls = 0; fixture.Service.HostInvoke = async (_, args, _) => { if (++calls > 1) await File.WriteAllTextAsync(file, "changed during embedding"); return new JsonObject { ["profile"] = "same", ["vectors"] = new JsonArray(args["input"]!.AsArray().Select(_ => (JsonNode?)new JsonArray(1, 0)).ToArray()) }; };
        await fixture.Index(file); Assert.Equal("failed", (await fixture.Status(file))["status"]!.GetValue<string>());
    }
    [Fact]
    public async Task KeywordFallbackUsesVerifiedSourceTextWhenEmbeddingServiceIsUnavailable()
    {
        await using var fixture = new Fixture(); var file = await fixture.File("source.txt", "nebula verified fallback");
        await fixture.Settings.InvokeAsync("settings.update", new() { ["embeddingModelId"] = "fixture" });
        fixture.Service.HostInvoke = (_, args, _) => Task.FromResult<JsonNode?>(new JsonObject { ["profile"] = "version-a", ["vectors"] = new JsonArray(args["input"]!.AsArray().Select(_ => (JsonNode?)new JsonArray(1, 0)).ToArray()) });
        await fixture.Index(file); fixture.Service.HostInvoke = (_, _, _) => throw new HttpRequestException("The model service is offline.");
        var hit = Assert.Single(await fixture.Search("nebula"))!; Assert.Equal("keyword", hit["retrieval"]!.GetValue<string>());
        Assert.Contains(hit["warnings"]!.AsArray(), item => item!.GetValue<string>().Contains("Semantic retrieval was unavailable", StringComparison.Ordinal));
        await File.WriteAllTextAsync(file, "Changed source"); Assert.Empty(await fixture.Search("nebula"));
    }
    [Fact]
    public async Task NeighborContextPreservesPrimaryHitCountAndDoesNotCrossPdfPages()
    {
        await using var fixture = new Fixture(); var file = await fixture.File("pages.pdf", "fixture bytes");
        await fixture.Settings.InvokeAsync("settings.update", new() { ["chunkSize"] = 200, ["chunkOverlap"] = 0 });
        fixture.Service.HostInvoke = (_, _, _) => Task.FromResult<JsonNode?>(new JsonObject { ["blocks"] = new JsonArray(new JsonObject { ["text"] = new string('a', 200) + "needle " + new string('b', 193), ["page"] = 1 }, new JsonObject { ["text"] = "Unrelated next page", ["page"] = 2 }) });
        await fixture.Index(file); var hit = Assert.Single(await fixture.Search("needle"))!;
        var neighbor = Assert.Single(hit["neighbors"]!.AsArray())!; Assert.Equal(1, neighbor["citation"]!["pageNumber"]!.GetValue<int>()); Assert.Equal(0, neighbor["chunkIndex"]!.GetValue<int>());
        Assert.DoesNotContain("Unrelated", neighbor["text"]!.GetValue<string>());
    }
    [Fact]
    public async Task MyAgentReceivesOnlyPinnedSelectedDocumentsAndCredentialsStayBoundToEndpoint()
    {
        var handler = new MyAgentFixture(); await using var fixture = new Fixture(handler); handler.Root = fixture.Root; var path = await fixture.File("source.txt", "nebula service evidence"); handler.Hash = Hash(await File.ReadAllBytesAsync(path));
        await fixture.Service.InvokeAsync("knowledge.configure", new() { ["backend"] = "myagent", ["apiKey"] = "fixture-private-key" });
        await fixture.Index(path); var hit = Assert.Single(await fixture.Search("nebula", path))!; Assert.Equal("doc-selected", hit["documentId"]!.GetValue<string>()); Assert.Equal("revision-a", hit["indexRevision"]!.GetValue<string>());
        Assert.Equal(new[] { "doc-selected" }, handler.LastSearch!["documentIds"]!.AsArray().Select(x => x!.GetValue<string>())); Assert.All(handler.Keys, key => Assert.Equal("fixture-private-key", key));
        var config = await File.ReadAllTextAsync(Path.Combine(fixture.Scope.Directory, "knowledge-settings.json")); Assert.DoesNotContain("fixture-private-key", config); Assert.False((await fixture.Service.InvokeAsync("knowledge.settings", new()))!.AsObject().ContainsKey("apiKey"));
        await fixture.Service.InvokeAsync("knowledge.configure", new() { ["serverUrl"] = "http://localhost:5190" }); Assert.False((await fixture.Service.InvokeAsync("knowledge.settings", new()))!["hasKey"]!.GetValue<bool>());
        await fixture.Service.InvokeAsync("knowledge.test", new()); Assert.Null(handler.Keys.Last());
    }
    [Fact]
    public async Task MyAgentNeverUsesUnrestrictedEmptySearchAndRejectsWrongSourceRevision()
    {
        var handler = new MyAgentFixture(); await using var fixture = new Fixture(handler); handler.Root = fixture.Root; await fixture.Service.InvokeAsync("knowledge.configure", new() { ["backend"] = "myagent" });
        Assert.Empty(await fixture.Search("nebula")); Assert.Null(handler.LastSearch);
        var path = await fixture.File("source.txt", "nebula"); handler.Hash = Hash(await File.ReadAllBytesAsync(path)); await fixture.Index(path); handler.MismatchedHit = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Search("nebula", path));
        handler.MismatchedHit = false; handler.Revision = "revision-b";
        await Assert.ThrowsAsync<IOException>(() => fixture.Search("nebula", path));
    }
    [Fact]
    public async Task MyAgentAdjacentContextKeepsExactSelectedSourceRevision()
    {
        var handler = new MyAgentFixture { IncludeNeighbor = true }; await using var fixture = new Fixture(handler); handler.Root = fixture.Root;
        var path = await fixture.File("source.txt", "nebula context"); handler.Hash = Hash(await File.ReadAllBytesAsync(path));
        await fixture.Service.InvokeAsync("knowledge.configure", new() { ["backend"] = "myagent" }); await fixture.Index(path);
        var hit = Assert.Single(await fixture.Search("nebula", path))!; Assert.Equal("Additional same-page context", Assert.Single(hit["neighbors"]!.AsArray())!["text"]!.GetValue<string>());
        handler.ChangedNeighborRevision = true; await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Search("nebula", path));
    }
    [Fact]
    public async Task MyAgentToolManifestAndArgumentDocumentIdsAreConfinedToSelectedFiles()
    {
        var handler = new MyAgentFixture(); await using var fixture = new Fixture(handler); handler.Root = fixture.Root; var path = await fixture.File("source.txt", "nebula"); handler.Hash = Hash(await File.ReadAllBytesAsync(path)); await fixture.Service.InvokeAsync("knowledge.configure", new() { ["backend"] = "myagent" }); await fixture.Index(path);
        var args = new JsonObject { ["workspaceId"] = fixture.Id, ["paths"] = new JsonArray(path), ["tool"] = "document_read", ["arguments"] = new JsonObject { ["documentId"] = "outside" } };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.InvokeAsync("knowledge.tools.execute", args)); Assert.Equal(0, handler.ToolCalls);
        args["arguments"] = new JsonObject { ["documentId"] = "doc-selected" }; var result = await fixture.Service.InvokeAsync("knowledge.tools.execute", args); Assert.True(result!["localSourcesVerified"]!.GetValue<bool>()); Assert.Equal(path, result["sources"]![0]!["path"]!.GetValue<string>());
        handler.BadManifest = true; await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.InvokeAsync("knowledge.tools.execute", args));
    }
    [Fact]
    public async Task RemoteServiceRequiresExplicitHttpsAndNeverAcceptsCredentialsInUrl()
    {
        await using var fixture = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.InvokeAsync("knowledge.configure", new() { ["serverUrl"] = "https://example.com" }));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.InvokeAsync("knowledge.configure", new() { ["serverUrl"] = "http://example.com", ["allowRemote"] = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.InvokeAsync("knowledge.configure", new() { ["serverUrl"] = "https://name:secret@example.com", ["allowRemote"] = true }));
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private sealed class Fixture : IAsyncDisposable
    {
        public AgentTestScope Scope { get; } = new(); public NawaEventBus Events { get; } = new(); public WorkspaceService Workspace { get; } public SettingsService Settings { get; } public KnowledgeService Service { get; } public string Root { get; } public string Id { get; }
        public Fixture(HttpMessageHandler? handler = null) { Root = Path.Combine(Scope.Directory, "workspace"); Directory.CreateDirectory(Root); Workspace = new(Scope.Environment, Events); Settings = new(Scope.Environment, Events); Service = new(Scope.Environment, Workspace, Settings, Events, new AgentTestSecrets(), handler); Id = Workspace.InvokeAsync("workspaces.add", new() { ["path"] = Root }).GetAwaiter().GetResult()!["id"]!.GetValue<string>(); }
        public async Task<string> File(string name, string content) { var path = Path.Combine(Root, name); await System.IO.File.WriteAllTextAsync(path, content); return path; }
        public async Task Index(params string[] paths) { var args = new JsonObject { ["workspaceId"] = Id }; if (paths.Length > 0) args["paths"] = new JsonArray(paths.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()); var wait = AgentsTests.WaitFor(Events, "knowledge.complete"); await Service.InvokeAsync("knowledge.index", args); var result = await wait; Assert.Equal("completed", result["status"]!.GetValue<string>()); }
        public async Task<JsonArray> Search(string query, params string[] paths) { var args = new JsonObject { ["workspaceId"] = Id, ["query"] = query }; if (paths.Length > 0) args["paths"] = new JsonArray(paths.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()); return (JsonArray)(await Service.InvokeAsync("knowledge.search", args))!; }
        public async Task<JsonObject> Status(string path) => ((JsonArray)(await Service.InvokeAsync("knowledge.status", new() { ["workspaceId"] = Id, ["paths"] = new JsonArray(path) }))!)[0]!.AsObject();
        public async ValueTask DisposeAsync() { await Service.DisposeAsync(); Scope.Dispose(); }
    }
    private sealed class MyAgentFixture : HttpMessageHandler
    {
        public string Root { get; set; } = ""; public string Hash { get; set; } = ""; public string Revision { get; set; } = "revision-a"; public bool MismatchedHit { get; set; } public bool BadManifest { get; set; } public bool IncludeNeighbor { get; set; } public bool ChangedNeighborRevision { get; set; } public int ToolCalls { get; private set; } public JsonObject? LastSearch { get; private set; } public List<string?> Keys { get; } = []; private JsonObject? admission;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Keys.Add(request.Headers.TryGetValues("X-MyAgent-Key", out var keys) ? keys.Single() : null); var route = request.RequestUri!.AbsolutePath; var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject(); JsonNode value;
            if (route.EndsWith("/roots", StringComparison.Ordinal)) value = new JsonArray(new JsonObject { ["id"] = "root", ["localPath"] = Root, ["available"] = true, ["maxFilesPerJob"] = 20, ["maxFileSizeBytes"] = 100000, ["allowedExtensions"] = new JsonArray(".txt") });
            else if (route.EndsWith("/jobs", StringComparison.Ordinal)) { admission = body; value = new JsonObject { ["jobId"] = body!["jobId"]!.DeepClone() }; }
            else if (route.Contains("/jobs/", StringComparison.Ordinal)) value = new JsonObject { ["status"] = "completed", ["files"] = new JsonArray(admission!["selections"]!.AsArray().Select(x => (JsonNode)new JsonObject { ["relativePath"] = x!.DeepClone(), ["status"] = "indexed", ["documentId"] = "doc-selected" }).ToArray()) };
            else if (route.Contains("/chunks/", StringComparison.Ordinal)) value = new JsonObject { ["documentId"] = "doc-selected", ["contentHash"] = Hash, ["indexRevision"] = ChangedNeighborRevision ? "changed" : Revision, ["chunks"] = IncludeNeighbor ? new JsonArray(new JsonObject { ["chunkId"] = "neighbor", ["chunkIndex"] = 1, ["text"] = "Additional same-page context", ["citation"] = new JsonObject { ["pageNumber"] = 2 } }) : new JsonArray() };
            else if (route.Contains("/documents/", StringComparison.Ordinal)) value = new JsonObject { ["id"] = "doc-selected", ["contentHash"] = Hash, ["indexRevision"] = Revision, ["chunkCount"] = IncludeNeighbor ? 2 : 1, ["fullyEmbedded"] = true };
            else if (route.EndsWith("/search", StringComparison.Ordinal)) { LastSearch = body; value = new JsonObject { ["results"] = new JsonArray(new JsonObject { ["documentId"] = MismatchedHit ? "outside" : "doc-selected", ["contentHash"] = Hash, ["indexRevision"] = Revision, ["chunkId"] = "chunk", ["chunkIndex"] = 0, ["text"] = "nebula service evidence", ["score"] = 0.9, ["citation"] = new JsonObject { ["pageNumber"] = 2 } }) }; }
            else if (route.EndsWith("/tools/catalog", StringComparison.Ordinal)) value = new JsonObject { ["tools"] = new JsonArray(), ["names"] = new JsonArray("document_read"), ["total"] = 1, ["sources"] = new JsonArray(), ["scopeChecked"] = false };
            else if (route.EndsWith("/tools/execute", StringComparison.Ordinal)) { ToolCalls++; var sources = body!["scope"]!["sources"]!.DeepClone(); if (BadManifest) sources![0]!["contentHash"] = new string('0', 64); value = new JsonObject { ["tool"] = body["tool"]!.DeepClone(), ["succeeded"] = true, ["content"] = "bounded document evidence", ["sources"] = sources }; }
            else throw new InvalidOperationException(route);
            return new(HttpStatusCode.OK) { Content = new StringContent(value.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
}
