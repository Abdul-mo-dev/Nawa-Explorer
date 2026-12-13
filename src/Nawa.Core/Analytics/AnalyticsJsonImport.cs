using System.Text;
using System.Text.Json;

namespace Nawa.Core.Analytics;

public sealed partial class AnalyticsService
{
    private static string[][] ReadJsonRecords(byte[] bytes, bool lines, List<string> warnings, CancellationToken ct)
    {
        var names = new List<string>(); var known = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Dictionary<string, string>>(); var nested = false;
        var options = new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false };
        void Add(JsonElement value)
        {
            ct.ThrowIfCancellationRequested();
            if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Every JSON record must be an object with named properties.");
            if (rows.Count >= MaxRows) throw new InvalidDataException("The JSON source exceeds 100,000 records.");
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (property.Name.Length > 1024) throw new InvalidDataException("A JSON property name exceeds 1,024 characters.");
                if (row.ContainsKey(property.Name)) throw new InvalidDataException("Duplicate JSON property names are ambiguous and cannot be imported.");
                if (known.Add(property.Name))
                {
                    if (names.Count >= MaxColumns) throw new InvalidDataException("The JSON source exceeds 128 columns.");
                    names.Add(property.Name);
                }
                var cell = property.Value;
                nested |= cell.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
                row[property.Name] = cell.ValueKind switch
                {
                    JsonValueKind.Null => "",
                    JsonValueKind.String => cell.GetString() ?? "",
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => cell.GetRawText()
                };
            }
            rows.Add(row);
            if ((long)rows.Count * names.Count > MaxCells) throw new InvalidDataException("The JSON source exceeds two million cells.");
        }
        try
        {
            using var stream = new MemoryStream(bytes); using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            if (lines)
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var document = JsonDocument.Parse(line, options); Add(document.RootElement);
                }
            }
            else
            {
                using var document = JsonDocument.Parse(reader.ReadToEnd(), options);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var record in document.RootElement.EnumerateArray()) Add(record);
                else if (document.RootElement.ValueKind == JsonValueKind.Object) Add(document.RootElement);
                else throw new InvalidDataException("Use a JSON array of objects, a single record object, or JSONL records.");
            }
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid JSON record data: " + ex.Message, ex); }
        if (rows.Count == 0 || names.Count == 0) throw new InvalidDataException("The JSON source contains no record fields.");
        warnings.Add("JSON source-row references are 1-based record numbers. The reviewed table has a generated property-name header.");
        if (nested) warnings.Add("Nested JSON arrays and objects remain JSON text in a column; they are not silently flattened or expanded into additional facts.");
        return new[] { names.ToArray() }.Concat(rows.Select(row => names.Select(name => row.GetValueOrDefault(name, "")).ToArray())).ToArray();
    }
}
