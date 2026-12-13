using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Contracts;

namespace Nawa.Core.Storage;

/// <summary>Independent composer drafts. Revisions and tombstones prevent late saves from restoring cleared drafts.</summary>
public sealed class ChatDraftStore : INawaModule
{
    private readonly string databasePath;
    public ChatDraftStore(NawaEnvironment environment)
    {
        Directory.CreateDirectory(environment.DataDirectory);
        databasePath = Path.Combine(environment.DataDirectory, "chat-drafts.sqlite3");
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS drafts(id TEXT PRIMARY KEY, revision INTEGER NOT NULL, updated_at TEXT NOT NULL, state TEXT, deleted INTEGER NOT NULL DEFAULT 0)";
        command.ExecuteNonQuery();
    }
    public bool CanHandle(string method) => method.StartsWith("drafts.", StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        using var db = Open(); using var command = db.CreateCommand();
        if (method == "drafts.list")
        {
            command.CommandText = "SELECT id,revision,updated_at,state,deleted FROM drafts WHERE deleted=0 ORDER BY updated_at DESC LIMIT 500";
            using var rows = await command.ExecuteReaderAsync(ct); var result = new JsonArray();
            while (await rows.ReadAsync(ct)) result.Add(Read(rows)); return result;
        }
        var id = args["id"]?.GetValue<string>() ?? "";
        if (id.Length is < 1 or > 80 || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_')) throw new ArgumentException("Invalid draft identity.");
        command.Parameters.AddWithValue("$id", id);
        if (method == "drafts.get")
        {
            command.CommandText = "SELECT id,revision,updated_at,state,deleted FROM drafts WHERE id=$id";
            using var row = await command.ExecuteReaderAsync(ct); return await row.ReadAsync(ct) ? Read(row) : null;
        }
        if (method is not ("drafts.save" or "drafts.delete")) throw new NotSupportedException(method);
        var expected = args["expectedRevision"]?.Deserialize<long>() ?? -1;
        if (expected < 0) throw new ArgumentException("A draft revision is required.");
        var deleted = method == "drafts.delete";
        var state = deleted ? null : Validate(args["state"] as JsonObject ?? throw new ArgumentException("A draft state is required."));
        using var transaction = db.BeginTransaction(); command.Transaction = transaction;
        command.CommandText = "SELECT revision,deleted FROM drafts WHERE id=$id";
        long revision = 0; var tombstone = false;
        using (var row = await command.ExecuteReaderAsync(ct))
            if (await row.ReadAsync(ct)) { revision = row.GetInt64(0); tombstone = row.GetInt64(1) != 0; }
        if (revision != expected || tombstone) throw new InvalidOperationException("This draft changed or was deleted. Reload it before saving; your current text remains in the composer.");
        var now = DateTimeOffset.UtcNow.ToString("O");
        command.CommandText = "INSERT INTO drafts(id,revision,updated_at,state,deleted) VALUES($id,$revision,$now,$state,$deleted) ON CONFLICT(id) DO UPDATE SET revision=$revision,updated_at=$now,state=$state,deleted=$deleted";
        command.Parameters.AddWithValue("$revision", revision + 1); command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$state", (object?)state?.ToJsonString() ?? DBNull.Value); command.Parameters.AddWithValue("$deleted", deleted ? 1 : 0);
        await command.ExecuteNonQueryAsync(ct); await transaction.CommitAsync(ct);
        return new JsonObject { ["id"] = id, ["revision"] = revision + 1, ["updatedAt"] = now, ["deleted"] = deleted, ["state"] = state };
    }
    private static JsonObject Validate(JsonObject input)
    {
        var allowed = new HashSet<string>(["conversationId", "text", "mode", "modelId", "workspaceId", "workingDirectory", "filePath", "documentId", "attachments", "options", "selectionOnly"], StringComparer.Ordinal);
        if (input.Any(pair => !allowed.Contains(pair.Key))) throw new ArgumentException("Unsupported draft state field.");
        var mode = input["mode"]?.GetValue<string>() ?? "agent";
        if (mode is not ("agent" or "workspace" or "file")) throw new ArgumentException("Invalid draft mode.");
        if ((input["text"]?.GetValue<string>()?.Length ?? 0) > 200_000) throw new ArgumentException("The draft is too large.");
        foreach (var key in new[] { "conversationId", "modelId", "workspaceId", "workingDirectory", "filePath", "documentId" })
            if ((input[key]?.GetValue<string>()?.Length ?? 0) > 8192) throw new ArgumentException("A draft identifier is too long.");
        if (input["attachments"] is JsonArray paths && (paths.Count > 128 || paths.Any(path => path is not JsonValue || (path.GetValue<string>()?.Length ?? 0) > 8192))) throw new ArgumentException("Too many or invalid draft attachments.");
        if (input.ToJsonString().Length > 512_000) throw new ArgumentException("The draft exceeds its storage bound.");
        return (JsonObject)input.DeepClone();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false, DefaultTimeout = 10 }.ToString()); db.Open(); return db;
    }
    private static JsonObject Read(SqliteDataReader row) => new()
    {
        ["id"] = row.GetString(0), ["revision"] = row.GetInt64(1), ["updatedAt"] = row.GetString(2),
        ["state"] = row.IsDBNull(3) ? null : JsonNode.Parse(row.GetString(3)), ["deleted"] = row.GetInt64(4) != 0
    };
}
