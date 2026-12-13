using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Cli;

/// <summary>A process-independent reviewed import request; previews themselves remain ephemeral.</summary>
public static class ReviewedAnalyticsImport
{
    public static async Task<JsonNode?> RunAsync(INawaApi api, JsonObject request, CancellationToken ct = default)
    {
        if (request.Any(x => x.Key is not ("source" or "review")) || request["source"] is not JsonObject source || request["review"] is not JsonObject review)
            throw new ArgumentException("Reviewed import requires source (preview options) and review (explicit schema, sourceHash and grain) objects.");
        var sourceKeys = new HashSet<string>(["path", "sheet", "delimiter", "headerRow", "firstDataRow", "lastDataRow", "skipRows", "culture", "name"], StringComparer.Ordinal);
        var reviewKeys = new HashSet<string>(["sourceHash", "reviewed", "grain", "columns", "key", "culture", "invalidValues", "replaceDatasetId", "expectedGeneration", "name"], StringComparer.Ordinal);
        if (source.Any(x => !sourceKeys.Contains(x.Key)) || review.Any(x => !reviewKeys.Contains(x.Key))) throw new ArgumentException("The import contains an unknown preview or review field.");
        if (!review.Flag("reviewed") || review["columns"] is not JsonArray { Count: > 0 }) throw new ArgumentException("Explicitly review the source sample, columns, types and row grain before importing.");
        var hash = review.Required("sourceHash"); _ = review.Required("grain"); _ = review.Required("invalidValues");
        var preview = await api.InvokeAsync("analytics.previewImport", (JsonObject)source.DeepClone(), ct) as JsonObject ?? throw new InvalidOperationException("The import preview did not return a result.");
        if (preview.Text("sourceHash") != hash) throw new IOException("The source no longer matches the reviewed hash. Preview and review the current file before importing.");
        var commit = (JsonObject)review.DeepClone(); commit["previewId"] = preview.Required("previewId");
        return await api.InvokeAsync("analytics.commitImport", commit, ct);
    }
}
