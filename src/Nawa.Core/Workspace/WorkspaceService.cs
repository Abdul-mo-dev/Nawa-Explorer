using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Core.Workspace;

public sealed class WorkspaceService : INawaModule
{
    private readonly NawaEnvironment environment;
    private readonly NawaEventBus events;
    private readonly AtomicJsonStore roots;
    public WorkspaceService(NawaEnvironment environment, NawaEventBus events)
    {
        this.environment = environment; this.events = events;
        roots = new(Path.Combine(environment.DataDirectory, "workspaces.json"), () => new() { ["roots"] = new JsonArray(), ["recents"] = new JsonArray(), ["starred"] = new JsonArray() });
    }
    public bool CanHandle(string method) => method.StartsWith("workspaces.", StringComparison.Ordinal) || method.StartsWith("files.", StringComparison.Ordinal);
    public async Task<JsonArray> ListRootsAsync(CancellationToken ct = default) => (JsonArray)(await roots.ReadAsync(ct))["roots"]!.DeepClone();
    public async Task<string> RootPathAsync(string id, CancellationToken ct = default) => (await ListRootsAsync(ct)).OfType<JsonObject>().FirstOrDefault(x => x.Text("id") == id)?.Required("path") ?? throw new KeyNotFoundException("Workspace not found.");
    public static string CanonicalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) throw new ArgumentException("Choose an absolute file or folder path.");
        return Path.GetFullPath(path);
    }
    public static string Kind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".docx" or ".docm" or ".dotx" or ".dotm" or ".doc" or ".dot" or ".odt" or ".ott" or ".rtf" or ".hwp" or ".hwpx" => "docs",
        ".xlsx" or ".xlsm" or ".xltx" or ".xltm" or ".xls" or ".xlsb" or ".ods" or ".ots" or ".csv" or ".tsv" => "sheets",
        ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" or ".ppt" or ".pps" or ".pot" or ".odp" or ".otp" => "slides", ".pdf" => "pdf", ".md" or ".markdown" => "markdown", ".html" or ".htm" => "html",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" => "image",
        ".mp3" or ".wav" or ".ogg" or ".m4a" or ".flac" => "audio", ".mp4" or ".webm" or ".mov" or ".m4v" => "video", _ => "text"
    };
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        switch (method)
        {
            case "workspaces.list": return await ListRootsAsync(ct);
            case "workspaces.add":
            {
                var path = CanonicalPath(args.Required("path"));
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
                path = new DirectoryInfo(path).ResolveLinkTarget(true)?.FullName ?? path;
                var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)))[..20].ToLowerInvariant();
                var entry = new JsonObject { ["id"] = id, ["name"] = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), ["path"] = path };
                await roots.UpdateAsync(state => { var list = (JsonArray)state["roots"]!; if (!list.OfType<JsonObject>().Any(x => x.Text("id") == id)) list.Add(entry.DeepClone()); return state; }, ct);
                events.Publish("workspaces.changed"); return entry;
            }
            case "workspaces.remove":
                await roots.UpdateAsync(state => { var list = (JsonArray)state["roots"]!; var entry = list.OfType<JsonObject>().FirstOrDefault(x => x.Text("id") == args.Required("id")); if (entry is not null) list.Remove(entry); return state; }, ct);
                events.Publish("workspaces.changed"); return JsonValue.Create(true);
            case "files.list":
            {
                var path = args.Text("path") ?? await RootPathAsync(args.Required("workspaceId"), ct);
                var directory = new DirectoryInfo(CanonicalPath(path));
                return new JsonArray(directory.EnumerateFileSystemInfos().Where(x => !x.Attributes.HasFlag(FileAttributes.Hidden) && x.Name is not ".git" and not "node_modules")
                    .OrderByDescending(x => x is DirectoryInfo).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Take(10000).Select(Describe).Cast<JsonNode?>().ToArray());
            }
            case "files.read":
            {
                var path = CanonicalPath(args.Required("path")); var info = new FileInfo(path);
                if (info.Length > 8 * 1024 * 1024) throw new IOException("This file is too large for the text editor. Open it in its document editor.");
                return new JsonObject { ["path"] = path, ["content"] = await File.ReadAllTextAsync(path, ct), ["revision"] = await FingerprintAsync(path, ct) };
            }
            case "files.write":
            {
                var path = CanonicalPath(args.Required("path"));
                if (args.Text("revision") is { } expected && File.Exists(path) && await FingerprintAsync(path, ct) != expected) throw new IOException("This file changed outside Nawa. Reload before saving.");
                await AtomicJsonStore.WriteFileAsync(path, args.Text("content") ?? "", ct); events.Publish("files.changed", new JsonObject { ["path"] = path }); return new JsonObject { ["path"] = path, ["revision"] = await FingerprintAsync(path, ct) };
            }
            case "files.create":
            {
                var path = CanonicalPath(args.Required("path"));
                if (File.Exists(path) || Directory.Exists(path)) throw new IOException("An item already exists at this path.");
                if (args.Text("kind") == "folder") Directory.CreateDirectory(path);
                else { Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllTextAsync(path, args.Text("content") ?? "", ct); }
                events.Publish("files.changed"); return new JsonObject { ["path"] = path };
            }
            case "files.rename":
            {
                var path = CanonicalPath(args.Required("path")); var name = args.Required("name");
                if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\')) throw new ArgumentException("Enter a valid file name without a folder path.");
                var target = Path.Combine(Path.GetDirectoryName(path)!, name);
                if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target, false);
                events.Publish("files.changed"); return new JsonObject { ["path"] = target };
            }
            case "files.copy":
            case "files.move":
            {
                var path = CanonicalPath(args.Required("path"));
                var move = method == "files.move";
                if (move && (await ListRootsAsync(ct)).OfType<JsonObject>().Any(root => WorkspaceFileTransfer.IsWithin(root.Required("path"), path)))
                    throw new IOException("A registered workspace folder cannot be moved. Remove it from Nawa first.");
                var destination = await WorkspaceFileTransfer.TransferAsync(path, args.Required("destinationDirectory"), move, ct,
                    progress: value => events.Publish("files.transfer.progress", new JsonObject
                    {
                        ["source"] = path, ["destination"] = value.Destination,
                        ["completedEntries"] = value.CompletedEntries, ["totalEntries"] = value.TotalEntries,
                        ["copiedBytes"] = value.CopiedBytes, ["totalBytes"] = value.TotalBytes
                    }));
                events.Publish("files.changed", new JsonObject { ["path"] = destination, ["source"] = path, ["operation"] = move ? "move" : "copy" });
                return new JsonObject { ["path"] = destination };
            }
            case "files.delete":
            {
                var path = CanonicalPath(args.Required("path"));
                if (Path.TrimEndingDirectorySeparator(path) == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!)) throw new ArgumentException("A filesystem root cannot be removed.");
                var id = Guid.NewGuid().ToString("N"); var trash = Path.Combine(environment.DataDirectory, "trash", id); Directory.CreateDirectory(trash);
                await AtomicJsonStore.WriteFileAsync(Path.Combine(trash, "manifest.json"), new JsonObject { ["path"] = path, ["deletedAt"] = DateTimeOffset.UtcNow.ToString("O") }.ToJsonString(), ct);
                var destination = Path.Combine(trash, "item");
                if (Directory.Exists(path)) Directory.Move(path, destination); else File.Move(path, destination, false);
                events.Publish("files.changed"); return new JsonObject { ["trashId"] = id, ["path"] = path };
            }
            case "files.restore":
            {
                var id = args.Required("id"); if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid trash entry.");
                var directory = Path.Combine(environment.DataDirectory, "trash", id); var manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "manifest.json"), ct))!.AsObject();
                var destination = manifest.Required("path"); if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("The original location is already occupied.");
                var item = Path.Combine(directory, "item"); if (Directory.Exists(item)) Directory.Move(item, destination); else File.Move(item, destination, false);
                Directory.Delete(directory, true); events.Publish("files.changed"); return manifest;
            }
            case "files.search":
            {
                var query = args.Required("query"); var selected = args.Text("workspaceId");
                string[] searchRoots;
                if (args.Text("path") is { Length: > 0 } requestedPath)
                {
                    var path = CanonicalPath(requestedPath);
                    if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
                    searchRoots = [path];
                }
                else searchRoots = (await ListRootsAsync(ct)).OfType<JsonObject>().Where(x => selected is null || x.Text("id") == selected).Select(x => x.Required("path")).ToArray();
                return await Task.Run(() =>
                {
                    var result = new JsonArray();
                    foreach (var root in searchRoots)
                    foreach (var file in EnumerateFiles(root, ct))
                    {
                        if (Path.GetFileName(file).Contains(query, StringComparison.CurrentCultureIgnoreCase)) result.Add(Describe(new FileInfo(file)));
                        if (result.Count >= 200) return result;
                    }
                    return result;
                }, ct);
            }
            case "files.recents": return (await roots.ReadAsync(ct))["recents"]!.DeepClone();
            case "files.starred": return (await roots.ReadAsync(ct))["starred"]!.DeepClone();
            case "files.star":
                return await roots.UpdateAsync(state => { var list = state["starred"]!.AsArray(); var path = CanonicalPath(args.Required("path")); var found = list.FirstOrDefault(x => x?.GetValue<string>() == path); if (found is null) list.Add(path); else list.Remove(found); return state; }, ct);
            default: throw new NotSupportedException(method);
        }
    }
    public async Task RecordRecentAsync(string path, CancellationToken ct = default) => _ = await roots.UpdateAsync(state =>
    {
        var old = state["recents"]!.AsArray().OfType<JsonObject>().Where(x => x.Text("path") != path).Take(99).Select(x => x.DeepClone()).ToArray();
        state["recents"] = new JsonArray(new[] { (JsonNode)new JsonObject { ["path"] = path, ["name"] = Path.GetFileName(path), ["kind"] = Kind(path), ["openedAt"] = DateTimeOffset.UtcNow.ToString("O") } }.Concat(old).ToArray()); return state;
    }, ct);
    public static IEnumerable<string> EnumerateFiles(string root, CancellationToken ct = default)
    {
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested(); var directory = pending.Pop(); FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(directory).GetFileSystemInfos(); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.Name is ".git" or "node_modules" or "bin" or "obj" or ".venv") continue;
                if (entry is DirectoryInfo) pending.Push(entry.FullName); else yield return entry.FullName;
            }
        }
    }
    public static async Task<string> FingerprintAsync(string path, CancellationToken ct = default)
    { await using var stream = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant(); }
    private static JsonObject Describe(FileSystemInfo info) => new()
    {
        ["name"] = info.Name, ["path"] = info.FullName, ["isDirectory"] = info is DirectoryInfo, ["kind"] = info is DirectoryInfo ? "folder" : Kind(info.FullName),
        ["size"] = info is FileInfo file ? file.Length : 0, ["modifiedAt"] = info.LastWriteTimeUtc.ToString("O")
    };
}
