using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nawa.Core.Analytics;

public sealed partial class AnalyticsService
{
    private async Task<AnalyticsRelation> RelationAsync(JsonObject args, CancellationToken ct)
    {
        var ids = AnalyticsJson.Strings(args, "datasetIds");
        if (ids.Length == 0 && AnalyticsJson.Text(args, "datasetId").Length > 0) ids = [AnalyticsJson.Text(args, "datasetId")];
        if (ids.Length is < 1 or > 8 || ids.Distinct().Count() != ids.Length) throw new ArgumentException("Choose 1–8 distinct reviewed datasets.");
        var datasets = ids.Select(ReadDataset).ToList(); VerifyRequestedGenerations(args, datasets); await VerifyAsync(datasets, ct);
        var basis = datasets[0];
        var signature = JsonSerializer.Serialize(basis.Policy, AnalyticsJson.Options);
        if (datasets.Skip(1).Any(dataset => JsonSerializer.Serialize(dataset.Policy, AnalyticsJson.Options) != signature)) throw new InvalidOperationException("Union requires identical reviewed columns, types, units, grain, culture and key policies.");
        for (var left = 0; left < datasets.Count; left++)
            for (var right = left + 1; right < datasets.Count; right++)
                if (datasets[left].Hash == datasets[right].Hash && !AnalyticsJson.SamePath(datasets[left].Path, datasets[right].Path)) throw new InvalidOperationException("Identical source exports would be counted twice. Select only one copy.");
        var rows = new List<AnalyticsRow>(); foreach (var dataset in datasets) { rows.AddRange(ReadRows(dataset, ct)); if (rows.Count > 200_000) throw new InvalidDataException("Combined analysis is limited to 200,000 rows."); }
        var warnings = datasets.SelectMany(x => x.Warnings).Distinct().ToList(); var columns = basis.Policy.Columns.ToList();
        if (datasets.Count > 1)
        {
            if (basis.Policy.Key.Length == 0) throw new InvalidOperationException("Cross-file union requires an approved unique business key to prevent overlapping exports from being counted twice.");
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows) if (!keys.Add(Key(basis.Policy.Key.Select(key => row.Values[key])))) throw new InvalidOperationException("Overlapping business keys occur across these datasets. Resolve overlap before aggregating them.");
        }
        if (args["join"] is JsonObject join)
        {
            var right = ReadDataset(AnalyticsJson.Required(join, "datasetId", 80)); if (ids.Contains(right.Id)) throw new ArgumentException("Choose a distinct lookup dataset; self-joins are not supported.");
            VerifyRequestedGenerations(args, [right]);
            await VerifyAsync([right], ct); var leftKeys = AnalyticsJson.Strings(join, "leftKeys"); var rightKeys = AnalyticsJson.Strings(join, "rightKeys");
            if (leftKeys.Length is < 1 or > 8 || leftKeys.Length != rightKeys.Length) throw new ArgumentException("Supply 1–8 corresponding left and right join keys.");
            for (var index = 0; index < leftKeys.Length; index++)
            {
                var leftColumn = columns.FirstOrDefault(x => x.Id == leftKeys[index]) ?? throw new ArgumentException("Unknown left join column.");
                var rightColumn = right.Policy.Columns.FirstOrDefault(x => x.Id == rightKeys[index]) ?? throw new ArgumentException("Unknown right join column.");
                if (leftColumn.Type == "real" || leftColumn.Type != rightColumn.Type || leftColumn.Unit != rightColumn.Unit) throw new ArgumentException("Join keys must have identical non-REAL types and units.");
            }
            var kind = AnalyticsJson.Text(join, "kind", "left"); if (kind is not ("left" or "inner")) throw new ArgumentException("Join kind must be left or inner.");
            var lookup = new Dictionary<string, AnalyticsRow>(StringComparer.Ordinal);
            foreach (var row in ReadRows(right, ct))
            {
                var values = rightKeys.Select(key => row.Values[key]).ToArray(); if (values.Any(value => value is null)) continue;
                if (!lookup.TryAdd(Key(values), row)) throw new InvalidOperationException("The lookup's join key is not unique. This join would multiply fact rows; correct or aggregate the lookup first.");
            }
            var joined = new List<AnalyticsRow>(); var unmatched = 0;
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested(); var values = leftKeys.Select(key => row.Values[key]).ToArray(); AnalyticsRow? match = null;
                if (values.All(value => value is not null)) lookup.TryGetValue(Key(values), out match);
                if (match is null) { unmatched++; if (kind == "inner") continue; }
                var combined = new Dictionary<string, object?>(row.Values, StringComparer.Ordinal);
                foreach (var column in right.Policy.Columns) combined["r." + column.Id] = match?.Values[column.Id];
                joined.Add(row with { Values = combined });
            }
            rows = joined; datasets.Add(right); columns.AddRange(right.Policy.Columns.Select(column => column with { Id = "r." + column.Id, Name = right.Name + " · " + column.Name }));
            warnings.AddRange(right.Warnings); if (unmatched > 0) warnings.Add($"{unmatched} fact rows have no matching lookup key; {(kind == "inner" ? "the inner join excluded them" : "their lookup values are null")}.");
        }
        if (args["filters"] is JsonArray filters)
        {
            if (filters.Count > 30) throw new ArgumentException("Use at most 30 filters.");
            foreach (var filter in filters.OfType<JsonObject>())
            {
                var column = columns.FirstOrDefault(x => x.Id == AnalyticsJson.Required(filter, "column", 80)) ?? throw new ArgumentException("Unknown filter column.");
                var operation = AnalyticsJson.Required(filter, "op", 30); var expected = filter["value"]; var culture = AnalyticsJson.Culture(basis.Policy.Culture);
                object? Convert(JsonNode? value) => ConvertCell(AnalyticsJson.Scalar(value)?.ToString(), column.Type, culture);
                object? single = null; object?[] many = [];
                if (operation is "in" or "notIn" or "between") { if (expected is not JsonArray array || array.Count > 1000) throw new ArgumentException("This filter requires an array containing at most 1,000 values."); many = array.Select(Convert).ToArray(); if (operation == "between" && many.Length != 2) throw new ArgumentException("Between requires two bounds."); }
                else if (operation is not ("isNull" or "notNull")) single = Convert(expected);
                if (operation is "contains" or "startsWith" or "endsWith" && column.Type != "text") throw new ArgumentException("Text matching requires a text column.");
                var stringComparison = AnalyticsJson.Flag(filter, "caseSensitive") ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                bool Matches(AnalyticsRow row)
                {
                    ct.ThrowIfCancellationRequested(); var actual = row.Values[column.Id];
                    return operation switch
                    {
                        "isNull" => actual is null,
                        "notNull" => actual is not null,
                        "eq" => Compare(actual, single) == 0,
                        "ne" => Compare(actual, single) != 0,
                        "gt" => actual is not null && single is not null && Compare(actual, single) > 0,
                        "gte" => actual is not null && single is not null && Compare(actual, single) >= 0,
                        "lt" => actual is not null && single is not null && Compare(actual, single) < 0,
                        "lte" => actual is not null && single is not null && Compare(actual, single) <= 0,
                        "in" => many.Any(value => Compare(actual, value) == 0),
                        "notIn" => many.All(value => Compare(actual, value) != 0),
                        "between" => actual is not null && many.All(value => value is not null) && Compare(actual, many[0]) >= 0 && Compare(actual, many[1]) <= 0,
                        "contains" => actual is string text && single is string part && text.Contains(part, stringComparison),
                        "startsWith" => actual is string text && single is string part && text.StartsWith(part, stringComparison),
                        "endsWith" => actual is string text && single is string part && text.EndsWith(part, stringComparison),
                        _ => throw new ArgumentException("Unsupported filter operation: " + operation)
                    };
                }
                // Reject unknown operations even for empty tables.
                if (operation is not ("isNull" or "notNull" or "eq" or "ne" or "gt" or "gte" or "lt" or "lte" or "in" or "notIn" or "between" or "contains" or "startsWith" or "endsWith")) throw new ArgumentException("Unsupported filter operation: " + operation);
                rows = rows.Where(Matches).ToList();
            }
        }
        return new(columns.ToArray(), rows, datasets.ToArray(), warnings.Distinct().ToList());
    }

    private async Task<JsonNode?> QueryAsync(JsonObject args, CancellationToken ct)
    {
        var relation = await RelationAsync(args, ct); var group = AnalyticsJson.Strings(args, "groupBy"); var metrics = (args["metrics"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        if (group.Length > 12 || metrics.Length > 20) throw new ArgumentException("Use at most 12 grouping columns and 20 metrics.");
        var columnMap = relation.Columns.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var id in group) if (!columnMap.ContainsKey(id)) throw new ArgumentException("Unknown grouping column: " + id);
        if (group.Distinct().Count() != group.Length) throw new ArgumentException("Grouping columns must be distinct.");
        var resultColumns = new List<AnalyticsColumn>(); var resultRows = new List<AnalyticsRow>();
        if (metrics.Length > 0 || group.Length > 0)
        {
            resultColumns.AddRange(group.Select(id => columnMap[id]));
            var prepared = new List<(string Id, AnalyticsColumn? Column, string Operation)>(); var names = group.ToHashSet(StringComparer.Ordinal);
            foreach (var metric in metrics)
            {
                var operation = AnalyticsJson.Required(metric, "op", 30); var id = AnalyticsJson.Text(metric, "column", "*"); var alias = AnalyticsJson.Text(metric, "as", operation + "_" + id.Replace('.', '_').Replace("*", "rows"));
                if (alias.Length is < 1 or > 160 || !names.Add(alias)) throw new ArgumentException("Metric aliases must be nonempty and distinct from grouping columns.");
                var column = id == "*" ? null : columnMap.GetValueOrDefault(id) ?? throw new ArgumentException("Unknown metric column: " + id);
                if (operation is not ("count" or "countDistinct" or "sum" or "avg" or "min" or "max" or "median" or "stddev" or "variance")) throw new ArgumentException("Unsupported metric operation.");
                if (column is null && operation != "count") throw new ArgumentException("Only count can use the * row selector.");
                if (operation is "sum" or "avg" or "median" or "stddev" or "variance" && column?.Type is not ("integer" or "decimal" or "real")) throw new ArgumentException("This metric requires a reviewed numeric column.");
                prepared.Add((alias, column, operation));
                resultColumns.Add(new(alias, alias, operation is "count" or "countDistinct" ? "integer" : operation is "stddev" or "variance" ? "real" : operation is "sum" or "avg" or "median" && column?.Type == "integer" ? "decimal" : column!.Type, column?.Unit ?? ""));
            }
            var groups = group.Length == 0 ? new[] { relation.Rows.ToArray() } : relation.Rows.GroupBy(row => Key(group.Select(id => row.Values[id]))).Select(rows => rows.ToArray()).ToArray();
            foreach (var rows in groups)
            {
                ct.ThrowIfCancellationRequested(); var values = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var id in group) values[id] = rows[0].Values[id];
                foreach (var metric in prepared) values[metric.Id] = Aggregate(metric.Operation, metric.Column is null ? rows.Select(_ => (object?)1L).ToArray() : rows.Select(row => row.Values[metric.Column.Id]).ToArray(), metric.Column?.Type ?? "integer");
                resultRows.Add(new(values, "", 0));
            }
        }
        else
        {
            var select = AnalyticsJson.Strings(args, "select"); if (select.Length == 0) select = relation.Columns.Select(x => x.Id).ToArray();
            if (select.Distinct().Count() != select.Length || select.Any(id => !columnMap.ContainsKey(id))) throw new ArgumentException("Select distinct, known column IDs.");
            resultColumns.AddRange(select.Select(id => columnMap[id])); resultRows = relation.Rows;
        }
        var order = (args["orderBy"] as JsonArray ?? []).OfType<JsonObject>().ToArray(); if (order.Length > 8) throw new ArgumentException("Use at most eight sort columns.");
        foreach (var sort in order)
        {
            if (!resultColumns.Any(x => x.Id == AnalyticsJson.Text(sort, "column"))) throw new ArgumentException("Sort columns must appear in the result.");
            if (AnalyticsJson.Text(sort, "direction", "asc") is not ("asc" or "desc")) throw new ArgumentException("Sort direction must be asc or desc.");
        }
        if (order.Length > 0) resultRows.Sort((left, right) => { foreach (var sort in order) { var difference = Compare(left.Values[AnalyticsJson.Text(sort, "column")], right.Values[AnalyticsJson.Text(sort, "column")]); if (difference != 0) return AnalyticsJson.Text(sort, "direction", "asc") == "desc" ? -difference : difference; } return 0; });
        var limit = AnalyticsJson.Number(args, "limit", 200, 1, 2000); var offset = AnalyticsJson.Number(args, "offset", 0, 0, 200_000); var page = resultRows.Skip(offset).Take(limit).ToArray();
        await VerifyAsync(relation.Datasets, ct);
        return new JsonObject
        {
            ["columns"] = AnalyticsJson.Node(resultColumns), ["rows"] = new JsonArray(page.Select(row => (JsonNode)AnalyticsJson.Values(resultColumns.Select(column => row.Values[column.Id]))).ToArray()),
            ["totalRows"] = resultRows.Count, ["matchedInputRows"] = relation.Rows.Count, ["truncated"] = resultRows.Count > offset + limit,
            ["sources"] = Sources(relation.Datasets), ["warnings"] = AnalyticsJson.Node(relation.Warnings),
            ["rowSources"] = new JsonArray(page.Select(row => (JsonNode)new JsonObject { ["datasetId"] = row.DatasetId, ["sourceRow"] = row.SourceRow }).ToArray())
        };
    }
    private async Task<JsonNode?> StatisticsAsync(JsonObject args, CancellationToken ct)
    {
        var relation = await RelationAsync(args, ct); var requested = AnalyticsJson.Strings(args, "columns");
        if (requested.Length == 0) requested = relation.Columns.Where(x => x.Type is "integer" or "decimal" or "real").Select(x => x.Id).ToArray();
        if (requested.Length > 32 || requested.Any(id => !relation.Columns.Any(x => x.Id == id))) throw new ArgumentException("Select at most 32 known columns for statistics.");
        var results = new JsonArray(); var bins = AnalyticsJson.Number(args, "bins", 10, 1, 50);
        foreach (var id in requested)
        {
            ct.ThrowIfCancellationRequested(); var column = relation.Columns.First(x => x.Id == id); var values = relation.Rows.Select(row => row.Values[id]).Where(value => value is not null).ToArray();
            var statistics = new JsonObject { ["column"] = id, ["name"] = column.Name, ["type"] = column.Type, ["unit"] = column.Unit, ["count"] = values.Length, ["missing"] = relation.Rows.Count - values.Length, ["distinct"] = values.Select(value => Key([value])).Distinct().Count() };
            if (values.Length > 0)
            {
                var frequencies = values.GroupBy(value => Key([value])).OrderByDescending(group => group.Count()).Take(20).ToArray();
                statistics["topValues"] = new JsonArray(frequencies.Select(group => (JsonNode)new JsonObject { ["value"] = AnalyticsJson.Value(group.First()), ["count"] = group.Count() }).ToArray());
                statistics["min"] = AnalyticsJson.Value(Aggregate("min", values, column.Type)); statistics["max"] = AnalyticsJson.Value(Aggregate("max", values, column.Type));
                if (column.Type is "integer" or "decimal" or "real")
                {
                    foreach (var metric in new[] { "sum", "avg", "median", "stddev", "variance" }) statistics[metric] = AnalyticsJson.Value(Aggregate(metric, values, column.Type));
                    var sorted = values.Select(value => Convert.ToDouble(value, CultureInfo.InvariantCulture)).Order().ToArray();
                    if (column.Type == "real")
                    {
                        statistics["q1"] = Percentile(sorted, .25); statistics["q3"] = Percentile(sorted, .75);
                    }
                    else
                    {
                        var exact = values.Select(value => Convert.ToDecimal(value, CultureInfo.InvariantCulture)).Order().ToArray();
                        statistics["q1"] = AnalyticsJson.Value(Percentile(exact, .25m)); statistics["q3"] = AnalyticsJson.Value(Percentile(exact, .75m));
                    }
                    var min = sorted[0]; var max = sorted[^1]; var halfRange = max / 2 - min / 2; var counts = new int[halfRange == 0 ? 1 : bins];
                    foreach (var value in sorted) counts[halfRange == 0 ? 0 : Math.Clamp((int)((value / 2 - min / 2) / halfRange * bins), 0, bins - 1)]++;
                    statistics["histogram"] = new JsonArray(counts.Select((count, index) => (JsonNode)new JsonObject { ["from"] = Interpolate(min, max, (double)index / counts.Length), ["to"] = Interpolate(min, max, (double)(index + 1) / counts.Length), ["count"] = count }).ToArray());
                    statistics["histogramConvention"] = "Approximate equal-width numeric bins; exact decimal quartiles are retained separately.";
                    statistics["varianceConvention"] = "sample (n-1); null for fewer than two values";
                }
            }
            results.Add(statistics);
        }
        JsonNode? correlation = null;
        if (args["correlation"] is JsonObject pair)
        {
            var x = AnalyticsJson.Required(pair, "x", 80); var y = AnalyticsJson.Required(pair, "y", 80);
            if (new[] { x, y }.Any(id => !relation.Columns.Any(column => column.Id == id && column.Type is "integer" or "decimal" or "real"))) throw new ArgumentException("Correlation requires two numeric columns.");
            var points = relation.Rows.Where(row => row.Values[x] is not null && row.Values[y] is not null).Select(row => (X: Convert.ToDouble(row.Values[x], CultureInfo.InvariantCulture), Y: Convert.ToDouble(row.Values[y], CultureInfo.InvariantCulture))).ToArray();
            if (points.Length >= 2)
            {
                var meanX = points.Average(point => point.X); var meanY = points.Average(point => point.Y); var xx = points.Sum(point => Math.Pow(point.X - meanX, 2)); var yy = points.Sum(point => Math.Pow(point.Y - meanY, 2)); var xy = points.Sum(point => (point.X - meanX) * (point.Y - meanY));
                correlation = new JsonObject { ["x"] = x, ["y"] = y, ["pairs"] = points.Length, ["pearson"] = xx > 0 && yy > 0 ? Finite(xy / Math.Sqrt(xx * yy)) : null, ["slope"] = xx > 0 ? Finite(xy / xx) : null, ["intercept"] = xx > 0 ? Finite(meanY - xy / xx * meanX) : null };
            }
        }
        await VerifyAsync(relation.Datasets, ct);
        return new JsonObject { ["statistics"] = results, ["correlation"] = correlation, ["matchedInputRows"] = relation.Rows.Count, ["sources"] = Sources(relation.Datasets), ["warnings"] = AnalyticsJson.Node(relation.Warnings) };
    }
    private static object? Aggregate(string operation, object?[] values, string type)
    {
        var present = values.Where(x => x is not null).ToArray();
        if (operation == "count") return (long)present.Length;
        if (operation == "countDistinct") return (long)present.Select(value => Key([value])).Distinct().Count();
        if (present.Length == 0) return null;
        if (operation is "min" or "max") { Array.Sort(present, Compare); return operation == "min" ? present[0] : present[^1]; }
        if (operation is "stddev" or "variance")
        {
            if (present.Length < 2) return null; double mean = 0, squared = 0; var count = 0;
            foreach (var value in present) { var number = Convert.ToDouble(value, CultureInfo.InvariantCulture); count++; var delta = number - mean; mean += delta / count; squared += delta * (number - mean); }
            var variance = squared / (count - 1); return Finite(operation == "stddev" ? Math.Sqrt(Math.Max(0, variance)) : variance);
        }
        if (type == "real")
        {
            var numbers = present.Select(value => Convert.ToDouble(value, CultureInfo.InvariantCulture)).ToArray();
            if (operation == "sum") return Finite(numbers.Sum()); if (operation == "avg") return Finite(numbers.Average());
            if (operation == "median") { Array.Sort(numbers); return numbers.Length % 2 != 0 ? numbers[numbers.Length / 2] : Finite(numbers[numbers.Length / 2 - 1] / 2 + numbers[numbers.Length / 2] / 2); }
        }
        var exact = present.Select(value => Convert.ToDecimal(value, CultureInfo.InvariantCulture)).ToArray();
        return operation switch { "sum" => exact.Sum(), "avg" => exact.Sum() / exact.Length, "median" => Percentile(exact.Order().ToArray(), .5m), _ => throw new ArgumentException("Unsupported aggregate.") };
    }
    private static decimal Percentile(decimal[] sorted, decimal fraction)
    {
        if (sorted.Length == 0) throw new ArgumentException("Percentile requires values."); var at = (sorted.Length - 1) * fraction; var low = (int)decimal.Floor(at); var high = (int)decimal.Ceiling(at); var weight = at - low; return sorted[low] * (1 - weight) + sorted[high] * weight;
    }
    private static double Percentile(double[] sorted, double fraction) { var at = (sorted.Length - 1) * fraction; var low = (int)Math.Floor(at); return Interpolate(sorted[low], sorted[(int)Math.Ceiling(at)], at - low); }
    private static double Interpolate(double low, double high, double fraction) => Finite(low * (1 - fraction) + high * fraction);
    private static double Finite(double value) => double.IsFinite(value) ? value : throw new OverflowException("The result exceeds finite numeric range.");
    private static int Compare(object? left, object? right)
    {
        if (left is null) return right is null ? 0 : -1; if (right is null) return 1;
        if (left is string a && right is string b) return StringComparer.Ordinal.Compare(a, b);
        if (left is IComparable comparable && left.GetType() == right.GetType()) return comparable.CompareTo(right);
        if (left is long or int or decimal or double && right is long or int or decimal or double) return Convert.ToDecimal(left, CultureInfo.InvariantCulture).CompareTo(Convert.ToDecimal(right, CultureInfo.InvariantCulture));
        return StringComparer.Ordinal.Compare(left.ToString(), right.ToString());
    }
    private static string Key(IEnumerable<object?> values) => JsonSerializer.Serialize(values.Select(value => new { type = value?.GetType().Name, value = StorageValue(value) }), AnalyticsJson.Options);
    private static JsonArray Sources(IEnumerable<AnalyticsDataset> datasets) => new(datasets.Select(dataset => (JsonNode)new JsonObject { ["datasetId"] = dataset.Id, ["path"] = dataset.Path, ["sheet"] = dataset.Sheet, ["hash"] = dataset.Hash, ["generation"] = dataset.Generation, ["grain"] = dataset.Policy.Grain }).ToArray());
}
