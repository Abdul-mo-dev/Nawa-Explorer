using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Contracts;

namespace Nawa.Core.Storage;

public sealed class ConversationStore : IConversationStore, IEditorConversationStore
{
    private readonly string connectionString;
    public ConversationStore(NawaEnvironment environment)
    {
        Directory.CreateDirectory(environment.DataDirectory);
        connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(environment.DataDirectory, "nawa.sqlite3"), ForeignKeys = true, DefaultTimeout = 15 }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        if (Convert.ToInt64(command.ExecuteScalar()) > 1) throw new InvalidDataException("This Nawa profile was created by a newer application version. Use that version to open it.");
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS conversations (
              id TEXT PRIMARY KEY, title TEXT NOT NULL, mode TEXT NOT NULL,
              workspace_id TEXT, updated_at TEXT NOT NULL, starred INTEGER NOT NULL DEFAULT 0,
              archived INTEGER NOT NULL DEFAULT 0, metadata TEXT NOT NULL DEFAULT '{}'
            );
            CREATE TABLE IF NOT EXISTS messages (
              seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT UNIQUE NOT NULL,
              conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
              role TEXT NOT NULL, content TEXT NOT NULL, created_at TEXT NOT NULL, metadata TEXT
            );
            CREATE INDEX IF NOT EXISTS messages_conversation ON messages(conversation_id, seq);
            CREATE TABLE IF NOT EXISTS migration_receipts (source TEXT PRIMARY KEY, imported_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS editor_sessions (conversation_id TEXT PRIMARY KEY REFERENCES conversations(id) ON DELETE CASCADE, revision INTEGER NOT NULL, state TEXT NOT NULL);
            PRAGMA user_version=1;
            """;
        command.ExecuteNonQuery();
    }
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    public async Task<JsonArray> ListAsync(CancellationToken ct = default)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,title,mode,workspace_id,updated_at,starred,archived,metadata FROM conversations ORDER BY starred DESC,updated_at DESC";
        using var rows = await cmd.ExecuteReaderAsync(ct); var result = new JsonArray();
        while (await rows.ReadAsync(ct)) result.Add(ReadConversation(rows));
        return result;
    }
    public async Task<JsonObject> CreateAsync(string title, string mode, string? workspaceId = null, CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("N"); var now = DateTimeOffset.UtcNow.ToString("O");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO conversations(id,title,mode,workspace_id,updated_at) VALUES($id,$title,$mode,$workspace,$now)";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(title) ? "New conversation" : title[..Math.Min(title.Length, 240)]);
        cmd.Parameters.AddWithValue("$mode", mode); cmd.Parameters.AddWithValue("$workspace", (object?)workspaceId ?? DBNull.Value); cmd.Parameters.AddWithValue("$now", now);
        await cmd.ExecuteNonQueryAsync(ct); return (await GetAsync(id, ct))!;
    }
    public async Task<JsonObject?> GetAsync(string id, CancellationToken ct = default)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,title,mode,workspace_id,updated_at,starred,archived,metadata FROM conversations WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        JsonObject result;
        using (var rows = await cmd.ExecuteReaderAsync(ct)) { if (!await rows.ReadAsync(ct)) return null; result = ReadConversation(rows); }
        cmd.CommandText = "SELECT id,role,content,created_at,metadata FROM messages WHERE conversation_id=$id ORDER BY seq";
        using var messages = await cmd.ExecuteReaderAsync(ct); var list = new JsonArray();
        while (await messages.ReadAsync(ct)) list.Add(new JsonObject { ["id"] = messages.GetString(0), ["role"] = messages.GetString(1), ["content"] = messages.GetString(2), ["createdAt"] = messages.GetString(3), ["metadata"] = messages.IsDBNull(4) ? null : JsonNode.Parse(messages.GetString(4)) });
        result["messages"] = list; return result;
    }
    public async Task<JsonObject> AppendAsync(string conversationId, string role, string content, JsonNode? metadata = null, CancellationToken ct = default)
    {
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        var id = Guid.NewGuid().ToString("N"); var now = DateTimeOffset.UtcNow.ToString("O");
        cmd.CommandText = "INSERT INTO messages(id,conversation_id,role,content,created_at,metadata) VALUES($id,$conversation,$role,$content,$now,$metadata)";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$conversation", conversationId); cmd.Parameters.AddWithValue("$role", role); cmd.Parameters.AddWithValue("$content", content); cmd.Parameters.AddWithValue("$now", now); cmd.Parameters.AddWithValue("$metadata", (object?)metadata?.ToJsonString() ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct); cmd.CommandText = "UPDATE conversations SET updated_at=$now WHERE id=$conversation"; await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct);
        return new JsonObject { ["id"] = id, ["role"] = role, ["content"] = content, ["createdAt"] = now, ["metadata"] = metadata?.DeepClone() };
    }
    public async Task UpdateAsync(string id, JsonObject patch, CancellationToken ct = default)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); var fields = new List<string>();
        foreach (var (jsonKey, sqlKey) in new[] { ("title", "title"), ("starred", "starred"), ("archived", "archived"), ("metadata", "metadata") })
        {
            if (!patch.TryGetPropertyValue(jsonKey, out var value) || value is null) continue;
            fields.Add($"{sqlKey}=${sqlKey}");
            object data = jsonKey is "starred" or "archived" ? (value.GetValue<bool>() ? 1 : 0) : jsonKey == "metadata" ? value.ToJsonString() : value.GetValue<string>();
            cmd.Parameters.AddWithValue($"${sqlKey}", data);
        }
        if (fields.Count == 0) return;
        cmd.CommandText = $"UPDATE conversations SET {string.Join(',', fields)} WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        if (await cmd.ExecuteNonQueryAsync(ct) == 0) throw new KeyNotFoundException("Conversation not found.");
    }
    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM conversations WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task<JsonObject?> LoadEditorSessionAsync(string conversationId, CancellationToken ct = default)
    {
        using var db = Open(); using var command = db.CreateCommand(); command.CommandText = "SELECT revision,state FROM editor_sessions WHERE conversation_id=$id"; command.Parameters.AddWithValue("$id", conversationId);
        using var result = await command.ExecuteReaderAsync(ct); return await result.ReadAsync(ct) ? new JsonObject { ["revision"] = result.GetInt32(0), ["state"] = JsonNode.Parse(result.GetString(1)) } : null;
    }
    public async Task<int> SaveEditorSessionAsync(string conversationId, int revision, JsonObject state, CancellationToken ct = default)
    {
        if (revision is < 0 or int.MaxValue) throw new ArgumentException("Invalid editor conversation revision.");
        var encoded = state.ToJsonString(); if (System.Text.Encoding.UTF8.GetByteCount(encoded) > 16 * 1024 * 1024) throw new IOException("The editor conversation exceeds the 16 MB storage limit.");
        // Persist and mirror the same captured state even if the caller edits its in-memory draft
        // while database I/O is pending. Opaque nested provider/tool state is retained verbatim.
        state = JsonNode.Parse(encoded)!.AsObject();
        if (state["schema"]?.GetValue<int>() != 1 || state["chats"] is not JsonArray chats || chats.Count > 100) throw new ArgumentException("Invalid editor conversation state.");
        var chatIds = new HashSet<string>();
        foreach (var node in chats)
        {
            if (node is not JsonObject chat || chat.Text("id") is not { Length: > 0 } chatId || !chatIds.Add(chatId) || chat["versions"] is not JsonArray chatVersions || chatVersions.Count is < 1 or > 100) throw new ArgumentException("Invalid editor conversation or duplicate ID.");
            var versionIds = new HashSet<string>();
            foreach (var versionNode in chatVersions)
            {
                if (versionNode is not JsonObject version || version.Text("id") is not { Length: > 0 } versionId || !versionIds.Add(versionId) || version["messages"] is not JsonArray versionMessages) throw new ArgumentException("Invalid editor conversation version.");
                foreach (var message in versionMessages)
                {
                    if (message is not JsonObject item || item.Text("role") is not ("user" or "assistant")) throw new ArgumentException("Invalid editor conversation message.");
                    var text = item["text"] ?? item["content"];
                    if (text is not JsonValue value || !value.TryGetValue<string>(out _)) throw new ArgumentException("Editor conversation messages must contain text.");
                }
            }
            if (chat.Text("active") is not { } selectedVersion || !versionIds.Contains(selectedVersion)) throw new ArgumentException("The active editor conversation version is missing.");
        }
        var active = chats.OfType<JsonObject>().FirstOrDefault(chat => chat.Text("id") == state.Text("active"));
        if (active is null && chats.Count > 0) throw new ArgumentException("The active editor conversation is missing.");
        if (active?.Flag("trashed") == true) throw new ArgumentException("A trashed editor conversation cannot be active.");
        var versions = active?["versions"] as JsonArray ?? [];
        var activeVersion = versions.OfType<JsonObject>().FirstOrDefault(version => version.Text("id") == active!.Text("active"));
        if (active is not null && activeVersion is null) throw new ArgumentException("The active editor conversation version is missing.");
        var messages = activeVersion?["messages"] as JsonArray ?? [];
        using var db = Open(); using var transaction = db.BeginTransaction(); using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT revision FROM editor_sessions WHERE conversation_id=$id"; command.Parameters.AddWithValue("$id", conversationId);
        var previous = await command.ExecuteScalarAsync(ct); if ((previous is null ? 0L : Convert.ToInt64(previous)) != revision) throw new IOException("This document conversation changed in another window. Reopen it before saving history.");
        command.CommandText = "INSERT INTO editor_sessions(conversation_id,revision,state) VALUES($id,$revision,$state) ON CONFLICT(conversation_id) DO UPDATE SET revision=excluded.revision,state=excluded.state";
        command.Parameters.AddWithValue("$revision", revision + 1); command.Parameters.AddWithValue("$state", encoded); await command.ExecuteNonQueryAsync(ct);
        command.CommandText = "DELETE FROM messages WHERE conversation_id=$id"; await command.ExecuteNonQueryAsync(ct);
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var message in messages.OfType<JsonObject>())
        {
            var role = message.Text("role"); if (role is not ("user" or "assistant")) continue;
            using var insert = db.CreateCommand(); insert.Transaction = transaction; insert.CommandText = "INSERT INTO messages(id,conversation_id,role,content,created_at,metadata) VALUES($message,$id,$role,$content,$now,$metadata)";
            insert.Parameters.AddWithValue("$message", Guid.NewGuid().ToString("N")); insert.Parameters.AddWithValue("$id", conversationId); insert.Parameters.AddWithValue("$role", role); insert.Parameters.AddWithValue("$content", message.Text("text") ?? message.Text("content") ?? "");
            insert.Parameters.AddWithValue("$now", now); insert.Parameters.AddWithValue("$metadata", new JsonObject { ["editorMessage"] = message.DeepClone() }.ToJsonString()); await insert.ExecuteNonQueryAsync(ct);
        }
        command.CommandText = "UPDATE conversations SET updated_at=$now WHERE id=$id"; command.Parameters.AddWithValue("$now", now); await command.ExecuteNonQueryAsync(ct); await transaction.CommitAsync(ct); return revision + 1;
    }
    private static JsonObject ReadConversation(SqliteDataReader row) => new()
    {
        ["id"] = row.GetString(0), ["title"] = row.GetString(1), ["mode"] = row.GetString(2), ["workspaceId"] = row.IsDBNull(3) ? null : row.GetString(3),
        ["updatedAt"] = row.GetString(4), ["starred"] = row.GetInt64(5) != 0, ["archived"] = row.GetInt64(6) != 0, ["metadata"] = JsonNode.Parse(row.GetString(7))
    };
}
