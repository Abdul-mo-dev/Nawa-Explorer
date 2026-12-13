using System.Text.Json.Nodes;
using Nawa.Core.Models;

namespace Nawa.Core.Security;

/// <summary>Validates privileged host tool requests independently from model instructions and approvals.</summary>
internal sealed class AgentSecurityBroker(AgentSecurityScope scope, Func<string, JsonObject, CancellationToken, Task<JsonNode?>> host)
{
    private readonly Dictionary<string, string> importPreviews = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SafeTools = new(StringComparer.Ordinal)
    {
        "list_files", "read_file", "write_file", "edit_file", "run_command", "web_fetch", "web_search",
        "knowledge_search", "knowledge_status", "knowledge_index_files", "knowledge_jobs", "knowledge_read", "myagent_tools", "myagent_execute",
        "read_document", "open_document", "list_documents", "create_document", "save_document", "export_document", "document_operations", "document_operation",
        "trace_spreadsheet_formula", "read_pdf_objects", "search_media", "generate_image", "connections_accounts", "connection_operation",
        "analytics_catalog", "analytics_dataset", "analytics_query", "analytics_statistics", "analytics_sql", "analytics_preview_import", "analytics_commit_import", "analytics_export",
        "read_mail_merge_data", "preview_mail_merge", "export_mail_merge", "list_results", "check_result", "register_result"
    };

    public async Task AuthorizeAsync(string tool, JsonObject args, CancellationToken ct)
    {
        if (!scope.Policy.Enabled) return;
        if (!SafeTools.Contains(tool) && !tool.StartsWith("mcp_", StringComparison.Ordinal)) throw new UnauthorizedAccessException("This tool has no MXC broker policy.");
        if (tool is "web_fetch" or "web_search" or "search_media" or "generate_image" or "connection_operation" or "myagent_tools" or "myagent_execute") scope.RequireNetwork();
        var write = tool is "write_file" or "edit_file" or "create_document" or "export_document" or "generate_image" or "analytics_export" or "export_mail_merge";
        if (args["path"] is JsonValue path && path.TryGetValue<string>(out var text)) scope.RequirePath(text, write);
        if (args["workingDirectory"] is JsonValue directory && directory.TryGetValue<string>(out var working)) scope.RequirePath(working);
        foreach (var output in args.Strings("outputPaths")) scope.RequirePath(output, write: true);
        foreach (var selected in args.Strings("paths")) scope.RequirePath(selected, write: false);

        if (tool.StartsWith("knowledge_", StringComparison.Ordinal) || tool.StartsWith("myagent_", StringComparison.Ordinal))
        {
            if (scope.Workspace is null) throw new UnauthorizedAccessException("Select a workspace before accessing knowledge with MXC enabled.");
            scope.RequirePath(scope.Workspace);
            if (scope.Policy.NetworkAccess != "allowed" && tool is "knowledge_search" or "knowledge_index_files" or "knowledge_read" or "knowledge_status")
            {
                var settings = await host("knowledge.settings", new(), ct) as JsonObject ?? throw new InvalidOperationException("Cannot verify the knowledge connection's network policy.");
                if (settings.ReadText("backend", "native") == "myagent") scope.RequireNetwork();
            }
        }
        if (args["documentId"] is JsonValue document && document.TryGetValue<string>(out var id))
        {
            var documents = await host("documents.list", new(), ct) as JsonArray ?? throw new InvalidOperationException("Cannot verify the open document's file policy.");
            var current = documents.OfType<JsonObject>().FirstOrDefault(x => x.ReadText("id") == id || x.ReadText("documentId") == id)
                ?? throw new InvalidOperationException("The requested document is no longer open.");
            var file = current.ReadText("path");
            if (file.Length == 0) throw new UnauthorizedAccessException("Save the document to an explicitly granted folder before agent editing with MXC enabled.");
            scope.RequirePath(file, tool is "save_document" or "document_operation");
        }
        // A reviewed document/cloud operation can reference additional local inputs. Validate them too.
        foreach (var key in new[] { "arguments", "args", "recipients", "attachments" }) if (args[key] is { } nested) ValidateNestedPaths(nested);
        if (tool == "analytics_commit_import")
        {
            if (!importPreviews.TryGetValue(args.RequireText("previewId"), out var previewPath))
                throw new UnauthorizedAccessException("Preview this source in the current task before committing it with MXC enabled.");
            scope.RequirePath(previewPath);
        }
        if (tool.StartsWith("analytics_", StringComparison.Ordinal) && tool is not ("analytics_catalog" or "analytics_preview_import"))
        {
            var catalog = await host("analytics.catalog", new JsonObject { ["verifySources"] = false }, ct);
            var ids = args.Strings("datasetIds").Concat(new[] { args.ReadText("datasetId"), args.ReadText("replaceDatasetId") }).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal);
            foreach (var dataset in EnumerateObjects(catalog))
            {
                if (!ids.Contains(dataset.ReadText("id"))) continue;
                var source = dataset.ReadText("sourcePath", dataset.ReadText("path"));
                if (source.Length == 0) throw new UnauthorizedAccessException("This dataset has no verifiable source path.");
                scope.RequirePath(source);
            }
        }
    }

    private void ValidateNestedPaths(JsonNode node)
    {
        if (node is JsonArray array) { foreach (var item in array) if (item is not null) ValidateNestedPaths(item); return; }
        if (node is not JsonObject obj) return;
        foreach (var (key, value) in obj)
        {
            if (key is "path" or "filePath" or "imagePath" or "sourcePath" or "templatePath" or "dataPath" or "audioPath" or "videoPath")
            { if (value is JsonValue text && text.TryGetValue<string>(out var path) && !string.IsNullOrWhiteSpace(path)) scope.RequirePath(path); }
            else if (key is "outputPath" or "destinationPath")
            { if (value is JsonValue text && text.TryGetValue<string>(out var path) && !string.IsNullOrWhiteSpace(path)) scope.RequirePath(path, true); }
            else if (value is JsonObject or JsonArray) ValidateNestedPaths(value);
        }
    }

    private static IEnumerable<JsonObject> EnumerateObjects(JsonNode? node)
    {
        if (node is JsonObject obj) { yield return obj; foreach (var child in obj.Select(x => x.Value)) foreach (var item in EnumerateObjects(child)) yield return item; }
        else if (node is JsonArray array) foreach (var child in array) foreach (var item in EnumerateObjects(child)) yield return item;
    }

    public JsonNode? FilterResult(string tool, JsonNode? result)
    {
        if (!scope.Policy.Enabled || result is null) return result;
        if (tool == "analytics_preview_import" && result is JsonObject preview && preview.ReadText("previewId") is { Length: > 0 } id)
        {
            var path = preview.RequireText("path"); scope.RequirePath(path); importPreviews[id] = path;
        }
        if (tool is "list_documents" or "analytics_catalog" || tool.StartsWith("knowledge_", StringComparison.Ordinal)) FilterSources(result);
        return result;
    }

    private void FilterSources(JsonNode node)
    {
        if (node is JsonArray array)
            foreach (var item in array.ToArray())
            {
                if (item is JsonObject source && source.ReadText("path", source.ReadText("sourcePath")) is { Length: > 0 } path && !scope.CanRead(path)) array.Remove(item);
                else if (item is not null) FilterSources(item);
            }
        else if (node is JsonObject obj) foreach (var child in obj.Select(x => x.Value)) if (child is not null) FilterSources(child);
    }
}
