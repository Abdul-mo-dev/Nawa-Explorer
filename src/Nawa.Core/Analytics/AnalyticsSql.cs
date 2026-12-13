using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Nawa.Core.Analytics;

public sealed partial class AnalyticsService
{
    private async Task<JsonNode?> SqlAsync(JsonObject args, CancellationToken ct)
    {
        var ids = AnalyticsJson.Strings(args, "datasetIds");
        if (ids.Length is < 1 or > 8 || ids.Distinct().Count() != ids.Length) throw new ArgumentException("Select 1–8 distinct reviewed datasets for SQL.");
        var datasets = ids.Select(ReadDataset).ToArray(); VerifyRequestedGenerations(args, datasets); await VerifyAsync(datasets, ct);
        var sql = ValidateSql(AnalyticsJson.Required(args, "sql", 64_000)); var limit = AnalyticsJson.Number(args, "limit", 200, 1, 2000);
        var snapshot = Path.Combine(Path.GetDirectoryName(databasePath)!, ".query-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        try
        {
            WriteSqliteSnapshot(snapshot, datasets, false, ct);
            await VerifyAsync(datasets, ct);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapshot, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5 }.ToString()); db.Open(); db.EnableExtensions(false);
            using (var guard = db.CreateCommand()) { guard.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF"; guard.ExecuteNonQuery(); }
            RegisterDecimalFunctions(db);
            using var timeLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5)); using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, timeLimit.Token);
            using var interrupt = cancellation.Token.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle));
            using var command = db.CreateCommand(); command.CommandText = $"SELECT * FROM ({sql}) AS reviewed_query LIMIT {limit + 1}";
            if (args["parameters"] is JsonObject parameters)
            {
                if (parameters.Count > 100) throw new ArgumentException("SQL supports at most 100 bound parameters.");
                foreach (var parameter in parameters)
                {
                    if (parameter.Key.Length is < 2 or > 100 || parameter.Key[0] is not ('$' or '@' or ':') || parameter.Key.Skip(1).Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_')) throw new ArgumentException("SQL parameters must use a named $parameter, @parameter or :parameter.");
                    if (parameter.Value is JsonObject or JsonArray) throw new ArgumentException("SQL parameters must be scalar values.");
                    command.Parameters.AddWithValue(parameter.Key, AnalyticsJson.Scalar(parameter.Value) ?? DBNull.Value);
                }
            }
            var rows = new JsonArray(); var columns = new JsonArray(); var truncated = false;
            try
            {
                using var reader = command.ExecuteReader();
                for (var column = 0; column < reader.FieldCount; column++) columns.Add(new JsonObject { ["id"] = "result_" + column, ["name"] = reader.GetName(column), ["type"] = "sql" });
                while (reader.Read())
                {
                    cancellation.Token.ThrowIfCancellationRequested(); if (rows.Count == limit) { truncated = true; break; }
                    var row = new JsonArray(); for (var column = 0; column < reader.FieldCount; column++)
                    {
                        if (reader.IsDBNull(column)) row.Add((JsonNode?)null);
                        else if (reader.GetValue(column) is byte[] bytes) { if (bytes.Length > 64_000) throw new InvalidDataException("A SQL result BLOB exceeds 64,000 bytes."); row.Add(Convert.ToBase64String(bytes)); }
                        else { var value = reader.GetValue(column); if (value is string text && text.Length > 64_000) throw new InvalidDataException("A SQL result cell exceeds 64,000 characters."); row.Add(AnalyticsJson.Value(value)); }
                    }
                    rows.Add(row);
                }
            }
            catch (Exception error) when (error is SqliteException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested(); if (timeLimit.IsCancellationRequested) throw new TimeoutException("SQL exceeded the five-second execution budget. Narrow the query or reduce its joins.", error); throw;
            }
            await VerifyAsync(datasets, ct);
            return new JsonObject
            {
                ["columns"] = columns, ["rows"] = rows, ["truncated"] = truncated, ["sources"] = Sources(datasets),
                ["warnings"] = new JsonArray("SQL runs against a read-only snapshot of only the selected reviewed datasets. Review join cardinality before trusting totals.", "Decimal columns are stored as exact text. Use decimal_sum(column), decimal_avg(column), decimal_add(a,b), decimal_subtract(a,b), decimal_multiply(a,b) or decimal_divide(a,b) for exact finite decimal operations; SQLite SUM/AVG and CAST AS REAL use floating-point arithmetic.")
            };
        }
        finally { CleanupSnapshot(snapshot); }
    }

    private async Task<JsonNode?> ExportAsync(JsonObject args, CancellationToken ct)
    {
        var ids = AnalyticsJson.Strings(args, "datasetIds"); if (ids.Length == 0 && AnalyticsJson.Text(args, "datasetId").Length > 0) ids = [AnalyticsJson.Text(args, "datasetId")];
        if (ids.Length is < 1 or > 16 || ids.Distinct().Count() != ids.Length) throw new ArgumentException("Select 1–16 distinct reviewed datasets to export.");
        var datasets = ids.Select(ReadDataset).ToArray(); VerifyRequestedGenerations(args, datasets); await VerifyAsync(datasets, ct);
        var path = Path.GetFullPath(AnalyticsJson.Required(args, "path", 32_768)); var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".sqlite" or ".sqlite3" or ".db" or ".csv" or ".tsv")) throw new ArgumentException("Choose a .sqlite, .sqlite3, .db, .csv or .tsv destination.");
        if (datasets.Any(dataset => AnalyticsJson.SamePath(path, dataset.Path)) || AnalyticsJson.SamePath(path, databasePath)) throw new InvalidOperationException("Export cannot overwrite a source or Nawa's internal analytics database.");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Choose a new export path; existing destinations are never overwritten.");
        var folder = Path.GetDirectoryName(path)!; if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Choose an existing export folder.");
        var temporary = Path.Combine(folder, ".nawa-export-" + Guid.NewGuid().ToString("N") + extension); var escaped = 0;
        try
        {
            if (extension is ".csv" or ".tsv")
            {
                if (datasets.Length != 1) throw new ArgumentException("Delimited export supports one table at a time; use SQLite for multiple datasets.");
                var dataset = datasets[0]; var delimiter = extension == ".tsv" ? '\t' : ',';
                await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                await writer.WriteLineAsync(string.Join(delimiter, dataset.Policy.Columns.Select(column => Csv(column.Name, delimiter))).AsMemory(), ct);
                foreach (var row in ReadRows(dataset, ct))
                {
                    var values = dataset.Policy.Columns.Select(column =>
                    {
                        var value = row.Values[column.Id]; var text = value is null ? "" : Convert.ToString(StorageValue(value), CultureInfo.InvariantCulture) ?? "";
                        if (column.Type == "text" && text.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') { text = "'" + text; escaped++; }
                        return Csv(text, delimiter);
                    });
                    await writer.WriteLineAsync(string.Join(delimiter, values).AsMemory(), ct);
                }
                await writer.FlushAsync(ct); stream.Flush(true);
            }
            else WriteSqliteSnapshot(temporary, datasets, AnalyticsJson.Flag(args, "includeSourcePaths"), ct);
            await VerifyAsync(datasets, ct); ct.ThrowIfCancellationRequested(); File.Move(temporary, path, false);
            return new JsonObject { ["path"] = path, ["format"] = extension, ["datasets"] = datasets.Length, ["rows"] = datasets.Sum(dataset => dataset.Rows), ["sources"] = Sources(datasets), ["escapedFormulaTextCells"] = escaped, ["sourceFilesUnchanged"] = true };
        }
        finally { CleanupSnapshot(temporary); }
    }
    private static string Csv(string value, char separator) => value.IndexOfAny([separator, '"', '\r', '\n']) >= 0 ? '"' + value.Replace("\"", "\"\"") + '"' : value;
    private void WriteSqliteSnapshot(string path, AnalyticsDataset[] datasets, bool includeSourcePaths, CancellationToken ct)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()); db.Open();
        using var transaction = db.BeginTransaction();
        using (var create = db.CreateCommand())
        {
            create.Transaction = transaction; create.CommandText = "CREATE TABLE _nawa_sources(dataset_id TEXT PRIMARY KEY,table_name TEXT NOT NULL,source_name TEXT NOT NULL,source_path TEXT,sheet TEXT NOT NULL,source_hash TEXT NOT NULL,generation TEXT NOT NULL,reviewed_policy_json TEXT NOT NULL,exported_at TEXT NOT NULL)"; create.ExecuteNonQuery();
        }
        foreach (var dataset in datasets)
        {
            ct.ThrowIfCancellationRequested();
            using (var create = db.CreateCommand())
            {
                create.Transaction = transaction; create.CommandText = $"CREATE TABLE {AnalyticsJson.Quote(dataset.SqlTable)}(__source_row INTEGER NOT NULL,{string.Join(',', dataset.Policy.Columns.Select(column => AnalyticsJson.Quote(column.Name) + " " + SqlType(column.Type)))})"; create.ExecuteNonQuery();
            }
            using (var insert = db.CreateCommand())
            {
                insert.Transaction = transaction; insert.CommandText = $"INSERT INTO {AnalyticsJson.Quote(dataset.SqlTable)} VALUES($row,{string.Join(',', dataset.Policy.Columns.Select((_, index) => "$v" + index))})";
                insert.Parameters.Add("$row", SqliteType.Integer); for (var index = 0; index < dataset.Policy.Columns.Length; index++) insert.Parameters.AddWithValue("$v" + index, DBNull.Value); insert.Prepare();
                foreach (var row in ReadRows(dataset, ct))
                {
                    ct.ThrowIfCancellationRequested(); insert.Parameters["$row"].Value = row.SourceRow;
                    for (var index = 0; index < dataset.Policy.Columns.Length; index++) insert.Parameters["$v" + index].Value = StorageValue(row.Values[dataset.Policy.Columns[index].Id]); insert.ExecuteNonQuery();
                }
            }
            using var metadata = db.CreateCommand(); metadata.Transaction = transaction; metadata.CommandText = "INSERT INTO _nawa_sources VALUES($id,$table,$name,$path,$sheet,$hash,$generation,$policy,$now)";
            metadata.Parameters.AddWithValue("$id", dataset.Id); metadata.Parameters.AddWithValue("$table", dataset.SqlTable); metadata.Parameters.AddWithValue("$name", Path.GetFileName(dataset.Path)); metadata.Parameters.AddWithValue("$path", includeSourcePaths ? dataset.Path : DBNull.Value); metadata.Parameters.AddWithValue("$sheet", dataset.Sheet); metadata.Parameters.AddWithValue("$hash", dataset.Hash); metadata.Parameters.AddWithValue("$generation", dataset.Generation); metadata.Parameters.AddWithValue("$policy", JsonSerializer.Serialize(dataset.Policy, AnalyticsJson.Options)); metadata.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); metadata.ExecuteNonQuery();
        }
        ct.ThrowIfCancellationRequested(); transaction.Commit();
    }
    private static string ValidateSql(string input)
    {
        var sql = input.Trim(); if (sql.EndsWith(';')) sql = sql[..^1].TrimEnd();
        var tokens = new List<string>(); var token = new StringBuilder();
        void Finish() { if (token.Length > 0) { tokens.Add(token.ToString().ToUpperInvariant()); token.Clear(); } }
        for (var index = 0; index < sql.Length; index++)
        {
            var character = sql[index];
            if (character == '\0' || character == ';') throw new ArgumentException("Only one SELECT statement is permitted.");
            if (character == '-' && index + 1 < sql.Length && sql[index + 1] == '-') { Finish(); while (index < sql.Length && sql[index] is not ('\r' or '\n')) index++; continue; }
            if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '*') { Finish(); var end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal); if (end < 0) throw new ArgumentException("Unterminated SQL comment."); index = end + 1; continue; }
            if (character is '\'' or '"' or '`' or '[')
            {
                Finish(); var end = character == '[' ? ']' : character; var literal = character == '\''; var identifier = new StringBuilder(); var closed = false;
                for (index++; index < sql.Length; index++)
                {
                    if (sql[index] == end) { if (end != ']' && index + 1 < sql.Length && sql[index + 1] == end) { identifier.Append(end); index++; continue; } closed = true; break; }
                    identifier.Append(sql[index]);
                }
                if (!closed) throw new ArgumentException("Unterminated SQL quote."); if (!literal) tokens.Add(identifier.ToString().ToUpperInvariant()); continue;
            }
            if (char.IsAsciiLetterOrDigit(character) || character == '_') token.Append(character); else Finish();
        }
        Finish(); if (tokens.Count == 0 || tokens[0] is not ("SELECT" or "WITH")) throw new ArgumentException("SQL must be a SELECT or WITH ... SELECT query.");
        string[] forbidden = ["ATTACH", "DETACH", "PRAGMA", "INSERT", "UPDATE", "DELETE", "REPLACE", "CREATE", "DROP", "ALTER", "VACUUM", "REINDEX", "ANALYZE", "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT", "RELEASE", "LOAD_EXTENSION", "READFILE", "WRITEFILE", "EDIT", "RECURSIVE"];
        if (tokens.Any(forbidden.Contains)) throw new ArgumentException("SQL is restricted to read-only, nonrecursive SELECT queries without filesystem or extension operations.");
        return sql;
    }
    private readonly record struct DecimalAccumulator(decimal Sum, long Count);
    private static void RegisterDecimalFunctions(SqliteConnection db)
    {
        static decimal Number(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
        db.CreateAggregate<string?, DecimalAccumulator, string?>("decimal_sum", new(0, 0), (state, value) => value is null ? state : new(state.Sum + Number(value), state.Count + 1), state => state.Count == 0 ? null : state.Sum.ToString(CultureInfo.InvariantCulture), true);
        db.CreateAggregate<string?, DecimalAccumulator, string?>("decimal_avg", new(0, 0), (state, value) => value is null ? state : new(state.Sum + Number(value), state.Count + 1), state => state.Count == 0 ? null : (state.Sum / state.Count).ToString(CultureInfo.InvariantCulture), true);
        db.CreateFunction<string?, string?, string?>("decimal_add", (left, right) => left is null || right is null ? null : (Number(left) + Number(right)).ToString(CultureInfo.InvariantCulture), true);
        db.CreateFunction<string?, string?, string?>("decimal_subtract", (left, right) => left is null || right is null ? null : (Number(left) - Number(right)).ToString(CultureInfo.InvariantCulture), true);
        db.CreateFunction<string?, string?, string?>("decimal_multiply", (left, right) => left is null || right is null ? null : (Number(left) * Number(right)).ToString(CultureInfo.InvariantCulture), true);
        db.CreateFunction<string?, string?, string?>("decimal_divide", (left, right) => left is null || right is null || Number(right) == 0 ? null : (Number(left) / Number(right)).ToString(CultureInfo.InvariantCulture), true);
    }
    private static void CleanupSnapshot(string path)
    {
        foreach (var item in new[] { path, path + "-journal", path + "-wal", path + "-shm" }) { try { File.Delete(item); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
