using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Documents;

namespace Nawa.Remote;

/// <summary>Remote users own one files directory. A browser approval never grants host shell execution or another user's data.</summary>
public sealed class RemoteAccessPolicy : INawaAccessPolicy
{
    private readonly string physicalRoot;
    private readonly string artifacts;
    private int suspended;
    internal void SetSuspended(bool value) => Volatile.Write(ref suspended, value ? 1 : 0);
    private void DemandActive() { if (Volatile.Read(ref suspended) != 0) throw new UnauthorizedAccessException("This account is disabled. Sign in after an administrator restores access."); }
    public string Root { get; }
    private static readonly HashSet<string> AllowedOperations = new(StringComparer.Ordinal)
    {
        "settings.get", "settings.update", "system.info", "models.list", "models.embed",
        "conversations.list", "conversations.create", "conversations.get", "conversations.update", "conversations.delete",
        "chat.send", "chat.cancel", "chat.status", "chat.retrySave", "chat.options.get", "chat.options.set", "chat.context", "chat.results.list", "chat.results.check", "chat.results.register",
        "approvals.list", "approvals.decide", "workspaces.list", "workspaces.add", "workspaces.remove",
        "files.list", "files.read", "files.write", "files.create", "files.rename", "files.delete", "files.restore", "files.search", "files.recents", "files.starred", "files.star",
        "documents.open", "documents.new", "documents.generate", "documents.list", "documents.read", "documents.get", "documents.readText", "documents.bytes", "documents.extract", "documents.capabilities", "documents.operations",
        "documents.execute", "documents.setText", "documents.undo", "documents.redo", "documents.dirty", "documents.save", "documents.saveAs", "documents.export", "documents.close", "documents.ocr.status", "documents.pdfObjects", "documents.trace", "documents.mailmerge.import", "documents.mailmerge.preview", "documents.mailmerge.export",
        "documents.recovery.list", "documents.recovery.restore", "documents.recovery.discard", "documents.recovery.checkpoint",
        "knowledge.settings", "knowledge.status", "knowledge.inventory", "knowledge.index", "knowledge.cancel", "knowledge.jobs", "knowledge.search", "knowledge.read", "knowledge.verify", "knowledge.remove",
        "analytics.catalog", "analytics.dataset", "analytics.previewImport", "analytics.commitImport", "analytics.query", "analytics.statistics", "analytics.sql", "analytics.export", "analytics.remove", "analytics.cancel", "analytics.jobs",
        "guide.topics", "guide.get", "guide.search", "skills.resolve", "skills.list", "connections.accounts"
    };
    private static readonly HashSet<string> AllowedTools = new(StringComparer.Ordinal)
    {
        "list_files", "read_file", "write_file", "edit_file", "web_fetch", "web_search", "knowledge_search", "knowledge_read", "knowledge_verify", "knowledge_index", "knowledge_inventory",
        "read_document", "open_document", "list_documents", "create_document", "save_document", "export_document", "document_operations", "document_operation", "read_pdf_objects", "trace_spreadsheet_formula", "read_mail_merge_data", "preview_mail_merge", "export_mail_merge",
        "analytics_catalog", "analytics_dataset", "analytics_query", "analytics_statistics", "analytics_sql", "analytics_preview_import", "analytics_commit_import", "analytics_export",
        "list_results", "check_result", "register_result", "connections_accounts"
    };
    private static readonly HashSet<string> PathKeys = new(StringComparer.OrdinalIgnoreCase) { "path", "paths", "filePath", "filePaths", "workspacePath", "workingDirectory", "directory", "directories", "sourcePath", "destinationPath", "outputPaths", "imagePath", "attachmentPath", "defaultSaveDirectory", "sourceFile", "imageFile", "file", "pfxPath", "outputDirectory", "recipientsPath" };
    private static readonly HashSet<string> SettingKeys = new(StringComparer.Ordinal)
        { "language", "theme", "documentTheme", "pattern", "fontSize", "defaultModelId", "embeddingModelId", "imageModelId", "maxToolRounds", "systemPrompt", "chunkSize", "chunkOverlap", "retrievalLimit", "defaultSaveDirectory", "showToolDetails" };

