using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

/// <summary>A bounded, atomic recovery snapshot. Source documents are never written by this store.</summary>
public sealed record DocumentRecoverySnapshot(string Id, string Path, string Kind, byte[] Bytes, string FileRevision, string SourcePhysicalPath, long Revision, long DraftGeneration, bool RequiresSaveAs, string? ImportedFrom, JsonObject EditorState, DateTimeOffset CapturedAt, string? SuggestedName = null);

public sealed class DocumentRecoveryStore
{
    public const int MaximumEntries = 100;
    public const long MaximumTotalBytes = 512L * 1024 * 1024;
    public const int MaximumEditorStateBytes = 2 * 1024 * 1024;
    private const int MaximumManifestBytes = MaximumEditorStateBytes + 65536;
    private readonly string directory;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, long> epochs = new();
    private readonly ConcurrentDictionary<string, (long Revision, long Draft)> latest = new();
    public DocumentRecoveryStore(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("The recovery directory must be an absolute path.");
        this.directory = Path.GetFullPath(directory); Directory.CreateDirectory(this.directory);
        if (new DirectoryInfo(this.directory).LinkTarget is not null) throw new IOException("The recovery directory must not be a symbolic link.");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(this.directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    public long BeginCheckpoint(string id) { ValidateId(id); return epochs.GetOrAdd(id, 0); }
    public async Task<JsonObject> CheckpointAsync(DocumentRecoverySnapshot snapshot, long epoch, CancellationToken ct = default)
    {
        ValidateId(snapshot.Id); if (snapshot.Bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The recovery document exceeds 64 MiB.");
        ValidateEditorState(snapshot.EditorState); ValidateSourceSnapshot(snapshot); await gate.WaitAsync(ct);
        try
        {
            if (epochs.GetOrAdd(snapshot.Id, 0) != epoch) return new() { ["saved"] = false, ["superseded"] = true };
            if (latest.TryGetValue(snapshot.Id, out var previous) && (snapshot.Revision < previous.Revision || snapshot.Revision == previous.Revision && snapshot.DraftGeneration < previous.Draft)) return new() { ["saved"] = false, ["superseded"] = true };
            var folder = EntryDirectory(snapshot.Id); var folders = Directory.EnumerateDirectories(directory).Take(MaximumEntries + 1).ToArray();
            if (!Directory.Exists(folder) && folders.Length >= MaximumEntries) throw new DocumentOperationException("RECOVERY_LIMIT", "Recovery storage holds 100 documents. Review or discard older recovery entries before creating another checkpoint.");
            var total = folders.Where(path => !PathEquals(path, folder)).Sum(FolderBytes);
            if (total + snapshot.Bytes.Length + Encoding.UTF8.GetByteCount(snapshot.EditorState.ToJsonString()) > MaximumTotalBytes) throw new DocumentOperationException("RECOVERY_LIMIT", "Recovery storage reached 512 MiB. Review or discard older recovery entries.");
            Directory.CreateDirectory(folder); if (new DirectoryInfo(folder).LinkTarget is not null) throw new IOException("The recovery entry was redirected.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var blob = Guid.NewGuid().ToString("N"); var manifest = new JsonObject
            {
                ["version"] = 1, ["id"] = snapshot.Id, ["path"] = snapshot.Path, ["title"] = snapshot.Path.Length == 0 ? snapshot.SuggestedName : Path.GetFileName(snapshot.Path), ["kind"] = snapshot.Kind, ["blob"] = blob,
                ["unsaved"] = snapshot.Path.Length == 0, ["suggestedName"] = snapshot.SuggestedName,
                ["contentHash"] = DocumentEngine.Fingerprint(snapshot.Bytes), ["fileRevision"] = snapshot.FileRevision, ["sourcePhysicalPath"] = snapshot.SourcePhysicalPath, ["bytes"] = snapshot.Bytes.Length,
                ["revision"] = snapshot.Revision, ["draftGeneration"] = snapshot.DraftGeneration, ["requiresSaveAs"] = snapshot.RequiresSaveAs, ["importedFrom"] = snapshot.ImportedFrom,
                ["editorState"] = snapshot.EditorState.DeepClone(), ["capturedAt"] = snapshot.CapturedAt.ToString("O")
            };
            var raw = Encoding.UTF8.GetBytes(manifest.ToJsonString()); if (raw.Length > MaximumManifestBytes) throw new InvalidDataException("Recovery metadata exceeds its 2 MiB limit.");
            var blobPath = Path.Combine(folder, blob + ".bin"); await AtomicWriteAsync(blobPath, snapshot.Bytes, ct);
            // Publishing the manifest is the commit point. An interrupted blob write cannot replace the previous checkpoint.
            if (epochs.GetOrAdd(snapshot.Id, 0) != epoch) { File.Delete(blobPath); return new() { ["saved"] = false, ["superseded"] = true }; }
            await AtomicWriteAsync(Path.Combine(folder, "manifest.json"), raw, ct); latest[snapshot.Id] = (snapshot.Revision, snapshot.DraftGeneration);
            foreach (var old in Directory.EnumerateFiles(folder).Where(path => Path.GetFileName(path) != "manifest.json" && !PathEquals(path, blobPath)).Take(200)) if (new FileInfo(old).LinkTarget is null) File.Delete(old);
            return new() { ["saved"] = true, ["id"] = snapshot.Id, ["generation"] = DocumentEngine.Fingerprint(raw), ["capturedAt"] = snapshot.CapturedAt.ToString("O"), ["bytes"] = snapshot.Bytes.Length };
        }
        finally { gate.Release(); }
    }
    public async Task<JsonArray> ListAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var entries = new JsonArray();
            foreach (var folder in Directory.EnumerateDirectories(directory).OrderBy(path => path, StringComparer.Ordinal).Take(MaximumEntries))
            {
                ct.ThrowIfCancellationRequested(); var id = Path.GetFileName(folder); if (!Guid.TryParseExact(id, "N", out _)) continue;
                var generation = await GenerationAsync(id, ct);
                try
                {
                    var snapshot = await ReadUnlockedAsync(id, generation, ct); var source = await SourceStatusAsync(snapshot, ct);
                    entries.Add(new JsonObject { ["id"] = id, ["generation"] = generation, ["path"] = snapshot.Path, ["title"] = snapshot.Path.Length == 0 ? snapshot.SuggestedName : Path.GetFileName(snapshot.Path), ["kind"] = snapshot.Kind, ["bytes"] = snapshot.Bytes.Length,
                        ["capturedAt"] = snapshot.CapturedAt.ToString("O"), ["revision"] = snapshot.Revision, ["draftGeneration"] = snapshot.DraftGeneration, ["requiresSaveAs"] = snapshot.RequiresSaveAs || source != "unchanged", ["importedFrom"] = snapshot.ImportedFrom,
                        ["status"] = source is "unchanged" or "unsaved" ? "available" : source, ["unsaved"] = snapshot.Path.Length == 0, ["canRestore"] = true });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
                { entries.Add(new JsonObject { ["id"] = id, ["generation"] = generation, ["title"] = "Unreadable recovery entry", ["status"] = "corrupt", ["canRestore"] = false, ["error"] = "The recovery metadata or document checksum is invalid. The original file was not changed." }); }
            }
            return entries;
        }
        finally { gate.Release(); }
    }
    public async Task<DocumentRecoverySnapshot> ReadAsync(string id, string expectedGeneration, CancellationToken ct = default)
    { await gate.WaitAsync(ct); try { return await ReadUnlockedAsync(id, expectedGeneration, ct); } finally { gate.Release(); } }
    private async Task<DocumentRecoverySnapshot> ReadUnlockedAsync(string id, string expectedGeneration, CancellationToken ct)
    {
        var folder = EntryDirectory(id); if (new DirectoryInfo(folder).LinkTarget is not null) throw new IOException("The recovery entry was redirected.");
        var raw = await ReadManifestAsync(Path.Combine(folder, "manifest.json"), ct);
        if (DocumentEngine.Fingerprint(raw) != expectedGeneration) throw new DocumentOperationException("RECOVERY_CHANGED", "The recovery entry changed after review. Refresh the recovery list before continuing.");
        var value = JsonNode.Parse(raw, documentOptions: new() { MaxDepth = 64 })?.AsObject() ?? throw new InvalidDataException("Invalid recovery metadata.");
        if (Input.Number(value, "version") != 1 || Input.Text(value, "id") != id) throw new InvalidDataException("Unsupported recovery format.");
        var blob = Input.Required(value, "blob", 32); ValidateId(blob); var path = Input.Required(value, "path");
        if ((path.Length == 0) != Input.Flag(value, "unsaved")) throw new InvalidDataException("Recovery source path is invalid.");
        var blobPath = Path.Combine(folder, blob + ".bin"); if (new FileInfo(blobPath).LinkTarget is not null) throw new IOException("The recovery data was redirected.");
        var bytes = await DocumentEngine.ReadBoundedAsync(blobPath, ct); if (bytes.LongLength != value["bytes"]?.GetValue<long>() || DocumentEngine.Fingerprint(bytes) != Input.Text(value, "contentHash")) throw new InvalidDataException("Recovery checksum mismatch.");
        var state = value["editorState"] as JsonObject ?? new(); ValidateEditorState(state); var kind = DocumentCapabilities.NormalizeKind(Input.Required(value, "kind", 32));
        if (!DateTimeOffset.TryParse(Input.Text(value, "capturedAt"), out var captured)) throw new InvalidDataException("Invalid recovery date.");
        var fileRevision = Input.Required(value, "fileRevision", 64); var physical = Input.Required(value, "sourcePhysicalPath"); var revision = value["revision"]!.GetValue<long>(); var draft = value["draftGeneration"]!.GetValue<long>();
        var snapshot = new DocumentRecoverySnapshot(id, path, kind, bytes, fileRevision, physical, revision, draft, Input.Flag(value, "requiresSaveAs"), value["importedFrom"]?.GetValue<string>(), (JsonObject)state.DeepClone(), captured, value["suggestedName"]?.GetValue<string>());
        ValidateSourceSnapshot(snapshot); return snapshot;
    }
    public async Task ClearAsync(string id, CancellationToken ct = default)
    {
        ValidateId(id); epochs.AddOrUpdate(id, 1, (_, value) => checked(value + 1)); await gate.WaitAsync(ct);
        try { var folder = EntryDirectory(id); if (Directory.Exists(folder)) { if (new DirectoryInfo(folder).LinkTarget is not null) throw new IOException("The recovery entry was redirected."); Directory.Delete(folder, true); } latest.TryRemove(id, out _); }
        finally { gate.Release(); }
    }
    public async Task DiscardAsync(IReadOnlyList<(string Id, string Generation)> entries, CancellationToken ct = default)
    {
        if (entries.Count is < 1 or > MaximumEntries || entries.Select(x => x.Id).Distinct().Count() != entries.Count) throw new ArgumentException("Choose distinct recovery entries to discard.");
        await gate.WaitAsync(ct);
        try
        {
            foreach (var entry in entries) if (await GenerationAsync(entry.Id, ct) != entry.Generation) throw new DocumentOperationException("RECOVERY_CHANGED", "A recovery entry changed after review. Refresh before discarding it.");
            foreach (var entry in entries)
            {
                epochs.AddOrUpdate(entry.Id, 1, (_, value) => checked(value + 1)); var folder = EntryDirectory(entry.Id);
                if (Directory.Exists(folder)) { if (new DirectoryInfo(folder).LinkTarget is not null) throw new IOException("The recovery entry was redirected."); Directory.Delete(folder, true); } latest.TryRemove(entry.Id, out _);
            }
        }
        finally { gate.Release(); }
    }
    public static async Task<string> SourceStatusAsync(DocumentRecoverySnapshot snapshot, CancellationToken ct = default)
    {
        if (snapshot.Path.Length == 0) { ct.ThrowIfCancellationRequested(); return "unsaved"; }
        try
        {
            if (!File.Exists(snapshot.Path)) return "source-missing";
            if (!PathEquals(ResolvePhysicalPath(snapshot.Path), snapshot.SourcePhysicalPath)) return "source-changed";
            return DocumentEngine.Fingerprint(await DocumentEngine.ReadBoundedAsync(snapshot.Path, ct)) == snapshot.FileRevision ? "unchanged" : "source-changed";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return "source-unavailable"; }
    }
    internal static void ValidateSourceSnapshot(DocumentRecoverySnapshot snapshot)
    {
        if (snapshot.Revision < 0 || snapshot.Revision == long.MaxValue || snapshot.DraftGeneration < 0 || snapshot.DraftGeneration == long.MaxValue)
            throw new InvalidDataException("Invalid recovery source revision.");
        if (snapshot.Path.Length == 0)
        {
            if (snapshot.Kind is not ("text" or "markdown" or "html") || !snapshot.RequiresSaveAs || snapshot.ImportedFrom is not null || snapshot.FileRevision.Length != 0 || snapshot.SourcePhysicalPath.Length != 0
                || snapshot.SuggestedName is null || snapshot.SuggestedName != DocumentEngine.DraftName(snapshot.SuggestedName, snapshot.Kind))
                throw new InvalidDataException("Invalid unsaved source recovery snapshot.");
        }
        else if (!Path.IsPathFullyQualified(snapshot.Path) || !Path.IsPathFullyQualified(snapshot.SourcePhysicalPath) || snapshot.FileRevision.Length != 64 || snapshot.FileRevision.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException("Invalid recovery source snapshot.");
    }
    internal static void ValidateEditorState(JsonObject state)
    {
        if (Encoding.UTF8.GetByteCount(state.ToJsonString()) > MaximumEditorStateBytes) throw new InvalidDataException("Unsaved editor fields exceed the 2 MiB recovery limit.");
        if (state.Any(x => x.Key is not ("version" or "content" or "rows" or "cells" or "pendingOperations" or "editorDrafts"))) throw new ArgumentException("Unknown recovery editor state field.");
        if (state["version"] is not null && state["version"]!.GetValue<int>() != 1) throw new ArgumentException("Unsupported editor recovery state version.");
        foreach (var field in new[] { "rows", "cells", "pendingOperations" }) if (state[field] is not null && state[field] is not JsonArray { Count: <= 50000 }) throw new ArgumentException("Recovery editor fields must be bounded arrays.");
        if (state["editorDrafts"] is not null && state["editorDrafts"] is not JsonObject { Count: <= 1000 }) throw new ArgumentException("Recovery form fields are invalid.");
        if (state["content"] is not null && (state["content"] is not JsonValue content || !content.TryGetValue<string>(out _))) throw new ArgumentException("Recovery text must be a string.");
        foreach (var (field, names) in new[] { ("rows", new[] { "id", "parentId", "text" }), ("cells", new[] { "sheetId", "address", "text" }), ("pendingOperations", new[] { "key", "operation" }) })
            if (state[field] is JsonArray entries)
                foreach (var item in entries)
                    if (item is not JsonObject value || names.Any(name => value[name] is not JsonValue node || !node.TryGetValue<string>(out _)) || field == "pendingOperations" && value["args"] is not JsonObject) throw new ArgumentException("Recovery editor fields contain an invalid entry.");
        if (state["editorDrafts"] is JsonObject drafts && drafts.Any(item => item.Value is not JsonValue value || !value.TryGetValue<string>(out _))) throw new ArgumentException("Recovery form fields must be strings.");
    }
    internal static string ResolvePhysicalPath(string path)
    {
        var full = Path.GetFullPath(path); var root = Path.GetPathRoot(full)!; var current = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part); FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null) current = info.ResolveLinkTarget(true)?.FullName ?? throw new IOException("The source link target is unavailable.");
        }
        return Path.GetFullPath(current);
    }
    private string EntryDirectory(string id) { ValidateId(id); return Path.Combine(directory, id); }
    private static void ValidateId(string id) { if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid recovery entry ID."); }
    private static bool PathEquals(string left, string right) => string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static long FolderBytes(string folder) => new DirectoryInfo(folder).LinkTarget is not null ? MaximumTotalBytes : Directory.EnumerateFiles(folder).Take(202).Sum(path => new FileInfo(path).Length);
    private async Task<string> GenerationAsync(string id, CancellationToken ct)
    {
        var folder = EntryDirectory(id); var manifest = Path.Combine(folder, "manifest.json");
        if (new DirectoryInfo(folder).LinkTarget is not null) return "redirected";
        if (!File.Exists(manifest)) return "missing:" + new DirectoryInfo(folder).LastWriteTimeUtc.Ticks;
        if (new FileInfo(manifest) is { Length: > MaximumManifestBytes } large) return "oversize:" + large.Length + ":" + large.LastWriteTimeUtc.Ticks;
        try { return DocumentEngine.Fingerprint(await ReadManifestAsync(manifest, ct)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return "unreadable:" + new FileInfo(manifest).LastWriteTimeUtc.Ticks; }
    }
    private static async Task<byte[]> ReadManifestAsync(string path, CancellationToken ct)
    {
        if (new FileInfo(path).LinkTarget is not null) throw new IOException("Recovery metadata was redirected.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.Asynchronous);
        if (stream.Length > MaximumManifestBytes) throw new InvalidDataException("Recovery metadata is too large."); using var output = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) { if (output.Length + read > MaximumManifestBytes) throw new InvalidDataException("Recovery metadata is too large."); output.Write(buffer, 0, read); } return output.ToArray();
    }
    private static async Task AtomicWriteAsync(string path, byte[] content, CancellationToken ct)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough)) { await stream.WriteAsync(content, ct); await stream.FlushAsync(ct); stream.Flush(true); }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite); File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
