using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Contracts;

namespace Nawa.Core.Analytics;

/// <summary>Reviewed, typed local table analysis. Source files are never changed by import or query.</summary>
public sealed partial class AnalyticsService : INawaModule, IAsyncDisposable
{
    private const int MaxRows = 100_000, MaxColumns = 128, MaxCells = 2_000_000, MaxCellChars = 32_768;
    private const long MaxFileBytes = 32L * 1024 * 1024;
    private readonly string databasePath;
    private readonly NawaEventBus events;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> running = new();
    private readonly Dictionary<string, AnalyticsPreview> previews = new();
    private int disposed;

    public AnalyticsService(NawaEnvironment environment, NawaEventBus events)
    {
        this.events = events; Directory.CreateDirectory(environment.DataDirectory);
        databasePath = Path.Combine(environment.DataDirectory, "analytics.sqlite3");
        using var db = Open(); using var command = db.CreateCommand(); command.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 1) throw new InvalidDataException("This analytics database belongs to a newer version of Nawa.");
        command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS datasets(id TEXT PRIMARY KEY,metadata TEXT NOT NULL); PRAGMA user_version=1"; command.ExecuteNonQuery();
    }

    public bool CanHandle(string method) => method.StartsWith("analytics.", StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (method == "analytics.cancel")
        {
            var id = AnalyticsJson.Required(args, "operationId", 80);
            if (running.TryGetValue(id, out var work)) { try { await work.CancelAsync(); } catch (ObjectDisposedException) { } }
            return new JsonObject { ["cancelRequested"] = true };
        }
        var operationId = AnalyticsJson.Text(args, "operationId", Guid.NewGuid().ToString("N"));
        if (operationId.Length is < 1 or > 80) throw new ArgumentException("Invalid analytics operation ID.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!running.TryAdd(operationId, cancellation)) throw new InvalidOperationException("That analytics operation is already running.");
        var entered = false;
        try
        {
            await gate.WaitAsync(cancellation.Token); entered = true;
            events.Publish("analytics.progress", new JsonObject { ["operationId"] = operationId, ["phase"] = method, ["status"] = "running" });
            var result = await Task.Run(async () => method switch
            {
                "analytics.previewImport" => await PreviewImportAsync(args, cancellation.Token),
                "analytics.commitImport" => await CommitImportAsync(args, cancellation.Token),
                "analytics.catalog" => await CatalogAsync(cancellation.Token, AnalyticsJson.Flag(args, "verifySources", true)),
                "analytics.dataset" => await DatasetAsync(args, cancellation.Token),
                "analytics.query" => await QueryAsync(args, cancellation.Token),
                "analytics.statistics" => await StatisticsAsync(args, cancellation.Token),
                "analytics.sql" => await SqlAsync(args, cancellation.Token),
                "analytics.export" => await ExportAsync(args, cancellation.Token),
                "analytics.remove" => Remove(args),
                _ => throw new NotSupportedException(method)
            }, cancellation.Token);
            events.Publish("analytics.complete", new JsonObject { ["operationId"] = operationId, ["status"] = "completed" });
            return result;
        }
        catch (Exception error)
        {
            events.Publish("analytics.complete", new JsonObject { ["operationId"] = operationId, ["status"] = error is OperationCanceledException ? "cancelled" : "failed", ["error"] = error.Message });
            throw;
        }
        finally { running.TryRemove(operationId, out _); if (entered) gate.Release(); }
    }

    private SqliteConnection Open(bool readOnly = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open(); return db;
    }
    private AnalyticsDataset[] ReadCatalog()
    {
        using var db = Open(true); using var command = db.CreateCommand(); command.CommandText = "SELECT metadata FROM datasets ORDER BY json_extract(metadata,'$.name') COLLATE NOCASE";
        using var rows = command.ExecuteReader(); var result = new List<AnalyticsDataset>();
        while (rows.Read()) result.Add(JsonSerializer.Deserialize<AnalyticsDataset>(rows.GetString(0), AnalyticsJson.Options) ?? throw new InvalidDataException("A dataset record is damaged."));
        return result.ToArray();
    }
    private AnalyticsDataset ReadDataset(string id) => ReadCatalog().FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("The requested dataset is not in the catalog.");
    private async Task<JsonNode?> CatalogAsync(CancellationToken ct, bool verifySources = true)
    {
        var result = new JsonArray();
        foreach (var dataset in ReadCatalog())
        {
            ct.ThrowIfCancellationRequested(); var node = Describe(dataset); string status = "ready";
            // A trusted broker first needs stored provenance to authorize sources.
            // Metadata-only listing must not touch every source before authorization.
            if (!verifySources) { node["status"] = "not-checked"; result.Add(node); continue; }
            try { if (await FingerprintAsync(dataset.Path, ct) != dataset.Hash) status = "changed"; }
            catch (IOException) { status = "unavailable"; } catch (UnauthorizedAccessException) { status = "unavailable"; }
            node["status"] = status; result.Add(node);
        }
        return result;
    }
    private async Task<JsonNode?> DatasetAsync(JsonObject args, CancellationToken ct)
    {
        var dataset = ReadDataset(AnalyticsJson.Required(args, "datasetId", 80));
        if (args["expectedGeneration"] is not null && AnalyticsJson.Text(args, "expectedGeneration") != dataset.Generation) throw new InvalidOperationException("This reviewed table changed. Refresh the catalog before using it.");
        await VerifyAsync([dataset], ct); var node = Describe(dataset);
        node["columns"] = AnalyticsJson.Node(dataset.Policy.Columns);
        var rows = ReadRows(dataset, ct); var limit = AnalyticsJson.Number(args, "limit", 100, 1, 2000); var offset = AnalyticsJson.Number(args, "offset", 0, 0, MaxRows);
        node["sample"] = new JsonArray(rows.Skip(offset).Take(limit).Select(row => (JsonNode)AnalyticsJson.Values(dataset.Policy.Columns.Select(c => row.Values[c.Id]))).ToArray());
        node["sourceRows"] = new JsonArray(rows.Skip(offset).Take(limit).Select(row => (JsonNode?)JsonValue.Create(row.SourceRow)).ToArray());
        node["truncated"] = rows.Count > offset + limit; await VerifyAsync([dataset], ct); return node;
    }
    private static JsonObject Describe(AnalyticsDataset dataset)
    {
        var result = AnalyticsJson.Node(dataset)!.AsObject(); result["sqlTable"] = dataset.SqlTable; result["status"] = "ready"; return result;
    }
    private async Task VerifyAsync(IEnumerable<AnalyticsDataset> datasets, CancellationToken ct)
    {
        foreach (var dataset in datasets)
        {
            ct.ThrowIfCancellationRequested(); var current = ReadDataset(dataset.Id);
            if (current.Generation != dataset.Generation || current.Hash != dataset.Hash) throw new InvalidOperationException("A reviewed dataset changed during analysis. Run the operation again.");
            if (await FingerprintAsync(dataset.Path, ct) != dataset.Hash) throw new InvalidOperationException($"Source changed since review: {Path.GetFileName(dataset.Path)}. Import and review it again before analysis.");
        }
    }
    private static void VerifyRequestedGenerations(JsonObject args, IEnumerable<AnalyticsDataset> datasets)
    {
        if (args["expectedGenerations"] is not JsonObject expected) return;
        foreach (var dataset in datasets)
            if (expected[dataset.Id]?.GetValue<string>() != dataset.Generation) throw new InvalidOperationException("The selected reviewed tables changed. Refresh the catalog and review your column selections.");
    }
    private static async Task<string> FingerprintAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Directory)) throw new FileNotFoundException("The analytical source is unavailable.", path);
        if (info.Length > MaxFileBytes) throw new IOException("Analytical sources are limited to 32 MiB each.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[81920]; long bytes = 0; int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) { bytes += read; if (bytes > MaxFileBytes) throw new IOException("The analytical source exceeds 32 MiB."); hash.AppendData(buffer, 0, read); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private JsonNode Remove(JsonObject args)
    {
        var dataset = ReadDataset(AnalyticsJson.Required(args, "datasetId", 80));
        if (AnalyticsJson.Required(args, "expectedGeneration", 80) != dataset.Generation) throw new InvalidOperationException("The dataset changed. Refresh the catalog before removing it.");
        using var db = Open(); using var transaction = db.BeginTransaction(); using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = $"DROP TABLE {AnalyticsJson.Quote(dataset.Table)}; DELETE FROM datasets WHERE id=$id"; command.Parameters.AddWithValue("$id", dataset.Id); command.ExecuteNonQuery(); transaction.Commit();
        events.Publish("analytics.changed"); return new JsonObject { ["removed"] = true, ["sourcePreserved"] = true };
    }
    private List<AnalyticsRow> ReadRows(AnalyticsDataset dataset, CancellationToken ct)
    {
        using var db = Open(true); using var command = db.CreateCommand();
        command.CommandText = $"SELECT __source_row,{string.Join(',', dataset.Policy.Columns.Select(c => AnalyticsJson.Quote(c.Id)))} FROM {AnalyticsJson.Quote(dataset.Table)} ORDER BY __source_row";
        using var reader = command.ExecuteReader(); var rows = new List<AnalyticsRow>();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested(); var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < dataset.Policy.Columns.Length; i++)
            {
                var column = dataset.Policy.Columns[i]; object? value = reader.IsDBNull(i + 1) ? null : reader.GetValue(i + 1);
                if (value is not null) value = column.Type switch
                {
                    "decimal" => decimal.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
                    "boolean" => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
                    "date" => DateOnly.ParseExact((string)value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "datetime" => DateTimeOffset.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    _ => value
                };
                values[column.Id] = value;
            }
            rows.Add(new(values, dataset.Id, reader.GetInt32(0)));
            if (rows.Count > MaxRows) throw new InvalidDataException("Dataset exceeds the supported row budget.");
        }
        return rows;
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        foreach (var cancellation in running.Values) { try { await cancellation.CancelAsync(); } catch (ObjectDisposedException) { } }
        await gate.WaitAsync(); try { previews.Clear(); } finally { gate.Release(); }
    }
}
