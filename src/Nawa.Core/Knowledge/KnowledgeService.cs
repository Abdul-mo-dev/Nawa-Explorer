using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;
using Nawa.Core.Workspace;

namespace Nawa.Core.Knowledge;

/// <summary>Persisted, source-verified retrieval for registered workspaces. Saved evidence never grants access to a detached folder.</summary>
public sealed partial class KnowledgeService : INawaModule, IAsyncDisposable
{
    private int disposalStarted;
    private readonly string connectionString;
    private readonly WorkspaceService workspace;
    private readonly SettingsService settings;
    private readonly NawaEventBus events;
    private readonly ISecretStore? secrets;
    private readonly AtomicJsonStore configuration;
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<string, (string Workspace, CancellationTokenSource Cancellation, Task Work)> jobs = new();
    private readonly SemaphoreSlim jobGate = new(1, 1);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private const long MaximumFileBytes = 128L * 1024 * 1024;
    private const int MaximumTextCharacters = 16 * 1024 * 1024;
    public Func<string, JsonObject, CancellationToken, Task<JsonNode?>>? HostInvoke { get; set; }
    private static readonly HashSet<string> DocumentFormats = new(StringComparer.OrdinalIgnoreCase) { ".docx", ".docm", ".dotx", ".dotm", ".rtf", ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb", ".pptx", ".pptm", ".ppsx", ".ppsm", ".potx", ".potm", ".pdf", ".doc", ".dot", ".hwp", ".hwpx", ".xls", ".ppt", ".pps", ".pot", ".odt", ".ott", ".ods", ".ots", ".odp", ".otp", ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff", ".eml", ".msg" };
    private static readonly HashSet<string> TextFormats = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".markdown", ".html", ".htm", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".yaml", ".yml", ".cs", ".py", ".js", ".ts", ".tsx", ".jsx", ".css", ".sql", ".log" };
    private sealed record IndexOptions(string Backend, string ServerUrl, bool AllowRemote, int TimeoutMs, string OcrLanguage, int ChunkSize, int ChunkOverlap, string ModelId, int Limit)
    {
        public string ConfigurationHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"native-v2:{ChunkSize}:{ChunkOverlap}:{ModelId}:{OcrLanguage}"))).ToLowerInvariant();
    }
    private sealed record IndexedSource(string WorkspaceId, string Path, string Hash, string Profile, string Status, int Chunks, string? Error, string UpdatedAt, string PhysicalPath, string RootPhysical, JsonObject Metadata, string Backend, string DocumentId, string IndexRevision, string Server);
    private sealed record SourceFile(string Path, string PhysicalPath, string Hash, long Length);
    private sealed record Passage(string Text, JsonObject Citation);

    public KnowledgeService(NawaEnvironment environment, WorkspaceService workspace, SettingsService settings, NawaEventBus events, ISecretStore? secrets = null, HttpMessageHandler? handler = null)
    {
        this.workspace = workspace; this.settings = settings; this.events = events; this.secrets = secrets;
        configuration = new(Path.Combine(environment.DataDirectory, "knowledge-settings.json"), () => new() { ["backend"] = "native", ["serverUrl"] = "http://127.0.0.1:5187", ["allowRemote"] = false, ["timeoutMs"] = 60000, ["ocrLanguage"] = "auto" });
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(environment.DataDirectory, "knowledge.sqlite3"), DefaultTimeout = 30 }.ToString();
        Directory.CreateDirectory(environment.DataDirectory);
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(cmd.ExecuteScalar()) > 2) throw new InvalidDataException("This knowledge index belongs to a newer Nawa version and was not modified.");
        cmd.CommandText = "PRAGMA journal_mode=WAL"; cmd.ExecuteNonQuery(); using var transaction = db.BeginTransaction(); cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS indexed_files(path TEXT NOT NULL,workspace_id TEXT NOT NULL,hash TEXT NOT NULL,profile TEXT NOT NULL,status TEXT NOT NULL,chunks INTEGER NOT NULL,error TEXT,updated_at TEXT NOT NULL,PRIMARY KEY(workspace_id,path));
            CREATE TABLE IF NOT EXISTS chunks(id TEXT PRIMARY KEY,path TEXT NOT NULL,workspace_id TEXT NOT NULL,position INTEGER NOT NULL,text TEXT NOT NULL,vector BLOB,profile TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS chunks_workspace ON chunks(workspace_id);
            CREATE INDEX IF NOT EXISTS chunks_workspace_path ON chunks(workspace_id,path);
            CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(id UNINDEXED,text, tokenize='unicode61');
            """; cmd.ExecuteNonQuery();
        var columns = Columns("indexed_files");
        using (var schema = db.CreateCommand())
        {
            schema.Transaction = transaction; schema.CommandText = "PRAGMA table_info(indexed_files)"; using var rows = schema.ExecuteReader(); var scoped = false;
            while (rows.Read()) if (rows.GetString(1) == "workspace_id" && rows.GetInt32(5) > 0) scoped = true;
            rows.Close();
            if (!scoped)
            {
                cmd.CommandText = """
                    ALTER TABLE indexed_files RENAME TO indexed_files_v0;
                    CREATE TABLE indexed_files(path TEXT NOT NULL,workspace_id TEXT NOT NULL,hash TEXT NOT NULL,profile TEXT NOT NULL,status TEXT NOT NULL,chunks INTEGER NOT NULL,error TEXT,updated_at TEXT NOT NULL,PRIMARY KEY(workspace_id,path));
                    INSERT INTO indexed_files SELECT path,workspace_id,hash,profile,status,chunks,error,updated_at FROM indexed_files_v0;
                    DROP TABLE indexed_files_v0;
                    """; cmd.ExecuteNonQuery(); columns = Columns("indexed_files");
            }
        }
        foreach (var (name, declaration) in new (string, string)[] { ("physical_path", "TEXT NOT NULL DEFAULT ''"), ("root_physical", "TEXT NOT NULL DEFAULT ''"), ("metadata", "TEXT NOT NULL DEFAULT '{}'"), ("backend", "TEXT NOT NULL DEFAULT 'native'"), ("document_id", "TEXT NOT NULL DEFAULT ''"), ("index_revision", "TEXT NOT NULL DEFAULT ''"), ("server", "TEXT NOT NULL DEFAULT ''") })
            if (!columns.Contains(name)) { cmd.CommandText = $"ALTER TABLE indexed_files ADD COLUMN {name} {declaration}"; cmd.ExecuteNonQuery(); }
        if (!Columns("chunks").Contains("citation")) { cmd.CommandText = "ALTER TABLE chunks ADD COLUMN citation TEXT NOT NULL DEFAULT '{}'"; cmd.ExecuteNonQuery(); }
        cmd.CommandText = "PRAGMA user_version=2"; cmd.ExecuteNonQuery(); transaction.Commit();
        HashSet<string> Columns(string table) { using var schema = db.CreateCommand(); schema.Transaction = transaction; schema.CommandText = $"PRAGMA table_info({table})"; using var rows = schema.ExecuteReader(); var names = new HashSet<string>(); while (rows.Read()) names.Add(rows.GetString(1)); return names; }
    }
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    public bool CanHandle(string method) => method.StartsWith("knowledge.", StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposalStarted) != 0, this);
        switch (method)
        {
            case "knowledge.settings": return await PublicSettingsAsync(ct);
            case "knowledge.configure": return await ConfigureAsync(args, ct);
            case "knowledge.test": return await TestMyAgentAsync(await OptionsAsync(ct), ct);
            case "knowledge.status": return await StatusAsync(args, ct);
            case "knowledge.inventory": return await InventoryAsync(args, ct);
            case "knowledge.index": return await StartIndexAsync(args, ct);
            case "knowledge.cancel": if (jobs.TryGetValue(args.Required("jobId"), out var job)) { try { await job.Cancellation.CancelAsync(); } catch (ObjectDisposedException) { } } return JsonValue.Create(true);
            case "knowledge.jobs": return new JsonArray(jobs.Select(x => (JsonNode)new JsonObject { ["jobId"] = x.Key, ["workspaceId"] = x.Value.Workspace }).ToArray());
            case "knowledge.search": return await SearchAsync(args, ct);
            case "knowledge.read": return await ReadAsync(args, ct);
            case "knowledge.verify": return await VerifyAsync(args, ct);
            case "knowledge.tools.catalog": return await MyAgentToolsAsync(args, false, ct);
            case "knowledge.tools.execute": return await MyAgentToolsAsync(args, true, ct);
            case "knowledge.remove":
                await jobGate.WaitAsync(ct);
                try
                {
                    var id = args.Required("workspaceId"); if (jobs.Values.Any(x => x.Workspace == id)) throw new InvalidOperationException("Stop indexing before removing an index.");
                    var paths = ReadPaths(args); if (paths is not null) { var root = await workspace.RootPathAsync(id, ct); foreach (var path in paths) if (!Within(root, path)) throw new UnauthorizedAccessException("A selected file is outside this workspace."); }
                    await RemoveRowsAsync(id, paths, ct); events.Publish("knowledge.changed", new JsonObject() { ["workspaceId"] = id }); return JsonValue.Create(true);
                }
                finally { jobGate.Release(); }
            default: throw new NotSupportedException(method);
        }
    }
    private async Task<JsonObject> StartIndexAsync(JsonObject args, CancellationToken ct)
    {
        var id = args.Required("workspaceId"); var root = await workspace.RootPathAsync(id, ct); var physicalRoot = Physical(root); var paths = ReadPaths(args);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The workspace folder is unavailable.");
        if (paths is not null) foreach (var path in paths) _ = await InspectAsync(id, root, physicalRoot, path, null, false, ct);
        var options = await OptionsAsync(ct); var recursive = args["recursive"]?.GetValue<bool>() ?? true; var force = args["force"]?.GetValue<bool>() ?? false;
        await jobGate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposalStarted) != 0, this);
            if (jobs.Values.Any(x => x.Workspace == id)) throw new InvalidOperationException("This workspace is already being indexed.");
            var jobId = Guid.NewGuid().ToString("N"); var cancellation = new CancellationTokenSource(); var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = Task.Run(async () =>
            {
                await start.Task; var completion = new JsonObject { ["jobId"] = jobId, ["workspaceId"] = id, ["status"] = "completed", ["selection"] = paths is null ? "workspace" : "files" };
                try
                {
                    var files = paths ?? EnumerateIndexFiles(root, recursive, cancellation.Token).Where(SupportedFile).ToArray(); completion["files"] = files.Length;
                    if (options.Backend == "myagent") await IndexMyAgentAsync(jobId, id, root, physicalRoot, files, options, force, cancellation.Token);
                    else await IndexNativeAsync(jobId, id, root, physicalRoot, files, options, force, cancellation.Token);
                    if (paths is null) await PruneAsync(id, root, files, recursive, cancellation.Token);
                }
                catch (OperationCanceledException) { completion["status"] = "cancelled"; }
                catch (Exception ex) { completion["status"] = "failed"; completion["error"] = SafeError(ex); }
                finally { jobs.TryRemove(jobId, out _); cancellation.Dispose(); }
                events.Publish("knowledge.complete", completion);
            }, CancellationToken.None);
            jobs[jobId] = (id, cancellation, task); start.SetResult(); return new() { ["jobId"] = jobId, ["status"] = "running" };
        }
        finally { jobGate.Release(); }
    }
    private async Task IndexNativeAsync(string jobId, string workspaceId, string root, string physicalRoot, string[] files, IndexOptions options, bool force, CancellationToken ct)
    {
        var completed = 0;
        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested(); var status = "indexed";
            try
            {
                var file = await InspectAsync(workspaceId, root, physicalRoot, path, null, true, ct);
                if (!SupportedFile(path)) throw new NotSupportedException("This file format is not supported for native knowledge indexing.");
                var embeddingProfile = options.ModelId.Length == 0 ? "lexical" : await ProbeEmbeddingProfileAsync(options.ModelId, ct); var profile = options.ConfigurationHash + ":" + embeddingProfile;
                var previous = (await SourcesAsync(workspaceId, [path], ct)).SingleOrDefault();
                if (!force && previous is { Status: "indexed", Backend: "native" } && previous.Hash == file.Hash && previous.Profile == profile && Paths.Equals(previous.PhysicalPath, file.PhysicalPath) && Paths.Equals(previous.RootPhysical, physicalRoot)) status = "unchanged";
                else
                {
                    var (passages, metadata) = await ExtractAsync(path, options, ct); var vectors = new List<byte[]?>();
                    for (var offset = 0; offset < passages.Length; offset += 32)
                    {
                        ct.ThrowIfCancellationRequested(); await InspectAsync(workspaceId, root, physicalRoot, path, file.PhysicalPath, false, ct);
                        var batch = passages.Skip(offset).Take(32).Select(x => x.Text).ToArray();
                        if (options.ModelId.Length == 0) vectors.AddRange(batch.Select(_ => (byte[]?)null));
                        else
                        {
                            var response = await EmbedAsync(options.ModelId, batch, ct);
                            if (response.Required("profile") != embeddingProfile) throw new IOException("Embedding profile changed during indexing. Retry to create a consistent index.");
                            var values = response["vectors"]!.AsArray(); if (values.Count != batch.Length) throw new IOException("Embedding provider returned the wrong number of vectors.");
                            vectors.AddRange(values.Select(v => Encode(ReadVector(v))));
                        }
                    }
                    if ((await InspectAsync(workspaceId, root, physicalRoot, path, file.PhysicalPath, true, ct)).Hash != file.Hash) throw new IOException("File changed during indexing. Retry after it is saved.");
                    await SaveSourceAsync(new(workspaceId, path, file.Hash, profile, "indexed", passages.Length, null, DateTimeOffset.UtcNow.ToString("O"), file.PhysicalPath, physicalRoot, metadata, "native", "", "", ""), passages, vectors, ct);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { status = "failed"; await SaveFailureAsync(workspaceId, path, SafeError(ex), "native", ct); }
            events.Publish("knowledge.progress", new JsonObject() { ["jobId"] = jobId, ["workspaceId"] = workspaceId, ["completed"] = ++completed, ["total"] = files.Length, ["path"] = path, ["status"] = status });
        }
    }
    private async Task SaveSourceAsync(IndexedSource source, Passage[] passages, IReadOnlyList<byte[]?> vectors, CancellationToken ct)
    {
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM chunks_fts WHERE id IN (SELECT id FROM chunks WHERE path=$path AND workspace_id=$workspace); DELETE FROM chunks WHERE path=$path AND workspace_id=$workspace"; cmd.Parameters.AddWithValue("$path", source.Path); cmd.Parameters.AddWithValue("$workspace", source.WorkspaceId); await cmd.ExecuteNonQueryAsync(ct);
        for (var i = 0; i < passages.Length; i++)
        {
            cmd.Parameters.Clear(); var id = Guid.NewGuid().ToString("N"); cmd.CommandText = "INSERT INTO chunks(id,path,workspace_id,position,text,vector,profile,citation) VALUES($id,$path,$workspace,$position,$text,$vector,$profile,$citation); INSERT INTO chunks_fts(id,text) VALUES($id,$text)";
            cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$path", source.Path); cmd.Parameters.AddWithValue("$workspace", source.WorkspaceId); cmd.Parameters.AddWithValue("$position", i); cmd.Parameters.AddWithValue("$text", passages[i].Text); cmd.Parameters.AddWithValue("$vector", (object?)vectors[i] ?? DBNull.Value); cmd.Parameters.AddWithValue("$profile", source.Profile); cmd.Parameters.AddWithValue("$citation", passages[i].Citation.ToJsonString()); await cmd.ExecuteNonQueryAsync(ct);
        }
        cmd.Parameters.Clear(); cmd.CommandText = "INSERT OR REPLACE INTO indexed_files(path,workspace_id,hash,profile,status,chunks,error,updated_at,physical_path,root_physical,metadata,backend,document_id,index_revision,server) VALUES($path,$workspace,$hash,$profile,$status,$chunks,NULL,$now,$physical,$root,$metadata,$backend,$document,$revision,$server)";
        cmd.Parameters.AddWithValue("$path", source.Path); cmd.Parameters.AddWithValue("$workspace", source.WorkspaceId); cmd.Parameters.AddWithValue("$hash", source.Hash); cmd.Parameters.AddWithValue("$profile", source.Profile); cmd.Parameters.AddWithValue("$status", source.Status); cmd.Parameters.AddWithValue("$chunks", source.Chunks); cmd.Parameters.AddWithValue("$now", source.UpdatedAt); cmd.Parameters.AddWithValue("$physical", source.PhysicalPath); cmd.Parameters.AddWithValue("$root", source.RootPhysical); cmd.Parameters.AddWithValue("$metadata", source.Metadata.ToJsonString()); cmd.Parameters.AddWithValue("$backend", source.Backend); cmd.Parameters.AddWithValue("$document", source.DocumentId); cmd.Parameters.AddWithValue("$revision", source.IndexRevision); cmd.Parameters.AddWithValue("$server", source.Server); await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct);
    }
    private async Task SaveFailureAsync(string id, string path, string error, string backend, CancellationToken ct)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO indexed_files(path,workspace_id,hash,profile,status,chunks,error,updated_at,backend) VALUES($path,$workspace,'','','failed',0,$error,$now,$backend) ON CONFLICT(workspace_id,path) DO UPDATE SET status='failed',error=$error,updated_at=$now";
        cmd.Parameters.AddWithValue("$path", path); cmd.Parameters.AddWithValue("$workspace", id); cmd.Parameters.AddWithValue("$error", error); cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); cmd.Parameters.AddWithValue("$backend", backend); await cmd.ExecuteNonQueryAsync(ct);
    }
    private async Task RemoveRowsAsync(string id, IReadOnlyList<string>? paths, CancellationToken ct)
    {
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        var scope = "workspace_id=$workspace"; cmd.Parameters.AddWithValue("$workspace", id);
        if (paths is not null) { if (paths.Count == 0) return; scope += " AND path IN (" + string.Join(',', paths.Select((_, i) => "$p" + i)) + ")"; for (var i = 0; i < paths.Count; i++) cmd.Parameters.AddWithValue("$p" + i, paths[i]); }
        cmd.CommandText = $"DELETE FROM chunks_fts WHERE id IN (SELECT id FROM chunks WHERE {scope}); DELETE FROM chunks WHERE {scope}; DELETE FROM indexed_files WHERE {scope}"; await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct);
    }
    private async Task PruneAsync(string id, string root, string[] files, bool recursive, CancellationToken ct)
    {
        var existing = new HashSet<string>(files, Paths); var stale = (await SourcesAsync(id, null, ct)).Where(x => (recursive || Paths.Equals(Path.GetDirectoryName(x.Path), root)) && !existing.Contains(x.Path)).Select(x => x.Path).ToArray();
        foreach (var batch in stale.Chunk(200)) await RemoveRowsAsync(id, batch, ct);
    }
    private static string SafeError(Exception ex) => ex.Message.Length <= 1000 ? ex.Message : ex.Message[..1000];
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposalStarted, 1) != 0) return; var active = jobs.Values.ToArray(); foreach (var job in active) { try { await job.Cancellation.CancelAsync(); } catch (ObjectDisposedException) { } } await Task.WhenAll(active.Select(x => x.Work)); http.Dispose(); jobGate.Dispose();
    }
}
