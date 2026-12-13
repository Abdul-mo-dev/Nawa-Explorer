using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Contracts;

namespace Nawa.Core.Knowledge;

public sealed partial class KnowledgeService
{
    private sealed record SearchCandidate(string Id, string WorkspaceId, string Path, string Text, int Position, JsonObject Citation, double Score);
    private async Task<JsonArray> SearchAsync(JsonObject args, CancellationToken ct)
    {
        var query = args.Required("query").Trim(); if (query.Length is < 1 or > 4000) throw new ArgumentException("Use a knowledge query between 1 and 4,000 characters.");
        var workspaceId = args.Text("workspaceId"); var paths = ReadPaths(args); if (paths is not null && workspaceId is null) throw new ArgumentException("Select a workspace when restricting knowledge to individual files.");
        var options = await OptionsAsync(ct); var limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? options.Limit, 1, 50);
        if (options.Backend == "myagent") return await SearchMyAgentAsync(query, workspaceId, paths, limit, options, ct);
        var sources = (await SourcesAsync(workspaceId, paths, ct)).Where(x => x.Backend == "native" && x.Status == "indexed").ToDictionary(x => (x.WorkspaceId, x.Path));
        if (sources.Count == 0) return [];
        var vector = Array.Empty<float>(); var profile = options.ConfigurationHash + ":lexical"; var lexicalFallback = false;
        if (options.ModelId.Length > 0)
        {
            try { var response = await EmbedAsync(options.ModelId, [query], ct); vector = ReadVector(response["vectors"]?[0]); profile = options.ConfigurationHash + ":" + response.Required("profile"); }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or IOException or InvalidOperationException or ArgumentException or OperationCanceledException)
            { vector = []; lexicalFallback = true; }
        }
        var rawTokens = Regex.Matches(query, @"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Select(m => m.Value).Take(20).ToArray();
        var cjkTokens = rawTokens.Where(value => Regex.IsMatch(value, @"[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]", RegexOptions.CultureInvariant)).ToArray();
        var candidates = new Dictionary<string, SearchCandidate>(); var live = new Dictionary<(string Workspace, string Path), bool>(); var usedSemantic = false; var semanticTruncated = false;
        using var db = Open();
        async Task<bool> IsCurrentAsync(string id, string path)
        {
            var key = (id, path); if (live.TryGetValue(key, out var current)) return current;
            return live[key] = sources.TryGetValue(key, out var source) && (source.Profile == profile || lexicalFallback && source.Profile.StartsWith(options.ConfigurationHash + ":", StringComparison.Ordinal)) && (await SourceStatusAsync(source, options, false, ct)).Status == "indexed";
        }
        async Task LexicalAsync(string where, Action<Microsoft.Data.Sqlite.SqliteCommand> parameters, string order)
        {
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT c.id,c.workspace_id,c.path,c.text,c.position,c.citation FROM " + (where.Contains("MATCH", StringComparison.Ordinal) ? "chunks_fts f JOIN chunks c ON c.id=f.id" : "chunks c") + " JOIN indexed_files i ON i.path=c.path AND i.workspace_id=c.workspace_id WHERE i.status='indexed' AND i.backend='native' AND (c.profile=$profile OR ($fallback=1 AND c.profile LIKE $prefix)) AND ($workspace IS NULL OR c.workspace_id=$workspace) AND " + where + order + " LIMIT 1000";
            cmd.Parameters.AddWithValue("$workspace", (object?)workspaceId ?? DBNull.Value); cmd.Parameters.AddWithValue("$profile", profile); cmd.Parameters.AddWithValue("$fallback", lexicalFallback ? 1 : 0); cmd.Parameters.AddWithValue("$prefix", options.ConfigurationHash + ":%"); parameters(cmd);
            var rowsData = new List<SearchCandidate>(); using (var rows = await cmd.ExecuteReaderAsync(ct)) while (await rows.ReadAsync(ct)) rowsData.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetInt32(4), JsonNode.Parse(rows.GetString(5))!.AsObject(), 0));
            var rank = 0; foreach (var row in rowsData)
            {
                if (!await IsCurrentAsync(row.WorkspaceId, row.Path)) continue;
                candidates[row.Id] = row with { Score = (candidates.GetValueOrDefault(row.Id)?.Score ?? 0) + 1d / (60 + ++rank) };
            }
        }
        if (rawTokens.Length > 0) await LexicalAsync("chunks_fts MATCH $query", cmd => cmd.Parameters.AddWithValue("$query", string.Join(" OR ", rawTokens.Select(value => '"' + value.Replace("\"", "\"\"") + '"'))), " ORDER BY bm25(chunks_fts)");
        if (candidates.Count == 0 || cjkTokens.Length > 0)
        {
            var substrings = cjkTokens.Length > 0 ? cjkTokens : [query];
            await LexicalAsync("(" + string.Join(" OR ", substrings.Select((_, i) => $"instr(lower(c.text),lower($term{i}))>0")) + ")", cmd => { for (var i = 0; i < substrings.Length; i++) cmd.Parameters.AddWithValue("$term" + i, substrings[i]); }, "");
        }
        if (vector.Length > 0)
        {
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT c.id,c.workspace_id,c.path,c.text,c.position,c.citation,c.vector FROM chunks c JOIN indexed_files i ON i.path=c.path AND i.workspace_id=c.workspace_id WHERE i.status='indexed' AND i.backend='native' AND ($workspace IS NULL OR c.workspace_id=$workspace) AND c.vector IS NOT NULL AND c.profile=$profile ORDER BY c.workspace_id,c.path,c.position LIMIT 50001";
            cmd.Parameters.AddWithValue("$workspace", (object?)workspaceId ?? DBNull.Value); cmd.Parameters.AddWithValue("$profile", profile); var ranked = new List<SearchCandidate>();
            using (var rows = await cmd.ExecuteReaderAsync(ct))
            {
                var read = 0; while (await rows.ReadAsync(ct))
                {
                    if (++read > 50000) { semanticTruncated = true; break; }
                    if (!sources.ContainsKey((rows.GetString(1), rows.GetString(2)))) continue;
                    var stored = Decode((byte[])rows[6]); if (stored.Length != vector.Length) continue;
                    ranked.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetInt32(4), JsonNode.Parse(rows.GetString(5))!.AsObject(), Cosine(vector, stored)));
                }
            }
            var rank = 0; foreach (var row in ranked.OrderByDescending(x => x.Score))
            {
                if (!await IsCurrentAsync(row.WorkspaceId, row.Path)) continue;
                usedSemantic = true; candidates[row.Id] = row with { Score = (candidates.GetValueOrDefault(row.Id)?.Score ?? 0) + 1d / (60 + ++rank) }; if (rank >= 100) break;
            }
        }
        var chosen = candidates.Values.OrderByDescending(x => x.Score).ThenBy(x => x.Path, Paths).ThenBy(x => x.Position).Take(limit).ToArray();
        var results = new JsonArray(); var budget = 60000;
        foreach (var match in chosen)
        {
            if (match.Text.Length > budget) break; budget -= match.Text.Length; var source = sources[(match.WorkspaceId, match.Path)];
            var warnings = source.Metadata["warnings"]?.DeepClone() as JsonArray ?? []; if (semanticTruncated) warnings.Add("Semantic ranking covered the first 50,000 indexed passages. Restrict the selected files for a complete smaller search.");
            if (lexicalFallback) warnings.Add("Semantic retrieval was unavailable. These results use keyword retrieval over current source-verified text; no unavailable embedding vectors were used.");
            results.Add(new JsonObject { ["workspaceId"] = source.WorkspaceId, ["path"] = source.Path, ["text"] = match.Text, ["chunkIndex"] = match.Position, ["score"] = match.Score, ["retrieval"] = usedSemantic ? "hybrid" : "keyword", ["sourceHash"] = source.Hash, ["profile"] = source.Profile, ["citationId"] = CitationId(source, match.Position), ["citation"] = match.Citation.DeepClone(), ["partial"] = source.Metadata["partial"]?.DeepClone() ?? JsonValue.Create(false), ["warnings"] = warnings, ["verifiedAt"] = DateTimeOffset.UtcNow.ToString("O") });
        }
        // Preserve the requested primary-hit count. Context is nested instead of duplicating result cards.
        var used = chosen.Select(match => (match.WorkspaceId, match.Path, match.Position)).ToHashSet();
        foreach (var hit in results.OfType<JsonObject>().Take(2))
        {
            var source = sources[(hit.Required("workspaceId"), hit.Required("path"))]; var position = hit["chunkIndex"]!.GetValue<int>(); var neighbors = new JsonArray();
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT position,text,citation FROM chunks WHERE workspace_id=$workspace AND path=$path AND profile=$profile AND position IN ($before,$after) ORDER BY position";
            cmd.Parameters.AddWithValue("$workspace", source.WorkspaceId); cmd.Parameters.AddWithValue("$path", source.Path); cmd.Parameters.AddWithValue("$profile", source.Profile); cmd.Parameters.AddWithValue("$before", position - 1); cmd.Parameters.AddWithValue("$after", position + 1);
            using var rows = await cmd.ExecuteReaderAsync(ct);
            while (await rows.ReadAsync(ct))
            {
                var index = rows.GetInt32(0); var text = rows.GetString(1); var citation = JsonNode.Parse(rows.GetString(2))!.AsObject();
                if (used.Contains((source.WorkspaceId, source.Path, index)) || text.Length > budget || !SameSourceRegion(hit["citation"]!.AsObject(), citation)) continue;
                used.Add((source.WorkspaceId, source.Path, index)); budget -= text.Length;
                neighbors.Add(new JsonObject { ["text"] = text, ["chunkIndex"] = index, ["citationId"] = CitationId(source, index), ["citation"] = citation, ["neighbor"] = true });
            }
            if (neighbors.Count > 0) hit["neighbors"] = neighbors;
        }
        // Revalidate each distinct source after both ranking and context retrieval.
        var final = new HashSet<(string Workspace, string Path)>();
        foreach (var key in results.OfType<JsonObject>().Select(hit => (hit.Required("workspaceId"), hit.Required("path"))).Distinct())
            if ((await SourceStatusAsync(sources[key], options, false, ct)).Status == "indexed") final.Add(key);
        foreach (var hit in results.OfType<JsonObject>().ToArray())
            if (!final.Contains((hit.Required("workspaceId"), hit.Required("path")))) results.Remove(hit);
        return results;
    }
    private static bool SameSourceRegion(JsonObject left, JsonObject right) => new[] { "pageNumber", "sheetName", "slideNumber", "sectionPath", "attachment" }.All(key => JsonNode.DeepEquals(left[key], right[key]));
    private static string CitationId(IndexedSource source, int position) => "rag:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source.WorkspaceId + ":" + source.Path)))[..16].ToLowerInvariant() + ":" + source.Hash[..Math.Min(16, source.Hash.Length)] + ":" + position;
}
