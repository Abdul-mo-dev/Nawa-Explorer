using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Contracts;

namespace Nawa.Core.Storage;

public sealed class LegacyMigrationService(NawaEnvironment environment, SettingsService settings, NawaEventBus events) : INawaModule
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private const string Notice = "Visible conversations are copied into the .NET profile. The original profile is unchanged. Legacy runtime context is not converted; continued chats use the Copilot SDK. Reconnect accounts and re-enter model credentials, then rebuild indexes. Close the old Nawa application before importing.";
    public bool CanHandle(string method) => method.StartsWith("migration.", StringComparison.Ordinal);
    // The current shared database is authoritative. Older databases may contain stale copies,
    // including conversations subsequently deleted or moved to trash in the shared database.
    private static string[] Sources(string root) => new[] { Path.Combine(root, "history", "conversations.sqlite3"), Path.Combine(root, "general-agent", "chats.sqlite3"), Path.Combine(root, "agent", "chats.sqlite3") }.Where(File.Exists).ToArray();
    private static string SourceKey(string table,string id) => "nawa-electron:" + table + ":" + id;
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(args.Required("path")); if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        if (method == "migration.preview")
        {
            var result = new JsonArray(); var seen = new HashSet<string>();
            foreach (var path in Sources(root))
            {
                using var source = ReadOnly(path); var tables = Tables(source); using var snapshot = source.BeginTransaction(deferred:true); var count = 0;
                foreach (var table in new[] { "conversations", "chats" }.Where(tables.Contains))
                {
                    ValidateSchema(source,snapshot,table,tables);
                    foreach (var row in await ReadRowsAsync(source,snapshot,"SELECT * FROM " + table,null,ct))
                        if (seen.Add(SourceKey(table,Get(row,"id"))) && IsVisible(row)) count++;
                }
                await snapshot.CommitAsync(ct); result.Add(new JsonObject { ["path"] = path, ["conversations"] = count });
            }
            return new JsonObject { ["databases"] = result, ["settings"] = File.Exists(Path.Combine(root, "app-settings.json")), ["notice"] = Notice };
        }
        if (method != "migration.import") throw new NotSupportedException(method);
        await gate.WaitAsync(ct);
        try
        {
            // Parse preferences before writing any conversations. Invalid input cannot leave a
            // successful partial history import disguised as a failed operation.
            var preferences = await ReadPreferencesAsync(root,ct);
            var imported = 0; var skipped = 0; var seen = new HashSet<string>();
            using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(environment.DataDirectory, "nawa.sqlite3"), ForeignKeys = true, DefaultTimeout = 30 }.ToString()); await target.OpenAsync(ct);
            using (var transaction = target.BeginTransaction())
            {
                foreach (var path in Sources(root))
                {
                    using var source = ReadOnly(path); var tables = Tables(source); using var sourceTransaction = source.BeginTransaction(deferred:true);
                    foreach (var table in new[] { "conversations", "chats" }.Where(tables.Contains))
                    {
                        ValidateSchema(source,sourceTransaction,table,tables);
                        var rows = await ReadRowsAsync(source,sourceTransaction,"SELECT * FROM " + table,null,ct);
                        foreach (var row in rows)
                        {
                            var oldId = Get(row,"id"); var sourceKey = SourceKey(table,oldId);
                            // Tombstones participate in precedence even though they are not imported.
                            if (!seen.Add(sourceKey) || !IsVisible(row)) continue;
                            using var check = target.CreateCommand(); check.Transaction = transaction; check.CommandText = "SELECT count(*) FROM migration_receipts WHERE source=$source"; check.Parameters.AddWithValue("$source",sourceKey);
                            if (Convert.ToInt64(await check.ExecuteScalarAsync(ct)) != 0) { skipped++; continue; }
                            var id = StableId(sourceKey); var updatedAt = Timestamp(Get(row,table == "chats" ? "updatedAt" : "updated_at"));
                            var mode = table == "chats" ? "agent" : Get(row,"chat_kind") == "file" ? "file" : "workspace";
                            var metadata = new JsonObject { ["legacy"] = true,["legacyId"] = oldId,["legacyProfile"] = root,["nativeContextResumable"] = false,["source"] = row.DeepClone() };
                            using var insert = target.CreateCommand(); insert.Transaction = transaction;
                            insert.CommandText = "INSERT INTO conversations(id,title,mode,workspace_id,updated_at,starred,archived,metadata) VALUES($id,$title,$mode,NULL,$updated,0,$archived,$metadata)";
                            insert.Parameters.AddWithValue("$id",id); insert.Parameters.AddWithValue("$title",Get(row,"title","Imported conversation")); insert.Parameters.AddWithValue("$mode",mode); insert.Parameters.AddWithValue("$updated",updatedAt);
                            insert.Parameters.AddWithValue("$archived",row[table == "chats" ? "archivedAt" : "archived_at"] is null ? 0 : 1); insert.Parameters.AddWithValue("$metadata",metadata.ToJsonString()); await insert.ExecuteNonQueryAsync(ct);
                            var messageTable = table == "chats" ? "entries" : "messages"; var link = table == "chats" ? "chatId" : "conversation_id"; var order = table == "chats" ? "seq" : "ordinal";
                            if (tables.Contains(messageTable))
                            {
                                foreach (var message in await ReadRowsAsync(source,sourceTransaction,$"SELECT * FROM {messageTable} WHERE {link}=$id ORDER BY {order}",oldId,ct))
                                {
                                    var messageId = StableId(sourceKey + ":" + Get(message,"id",Get(message,order)));
                                    using var add = target.CreateCommand(); add.Transaction = transaction; add.CommandText = "INSERT INTO messages(id,conversation_id,role,content,created_at,metadata) VALUES($id,$conversation,$role,$content,$at,$metadata)";
                                    add.Parameters.AddWithValue("$id",messageId); add.Parameters.AddWithValue("$conversation",id); add.Parameters.AddWithValue("$role",Get(message,"role","assistant")); add.Parameters.AddWithValue("$content",Get(message,"text"));
                                    add.Parameters.AddWithValue("$at",Timestamp(Get(message,"created_at"),updatedAt)); add.Parameters.AddWithValue("$metadata",new JsonObject { ["legacy"] = true,["source"] = message.DeepClone() }.ToJsonString()); await add.ExecuteNonQueryAsync(ct);
                                }
                            }
                            using var receipt = target.CreateCommand(); receipt.Transaction = transaction; receipt.CommandText = "INSERT INTO migration_receipts(source,imported_at) VALUES($source,$now)"; receipt.Parameters.AddWithValue("$source",sourceKey); receipt.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToString("O")); await receipt.ExecuteNonQueryAsync(ct); imported++;
                        }
                    }
                    await sourceTransaction.CommitAsync(ct);
                }
                // All source databases commit together; a malformed later source rolls everything back.
                await transaction.CommitAsync(ct);
            }
            var warnings = new JsonArray();
            if (preferences.Count > 0)
            {
                try { await settings.InvokeAsync("settings.update",new() { ["patch"] = preferences },CancellationToken.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { warnings.Add("Conversations were imported, but preferences could not be saved. Change them in Settings. " + ex.Message); }
            }
            events.Publish("conversations.changed");
            return new JsonObject { ["imported"] = imported,["skipped"] = skipped,["warnings"] = warnings,["notice"] = warnings.Count == 0 ? Notice : Notice + " " + warnings[0]!.GetValue<string>() };
        }
        finally { gate.Release(); }
    }
    private static async Task<JsonObject> ReadPreferencesAsync(string root,CancellationToken ct)
    {
        var path = Path.Combine(root,"app-settings.json"); var patch = new JsonObject(); if (!File.Exists(path)) return patch;
        var old = JsonNode.Parse(await File.ReadAllTextAsync(path,ct)) as JsonObject ?? throw new InvalidDataException("Original app settings are invalid.");
        foreach (var key in new[] { "language","theme","documentTheme" }) if (old[key] is not null) patch[key] = old[key]!.DeepClone();
        if (patch["language"] is not null && patch["language"]!.GetValue<string>() is not ("en" or "ja" or "ar")) throw new InvalidDataException("The original app language is unsupported.");
        if (patch["theme"] is not null && patch["theme"]!.GetValue<string>() is not ("light" or "dark" or "system")) throw new InvalidDataException("The original app theme is unsupported.");
        if (old["autoSaveDefault"] is not null) patch["autoSave"] = old["autoSaveDefault"]!.GetValue<bool>();
        if (old["aiPanelPrefs"]?["side"] is not null) patch["chatSide"] = old["aiPanelPrefs"]!["side"]!.GetValue<string>();
        return patch;
    }
    private static string StableId(string value) => "legacy-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..32];
    private static string Get(JsonObject row,string key,string fallback = "") => row[key]?.ToString() ?? fallback;
    private static string Timestamp(string value,string? fallback = null) => long.TryParse(value,out var time) ? DateTimeOffset.FromUnixTimeMilliseconds(time).ToString("O") : fallback ?? DateTimeOffset.UtcNow.ToString("O");
    private static bool IsVisible(JsonObject row) => new[] { "deleted_at","trashed_at","deletedAt","trashedAt" }.All(key => row[key] is null);
    private static SqliteConnection ReadOnly(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path,Mode = SqliteOpenMode.ReadOnly,DefaultTimeout = 15 }.ToString());
        try { db.Open(); using var version = db.CreateCommand(); version.CommandText = "PRAGMA user_version"; if (Convert.ToInt32(version.ExecuteScalar()) > 4) throw new InvalidDataException("The original profile uses a newer, unsupported history schema. It was not modified."); return db; }
        catch { db.Dispose(); throw; }
    }
    private static HashSet<string> Tables(SqliteConnection db)
    { using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'"; using var rows = cmd.ExecuteReader(); var result = new HashSet<string>(); while (rows.Read()) result.Add(rows.GetString(0)); return result; }
    private static void ValidateSchema(SqliteConnection db,SqliteTransaction transaction,string table,HashSet<string> tables)
    {
        RequireColumns(table,table == "chats" ? ["id","title","updatedAt"] : ["id","title","updated_at"]);
        var messages = table == "chats" ? "entries" : "messages";
        if (tables.Contains(messages)) RequireColumns(messages,table == "chats" ? ["id","chatId","seq","role","text"] : ["id","conversation_id","ordinal","role","text"]);
        void RequireColumns(string name,string[] required)
        {
            using var cmd = db.CreateCommand(); cmd.Transaction = transaction; cmd.CommandText = $"PRAGMA table_info({name})"; using var rows = cmd.ExecuteReader(); var columns = new HashSet<string>(); while (rows.Read()) columns.Add(rows.GetString(1));
            if (required.Any(column => !columns.Contains(column))) throw new InvalidDataException($"The original {name} table uses an unsupported history schema. No conversations were imported.");
        }
    }
    private static async Task<List<JsonObject>> ReadRowsAsync(SqliteConnection db,SqliteTransaction transaction,string sql,string? id,CancellationToken ct)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = transaction; cmd.CommandText = sql; if (id is not null) cmd.Parameters.AddWithValue("$id",id);
        using var reader = await cmd.ExecuteReaderAsync(ct); var result = new List<JsonObject>();
        while (await reader.ReadAsync(ct)) { var row = new JsonObject(); for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : JsonSerializer.SerializeToNode(reader.GetValue(i)); result.Add(row); }
        return result;
    }
}
