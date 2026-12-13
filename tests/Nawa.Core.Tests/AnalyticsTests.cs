using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Analytics;
using Nawa.Core.Contracts;

namespace Nawa.Core.Tests;

public sealed class AnalyticsTests
{
    [Theory]
    [InlineData(".json", "[{\"id\":\"001\",\"amount\":0.10,\"details\":{\"region\":\"東\"}},{\"id\":\"002\",\"amount\":0.20,\"active\":true}]")]
    [InlineData(".jsonl", "{\"id\":\"001\",\"amount\":0.10,\"details\":{\"region\":\"東\"}}\n{\"id\":\"002\",\"amount\":0.20,\"active\":true}\n")]
    public async Task JsonRecordsRetainExactNumbersIdentifiersNestedValuesAndRecordProvenance(string extension, string content)
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("records" + extension, content);
        var preview = await fixture.Preview(path);
        Assert.Equal(2, preview["rows"]!.GetValue<int>()); Assert.Equal(4, preview["columns"]!.AsArray().Count);
        Assert.Equal("001", preview["sample"]![0]![0]!.GetValue<string>());
        Assert.Equal("0.10", preview["sample"]![0]![1]!.GetValue<string>());
        Assert.Contains("東", preview["sample"]![0]![2]!.GetValue<string>());
        Assert.Equal(1, preview["sourceRows"]![0]!.GetValue<int>());
        var imported = await fixture.Commit(preview, ["c1"]);
        var result = await fixture.Call("query", new() { ["datasetIds"] = new JsonArray(imported["id"]!.GetValue<string>()), ["metrics"] = new JsonArray(new JsonObject { ["column"] = "c2", ["op"] = "sum", ["as"] = "total" }) });
        Assert.Equal(.30m, decimal.Parse(result!["rows"]![0]![0]!.GetValue<string>(), CultureInfo.InvariantCulture));
        await File.AppendAllTextAsync(path, " ");
        Assert.Equal("changed", (await fixture.Call("catalog"))![0]!["status"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("[{\"a\":1,\"a\":2}]")]
    [InlineData("[1,2,3]")]
    [InlineData("[{\"a\":1},]")]
    public async Task AmbiguousOrMalformedJsonCannotBecomeAnalysisReady(string content)
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("bad.json", content);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Preview(path));
        Assert.Empty((await fixture.Call("catalog"))!.AsArray());
    }

    [Fact]
    public async Task StaleReviewedGenerationsCannotReuseAChangedColumnSelection()
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("generation.csv", "id,amount\n1,2.5\n"); var dataset = await fixture.Commit(await fixture.Preview(path)); var id = dataset["id"]!.GetValue<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("dataset", new() { ["datasetId"] = id, ["expectedGeneration"] = "obsolete" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("query", new() { ["datasetIds"] = new JsonArray(id), ["expectedGenerations"] = new JsonObject { [id] = "obsolete" } }));
        var current = await fixture.Call("query", new() { ["datasetIds"] = new JsonArray(id), ["expectedGenerations"] = new JsonObject { [id] = dataset["generation"]!.DeepClone() } }); Assert.Equal(1, current!["totalRows"]!.GetValue<int>());
    }
    [Fact]
    public async Task ReviewedCsvPreservesIdentifiersAndExactDecimalGroupsWithProvenance()
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("sales.csv", "ID,Region,Amount\n001,East,0.10\n002,East,0.20\n003,West,2.50\n");
        var preview = await fixture.Preview(path); Assert.Equal("text", preview["columns"]![0]!["type"]!.GetValue<string>());
        var imported = await fixture.Commit(preview, ["c1"]); Assert.Equal(3, imported["rows"]!.GetValue<int>());
        var result = (await fixture.Call("query", new() { ["datasetIds"] = new JsonArray(imported["id"]!.GetValue<string>()), ["groupBy"] = new JsonArray("c2"), ["metrics"] = new JsonArray(new JsonObject { ["column"] = "c3", ["op"] = "sum", ["as"] = "total" }), ["orderBy"] = new JsonArray(new JsonObject { ["column"] = "c2" }) }))!.AsObject();
        Assert.Equal("East", result["rows"]![0]![0]!.GetValue<string>()); Assert.Equal(.30m, decimal.Parse(result["rows"]![0]![1]!.GetValue<string>(), CultureInfo.InvariantCulture));
        Assert.Equal(2, result["totalRows"]!.GetValue<int>()); Assert.Equal(path, result["sources"]![0]!["path"]!.GetValue<string>()); Assert.Equal(imported["generation"]!.GetValue<string>(), result["sources"]![0]!["generation"]!.GetValue<string>());
        var sample = await fixture.Call("dataset", new() { ["datasetId"] = imported["id"]!.GetValue<string>() }); Assert.Equal("001", sample!["sample"]![0]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task PreviewRequiresReviewAndRejectsChangedSourcesWithoutCommitting()
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("data.csv", "id,value\n1,42\n"); var preview = await fixture.Preview(path);
        var args = Fixture.CommitArgs(preview); args["reviewed"] = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("commitImport", args));
        await File.AppendAllTextAsync(path, "2,99\n");
        await Assert.ThrowsAsync<IOException>(() => fixture.Commit(preview));
        Assert.Empty((await fixture.Call("catalog"))!.AsArray());
    }

    [Fact]
    public async Task ReviewedInvalidNullPolicyIsExplicitAndBusinessKeysCannotDuplicate()
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("mixed.csv", "id,value\na,12.5\nb,missing\n"); var preview = await fixture.Preview(path);
        preview["columns"]![1]!["type"] = "decimal";
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Commit(preview));
        var args = Fixture.CommitArgs(preview); args["invalidValues"] = "null"; var dataset = (await fixture.Call("commitImport", args))!;
        Assert.Contains("invalid values", dataset["warnings"]!.ToJsonString());
        var sample = await fixture.Call("dataset", new() { ["datasetId"] = dataset["id"]!.GetValue<string>() }); Assert.Null(sample!["sample"]![1]![1]);
        var duplicates = await fixture.Preview(await fixture.FileAsync("duplicates.csv", "id,value\na,1\na,2\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Commit(duplicates, ["c1"]));
        Assert.Single((await fixture.Call("catalog"))!.AsArray());
    }

    [Fact]
    public async Task SourceFreshnessBlocksQueriesAndReimportRequiresCurrentGeneration()
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("source.csv", "id,value\n1,4\n"); var original = await fixture.Commit(await fixture.Preview(path), ["c1"]);
        await File.WriteAllTextAsync(path, "id,value\n1,5\n2,6\n");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("query", new() { ["datasetIds"] = new JsonArray(original["id"]!.GetValue<string>()) }));
        Assert.Equal("changed", (await fixture.Call("catalog"))![0]!["status"]!.GetValue<string>());
        var preview = await fixture.Preview(path); var args = Fixture.CommitArgs(preview); args["expectedGeneration"] = "old";
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("commitImport", args));
        var replaced = await fixture.Commit(preview, ["c1"]); Assert.Equal(original["id"]!.GetValue<string>(), replaced["id"]!.GetValue<string>()); Assert.NotEqual(original["generation"]!.GetValue<string>(), replaced["generation"]!.GetValue<string>());
        Assert.Single((await fixture.Call("catalog"))!.AsArray()); Assert.Equal(2, replaced["rows"]!.GetValue<int>());
    }

    [Fact]
    public async Task UnionAndJoinRejectDuplicateFactsAndMultiplyingLookupRows()
    {
        await using var fixture = new Fixture();
        var left = await fixture.Commit(await fixture.Preview(await fixture.FileAsync("facts.csv", "id,region,amount\n1,E,10\n2,N,20\n")), ["c1"]);
        var overlap = await fixture.Commit(await fixture.Preview(await fixture.FileAsync("overlap.csv", "id,region,amount\n2,N,20\n3,S,30\n")), ["c1"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("query", new() { ["datasetIds"] = new JsonArray(left["id"]!.GetValue<string>(), overlap["id"]!.GetValue<string>()) }));
        var lookup = await fixture.Commit(await fixture.Preview(await fixture.FileAsync("lookup.csv", "region,label\nE,East\nE,Duplicate\n")));
        var args = new JsonObject { ["datasetIds"] = new JsonArray(left["id"]!.GetValue<string>()), ["join"] = new JsonObject { ["datasetId"] = lookup["id"]!.GetValue<string>(), ["leftKeys"] = new JsonArray("c2"), ["rightKeys"] = new JsonArray("c1"), ["kind"] = "left" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("query", args));
        var unique = await fixture.Commit(await fixture.Preview(await fixture.FileAsync("unique.csv", "region,label\nE,East\nS,South\n")), ["c1"]);
        args["join"]!["datasetId"] = unique["id"]!.GetValue<string>(); var result = (await fixture.Call("query", args))!;
        Assert.Equal(2, result["totalRows"]!.GetValue<int>()); Assert.Contains("no matching", result["warnings"]!.ToJsonString()); Assert.Null(result["rows"]![1]![4]);
    }

    [Fact]
    public async Task StatisticsProvideSampleVarianceQuartilesHistogramAndRegression()
    {
        await using var fixture = new Fixture(); var dataset = await fixture.Commit(await fixture.Preview(await fixture.FileAsync("measure.csv", "x,y\n1,2\n2,4\n3,6\n4,8\n")));
        var result = (await fixture.Call("statistics", new() { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["columns"] = new JsonArray("c1"), ["correlation"] = new JsonObject { ["x"] = "c1", ["y"] = "c2" }, ["bins"] = 2 }))!;
        var stats = result["statistics"]![0]!; Assert.Equal("2.5", stats["median"]!.GetValue<string>()); Assert.Equal("1.75", stats["q1"]!.GetValue<string>()); Assert.Equal(4, stats["histogram"]!.AsArray().Sum(bin => bin!["count"]!.GetValue<int>()));
        Assert.Equal(1, result["correlation"]!["pearson"]!.GetValue<double>(), 10); Assert.Equal(2, result["correlation"]!["slope"]!.GetValue<double>(), 10);
    }

    [Fact]
    public async Task SqlUsesParametersExactDecimalFunctionsAndActualReadOnlySnapshots()
    {
        await using var fixture = new Fixture(); var path = await fixture.FileAsync("sales.csv", "region,amount\nEast,0.10\nEast,0.20\nWest,9.99\n"); var dataset = await fixture.Commit(await fixture.Preview(path));
        var args = new JsonObject { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["sql"] = $"SELECT decimal_sum(amount) AS total FROM \"{dataset["sqlTable"]!.GetValue<string>()}\" WHERE region=$region", ["parameters"] = new JsonObject { ["$region"] = "East" } };
        var result = (await fixture.Call("sql", args))!; Assert.Equal(.3m, decimal.Parse(result["rows"]![0]![0]!.GetValue<string>(), CultureInfo.InvariantCulture));
        foreach (var attack in new[] { "ATTACH DATABASE '/tmp/elsewhere' AS secret", "SELECT 1; DELETE FROM datasets", "PRAGMA journal_mode=OFF", "SELECT load_extension('x')", "WITH x AS (SELECT 1) DELETE FROM datasets", "SELECT \"load_extension\"('x')", "WITH RECURSIVE x(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM x) SELECT n FROM x" })
        {
            args["sql"] = attack; await Assert.ThrowsAsync<ArgumentException>(() => fixture.Call("sql", args));
        }
        Assert.Equal("region,amount\nEast,0.10\nEast,0.20\nWest,9.99\n", await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(fixture.Profile, ".query-*"));
    }

    [Fact]
    public async Task SqlInterruptsComputationalQueriesWithinItsExecutionBudget()
    {
        await using var fixture = new Fixture(); var dataset = await fixture.Commit(await fixture.Preview(await fixture.FileAsync("many.csv", "value\n" + string.Join('\n', Enumerable.Range(1, 600)))));
        var table = dataset["sqlTable"]!.GetValue<string>(); var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => fixture.Call("sql", new() { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["sql"] = $"SELECT COUNT(*) FROM {table} a CROSS JOIN {table} b CROSS JOIN {table} c CROSS JOIN {table} d" }));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task SqliteExportHasReviewedRowsAndProvenanceAndNeverOverwritesSources()
    {
        await using var fixture = new Fixture(); var source = await fixture.FileAsync("_日本語.csv", "id,value\nA,12.50\nB,7.25\n"); var dataset = await fixture.Commit(await fixture.Preview(source), ["c1"]); var destination = Path.Combine(fixture.Root, "reviewed.sqlite3");
        await fixture.Call("export", new() { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["path"] = destination });
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = $"SELECT COUNT(*),SUM(CAST(value AS REAL)) FROM {dataset["sqlTable"]!.GetValue<string>()}"; using (var rows = command.ExecuteReader()) { Assert.True(rows.Read()); Assert.Equal(2, rows.GetInt32(0)); Assert.Equal(19.75, rows.GetDouble(1)); }
            command.CommandText = "SELECT source_name,source_path,source_hash,reviewed_policy_json FROM _nawa_sources"; using var sourceRows = command.ExecuteReader(); Assert.True(sourceRows.Read()); Assert.Equal(Path.GetFileName(source), sourceRows.GetString(0)); Assert.True(sourceRows.IsDBNull(1)); Assert.Equal(64, sourceRows.GetString(2).Length); Assert.Contains("one source row", sourceRows.GetString(3));
        }
        await Assert.ThrowsAsync<IOException>(() => fixture.Call("export", new() { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["path"] = destination }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("export", new() { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["path"] = source }));
    }

    [Fact]
    public async Task DelimitedImportHandlesQuotedNewlinesUnicodeAndFormulaSafeExport()
    {
        await using var fixture = new Fixture(); var source = await fixture.FileAsync("quoted.csv", "name;note\n日本語;\"first\nsecond\"\nالعربية;\"=1+1\"\n"); var preview = await fixture.Preview(source); Assert.Equal(";", preview["delimiter"]!.GetValue<string>()); Assert.Equal("first\nsecond", preview["sample"]![0]![1]!.GetValue<string>());
        var dataset = await fixture.Commit(preview); var export = Path.Combine(fixture.Root, "out.csv"); var receipt = (await fixture.Call("export", new() { ["datasetIds"] = new JsonArray(dataset["id"]!.GetValue<string>()), ["path"] = export }))!;
        Assert.Equal(1, receipt["escapedFormulaTextCells"]!.GetValue<int>()); var content = await File.ReadAllTextAsync(export); Assert.Contains("'=1+1", content); Assert.Contains("日本語", content); Assert.Contains("العربية", content);
    }

    [Fact]
    public async Task XlsxImportReadsSharedStringsDateStylesAndCachedFormulaWarnings()
    {
        await using var fixture = new Fixture(); var path = Path.Combine(fixture.Root, "book.xlsx");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            static void Part(ZipArchive zip, string name, string xml) { using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); writer.Write(xml); }
            Part(archive, "xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Sales\" sheetId=\"1\" r:id=\"rId1\"/></sheets><calcPr fullCalcOnLoad=\"1\"/></workbook>");
            Part(archive, "xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Part(archive, "xl/sharedStrings.xml", "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>Date</t></si><si><t>Revenue</t></si></sst>");
            Part(archive, "xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/></cellXfs></styleSheet>");
            Part(archive, "xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c></row><row r=\"2\"><c r=\"A2\" s=\"1\"><v>45658</v></c><c r=\"B2\"><f>1+2</f><v>3</v></c></row></sheetData></worksheet>");
        }
        var preview = await fixture.Preview(path); Assert.Equal("Sales", preview["sheet"]!.GetValue<string>()); Assert.Equal("date", preview["columns"]![0]!["type"]!.GetValue<string>()); Assert.Contains("cached results", preview["warnings"]!.ToJsonString());
        var dataset = await fixture.Commit(preview); var rows = await fixture.Call("dataset", new() { ["datasetId"] = dataset["id"]!.GetValue<string>() }); Assert.Equal("2025-01-01", rows!["sample"]![0]![0]!.GetValue<string>()); Assert.Equal(3, rows["sample"]![0]![1]!.GetValue<long>());
    }

    [Fact]
    public async Task CancelledImportDoesNotCommitAndRemovalKeepsSource()
    {
        await using var fixture = new Fixture(); var source = await fixture.FileAsync("small.csv", "a\n1\n"); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.InvokeAsync("analytics.previewImport", new() { ["path"] = source }, cancellation.Token)); Assert.Empty((await fixture.Call("catalog"))!.AsArray());
        var dataset = await fixture.Commit(await fixture.Preview(source));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Call("remove", new() { ["datasetId"] = dataset["id"]!.GetValue<string>(), ["expectedGeneration"] = "stale" }));
        await fixture.Call("remove", new() { ["datasetId"] = dataset["id"]!.GetValue<string>(), ["expectedGeneration"] = dataset["generation"]!.GetValue<string>() }); Assert.True(File.Exists(source)); Assert.Empty((await fixture.Call("catalog"))!.AsArray());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "nawa-analytics-tests-" + Guid.NewGuid().ToString("N"));
        public string Profile => Path.Combine(Root, "profile");
        public AnalyticsService Service { get; }
        public Fixture() { Directory.CreateDirectory(Root); Service = new(new(Profile, Root, Root), new NawaEventBus()); }
        public Task<JsonNode?> Call(string method, JsonObject? args = null) => Service.InvokeAsync("analytics." + method, args ?? new());
        public async Task<string> FileAsync(string name, string text) { var path = Path.Combine(Root, name); await File.WriteAllTextAsync(path, text, new UTF8Encoding(false)); return path; }
        public async Task<JsonObject> Preview(string path) => (await Call("previewImport", new() { ["path"] = path }))!.AsObject();
        public static JsonObject CommitArgs(JsonObject preview) => new()
        {
            ["previewId"] = preview["previewId"]!.GetValue<string>(), ["sourceHash"] = preview["sourceHash"]!.GetValue<string>(), ["reviewed"] = true,
            ["grain"] = "one source row", ["columns"] = preview["columns"]!.DeepClone(),
            ["replaceDatasetId"] = preview["existingDatasetId"]?.DeepClone(), ["expectedGeneration"] = preview["existingGeneration"]?.DeepClone()
        };
        public async Task<JsonObject> Commit(JsonObject preview, string[]? key = null) { var args = CommitArgs(preview); if (key is not null) args["key"] = new JsonArray(key.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()); return (await Call("commitImport", args))!.AsObject(); }
        public async ValueTask DisposeAsync() { await Service.DisposeAsync(); Directory.Delete(Root, true); }
    }
}
