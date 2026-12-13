using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Contracts;
using Nawa.Core.Workspace;

namespace Nawa.Core.Knowledge;

public sealed partial class KnowledgeService
{
    private async Task<IndexOptions> OptionsAsync(CancellationToken ct)
    {
        var config = await configuration.ReadAsync(ct); var preferences = (JsonObject)(await settings.InvokeAsync("settings.get", new(), ct))!;
        var size = Math.Clamp(preferences["chunkSize"]?.GetValue<int>() ?? 1600, 200, 16000);
        return new(config.Text("backend") ?? "native", config.Text("serverUrl") ?? "http://127.0.0.1:5187", config["allowRemote"]?.GetValue<bool>() ?? false,
            Math.Clamp(config["timeoutMs"]?.GetValue<int>() ?? 60000, 5000, 300000), config.Text("ocrLanguage") ?? "auto", size,
            Math.Clamp(preferences["chunkOverlap"]?.GetValue<int>() ?? 200, 0, size - 1), preferences.Text("embeddingModelId") ?? "", Math.Clamp(preferences["retrievalLimit"]?.GetValue<int>() ?? 8, 1, 50));
    }
    private static string SecretId(string server) => "knowledge.myagent." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server))).ToLowerInvariant();
    private async Task<JsonObject> PublicSettingsAsync(CancellationToken ct)
    {
        var value = await configuration.ReadAsync(ct); var server = value.Text("serverUrl") ?? "http://127.0.0.1:5187";
        value["hasKey"] = secrets is not null && !string.IsNullOrEmpty(await secrets.GetAsync(SecretId(server), ct)); value["canStoreKey"] = secrets is not null; return value;
    }
    private async Task<JsonObject> ConfigureAsync(JsonObject args, CancellationToken ct)
    {
        if (args.Any(x => x.Key is not ("backend" or "serverUrl" or "allowRemote" or "timeoutMs" or "ocrLanguage" or "apiKey" or "clearKey"))) throw new ArgumentException("Unknown knowledge setting.");
        await jobGate.WaitAsync(ct);
        try
        {
            if (!jobs.IsEmpty) throw new InvalidOperationException("Stop indexing before changing its backend or extraction settings.");
            var value = await configuration.ReadAsync(ct); foreach (var key in new[] { "backend", "serverUrl", "allowRemote", "timeoutMs", "ocrLanguage" }) if (args.ContainsKey(key)) value[key] = args[key]?.DeepClone();
            if (value.Text("backend") is not ("native" or "myagent")) throw new ArgumentException("Choose native or MyAgent knowledge retrieval.");
            var server = ValidateServer(value.Text("serverUrl") ?? "http://127.0.0.1:5187", value["allowRemote"]?.GetValue<bool>() ?? false); value["serverUrl"] = server;
            if (value["timeoutMs"]?.GetValue<int>() is not (>= 5000 and <= 300000)) throw new ArgumentException("Use a request timeout between 5 and 300 seconds.");
            var language = (value.Text("ocrLanguage") ?? "auto").Trim();
            if (language != "auto" && !Regex.IsMatch(language, "^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8}){0,3}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) throw new ArgumentException("Choose auto or one installed Windows OCR language tag, such as en-US, ja or ar. Legacy eng, jpn and ara aliases are accepted; combined language identifiers are not supported by Windows OCR.");
            value["ocrLanguage"] = language;
            var keyValue = args.Text("apiKey") ?? ""; var clear = args["clearKey"]?.GetValue<bool>() ?? false;
            if (keyValue.Length > 8192 || keyValue.Any(char.IsControl)) throw new ArgumentException("The MyAgent key is invalid.");
            if (keyValue.Length > 0 && clear) throw new ArgumentException("Choose either a replacement key or clear the saved key.");
            if (keyValue.Length > 0 || clear)
            {
                if (secrets is null) throw new InvalidOperationException("Protected credential storage is unavailable.");
                if (clear) await secrets.RemoveAsync(SecretId(server), ct); else await secrets.SetAsync(SecretId(server), keyValue, ct);
            }
            // Credentials are bound to the normalized endpoint. Changing the URL never forwards another server's saved key.
            await configuration.UpdateAsync(_ => value, ct); events.Publish("knowledge.settings.changed"); return await PublicSettingsAsync(ct);
        }
        finally { jobGate.Release(); }
    }
    private static string ValidateServer(string input, bool allowRemote)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) throw new ArgumentException("Enter an HTTP or HTTPS MyAgent server URL without credentials, query parameters, or a fragment.");
        if (!uri.IsLoopback && (!allowRemote || uri.Scheme != "https")) throw new ArgumentException("A remote MyAgent server requires HTTPS and explicit remote-service access.");
        return uri.AbsoluteUri.TrimEnd('/');
    }
    private static bool SupportedFile(string path) => TextFormats.Contains(Path.GetExtension(path)) || DocumentFormats.Contains(Path.GetExtension(path));
    private static string[]? ReadPaths(JsonObject args)
    {
        if (!args.ContainsKey("paths")) return null;
        if (args["paths"] is not JsonArray { Count: > 0 and <= 256 } array) throw new ArgumentException("Select between 1 and 256 individual files.");
        var paths = array.Select(x => WorkspaceService.CanonicalPath(x?.GetValue<string>() ?? "")).Distinct(Paths).ToArray();
        if (paths.Any(x => x.Length > 32768 || x.Contains('\0'))) throw new ArgumentException("Invalid selected file path."); return paths;
    }
    private static string Physical(string path)
    {
        var full = Path.GetFullPath(path); var root = Path.GetPathRoot(full)!; var current = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part); FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null) current = info.ResolveLinkTarget(true)?.FullName ?? throw new IOException("The symbolic link target is unavailable.");
        }
        return Path.GetFullPath(current);
    }
    private static bool Within(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
    private async Task<SourceFile> InspectAsync(string id, string root, string physicalRoot, string path, string? expectedPhysical, bool hash, CancellationToken ct)
    {
        if (!Paths.Equals(await workspace.RootPathAsync(id, ct), root) || !Directory.Exists(root) || !Paths.Equals(Physical(root), physicalRoot)) throw new UnauthorizedAccessException("The workspace was removed or redirected. Reopen the correct folder before using this source.");
        path = WorkspaceService.CanonicalPath(path); if (!Within(root, path)) throw new UnauthorizedAccessException("The selected file is outside this workspace.");
        var physical = Physical(path); if (!Within(physicalRoot, physical) || expectedPhysical is not null && !Paths.Equals(expectedPhysical, physical)) throw new UnauthorizedAccessException("The source path was redirected outside its indexed location.");
        var file = new FileInfo(path); if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0) throw new FileNotFoundException("The selected source file is unavailable.");
        if (file.Length > MaximumFileBytes) throw new IOException("File exceeds the 128 MiB knowledge limit.");
        var fingerprint = "";
        if (hash)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[65536]; long read = 0; int count;
            while ((count = await stream.ReadAsync(buffer, ct)) > 0) { if ((read += count) > MaximumFileBytes) throw new IOException("File exceeds the 128 MiB knowledge limit."); digest.AppendData(buffer, 0, count); }
            fingerprint = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            if (!Paths.Equals(Physical(path), physical) || !Paths.Equals(Physical(root), physicalRoot) || !Paths.Equals(await workspace.RootPathAsync(id, ct), root)) throw new IOException("The source location changed while it was being checked.");
        }
        return new(path, physical, fingerprint, file.Length);
    }
    private static IEnumerable<string> EnumerateIndexFiles(string root, bool recursive, CancellationToken ct)
    {
        var pending = new Stack<(string Path, int Depth)>(); pending.Push((root, 0)); var visited = 0;
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested(); var (directory, depth) = pending.Pop();
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested(); if (++visited > 200000) throw new IOException("The workspace has more than 200,000 entries. Index a smaller selection.");
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.Name.StartsWith('.') || entry.Name.StartsWith("~$", StringComparison.Ordinal) || entry.Name is "node_modules" or "bin" or "obj" or "__MACOSX") continue;
                if (entry is DirectoryInfo) { if (recursive) { if (depth >= 32) throw new IOException("The workspace exceeds 32 folder levels. Index a smaller selection."); pending.Push((entry.FullName, depth + 1)); } }
                else yield return entry.FullName;
            }
        }
    }
    private async Task<(Passage[] Passages, JsonObject Metadata)> ExtractAsync(string path, IndexOptions options, CancellationToken ct)
    {
        var metadata = new JsonObject { ["title"] = Path.GetFileName(path), ["format"] = Path.GetExtension(path).TrimStart('.'), ["partial"] = false, ["warnings"] = new JsonArray() };
        var blocks = new List<(string Text, JsonObject Citation)>(); var extension = Path.GetExtension(path);
        if (DocumentFormats.Contains(extension))
        {
            var extracted = (await InvokeHostAsync("documents.extract", new() { ["path"] = path, ["language"] = options.OcrLanguage }, ct))?.AsObject() ?? throw new IOException("Document extraction returned no content.");
            if (extracted["metadata"] is JsonObject description)
            {
                foreach (var key in new[] { "title", "format" }) if (description.Text(key) is { } value) metadata[key] = value[..Math.Min(value.Length, 1000)];
                metadata["partial"] = description["partial"]?.GetValue<bool>() ?? false;
                if (description["warnings"] is JsonArray warnings) metadata["warnings"] = new JsonArray(warnings.Take(50).Select(x => (JsonNode?)JsonValue.Create((x?.GetValue<string>() ?? "")[..Math.Min(x?.GetValue<string>().Length ?? 0, 1000)])).ToArray());
            }
            if (extracted["blocks"] is JsonArray { Count: > 0 } values)
            {
                if (values.Count > 50000) throw new IOException("Document extraction exceeds the 50,000 source-block limit.");
                var index = 0; foreach (var item in values.OfType<JsonObject>()) { var text = item.Text("text") ?? ""; var citation = Citation(item); citation["blockIndex"] = index++; blocks.Add((text, citation)); }
            }
            else blocks.Add((extracted.Text("text") ?? "", new() { ["type"] = "text" }));
        }
        else
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > 32L * 1024 * 1024) throw new IOException("Plain-text indexing is limited to 32 MiB per file.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 65536); var text = new StringBuilder(); var buffer = new char[65536]; int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0) { if (text.Length + count > MaximumTextCharacters) throw new IOException("Extracted text exceeds the 16-million-character limit."); text.Append(buffer, 0, count); }
            if (text.ToString().Contains('\0')) throw new InvalidDataException("The selected text source contains binary data.");
            var content = text.ToString(); if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)) content = System.Net.WebUtility.HtmlDecode(Regex.Replace(content, "<[^>]+>", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)));
            blocks.Add((content, new() { ["type"] = "text" }));
        }
        if (blocks.Sum(x => (long)x.Text.Length) > MaximumTextCharacters) throw new IOException("Extracted text exceeds the 16-million-character limit.");
        var passages = blocks.SelectMany(block => Chunk(block.Text, options.ChunkSize, options.ChunkOverlap).Select(part => new Passage(part, (JsonObject)block.Citation.DeepClone()))).Take(50001).ToArray();
        if (passages.Length > 50000) throw new IOException("This file requires more than 50,000 passages. Increase chunk size or choose a smaller source.");
        if (passages.Length == 0) throw new InvalidDataException("No searchable text was extracted. Check format support or Windows OCR readiness, package identity and the installed recognition language.");
        return (passages, metadata);
    }
    private static JsonObject Citation(JsonObject block)
    {
        var result = new JsonObject();
        foreach (var (target, source) in new[] { ("pageNumber", "pageNumber"), ("pageNumber", "page"), ("slideNumber", "slideNumber"), ("slideNumber", "slide"), ("rowStart", "rowStart"), ("rowEnd", "rowEnd") }) if (block[source] is JsonValue node && node.TryGetValue<int>(out var value) && value > 0) result[target] = value;
        foreach (var (target, source) in new[] { ("sheetName", "sheetName"), ("sheetName", "sheet"), ("sectionPath", "sectionPath"), ("language", "language"), ("provider", "provider"), ("type", "type"), ("extractionMode", "extractionMode"), ("locator", "locator"), ("attachment", "attachment") }) if (block[source] is JsonValue node && node.TryGetValue<string>(out var text)) result[target] = text[..Math.Min(text.Length, 500)];
        if (block["confidence"] is JsonValue confidence && confidence.TryGetValue<double>(out var score) && double.IsFinite(score)) result["confidence"] = score;
        return result;
    }
    private async Task<List<IndexedSource>> SourcesAsync(string? id, IReadOnlyList<string>? paths, CancellationToken ct)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT workspace_id,path,hash,profile,status,chunks,error,updated_at,physical_path,root_physical,metadata,backend,document_id,index_revision,server FROM indexed_files WHERE ($workspace IS NULL OR workspace_id=$workspace)"; cmd.Parameters.AddWithValue("$workspace", (object?)id ?? DBNull.Value);
        if (paths is not null) { if (paths.Count == 0) return []; cmd.CommandText += " AND path IN (" + string.Join(',', paths.Select((_, i) => "$p" + i)) + ")"; for (var i = 0; i < paths.Count; i++) cmd.Parameters.AddWithValue("$p" + i, paths[i]); }
        cmd.CommandText += " ORDER BY path LIMIT 200001"; var result = new List<IndexedSource>(); using var rows = await cmd.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4), rows.GetInt32(5), rows.IsDBNull(6) ? null : rows.GetString(6), rows.GetString(7), rows.GetString(8), rows.GetString(9), JsonNode.Parse(rows.GetString(10))?.AsObject() ?? new(), rows.GetString(11), rows.GetString(12), rows.GetString(13), rows.GetString(14)));
        if (result.Count > 200000) throw new IOException("Select a smaller indexed workspace."); return result;
    }
    private async Task<(string Status, string? Error)> SourceStatusAsync(IndexedSource source, IndexOptions options, bool remote, CancellationToken ct)
    {
        try
        {
            string root; try { root = await workspace.RootPathAsync(source.WorkspaceId, ct); } catch (KeyNotFoundException) { return ("detached", "Reopen the source workspace to use its index."); }
            if (!File.Exists(source.Path)) return ("unavailable", "The source file is missing or inaccessible.");
            if (source.Status == "failed" && source.PhysicalPath.Length == 0) return ("failed", source.Error);
            if (source.PhysicalPath.Length == 0 || source.RootPhysical.Length == 0) return ("needs-refresh", "Refresh this source to establish a verified source snapshot.");
            var file = await InspectAsync(source.WorkspaceId, root, source.RootPhysical, source.Path, source.PhysicalPath, true, ct);
            if (source.Status == "failed") return ("failed", source.Error);
            if (source.Hash != file.Hash) return ("changed", "The file changed after indexing. Refresh this source.");
            if (source.Backend != options.Backend || source.Backend == "native" && !source.Profile.StartsWith(options.ConfigurationHash + ":", StringComparison.Ordinal) || source.Backend == "myagent" && source.Server != options.ServerUrl) return ("needs-refresh", "Knowledge settings changed. Refresh this source for the active backend.");
            if (remote && source.Backend == "myagent") await CheckRemoteDocumentAsync(source, options, ct);
            return (source.Status, source.Error);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex) { return ("detached", SafeError(ex)); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or KeyNotFoundException) { return ("unavailable", SafeError(ex)); }
    }
    private static JsonObject SourceJson(IndexedSource source, string status, string? error) => new()
    {
        ["workspaceId"] = source.WorkspaceId, ["path"] = source.Path, ["name"] = Path.GetFileName(source.Path), ["status"] = status, ["chunks"] = source.Chunks, ["error"] = error, ["updatedAt"] = source.UpdatedAt,
        ["sourceHash"] = source.Hash, ["profile"] = source.Profile, ["backend"] = source.Backend, ["documentId"] = source.DocumentId, ["indexRevision"] = source.IndexRevision, ["metadata"] = source.Metadata.DeepClone(), ["canOpen"] = status is not ("detached" or "unavailable")
    };
    private async Task<JsonArray> StatusAsync(JsonObject args, CancellationToken ct)
    {
        var options = await OptionsAsync(ct); var paths = ReadPaths(args); var id = args.Text("workspaceId"); var sources = await SourcesAsync(id, paths, ct); var result = new JsonArray();
        foreach (var source in sources.Take(Math.Clamp(args["limit"]?.GetValue<int>() ?? 1000, 1, 5000))) { var (status, error) = await SourceStatusAsync(source, options, args["verifyRemote"]?.GetValue<bool>() ?? false, ct); result.Add(SourceJson(source, status, error)); }
        if (paths is not null)
            foreach (var path in paths.Where(path => !sources.Any(x => Paths.Equals(x.Path, path)))) result.Add(new JsonObject { ["workspaceId"] = id, ["path"] = path, ["name"] = Path.GetFileName(path), ["status"] = SupportedFile(path) ? "not-indexed" : "unsupported", ["chunks"] = 0 });
        return result;
    }
    private async Task<JsonObject> InventoryAsync(JsonObject args, CancellationToken ct)
    {
        var id = args.Required("workspaceId"); var root = await workspace.RootPathAsync(id, ct); var query = args.Text("query") ?? ""; var limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 250, 1, 1000); var offset = Math.Max(0, args["offset"]?.GetValue<int>() ?? 0);
        var files = EnumerateIndexFiles(root, true, ct).Where(SupportedFile).Where(path => query.Length == 0 || Path.GetRelativePath(root, path).Contains(query, StringComparison.OrdinalIgnoreCase)).OrderBy(path => path, Paths).ToArray();
        var paths = files.Skip(offset).Take(limit).ToArray(); var indexed = (await SourcesAsync(id, null, ct)).ToDictionary(x => x.Path, Paths); var result = new JsonArray(); var options = await OptionsAsync(ct);
        foreach (var path in paths)
        {
            if (indexed.TryGetValue(path, out var source)) { var (status, error) = await SourceStatusAsync(source, options, false, ct); result.Add(SourceJson(source, status, error)); }
            else result.Add(new JsonObject { ["workspaceId"] = id, ["path"] = path, ["name"] = Path.GetFileName(path), ["status"] = "not-indexed", ["chunks"] = 0, ["canOpen"] = true });
        }
        return new() { ["items"] = result, ["total"] = files.Length, ["offset"] = offset, ["nextOffset"] = offset + paths.Length < files.Length ? offset + paths.Length : null };
    }
    private async Task<JsonObject> ReadAsync(JsonObject args, CancellationToken ct)
    {
        var id = args.Required("workspaceId"); var path = WorkspaceService.CanonicalPath(args.Required("path")); var root = await workspace.RootPathAsync(id, ct); var physicalRoot = Physical(root); var file = await InspectAsync(id, root, physicalRoot, path, null, true, ct);
        if (args.Text("sourceHash") is { } expected && expected != file.Hash) throw new IOException("The source changed since the cited snapshot. Refresh the source before reading it.");
        if (!SupportedFile(path)) throw new NotSupportedException("This source format is not supported.");
        var (passages, metadata) = await ExtractAsync(path, await OptionsAsync(ct), ct); var offset = Math.Max(0, args["offset"]?.GetValue<int>() ?? 0); var limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 8, 1, 30);
        if ((await InspectAsync(id, root, physicalRoot, path, file.PhysicalPath, true, ct)).Hash != file.Hash) throw new IOException("The source changed while being read.");
        return new() { ["workspaceId"] = id, ["path"] = path, ["sourceHash"] = file.Hash, ["metadata"] = metadata, ["totalChunks"] = passages.Length, ["offset"] = offset, ["nextOffset"] = offset + limit < passages.Length ? offset + limit : null,
            ["chunks"] = new JsonArray(passages.Skip(offset).Take(limit).Select((part, index) => (JsonNode)new JsonObject { ["chunkIndex"] = offset + index, ["text"] = part.Text, ["citation"] = part.Citation.DeepClone() }).ToArray()) };
    }
    private async Task<JsonArray> VerifyAsync(JsonObject args, CancellationToken ct)
    {
        if (args["sources"] is not JsonArray { Count: > 0 and <= 100 } sources) throw new ArgumentException("Provide 1–100 source snapshots to verify."); var options = await OptionsAsync(ct); var result = new JsonArray();
        foreach (var item in sources.OfType<JsonObject>())
        {
            var id = item.Required("workspaceId"); var path = WorkspaceService.CanonicalPath(item.Required("path")); var hash = item.Required("sourceHash"); var source = (await SourcesAsync(id, [path], ct)).SingleOrDefault();
            if (source is null) { result.Add(new JsonObject { ["workspaceId"] = id, ["path"] = path, ["status"] = "not-indexed", ["verified"] = false }); continue; }
            var (status, error) = await SourceStatusAsync(source, options, true, ct);
            if (source.Hash != hash || item.Text("profile") is { } profile && source.Profile != profile || item.Text("indexRevision") is { } revision && source.IndexRevision != revision) { status = "changed"; error = "The requested evidence snapshot differs from the current index."; }
            var evidence = SourceJson(source, status, error); evidence["verified"] = status == "indexed"; evidence["checkedAt"] = DateTimeOffset.UtcNow.ToString("O"); result.Add(evidence);
        }
        if (result.Count != sources.Count) throw new ArgumentException("Each source must be an object."); return result;
    }
}
