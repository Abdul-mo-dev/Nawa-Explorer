using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace Nawa.Core.Analytics;

public sealed partial class AnalyticsService
{
    private async Task<JsonNode?> PreviewImportAsync(JsonObject args, CancellationToken ct)
    {
        foreach (var item in previews.Where(x => x.Value.Expires <= DateTimeOffset.UtcNow).ToArray()) previews.Remove(item.Key);
        if (previews.Count >= 4) previews.Remove(previews.MinBy(x => x.Value.Expires).Key);
        var path = Path.GetFullPath(AnalyticsJson.Required(args, "path", 32_768));
        if (AnalyticsJson.SamePath(path, databasePath)) throw new ArgumentException("The internal analytics database cannot be imported as a source.");
        var hash = await FingerprintAsync(path, ct); var bytes = await BoundedReadAsync(path, ct);
        string[][] raw; string sheet = "", actualDelimiter = ""; string[] sheets = []; var warnings = new List<string>();
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var records = extension is ".json" or ".jsonl" or ".ndjson";
        if (extension is ".xlsx" or ".xlsm")
        {
            (raw, sheet, sheets) = ReadWorkbook(bytes, AnalyticsJson.Text(args, "sheet"), warnings, ct);
            if (extension == ".xlsm") warnings.Add("Workbook macros are not executed. Analysis uses stored cell values and retains the original workbook.");
        }
        else if (records) raw = ReadJsonRecords(bytes, extension != ".json", warnings, ct);
        else if (extension is ".csv" or ".tsv")
        {
            using var stream = new MemoryStream(bytes); using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            var text = await reader.ReadToEndAsync(ct); var delimiter = AnalyticsJson.Text(args, "delimiter", extension == ".tsv" ? "\t" : "auto");
            if (delimiter == "auto") delimiter = DetectDelimiter(text).ToString();
            if (delimiter == "\\t") delimiter = "\t";
            if (delimiter.Length != 1 || delimiter is "\r" or "\n" or "\"") throw new ArgumentException("Choose a comma, tab, semicolon or another single-character delimiter.");
            raw = ParseDelimited(text, delimiter[0], ct); actualDelimiter = delimiter;
        }
        else throw new NotSupportedException("Structured import supports CSV, TSV, JSON records, JSONL/NDJSON, XLSX and XLSM.");
        if (hash != await FingerprintAsync(path, ct)) throw new IOException("The source changed during preview. Preview it again.");
        if (raw.Length == 0) throw new InvalidDataException("The source has no rows.");
        var header = AnalyticsJson.Number(args, "headerRow", 1, 0, raw.Length); // zero means generated column names
        if (records && header != 1) throw new ArgumentException("JSON property names supply the header. Keep header row 1 and select data from row 2 onward.");
        var first = AnalyticsJson.Number(args, "firstDataRow", header + 1, Math.Max(1, header + 1), raw.Length + 1);
        var last = AnalyticsJson.Number(args, "lastDataRow", raw.Length, first - 1, raw.Length);
        var skipped = args["skipRows"] is JsonArray skip ? skip.Select(x => x?.GetValue<int>() ?? 0).ToHashSet() : [];
        var selected = Enumerable.Range(first - 1, Math.Max(0, last - first + 1)).Where(index => !skipped.Contains(index + 1) && raw[index].Any(x => x.Length > 0)).ToArray();
        if (selected.Length == 0) throw new InvalidDataException("The selected data range contains no nonempty rows.");
        var width = Math.Max(header > 0 ? raw[header - 1].Length : 0, selected.Max(index => raw[index].Length));
        if (width > MaxColumns || selected.Length > MaxRows || (long)width * selected.Length > MaxCells) throw new InvalidDataException("The table exceeds 100,000 rows, 128 columns or two million cells.");
        var data = selected.Select(index => Enumerable.Range(0, width).Select(column => column < raw[index].Length ? raw[index][column] : "").ToArray()).ToArray();
        var cultureName = AnalyticsJson.Text(args, "culture", "invariant"); var culture = AnalyticsJson.Culture(cultureName);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var columns = new List<AnalyticsColumn>();
        for (var index = 0; index < width; index++)
        {
            var name = header > 0 && index < raw[header - 1].Length ? raw[header - 1][index].Trim() : "";
            if (name.Length == 0) name = "Column " + (index + 1);
            if (name.Length > 160) { name = name[..160]; warnings.Add("An overlong column name was shortened for review."); }
            var basis = name; var suffix = 2; while (!names.Add(name)) name = basis + " (" + suffix++ + ")";
            columns.Add(new("c" + (index + 1), name, InferType(data.Select(row => row[index]), culture)));
        }
        if (data.Any(row => row.Any(cell => cell.StartsWith('=') || cell.StartsWith('+') || cell.StartsWith('@')))) warnings.Add("Formula-like text is retained as data. CSV export protects text cells from spreadsheet formula execution.");
        var existing = ReadCatalog().FirstOrDefault(x => AnalyticsJson.SamePath(x.Path, path) && x.Sheet == sheet);
        var id = Guid.NewGuid().ToString("N"); var nameValue = AnalyticsJson.Text(args, "name", Path.GetFileNameWithoutExtension(path) + (sheet.Length > 0 ? " · " + sheet : ""));
        var preview = new AnalyticsPreview(id, path, sheet, nameValue, hash, DateTimeOffset.UtcNow.AddMinutes(20), data, selected.Select(x => records ? x : x + 1).ToArray(), columns.ToArray(), sheets, warnings.Distinct().ToArray(), cultureName, existing?.Id, existing?.Generation);
        previews[id] = preview;
        return new JsonObject
        {
            ["previewId"] = id, ["path"] = path, ["name"] = preview.Name, ["sheet"] = sheet, ["sheets"] = AnalyticsJson.Node(sheets), ["sourceHash"] = hash,
            ["rows"] = data.Length, ["columns"] = AnalyticsJson.Node(columns), ["sample"] = AnalyticsJson.Node(data.Take(30)), ["sourceRows"] = AnalyticsJson.Node(preview.SourceRows.Take(30)),
            ["warnings"] = AnalyticsJson.Node(preview.Warnings), ["culture"] = cultureName, ["delimiter"] = actualDelimiter, ["expiresAt"] = preview.Expires.ToString("O"),
            ["existingDatasetId"] = existing?.Id, ["existingGeneration"] = existing?.Generation, ["requiresReview"] = true
        };
    }

