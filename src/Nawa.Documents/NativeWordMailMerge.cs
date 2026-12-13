using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

public sealed record WordRecipientTable(string[] Columns, IReadOnlyList<IReadOnlyDictionary<string, string>> Records, string[] Warnings, string? Sheet = null)
{
    public JsonObject ToJson() => new() { ["columns"] = Input.Strings(Columns), ["records"] = new JsonArray(Records.Select(record => (JsonNode)new JsonObject(record.Select(pair => KeyValuePair.Create<string, JsonNode?>(pair.Key, JsonValue.Create(pair.Value))))).ToArray()), ["rowCount"] = Records.Count, ["warnings"] = Input.Strings(Warnings), ["sheet"] = Sheet };
}

/// <summary>Managed recipient import and real Word field merging. No document code, formulas or linked recipient sources are executed.</summary>
public static partial class NativeWordMailMerge
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const int MaximumInput = 16 * 1024 * 1024, MaximumRows = 10_000, MaximumColumns = 100, MaximumOutputRecords = 1000;

    public static IReadOnlyList<string> Worksheets(byte[] bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); if (bytes.Length > MaximumInput) throw new ArgumentException("Recipient files are limited to 16 MB.");
        var names = new SpreadsheetDocumentFormat().Read(bytes).Structure["sheets"]!.AsArray().Select(item => item!["name"]!.GetValue<string>()).ToArray();
        cancellationToken.ThrowIfCancellationRequested(); return names;
    }

    public static WordRecipientTable Import(byte[] bytes, string fileName, string? sheetName = null, char delimiter = ',', CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); if (bytes.Length > MaximumInput) throw new ArgumentException("Recipient files are limited to 16 MB.");
        IReadOnlyList<string[]> rows; var warnings = new List<string>(); string? selectedSheet = null;
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is ".csv" or ".tsv")
        {
            var encoding = bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }) ? new UnicodeEncoding(false, true, true) : bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }) ? new UnicodeEncoding(true, true, true) : (Encoding)new UTF8Encoding(false, true);
            var preamble = encoding.GetPreamble(); var offset = preamble.Length > 0 && bytes.AsSpan().StartsWith(preamble) ? preamble.Length : bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            rows = SpreadsheetDelimited.Parse(encoding.GetString(bytes, offset, bytes.Length - offset), extension == ".tsv" ? '\t' : delimiter);
        }
        else if (extension == ".xlsx")
        {
            var content = new SpreadsheetDocumentFormat().Read(bytes); warnings.AddRange(content.Warnings);
            var sheets = content.Structure["sheets"]!.AsArray().OfType<JsonObject>().ToArray();
            var sheet = sheetName is { Length: > 0 } ? sheets.FirstOrDefault(item => item.Text("name") == sheetName || item.Text("id") == sheetName) : sheets.FirstOrDefault();
            if (sheet is null) throw new ArgumentException("Choose a worksheet that exists in the recipient workbook."); selectedSheet = sheet.Text("name");
            var cells = sheet["cells"]!.AsArray().OfType<JsonObject>().ToDictionary(cell => cell.Text("address"), StringComparer.OrdinalIgnoreCase);
            var used = cells.Keys.Select(SpreadsheetDocumentFormat.ParseAddress).ToArray();
            if (used.Length == 0) throw new ArgumentException("The recipient worksheet is empty.");
            var rowCount = used.Max(cell => cell.Row); var columnCount = used.Max(cell => cell.Column);
            if (rowCount > MaximumRows + 1 || columnCount > MaximumColumns || (long)rowCount * columnCount > 100_000) throw new ArgumentException("Recipient sheets support 10,000 rows, 100 columns and 100,000 cells.");
            var output = new List<string[]>();
            for (var row = 1; row <= rowCount; row++)
            {
                cancellationToken.ThrowIfCancellationRequested(); var fields = new string[columnCount];
                for (var column = 1; column <= columnCount; column++)
                    fields[column - 1] = cells.TryGetValue(SpreadsheetDocumentFormat.ColumnName(column) + row, out var cell) ? cell.Text("formattedValue", cell["value"]?.ToString() ?? "") : "";
                output.Add(fields);
            }
            rows = output;
            if (cells.Values.Any(cell => cell.Text("formula").Length > 0)) warnings.Add("Formula cells use the native workbook's displayed or cached value; verify the recipient preview before merging.");
        }
        else throw new ArgumentException("Choose a CSV, TSV or XLSX recipient file.");
        if (rows.Count < 2) throw new ArgumentException("The recipient file needs a header row and at least one data row.");
        var headers = rows[0].Select(header => header.Trim()).ToArray(); ValidateHeaders(headers);
        var records = new List<IReadOnlyDictionary<string, string>>();
        for (var row = 1; row < rows.Count; row++)
        {
            cancellationToken.ThrowIfCancellationRequested(); var values = rows[row]; if (values.All(string.IsNullOrWhiteSpace)) continue;
            if (values.Length > headers.Length) throw new ArgumentException($"Recipient row {row + 1} contains more fields than the header row.");
            if (records.Count >= MaximumRows) throw new ArgumentException("Import at most 10,000 recipient records.");
            var record = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var column = 0; column < headers.Length; column++) { var value = column < values.Length ? values[column] : ""; ValidateValue(value); record.Add(headers[column], value); }
            records.Add(record);
        }
        if (records.Count == 0) throw new ArgumentException("The recipient file has no nonempty records.");
        return new(headers, records, warnings.Distinct().ToArray(), selectedSheet);
    }

    public static WordRecipientTable FromJson(JsonArray records)
    {
        if (records.Count is < 1 or > MaximumRows || records.Any(record => record is not JsonObject)) throw new ArgumentException("Supply between 1 and 10,000 recipient objects.");
        var headers = records[0]!.AsObject().Select(pair => pair.Key).ToArray(); ValidateHeaders(headers); if ((long)records.Count * headers.Length > 100_000) throw new ArgumentException("Import at most 100,000 recipient cells."); long totalCharacters = 0; var output = new List<IReadOnlyDictionary<string, string>>();
        foreach (var item in records.OfType<JsonObject>())
        {
            if (item.Count != headers.Length || headers.Any(header => !item.ContainsKey(header))) throw new ArgumentException("Every recipient must have the same field names.");
            var record = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers) { var node = item[header]; if (node is JsonArray or JsonObject) throw new ArgumentException("Recipient fields must be text, numbers, booleans or null."); var value = node?.ToString() ?? ""; ValidateValue(value); if ((totalCharacters += value.Length) > MaximumInput) throw new ArgumentException("Recipient text exceeds 16 million characters."); record.Add(header, value); }
            output.Add(record);
        }
        return new(headers, output, []);
    }

    public static byte[] MergeOne(byte[] template, IReadOnlyDictionary<string, string> record, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); ValidateHeaders(record.Keys.ToArray()); foreach (var value in record.Values) ValidateValue(value);
        if (template.LongLength > DocumentEngine.MaximumDocumentBytes) throw new ArgumentException("The merge template exceeds 64 MB.");
        var package = new ArchivePackage(template); package.RequireEditable();
        if (package.MainPart() != "word/document.xml") throw new DocumentOperationException("MERGE_TEMPLATE_LAYOUT", "Open and save an editable DOCX copy of this template before merging its nonstandard package layout.");
        var types = package.Xml("[Content_Types].xml");
        var mainType = types.Root!.Elements(ArchivePackage.ContentTypes + "Override").FirstOrDefault(element => (string?)element.Attribute("PartName") == "/word/document.xml")?.Attribute("ContentType");
        if (package.Names.Any(name => name.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)) || mainType?.Value.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) == true)
            throw new DocumentOperationException("MERGE_MACRO_TEMPLATE", "Save a reviewed macro-free DOCX copy before exporting mail merge as DOCX. The original template is preserved.");
        if (mainType is not null && mainType.Value.EndsWith("wordprocessingml.template.main+xml", StringComparison.Ordinal))
        { mainType.Value = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"; package.SetXml("[Content_Types].xml", types); }
        if (new WordDocumentFormat().Read(template).ReadOnly) throw new DocumentOperationException("READ_ONLY", "This Word template cannot be modified by mail merge.");
        var fields = new Dictionary<string, string>(record, StringComparer.OrdinalIgnoreCase); var changes = 0;
        foreach (var path in WordParts(package))
        {
            cancellationToken.ThrowIfCancellationRequested(); var xml = package.Xml(path);
            changes += MergeFields(xml, fields); package.SetXml(path, xml);
        }
        if (changes == 0) throw new ArgumentException("Insert at least one real MERGEFIELD in the template before merging.");
        if (package.OptionalXml("word/settings.xml") is { } settings)
        { settings.Descendants(W + "mailMerge").Remove(); package.SetXml("word/settings.xml", settings); }
        return Bounded(package.Build());
    }

    public static byte[] MergeArchive(byte[] template, WordRecipientTable recipients, string baseName, CancellationToken cancellationToken = default)
    {
        ValidateOutputCount(recipients); baseName = Path.GetFileNameWithoutExtension(EmailReader.SafeFileName(baseName, 0));
        if (baseName.Length > 100) baseName = baseName[..100]; if (baseName.Length == 0) baseName = "Merged";
        using var output = new MemoryStream(); long total = 0;
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true)) for (var index = 0; index < recipients.Records.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested(); var bytes = MergeOne(template, recipients.Records[index], cancellationToken); total += bytes.Length;
            if (total > DocumentEngine.MaximumDocumentBytes) throw new ArgumentException("The merged documents exceed 64 MB. Merge fewer recipients at a time.");
            using var entry = archive.CreateEntry($"{baseName}-{index + 1:D4}.docx", CompressionLevel.Optimal).Open(); entry.Write(bytes);
        }
        return Bounded(output.ToArray());
    }

    private static void ValidateHeaders(string[] headers)
    {
        if (headers.Length is < 1 or > MaximumColumns || headers.Any(header => string.IsNullOrWhiteSpace(header) || header.Length > 128 || header.Any(char.IsControl)) || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
            throw new ArgumentException("Use 1–100 unique nonempty recipient column names, each at most 128 characters.");
    }
    private static void ValidateValue(string value) { if (value.Length > 32767 || value.Contains('\0')) throw new ArgumentException("Recipient values are limited to 32,767 characters and cannot contain NUL."); }
    private static void ValidateOutputCount(WordRecipientTable recipients) { if (recipients.Records.Count is < 1 or > MaximumOutputRecords) throw new ArgumentException("Merge between 1 and 1,000 recipients at a time."); }
    private static byte[] Bounded(byte[] bytes) { if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new ArgumentException("The merged output exceeds 64 MB. Merge fewer recipients."); return bytes; }
    private static string[] WordParts(ArchivePackage package) => package.Names.Where(path => path == "word/document.xml" || path.StartsWith("word/header", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal) || path.StartsWith("word/footer", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal) || path is "word/footnotes.xml" or "word/endnotes.xml" or "word/comments.xml").ToArray();

    private sealed record FieldRange(XElement First, XElement FirstMarker, XElement Last, XElement LastMarker, string Instruction);
    private static int MergeFields(XDocument xml, IReadOnlyDictionary<string, string> record)
    {
        var count = 0;
        foreach (var simple in xml.Descendants(W + "fldSimple").ToArray())
        {
            var instruction = (string?)simple.Attribute(W + "instr") ?? ""; ValidateMergeRule(instruction);
            if (!TryMergeValue(instruction, record, out var value)) continue;
            simple.ReplaceWith(ResultRun(value, simple.Descendants(W + "rPr").FirstOrDefault())); count++;
        }
        foreach (var paragraph in xml.Descendants(W + "p"))
        {
            var stack = new Stack<(XElement First, XElement Marker, StringBuilder Instruction, bool Result)>(); var ranges = new List<FieldRange>();
            foreach (var run in paragraph.Descendants(W + "r").Where(run => run.Ancestors(W + "p").First() == paragraph))
            {
                foreach (var element in run.Elements())
                {
                    if (element.Name == W + "fldChar")
                    {
                        var kind = (string?)element.Attribute(W + "fldCharType");
                        if (kind == "begin") { if (stack.Count >= 64) throw new InvalidDataException("Word fields exceed 64 nesting levels."); stack.Push((run, element, new StringBuilder(), false)); }
                        else if (kind == "separate" && stack.Count > 0) { var field = stack.Pop(); stack.Push((field.First, field.Marker, field.Instruction, true)); }
                        else if (kind == "end" && stack.Count > 0) { var field = stack.Pop(); ranges.Add(new(field.First, field.Marker, run, element, field.Instruction.ToString())); }
                    }
                    else if (element.Name == W + "instrText" && stack.TryPeek(out var field) && !field.Result)
                    { if (field.Instruction.Length + element.Value.Length > 8192) throw new InvalidDataException("A Word field instruction exceeds 8,192 characters."); field.Instruction.Append(element.Value); }
                }
            }
            foreach (var field in ranges)
            {
                ValidateMergeRule(field.Instruction);
                if (!TryMergeValue(field.Instruction, record, out var value)) continue;
                ReplaceFieldRange(field, value); count++;
            }
        }
        return count;
    }
    private static void ReplaceFieldRange(FieldRange field, string value)
    {
        if (field.First.Parent is null || !ReferenceEquals(field.First.Parent, field.Last.Parent)) throw new InvalidDataException("A MERGEFIELD crossing XML containers needs to be recreated as one field before merging.");
        var siblings = field.First.Parent.Elements().ToArray(); var first = Array.IndexOf(siblings, field.First); var last = Array.IndexOf(siblings, field.Last);
        if (first < 0 || last < first) throw new InvalidDataException("A MERGEFIELD boundary is invalid.");
        var range = siblings[first..(last + 1)];
        bool StartMarker(XElement element) => element.Name.Namespace == W && (element.Name.LocalName is "bookmarkStart" or "commentRangeStart" || element.Name.LocalName == "proofErr" && ((string?)element.Attribute(W + "type"))?.EndsWith("Start", StringComparison.Ordinal) == true);
        bool EndMarker(XElement element) => element.Name.Namespace == W && (element.Name.LocalName is "bookmarkEnd" or "commentRangeEnd" || element.Name.LocalName == "proofErr" && ((string?)element.Attribute(W + "type"))?.EndsWith("End", StringComparison.Ordinal) == true);
        if (range.Any(element => element.Name != W + "r" && !StartMarker(element) && !EndMarker(element))) throw new InvalidDataException("A MERGEFIELD crosses unsupported objects; recreate that field before merging.");
        var prefix = field.First.Elements().TakeWhile(element => !ReferenceEquals(element, field.FirstMarker)).Where(element => element.Name != W + "rPr").ToArray();
        var suffix = field.Last.Elements().SkipWhile(element => !ReferenceEquals(element, field.LastMarker)).Skip(1).Where(element => element.Name != W + "rPr").ToArray();
        var replacement = new List<XElement>();
        XElement SurroundingRun(XElement original, XElement[] nodes)
        { var run = new XElement(original.Name, original.Attributes()); if (original.Element(W + "rPr") is { } properties) run.Add(new XElement(properties)); run.Add(nodes.Select(node => new XElement(node))); return run; }
        if (prefix.Length > 0) replacement.Add(SurroundingRun(field.First, prefix));
        replacement.AddRange(range.Where(StartMarker).Select(marker => new XElement(marker)));
        XElement? resultStyle = null; var inResult = false;
        foreach (var run in range.Where(element => element.Name == W + "r")) foreach (var child in run.Elements())
        {
            if (child.Name == W + "fldChar" && (string?)child.Attribute(W + "fldCharType") == "separate") inResult = true;
            if (inResult && child.Name == W + "t" && resultStyle is null) resultStyle = run.Element(W + "rPr");
        }
        replacement.Add(ResultRun(value, resultStyle ?? field.First.Element(W + "rPr")));
        replacement.AddRange(range.Where(EndMarker).Select(marker => new XElement(marker)));
        if (suffix.Length > 0) replacement.Add(SurroundingRun(field.Last, suffix));
        field.First.AddBeforeSelf(replacement); foreach (var element in range) element.Remove();
    }
    private static XElement ResultRun(string value, XElement? properties)
    {
        var run = new XElement(W + "r"); if (properties is not null) run.Add(new XElement(properties));
        var pieces = Regex.Split(value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), "([\\n\\t])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        foreach (var piece in pieces) if (piece == "\n") run.Add(new XElement(W + "br")); else if (piece == "\t") run.Add(new XElement(W + "tab")); else if (piece.Length > 0) run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), piece));
        if (!run.Elements(W + "t").Any() && !run.Elements(W + "br").Any() && !run.Elements(W + "tab").Any()) run.Add(new XElement(W + "t", ""));
        return run;
    }
    private static void ValidateMergeRule(string instruction)
    {
        var name = instruction.TrimStart().Split([' ', '\t', '\r', '\n'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
        if (name is "NEXT" or "NEXTIF" or "SKIPIF" or "IF" or "ASK" or "FILLIN" or "SET")
            throw new DocumentOperationException("MERGE_RULE_REVIEW", "This template contains a conditional or next-record field (" + name + "). Use ordinary MERGEFIELD values for this merge; the rule is not silently replaced with its cached result.");
    }
    private static bool TryMergeValue(string instruction, IReadOnlyDictionary<string, string> record, out string value)
    {
        value = ""; var match = Regex.Match(instruction, "^\\s*MERGEFIELD\\s+(?:\"(?<name>(?:[^\"]|\"\")+)\"|(?<name>[^\\s\\\\]+))(?<switches>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!match.Success) return false;
        var name = match.Groups["name"].Value.Replace("\"\"", "\"", StringComparison.Ordinal);
        if (!record.TryGetValue(name, out value!)) throw new ArgumentException($"The template field '{name}' is missing from the recipient columns.");
        var switches = match.Groups["switches"].Value;
        foreach (Match option in Regex.Matches(switches, "\\\\(?<kind>[*@#bf])\\s+(?:\"(?<arg>[^\"]*)\"|(?<arg>[^\\s\\\\]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            var argument = option.Groups["arg"].Value;
            switch (option.Groups["kind"].Value.ToLowerInvariant())
            {
                case "*": value = argument.ToUpperInvariant() switch { "UPPER" => value.ToUpperInvariant(), "LOWER" => value.ToLowerInvariant(), "FIRSTCAP" => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..], "CAPS" => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value), _ => value }; break;
                case "#": if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)) value = number.ToString(argument, CultureInfo.InvariantCulture); break;
                case "@": if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) value = date.ToString(argument, CultureInfo.InvariantCulture); break;
                case "b": if (value.Length > 0) value = argument + value; break;
                case "f": if (value.Length > 0) value += argument; break;
            }
        }
        return true;
    }
}