    public RemoteAccessPolicy(string root, string artifactDirectory)
    {
        Root = Path.GetFullPath(root); Directory.CreateDirectory(Root); physicalRoot = Physical(Root);
        artifacts = Path.GetFullPath(artifactDirectory); Directory.CreateDirectory(artifacts);
        if (Physical(artifacts) != artifacts) throw new IOException("The private artifacts directory must not be redirected.");
    }
    public string Resolve(string path, bool allowArtifacts = false)
    {
        DemandActive();
        if (string.IsNullOrWhiteSpace(path) || path.Length > 32768 || path.Contains('\0') || path.StartsWith("\\\\", StringComparison.Ordinal)) throw new UnauthorizedAccessException("Choose a path within your own Files area.");
        var requested = Path.GetFullPath(path, Root); var physical = Physical(requested);
        if (!Comparer.Equals(physicalRoot, Physical(Root)) || !Within(physicalRoot, physical) && !(allowArtifacts && Comparer.Equals(artifacts, Physical(artifacts)) && Within(artifacts, physical)))
            throw new UnauthorizedAccessException("The path is outside your Files area or has been redirected.");
        return physical;
    }
    public JsonObject PrepareOperation(string method, JsonObject arguments)
    {
        DemandActive();
        if (!AllowedOperations.Contains(method)) throw new UnauthorizedAccessException("This operation is unavailable in the remote workspace: " + method);
        var result = (JsonObject)arguments.DeepClone();
        if (method == "settings.update")
        {
            var patch = result["patch"] as JsonObject ?? result;
            if (patch.Any(x => !SettingKeys.Contains(x.Key))) throw new UnauthorizedAccessException("That setting is managed by the server owner.");
        }
        NormalizeRequest(result, method is "documents.open" or "documents.extract" or "documents.read" or "chat.send" or "chat.results.register", method == "documents.execute" ? MotionArguments(result) : null,
            method is "documents.mailmerge.preview" or "documents.mailmerge.export");
        if (method is "files.delete" or "files.rename" && result["path"] is JsonValue path && Comparer.Equals(path.GetValue<string>(), physicalRoot)) throw new UnauthorizedAccessException("The root Files folder cannot be renamed or deleted.");
        return result;
    }
    public JsonObject PrepareAgentInput(JsonObject arguments)
    {
        DemandActive();
        var result = (JsonObject)arguments.DeepClone(); Normalize(result, true);
        result["workspacePath"] ??= Root;
        return result;
    }
    public bool AllowsAgentTool(string tool) => Volatile.Read(ref suspended) == 0 && AllowedTools.Contains(tool);
    public JsonObject PrepareAgentTool(string tool, JsonObject arguments, string? workspace)
    {
        if (!AllowsAgentTool(tool)) throw new UnauthorizedAccessException("The remote agent cannot execute that tool.");
        if (workspace is not null) _ = Resolve(workspace);
        var result = (JsonObject)arguments.DeepClone(); NormalizeRequest(result, tool is "read_file" or "read_document" or "open_document" or "check_result" or "register_result", tool == "document_operation" ? MotionArguments(result) : null,
            tool is "preview_mail_merge" or "export_mail_merge");
        return result;
    }
    private void NormalizeRequest(JsonObject request, bool allowArtifacts, JsonObject? motionArguments, bool recipientData)
    {
        // Recipient column names are document data, never executable file parameters.
        // Only these fixed mail-merge contracts receive this narrow exception.
        var fields = recipientData ? new[] { "record", "records" } : [];
        var retained = fields.Where(request.ContainsKey).ToDictionary(k => k, k => request[k]);
        foreach (var key in retained.Keys) request.Remove(key);
        try { Normalize(request, allowArtifacts, motionArguments: motionArguments); }
        finally { foreach (var (key, value) in retained) request[key] = value; }
    }
    private static JsonObject? MotionArguments(JsonObject request)
    {
        if (request["operation"]?.GetValue<string>() != "set_shape_animation" || request["args"] is not JsonObject args || args["type"]?.GetValue<string>() != "motion") return null;
        var path = args["path"]?.GetValue<string>() ?? "";
        if (path.Length > 16384 || !PresentationPlayback.TryMotion(path, .5, out _, out _)) throw new ArgumentException("The motion path is invalid.");
        return args;
    }
    private void Normalize(JsonNode? node, bool allowArtifacts, bool isPath = false, int depth = 0, JsonObject? motionArguments = null)
    {
        if (depth > 40) throw new ArgumentException("Arguments are too deeply nested.");
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(x => x.Key).ToArray())
            {
                if (key == "path" && ReferenceEquals(obj, motionArguments)) continue;
                if (PathKeys.Contains(key) && obj[key] is JsonValue value && value.TryGetValue<string>(out var path)) obj[key] = Resolve(path, allowArtifacts);
                else Normalize(obj[key], allowArtifacts, PathKeys.Contains(key), depth + 1, motionArguments);
            }
        }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++)
                if (isPath && array[i] is JsonValue value && value.TryGetValue<string>(out var path)) array[i] = Resolve(path, allowArtifacts);
                else Normalize(array[i], allowArtifacts, false, depth + 1, motionArguments);
    }
    private static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static bool Within(string root, string path) => Comparer.Equals(root, path) || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string Physical(string path)
    {
        var root = Path.GetPathRoot(path)!; var current = root;
        foreach (var part in path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part); FileSystemInfo item = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException("Linked paths are unavailable in remote Files.");
        }
        return Path.GetFullPath(current);
    }
}
