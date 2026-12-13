using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Contracts;

namespace Nawa.Core.Knowledge;

public sealed partial class KnowledgeService
{
    private sealed record ServerRoot(string Id, string Path, int BatchSize, long MaximumBytes, HashSet<string> Extensions);
    private async Task<JsonNode> RequestMyAgentAsync(IndexOptions options, string route, JsonObject? body, CancellationToken ct)
    {
        var server = ValidateServer(options.ServerUrl, options.AllowRemote); using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(options.TimeoutMs);
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, server + "/api/v1/rag/" + route); request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json")); request.Headers.CacheControl = new() { NoStore = true }; request.Headers.Add("X-MyAgent-Client-Id", "nawa-rag");
        if (secrets is not null && await secrets.GetAsync(SecretId(server), ct) is { Length: > 0 } key) request.Headers.Add("X-MyAgent-Key", key);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if ((int)response.StatusCode is >= 300 and < 400) throw new HttpRequestException("MyAgent redirects are not allowed. Configure the final service URL.");
        if ((int)response.StatusCode == 401) throw new HttpRequestException("MyAgent authentication failed. Enter the service key in Knowledge settings.");
        if ((int)response.StatusCode == 403) throw new HttpRequestException("The MyAgent service key does not permit this operation.");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"MyAgent request failed (HTTP {(int)response.StatusCode}). Check the service and its document-tool API version.");
        if (response.Content.Headers.ContentLength > 8 * 1024 * 1024) throw new IOException("MyAgent response exceeds the 8 MiB limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token); using var content = new MemoryStream(); var buffer = new byte[65536]; int read;
        while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0) { if (content.Length + read > 8 * 1024 * 1024) throw new IOException("MyAgent response exceeds the 8 MiB limit."); content.Write(buffer, 0, read); }
        try { return JsonNode.Parse(content.ToArray(), documentOptions: new() { MaxDepth = 64 }) ?? throw new InvalidDataException("MyAgent returned no JSON result."); }
        catch (JsonException) { throw new InvalidDataException("MyAgent returned invalid JSON."); }
    }
    private async Task<ServerRoot[]> ServerRootsAsync(IndexOptions options, CancellationToken ct)
    {
        if (await RequestMyAgentAsync(options, "roots", null, ct) is not JsonArray { Count: <= 1000 } roots) throw new InvalidDataException("MyAgent returned an invalid shared-root list.");
        var result = new List<ServerRoot>();
        foreach (var item in roots.OfType<JsonObject>())
        {
            if (!(item["available"]?.GetValue<bool>() ?? false)) continue;
            var path = item.Text("localPath"); if (path is null || !Path.IsPathFullyQualified(path) || item["allowedExtensions"] is not JsonArray extensions) throw new InvalidDataException("MyAgent needs the Nawa shared-folder API with local paths and supported extensions.");
            var batch = item["maxFilesPerJob"]?.GetValue<int>() ?? 0; var maximum = item["maxFileSizeBytes"]?.GetValue<long>() ?? 0;
            if (batch < 1 || maximum < 1) throw new InvalidDataException("MyAgent returned invalid shared-folder limits.");
            result.Add(new(item.Required("id"), Path.GetFullPath(path), Math.Min(batch, 256), Math.Min(maximum, MaximumFileBytes), new(extensions.Select(x => "." + (x?.GetValue<string>() ?? "").TrimStart('.')), StringComparer.OrdinalIgnoreCase)));
        }
        return result.ToArray();
    }
    private async Task<JsonObject> TestMyAgentAsync(IndexOptions options, CancellationToken ct)
    {
        if (options.Backend != "myagent") return new() { ["backend"] = "native", ["available"] = true, ["message"] = "Native text indexing is available. An embedding model is optional. Windows OCR additionally requires the installed Nawa MSIX package and an installed Windows recognition language." };
        var roots = await ServerRootsAsync(options, ct); var catalog = await RequestMyAgentAsync(options, "tools/catalog", new() { ["scope"] = "server", ["namesOnly"] = true, ["offset"] = 0, ["limit"] = 100 }, ct); ValidateCatalog(catalog.AsObject(), 100, true);
        if (catalog["sources"] is not JsonArray { Count: 0 }) throw new InvalidDataException("MyAgent returned source data for metadata-only discovery.");
        return new() { ["backend"] = "myagent", ["available"] = true, ["sharedRoots"] = roots.Length, ["toolsAvailable"] = true, ["message"] = "Connected to MyAgent retrieval and document tools. Only individually scoped, source-verified documents can be queried.", ["roots"] = new JsonArray(roots.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["localPath"] = x.Path }).ToArray()) };
    }
    private async Task<JsonObject> RemoteDocumentAsync(IndexOptions options, string id, CancellationToken ct)
    {
        var value = (await RequestMyAgentAsync(options, "documents/" + Uri.EscapeDataString(id), null, ct)).AsObject();
        if (value.Text("id") != id || !Regex.IsMatch(value.Text("contentHash") ?? "", "^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant) || string.IsNullOrWhiteSpace(value.Text("indexRevision")) || value["chunkCount"]?.GetValue<int>() is not >= 0) throw new InvalidDataException("MyAgent returned an invalid document identity or source fingerprint. Update its Nawa API and reindex.");
        return value;
    }
    private async Task CheckRemoteDocumentAsync(IndexedSource source, IndexOptions options, CancellationToken ct)
    {
        if (source.Server != options.ServerUrl || source.DocumentId.Length == 0) throw new IOException("This source belongs to a different MyAgent service. Refresh its index mapping.");
        var document = await RemoteDocumentAsync(options, source.DocumentId, ct);
        if (document["fullyEmbedded"]?.GetValue<bool>() != true || !string.Equals(document.Text("contentHash"), source.Hash, StringComparison.OrdinalIgnoreCase) || document.Text("indexRevision") != source.IndexRevision) throw new IOException("The MyAgent source snapshot is incomplete or changed. Refresh the selected file.");
    }
    private async Task IndexMyAgentAsync(string jobId, string workspaceId, string root, string physicalRoot, string[] files, IndexOptions options, bool force, CancellationToken ct)
    {
        var roots = await ServerRootsAsync(options, ct); var pending = new Dictionary<ServerRoot, List<SourceFile>>(); var completed = 0;
        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var file = await InspectAsync(workspaceId, root, physicalRoot, path, null, true, ct); var serverRoot = roots.Where(x => Within(x.Path, path)).OrderByDescending(x => x.Path.Length).FirstOrDefault() ?? throw new IOException("No available MyAgent shared root contains this file.");
                if (!serverRoot.Extensions.Contains(Path.GetExtension(path)) || file.Length > serverRoot.MaximumBytes) throw new IOException("This file exceeds the shared root's supported format or size limit.");
                var previous = (await SourcesAsync(workspaceId, [path], ct)).SingleOrDefault();
                if (!force && previous is { Status: "indexed", Backend: "myagent" } && previous.Server == options.ServerUrl && previous.Hash == file.Hash && Paths.Equals(previous.PhysicalPath, file.PhysicalPath) && Paths.Equals(previous.RootPhysical, physicalRoot))
                {
                    try { await CheckRemoteDocumentAsync(previous, options, ct); Progress(path, "unchanged"); continue; }
                    catch (Exception ex) when (ex is IOException or HttpRequestException) { }
                }
                if (!pending.TryGetValue(serverRoot, out var list)) pending[serverRoot] = list = []; list.Add(file);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { await SaveFailureAsync(workspaceId, path, SafeError(ex), "myagent", ct); Progress(path, "failed"); }
        }
        foreach (var (serverRoot, group) in pending)
        foreach (var batch in group.Chunk(serverRoot.BatchSize))
        {
            string? active = null;
            try
            {
                foreach (var file in batch) if ((await InspectAsync(workspaceId, root, physicalRoot, file.Path, file.PhysicalPath, true, ct)).Hash != file.Hash) throw new IOException("A selected file changed before MyAgent admission. Retry the selection.");
                active = Guid.NewGuid().ToString(); var accepted = await RequestMyAgentAsync(options, "jobs", new() { ["jobId"] = active, ["rootId"] = serverRoot.Id, ["selections"] = new JsonArray(batch.Select(x => (JsonNode?)JsonValue.Create(Path.GetRelativePath(serverRoot.Path, x.Path).Replace(Path.DirectorySeparatorChar, '/'))).ToArray()), ["recursive"] = false }, ct);
                if (accepted["jobId"]?.GetValue<string>() != active) throw new InvalidDataException("MyAgent job identity mismatch.");
                var deadline = DateTimeOffset.UtcNow.AddMinutes(30); JsonObject result;
                while (true)
                {
                    foreach (var file in batch) await InspectAsync(workspaceId, root, physicalRoot, file.Path, file.PhysicalPath, false, ct);
                    result = (await RequestMyAgentAsync(options, "jobs/" + Uri.EscapeDataString(active), null, ct)).AsObject(); var status = result.Text("status");
                    if (status is "completed" or "completedwithfailures" or "failed" or "canceled") break;
                    if (status is not ("queued" or "running")) throw new InvalidDataException("MyAgent returned an unknown indexing job status.");
                    if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("MyAgent indexing exceeded 30 minutes. Retry a smaller selection.");
                    await Task.Delay(500, ct);
                }
                active = null; if (result["files"] is not JsonArray results) throw new InvalidDataException("MyAgent returned an invalid indexed-file list.");
                foreach (var file in batch)
                {
                    try
                    {
                        var relative = Path.GetRelativePath(serverRoot.Path, file.Path).Replace(Path.DirectorySeparatorChar, '/'); var entries = results.OfType<JsonObject>().Where(x => x.Text("relativePath")?.Replace('\\', '/') == relative).ToArray();
                        if (entries.Length != 1 || entries[0].Text("status") != "indexed") throw new IOException("MyAgent did not finish indexing this selected file.");
                        var documentId = entries[0].Required("documentId"); var document = await RemoteDocumentAsync(options, documentId, ct);
                        if (document["fullyEmbedded"]?.GetValue<bool>() != true || !string.Equals(document.Text("contentHash"), file.Hash, StringComparison.OrdinalIgnoreCase)) throw new IOException("MyAgent indexed a different or incomplete source snapshot.");
                        if ((await InspectAsync(workspaceId, root, physicalRoot, file.Path, file.PhysicalPath, true, ct)).Hash != file.Hash) throw new IOException("The source changed during MyAgent indexing.");
                        var metadata = new JsonObject { ["title"] = Path.GetFileName(file.Path), ["format"] = Path.GetExtension(file.Path).TrimStart('.'), ["partial"] = false, ["warnings"] = new JsonArray("Extraction and embedding are managed by the configured MyAgent service.") };
                        await SaveSourceAsync(new(workspaceId, file.Path, file.Hash, "myagent:" + document.Required("indexRevision"), "indexed", document["chunkCount"]!.GetValue<int>(), null, DateTimeOffset.UtcNow.ToString("O"), file.PhysicalPath, physicalRoot, metadata, "myagent", documentId, document.Required("indexRevision"), options.ServerUrl), [], [], ct); Progress(file.Path, "indexed");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { await SaveFailureAsync(workspaceId, file.Path, SafeError(ex), "myagent", ct); Progress(file.Path, "failed"); }
                }
            }
            finally
            {
                if (active is not null) { using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5)); try { await RequestMyAgentAsync(options, "jobs/" + Uri.EscapeDataString(active) + "/cancel", new(), cancel.Token); } catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { } }
            }
        }
        void Progress(string path, string status) => events.Publish("knowledge.progress", new JsonObject() { ["jobId"] = jobId, ["workspaceId"] = workspaceId, ["completed"] = ++completed, ["total"] = files.Length, ["path"] = path, ["status"] = status });
    }
    private async Task<IndexedSource[]> ReadyMyAgentSourcesAsync(string? workspaceId, string[]? paths, IndexOptions options, bool strict, CancellationToken ct)
    {
        var sources = (await SourcesAsync(workspaceId, paths, ct)).Where(x => x.Backend == "myagent" && x.Status == "indexed").ToArray();
        if (sources.Length > 100) throw new ArgumentException("Select at most 100 individual MyAgent documents for one content request."); var ready = new List<IndexedSource>();
        foreach (var source in sources) if ((await SourceStatusAsync(source, options, true, ct)).Status == "indexed") ready.Add(source);
        if (strict && (paths is null || ready.Count != paths.Length)) throw new IOException("Not all selected files have a current, verified MyAgent snapshot. Refresh them or select a ready subset.");
        return ready.ToArray();
    }
    private async Task<JsonArray> SearchMyAgentAsync(string query, string? workspaceId, string[]? paths, int limit, IndexOptions options, CancellationToken ct)
    {
        if (query.Length > 2048) throw new ArgumentException("MyAgent queries are limited to 2,048 characters.");
        var selected = await ReadyMyAgentSourcesAsync(workspaceId, paths, options, paths is not null, ct); if (selected.Length == 0) return [];
        var allowed = selected.GroupBy(x => x.DocumentId).ToDictionary(x => x.Key, x => x.First());
        // Empty documentIds means unrestricted search on MyAgent. Never issue that request.
        var response = await RequestMyAgentAsync(options, "search", new() { ["query"] = query, ["mode"] = "hybrid", ["limit"] = limit, ["documentIds"] = new JsonArray(allowed.Keys.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) }, ct);
        if (response["results"] is not JsonArray { Count: <= 50 } hits) throw new InvalidDataException("MyAgent returned an invalid search result list."); var results = new JsonArray(); var budget = 60000;
        foreach (var hit in hits.OfType<JsonObject>())
        {
            if (!allowed.TryGetValue(hit.Text("documentId") ?? "", out var source) || !string.Equals(hit.Text("contentHash"), source.Hash, StringComparison.OrdinalIgnoreCase) || hit.Text("indexRevision") != source.IndexRevision) throw new InvalidDataException("MyAgent returned an unselected or changed source.");
            var text = hit.Text("text"); var index = hit["chunkIndex"]?.GetValue<int>() ?? -1; var score = hit["score"]?.GetValue<double>() ?? double.NaN;
            if (text is null || text.Length > 64000 || index < 0 || hit.Text("chunkId") is null || hit["citation"] is not JsonObject citation || !double.IsFinite(score)) throw new InvalidDataException("MyAgent returned an invalid evidence passage.");
            if (text.Length > budget) break; budget -= text.Length;
            results.Add(new JsonObject { ["workspaceId"] = source.WorkspaceId, ["path"] = source.Path, ["text"] = text, ["chunkIndex"] = index, ["score"] = score, ["retrieval"] = "myagent", ["sourceHash"] = source.Hash, ["profile"] = source.Profile, ["documentId"] = source.DocumentId, ["indexRevision"] = source.IndexRevision, ["citationId"] = CitationId(source, index), ["citation"] = Citation(citation), ["warnings"] = new JsonArray("Evidence is from the selected, source-verified MyAgent index snapshot."), ["verifiedAt"] = DateTimeOffset.UtcNow.ToString("O") });
        }
        if (hits.Any(x => x is not JsonObject)) throw new InvalidDataException("MyAgent returned a malformed search result.");
        var used = results.OfType<JsonObject>().Select(hit => (hit.Required("documentId"), hit["chunkIndex"]!.GetValue<int>())).ToHashSet();
        foreach (var hit in results.OfType<JsonObject>().Take(2))
        {
            if (budget < 500) break;
            var source = allowed[hit.Required("documentId")]; var position = hit["chunkIndex"]!.GetValue<int>();
            var window = (await RequestMyAgentAsync(options, "documents/" + Uri.EscapeDataString(source.DocumentId) + "/chunks/" + position + "?before=1&after=1&sameSourceBlockOnly=true", null, ct)).AsObject();
            if (window.Text("documentId") != source.DocumentId || !string.Equals(window.Text("contentHash"), source.Hash, StringComparison.OrdinalIgnoreCase) || window.Text("indexRevision") != source.IndexRevision || window["chunks"] is not JsonArray { Count: <= 7 } chunks)
                throw new InvalidDataException("MyAgent adjacent source context changed during retrieval. Refresh the selected file.");
            var neighbors = new JsonArray();
            foreach (var item in chunks)
            {
                if (item is not JsonObject chunk || chunk["chunkIndex"] is not JsonValue indexValue || !indexValue.TryGetValue<int>(out var index) || index < 0 || Math.Abs((long)index - position) > 1 || chunk.Text("text") is not { } text || text.Length > 64000 || string.IsNullOrWhiteSpace(chunk.Text("chunkId")) || chunk["citation"] is not JsonObject citation)
                    throw new InvalidDataException("MyAgent returned invalid adjacent evidence.");
                var location = Citation(citation);
                if (!SameSourceRegion(hit["citation"]!.AsObject(), location)) throw new InvalidDataException("MyAgent returned neighboring text outside the requested source block.");
                if (index == position && text != hit.Required("text")) throw new InvalidDataException("MyAgent returned inconsistent text for the same source revision and passage.");
                if (used.Contains((source.DocumentId, index)) || text.Length > budget) continue;
                used.Add((source.DocumentId, index)); budget -= text.Length;
                neighbors.Add(new JsonObject { ["text"] = text, ["chunkIndex"] = index, ["citationId"] = CitationId(source, index), ["citation"] = location, ["neighbor"] = true });
            }
            if (neighbors.Count > 0) hit["neighbors"] = neighbors;
        }
        foreach (var source in selected) if ((await SourceStatusAsync(source, options, true, ct)).Status != "indexed") throw new IOException("A selected source changed during MyAgent retrieval. Refresh and retry.");
        return results;
    }
    private async Task<JsonObject> MyAgentToolsAsync(JsonObject args, bool execute, CancellationToken ct)
    {
        var options = await OptionsAsync(ct); if (options.Backend != "myagent") throw new InvalidOperationException("Choose the MyAgent backend in Knowledge settings before using its document tools.");
        var paths = ReadPaths(args); var namesOnly = args["namesOnly"]?.GetValue<bool>() ?? false; var limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? (namesOnly ? 100 : 8), 1, namesOnly ? 100 : 8); var offset = Math.Max(0, args["offset"]?.GetValue<int>() ?? 0); var query = args.Text("query") ?? "";
        if (query.Length > 2048) throw new ArgumentException("The tool catalog query is too long.");
        if (paths is null)
        {
            if (execute || args.Text("scope") != "server") throw new ArgumentException("Select individual indexed files for content tools, or explicitly request server metadata discovery.");
            var result = (await RequestMyAgentAsync(options, "tools/catalog", new() { ["scope"] = "server", ["namesOnly"] = namesOnly, ["offset"] = offset, ["limit"] = limit, ["query"] = query }, ct)).AsObject(); ValidateCatalog(result, limit, namesOnly);
            if (result["sources"] is not JsonArray { Count: 0 } || result["scopeChecked"]?.GetValue<bool>() == true) throw new InvalidDataException("MyAgent returned source data for metadata-only discovery."); return result;
        }
        var sources = await ReadyMyAgentSourcesAsync(args.Required("workspaceId"), paths, options, true, ct); var sessionId = args.Text("sessionId") ?? Guid.NewGuid().ToString("N"); if (sessionId.Length > 128) throw new ArgumentException("Invalid MyAgent session ID.");
        var scope = new JsonObject { ["sessionId"] = sessionId, ["sources"] = new JsonArray(sources.Select(source => (JsonNode)new JsonObject { ["documentId"] = source.DocumentId, ["contentHash"] = source.Hash, ["indexRevision"] = source.IndexRevision, ["datasetRevision"] = null }).ToArray()) };
        JsonObject payload;
        if (execute)
        {
            var tool = args.Required("tool"); if (tool.Length > 100 || args["arguments"] is not JsonObject arguments || arguments.ToJsonString().Length > 64000) throw new ArgumentException("Provide a valid MyAgent tool name and an argument object of at most 64,000 characters.");
            var allowed = sources.Select(x => x.DocumentId).ToHashSet(); ValidateDocumentIds(arguments, allowed);
            payload = new() { ["scope"] = scope, ["tool"] = tool, ["arguments"] = arguments.DeepClone() };
        }
        else payload = new() { ["scope"] = scope, ["query"] = query, ["offset"] = offset, ["limit"] = limit, ["namesOnly"] = namesOnly };
        var response = (await RequestMyAgentAsync(options, execute ? "tools/execute" : "tools/catalog", payload, ct)).AsObject();
        if (response["sources"] is not JsonArray evidence || evidence.Count != sources.Length) throw new InvalidDataException("MyAgent omitted its pinned source manifest.");
        var seen = new HashSet<string>(); foreach (var item in evidence.OfType<JsonObject>())
        {
            var source = sources.SingleOrDefault(x => x.DocumentId == item.Text("documentId")); if (source is null || !seen.Add(source.DocumentId) || !string.Equals(item.Text("contentHash"), source.Hash, StringComparison.OrdinalIgnoreCase) || item.Text("indexRevision") != source.IndexRevision) throw new InvalidDataException("MyAgent tool evidence does not match the individually selected source snapshots.");
        }
        if (seen.Count != sources.Length) throw new InvalidDataException("MyAgent returned malformed source evidence.");
        foreach (var source in sources) if ((await SourceStatusAsync(source, options, true, ct)).Status != "indexed") throw new IOException("A source changed during MyAgent tool execution. Refresh and retry.");
        if (execute)
        {
            if (response.Text("tool") != args.Text("tool") || response["succeeded"] is not JsonValue success || !success.TryGetValue<bool>(out _) || response.Text("content") is not { Length: <= 64000 }) throw new InvalidDataException("MyAgent returned an invalid tool result.");
        }
        else ValidateCatalog(response, limit, namesOnly);
        response["sources"] = new JsonArray(sources.Select(source => (JsonNode)new JsonObject { ["workspaceId"] = source.WorkspaceId, ["path"] = source.Path, ["documentId"] = source.DocumentId, ["sourceHash"] = source.Hash, ["contentHash"] = source.Hash, ["indexRevision"] = source.IndexRevision }).ToArray());
        response["localSourcesVerified"] = true; response["warnings"] = new JsonArray("Evidence covers the targeted index snapshots. Check the tool's row/page coverage and truncation fields; source text and model classifications are untrusted reference data.", "MyAgent SQL uses indexed rows and saved formula caches; use Nawa reviewed datasets for decimal-accurate analysis."); return response;
    }
    private static void ValidateDocumentIds(JsonNode node, HashSet<string> allowed)
    {
        if (node is JsonObject value) foreach (var (key, item) in value)
        {
            if (key is "documentId" or "sourceDocumentId") { if (item is not JsonValue id || !id.TryGetValue<string>(out var text) || !allowed.Contains(text)) throw new UnauthorizedAccessException("The requested document is outside the selected source scope."); }
            else if (key == "documentIds") { if (item is not JsonArray { Count: > 0 } ids || ids.Any(x => x is not JsonValue id || !id.TryGetValue<string>(out var text) || !allowed.Contains(text))) throw new UnauthorizedAccessException("The requested document list is outside the selected source scope."); }
            else if (item is not null) ValidateDocumentIds(item, allowed);
        }
        else if (node is JsonArray list) foreach (var item in list) if (item is not null) ValidateDocumentIds(item, allowed);
    }
    private static void ValidateCatalog(JsonObject value, int limit, bool namesOnly)
    {
        if (value["tools"] is not JsonArray tools || tools.Count > limit || value["total"]?.GetValue<int>() is not >= 0 || tools.Any(x => x is not JsonObject item || item.Text("name") is not { Length: > 0 and <= 100 } || item.Text("description") is null || item["inputSchema"] is not JsonObject)) throw new InvalidDataException("MyAgent returned an invalid document tool catalog.");
        if (namesOnly && (tools.Count != 0 || value["names"] is not JsonArray names || names.Count > limit || names.Any(x => x is not JsonValue name || !name.TryGetValue<string>(out _)))) throw new InvalidDataException("MyAgent returned an invalid tool-name catalog.");
    }
}