    private async Task<JsonNode?> CommitImportAsync(JsonObject args, CancellationToken ct)
    {
        var id = AnalyticsJson.Required(args, "previewId", 80);
        if (!previews.TryGetValue(id, out var preview) || preview.Expires < DateTimeOffset.UtcNow) throw new InvalidOperationException("This import preview expired. Preview the source again before review.");
        if (!AnalyticsJson.Flag(args, "reviewed")) throw new InvalidOperationException("Review the sample, headers, types, units, key and row grain before importing.");
        if (AnalyticsJson.Required(args, "sourceHash", 80) != preview.Hash || await FingerprintAsync(preview.Path, ct) != preview.Hash) throw new IOException("The source changed after preview. Preview and review the current file.");
        var grain = AnalyticsJson.Required(args, "grain", 300); var cultureName = AnalyticsJson.Text(args, "culture", preview.Culture); var culture = AnalyticsJson.Culture(cultureName);
        var invalidValues = AnalyticsJson.Text(args, "invalidValues", "reject");
        if (invalidValues is not ("reject" or "null")) throw new ArgumentException("invalidValues must be reject or null.");
        var choices = args["columns"] as JsonArray ?? throw new ArgumentException("Review and supply the column policy.");
        if (choices.Count == 0 || choices.Count > MaxColumns) throw new ArgumentException("Choose 1–128 columns.");
        var columns = new List<AnalyticsColumn>(); var indices = new List<int>(); var ids = new HashSet<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var choice in choices.OfType<JsonObject>())
        {
            if (!AnalyticsJson.Flag(choice, "include", true)) continue;
            var columnId = AnalyticsJson.Required(choice, "id", 20); var index = Array.FindIndex(preview.Columns, x => x.Id == columnId);
            if (index < 0 || !ids.Add(columnId)) throw new ArgumentException("The column policy includes an unknown or duplicate column.");
            var name = AnalyticsJson.Required(choice, "name", 160); if (!names.Add(name) || name == "__source_row") throw new ArgumentException("Column names must be unique and cannot be __source_row.");
            var type = AnalyticsJson.Required(choice, "type", 20);
            if (type is not ("text" or "integer" or "decimal" or "real" or "boolean" or "date" or "datetime")) throw new ArgumentException("Unsupported analytical column type.");
            var unit = AnalyticsJson.Text(choice, "unit"); if (unit.Length > 100) throw new ArgumentException("Column units are limited to 100 characters.");
            columns.Add(new(columnId, name, type, unit)); indices.Add(index);
        }
        if (columns.Count == 0) throw new ArgumentException("Include at least one column.");
        var keys = AnalyticsJson.Strings(args, "key");
        if (keys.Length > 8 || keys.Distinct().Count() != keys.Length || keys.Any(key => !ids.Contains(key))) throw new ArgumentException("Choose up to eight distinct included key columns.");
        if (keys.Any(key => columns.First(x => x.Id == key).Type == "real")) throw new ArgumentException("Approximate REAL values cannot be business-key columns.");
        var parsed = new object?[preview.Rows.Length][]; var conversionIssues = new List<string>(); var keySet = new HashSet<string>(StringComparer.Ordinal); var invalidCount = 0;
        for (var rowIndex = 0; rowIndex < preview.Rows.Length; rowIndex++)
        {
            ct.ThrowIfCancellationRequested(); var values = new object?[columns.Count];
            for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++)
            {
                var column = columns[columnIndex];
                try { values[columnIndex] = ConvertCell(preview.Rows[rowIndex][indices[columnIndex]], column.Type, culture); }
                catch (FormatException)
                {
                    invalidCount++; if (conversionIssues.Count < 8) conversionIssues.Add($"Row {preview.SourceRows[rowIndex]}, {column.Name}");
                    if (invalidValues == "reject") throw new InvalidDataException($"Cannot convert row {preview.SourceRows[rowIndex]}, column {column.Name} to {column.Type}. Correct the reviewed type or explicitly select invalid values as null.");
                }
            }
            if (keys.Length > 0)
            {
                var keyValues = keys.Select(key => values[columns.FindIndex(column => column.Id == key)]).ToArray();
                if (keyValues.Any(value => value is null)) throw new InvalidDataException($"Business key is missing at source row {preview.SourceRows[rowIndex]}.");
                if (!keySet.Add(Key(keyValues))) throw new InvalidDataException($"Duplicate business key at source row {preview.SourceRows[rowIndex]}. Fix the key policy before importing.");
            }
            parsed[rowIndex] = values;
        }
        AnalyticsDataset? existing = null;
        if (preview.ExistingId is not null)
        {
            existing = ReadDataset(preview.ExistingId);
            if (AnalyticsJson.Text(args, "replaceDatasetId") != existing.Id || AnalyticsJson.Text(args, "expectedGeneration") != existing.Generation || existing.Generation != preview.ExistingGeneration)
                throw new InvalidOperationException("Reimport replaces an existing reviewed dataset. Confirm its current dataset ID and generation from the preview.");
        }
        else if (ReadCatalog().Any(x => AnalyticsJson.SamePath(x.Path, preview.Path) && x.Sheet == preview.Sheet)) throw new InvalidOperationException("This source was imported after preview. Preview it again before replacing its data.");
        if (await FingerprintAsync(preview.Path, ct) != preview.Hash) throw new IOException("The source changed while validating the reviewed policy.");
        var warnings = preview.Warnings.ToList();
        if (invalidCount > 0) warnings.Add($"{invalidCount} invalid values were explicitly imported as null: {string.Join("; ", conversionIssues)}.");
        if (columns.Any(x => x.Type == "real")) warnings.Add("REAL columns use approximate floating-point arithmetic. Use decimal for exact finite decimal arithmetic.");
        var dataset = new AnalyticsDataset(existing?.Id ?? Guid.NewGuid().ToString("N"), AnalyticsJson.Text(args, "name", preview.Name), preview.Path, preview.Sheet, preview.Hash, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.ToString("O"), parsed.Length, new(columns.ToArray(), keys, grain, cultureName, invalidValues), warnings.ToArray());
        if (dataset.Name.Length is < 1 or > 200) throw new ArgumentException("Dataset name must contain 1–200 characters.");
        using var db = Open(); using var transaction = db.BeginTransaction();
        using (var create = db.CreateCommand())
        {
            create.Transaction = transaction; create.CommandText = $"DROP TABLE IF EXISTS {AnalyticsJson.Quote(dataset.Table)}; CREATE TABLE {AnalyticsJson.Quote(dataset.Table)}(__source_row INTEGER NOT NULL,{string.Join(',', columns.Select(c => AnalyticsJson.Quote(c.Id) + " " + SqlType(c.Type)))})"; create.ExecuteNonQuery();
        }
        using (var insert = db.CreateCommand())
        {
            insert.Transaction = transaction; insert.CommandText = $"INSERT INTO {AnalyticsJson.Quote(dataset.Table)} VALUES($row,{string.Join(',', columns.Select((_, index) => "$v" + index))})";
            insert.Parameters.Add("$row", SqliteType.Integer); for (var index = 0; index < columns.Count; index++) insert.Parameters.AddWithValue("$v" + index, DBNull.Value);
            insert.Prepare();
            for (var rowIndex = 0; rowIndex < parsed.Length; rowIndex++)
            {
                ct.ThrowIfCancellationRequested(); insert.Parameters["$row"].Value = preview.SourceRows[rowIndex];
                for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++) insert.Parameters["$v" + columnIndex].Value = StorageValue(parsed[rowIndex][columnIndex]);
                insert.ExecuteNonQuery();
            }
        }
        if (await FingerprintAsync(preview.Path, ct) != preview.Hash) throw new IOException("The source changed during import. No new dataset was committed.");
        using (var metadata = db.CreateCommand())
        {
            metadata.Transaction = transaction; metadata.CommandText = "INSERT INTO datasets(id,metadata) VALUES($id,$metadata) ON CONFLICT(id) DO UPDATE SET metadata=excluded.metadata";
            metadata.Parameters.AddWithValue("$id", dataset.Id); metadata.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(dataset, AnalyticsJson.Options)); metadata.ExecuteNonQuery();
        }
        ct.ThrowIfCancellationRequested(); transaction.Commit(); previews.Remove(preview.Id); events.Publish("analytics.changed", Describe(dataset)); return Describe(dataset);
    }
    private static object StorageValue(object? value) => value switch
    {
        null => DBNull.Value,
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        bool boolean => boolean ? 1L : 0L,
        _ => value
    };
    private static string SqlType(string type) => type switch { "integer" or "boolean" => "INTEGER", "real" => "REAL", _ => "TEXT" };
    private static object? ConvertCell(string? value, string type, CultureInfo culture)
    {
        if (value is null || value.Trim().Length == 0) return null;
        var text = value.Trim();
        return type switch
        {
            "text" => value,
            "integer" when long.TryParse(text, NumberStyles.Integer, culture, out var integer) => integer,
            "decimal" when decimal.TryParse(text, NumberStyles.Number, culture, out var number) => number,
            "real" when double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, culture, out var real) && double.IsFinite(real) => real,
            "boolean" when text is "1" or "0" => text == "1",
            "boolean" when bool.TryParse(text, out var boolean) => boolean,
            "date" when DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) => date,
            "datetime" when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dateTime) => dateTime,
            _ => throw new FormatException("Invalid typed cell value.")
        };
    }
    private static string InferType(IEnumerable<string> cells, CultureInfo culture)
    {
        var values = cells.Where(value => !string.IsNullOrWhiteSpace(value)).Take(10_000).ToArray();
        if (values.Length == 0) return "text";
        foreach (var type in new[] { "integer", "decimal", "boolean", "date" })
        {
            // Preserve identifiers such as 00123 instead of guessing that their leading zeros are dispensable.
            if (type is "integer" or "decimal" && values.Any(value => Regex.IsMatch(value.Trim(), "^[+-]?0[0-9]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))) continue;
            var valid = true; foreach (var value in values) { try { ConvertCell(value, type, culture); } catch (FormatException) { valid = false; break; } }
            if (valid) return type;
        }
        return "text";
    }
    private static async Task<byte[]> BoundedReadAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan); using var output = new MemoryStream();
        var buffer = new byte[81920]; int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) { if (output.Length + read > MaxFileBytes) throw new IOException("Source exceeds 32 MiB."); output.Write(buffer, 0, read); }
        return output.ToArray();
    }
    private static char DetectDelimiter(string text)
    {
        var candidates = new[] { ',', '\t', ';', '|' }; var quoted = false; var counts = new int[candidates.Length];
        foreach (var character in text.Take(64_000))
        {
            if (character == '"') quoted = !quoted;
            if (!quoted && character is '\n' or '\r') break;
            if (!quoted) { var index = Array.IndexOf(candidates, character); if (index >= 0) counts[index]++; }
        }
        return candidates[Array.IndexOf(counts, counts.Max())];
    }
    private static string[][] ParseDelimited(string text, char separator, CancellationToken ct)
    {
        var rows = new List<string[]>(); var row = new List<string>(); var cell = new StringBuilder(); var quoted = false; var afterQuote = false; var cells = 0;
        void Cell() { if (++cells > MaxCells + MaxColumns) throw new InvalidDataException("Delimited source exceeds the two-million-cell budget."); row.Add(cell.ToString()); cell.Clear(); afterQuote = false; if (row.Count > MaxColumns) throw new InvalidDataException("A row has more than 128 columns."); }
        void Row() { Cell(); rows.Add(row.ToArray()); row.Clear(); if (rows.Count > MaxRows + 1) throw new InvalidDataException("The source has more than 100,001 rows including its header."); }
        for (var index = 0; index < text.Length; index++)
        {
            if ((index & 4095) == 0) ct.ThrowIfCancellationRequested(); var character = text[index];
            if (quoted)
            {
                if (character == '"') { if (index + 1 < text.Length && text[index + 1] == '"') { cell.Append('"'); index++; } else { quoted = false; afterQuote = true; } }
                else cell.Append(character);
            }
            else if (character == separator) Cell();
            else if (character is '\r' or '\n') { if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++; Row(); }
            else if (character == '"') { if (cell.Length != 0 || afterQuote) throw new InvalidDataException("A quote appears inside an unquoted field."); quoted = true; }
            else { if (afterQuote) { if (!char.IsWhiteSpace(character)) throw new InvalidDataException("Unexpected text after a quoted field."); } else cell.Append(character); }
            if (cell.Length > MaxCellChars) throw new InvalidDataException("A cell exceeds 32,768 characters.");
        }
        if (quoted) throw new InvalidDataException("An imported quoted field is unterminated.");
        if (cell.Length > 0 || row.Count > 0 || afterQuote) Row(); return rows.ToArray();
    }

    private static (string[][] Rows, string Sheet, string[] Sheets) ReadWorkbook(byte[] bytes, string requestedSheet, List<string> warnings, CancellationToken ct)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read); long expanded = 0;
        if (archive.Entries.Count > 4000) throw new InvalidDataException("Workbook has too many archive parts.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            if (entry.Length > 64L * 1024 * 1024 || (expanded += entry.Length) > 128L * 1024 * 1024) throw new InvalidDataException("Workbook exceeds the decompressed size budget.");
            if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("Workbook contains duplicate part names.");
        }
        XDocument Xml(string name)
        {
            ct.ThrowIfCancellationRequested(); if (!entries.TryGetValue(name, out var entry)) throw new InvalidDataException("Workbook part is missing: " + name);
            using var stream = entry.Open(); using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 }); return XDocument.Load(reader);
        }
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var book = Xml("xl/workbook.xml"); if (book.Root?.Name.Namespace != ns) throw new NotSupportedException("Strict or unknown workbook XML namespaces are not supported by structured import.");
        var sheetElements = book.Descendants(ns + "sheet").ToArray(); if (sheetElements.Length == 0) throw new InvalidDataException("Workbook has no worksheets.");
        var sheets = sheetElements.Select(sheet => (string?)sheet.Attribute("name") ?? "").ToArray();
        var selected = requestedSheet.Length == 0 ? sheetElements[0] : sheetElements.FirstOrDefault(x => (string?)x.Attribute("name") == requestedSheet) ?? throw new ArgumentException("The selected worksheet does not exist.");
        var relationId = (string?)selected.Attribute(rel + "id"); var relationship = Xml("xl/_rels/workbook.xml.rels").Root?.Elements().FirstOrDefault(x => (string?)x.Attribute("Id") == relationId);
        if (relationship is null || (string?)relationship.Attribute("TargetMode") == "External") throw new InvalidDataException("External or missing worksheet relationships are unsupported.");
        var target = (string?)relationship.Attribute("Target") ?? throw new InvalidDataException("Worksheet relationship has no target.");
        var resolved = new Uri(new Uri("https://archive.invalid/xl/workbook.xml"), target);
        if (resolved.Host != "archive.invalid" || !resolved.AbsolutePath.StartsWith("/xl/", StringComparison.Ordinal)) throw new InvalidDataException("Worksheet relationship leaves the workbook.");
        var shared = entries.ContainsKey("xl/sharedStrings.xml") ? Xml("xl/sharedStrings.xml").Descendants(ns + "si").Select(item => string.Concat(item.Descendants(ns + "t").Select(t => t.Value))).ToArray() : [];
        if (shared.Length > MaxCells || shared.Any(value => value.Length > MaxCellChars)) throw new InvalidDataException("Workbook shared strings exceed the import budget.");
        var dateStyles = new HashSet<int>();
        if (entries.ContainsKey("xl/styles.xml"))
        {
            var styles = Xml("xl/styles.xml"); var custom = styles.Descendants(ns + "numFmt").ToDictionary(x => (int?)x.Attribute("numFmtId") ?? 0, x => (string?)x.Attribute("formatCode") ?? ""); var index = 0;
            foreach (var style in styles.Root?.Element(ns + "cellXfs")?.Elements(ns + "xf") ?? [])
            {
                var formatId = (int?)style.Attribute("numFmtId") ?? 0; var format = custom.GetValueOrDefault(formatId, ""); format = Regex.Replace(format, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                if (formatId is >= 14 and <= 22 or >= 45 and <= 47 || Regex.IsMatch(format, "[ymdhHsS]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) dateStyles.Add(index);
                index++;
            }
        }
        var epoch1904 = (string?)book.Root?.Element(ns + "workbookPr")?.Attribute("date1904") is "1" or "true";
        var result = new List<string[]>(); var count = 0; var formulaCount = 0; var missingFormula = 0;
        foreach (var row in Xml(Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'))).Descendants(ns + "sheetData").Elements(ns + "row"))
        {
            ct.ThrowIfCancellationRequested(); var rowIndex = (int?)row.Attribute("r") ?? result.Count + 1;
            if (rowIndex <= result.Count || rowIndex > MaxRows + 1) throw new InvalidDataException("Workbook row indexes exceed the supported range or are out of order.");
            while (result.Count < rowIndex - 1) result.Add([]);
            var values = new List<string>();
            foreach (var cell in row.Elements(ns + "c"))
            {
                if (++count > MaxCells + MaxColumns) throw new InvalidDataException("Workbook exceeds the two-million-cell budget.");
                var reference = (string?)cell.Attribute("r") ?? ""; var column = 0;
                foreach (var letter in reference.TakeWhile(char.IsLetter)) column = checked(column * 26 + char.ToUpperInvariant(letter) - 'A' + 1);
                if (column == 0) column = values.Count + 1;
                if (column > MaxColumns || column <= values.Count) throw new InvalidDataException("Workbook columns exceed the supported range or are out of order.");
                while (values.Count < column - 1) values.Add("");
                var type = (string?)cell.Attribute("t"); var value = cell.Element(ns + "v")?.Value ?? "";
                if (cell.Element(ns + "f") is not null) { formulaCount++; if (value.Length == 0) missingFormula++; }
                if (type == "s") { if (!int.TryParse(value, out var sharedIndex) || sharedIndex < 0 || sharedIndex >= shared.Length) throw new InvalidDataException("Workbook shared-string reference is invalid."); value = shared[sharedIndex]; }
                else if (type == "inlineStr") value = string.Concat(cell.Descendants(ns + "t").Select(t => t.Value));
                else if (type == "b") value = value == "1" ? "true" : "false";
                else if (type == "e") { warnings.Add("Workbook contains cached error cells; review their text values before selecting numeric column types."); }
                else if (dateStyles.Contains((int?)cell.Attribute("s") ?? -1) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
                {
                    try { var date = DateTime.FromOADate(serial + (epoch1904 ? 1462 : serial < 60 ? 1 : 0)); value = date.TimeOfDay == TimeSpan.Zero ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture); }
                    catch (ArgumentException) { warnings.Add("Some date-formatted cells have invalid date serial values."); }
                }
                if (value.Length > MaxCellChars) throw new InvalidDataException("Workbook cell text exceeds 32,768 characters."); values.Add(value);
            }
            result.Add(values.ToArray());
        }
        if (formulaCount > 0) warnings.Add($"{formulaCount} formula cells use saved cached results from the workbook. Structured import does not recalculate formulas; recalculate and save in the workbook editor before analysis.");
        if (missingFormula > 0) warnings.Add($"{missingFormula} formula cells have no cached result and appear blank in this preview.");
        if (book.Root?.Element(ns + "calcPr") is { } calculation && ((string?)calculation.Attribute("fullCalcOnLoad") is "1" or "true" || (string?)calculation.Attribute("forceFullCalc") is "1" or "true")) warnings.Add("The workbook requests recalculation. Saved formula caches can be stale; review or recalculate before approving this table.");
        return (result.ToArray(), (string?)selected.Attribute("name") ?? "", sheets);
    }
}
