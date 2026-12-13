using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ClosedXML.Excel;
using ExcelDataReader;

namespace Nawa.Documents;

public sealed record SpreadsheetImportResult(byte[] Bytes, string SourceFormat, IReadOnlyList<string> Warnings, int Sheets, int Cells, int? FormulasAsValues = null);

/// <summary>Bounded managed conversion. Callers must retain the source identity and require a new XLSX save destination.</summary>
public static partial class SpreadsheetImportService
{
    public const int MaximumStoredCells = 1_000_000;
    public const long MaximumSheetBoundingCells = 10_000_000;
    private static readonly SemaphoreSlim ConversionGate = new(1, 1);
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Manifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
    public static bool IsImportPath(string path) => Path.GetExtension(path).ToLowerInvariant() is ".xls" or ".xlt" or ".xlsb" or ".ods" or ".ots" or ".csv" or ".tsv";
    public static async Task<SpreadsheetImportResult> ConvertAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (!IsImportPath(sourcePath)) throw new ArgumentException("Choose an XLS, XLT, XLSB, ODS, OTS, CSV or TSV source.");
        await ConversionGate.WaitAsync(cancellationToken);
        try { var bytes = await DocumentEngine.ReadBoundedAsync(sourcePath, cancellationToken); return await Task.Run(() => Convert(bytes, Path.GetExtension(sourcePath), cancellationToken), cancellationToken); }
        finally { ConversionGate.Release(); }
    }
    public static SpreadsheetImportResult Convert(byte[] sourceBytes, string sourceFormat, CancellationToken cancellationToken = default)
    {
        if (sourceBytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new DocumentOperationException("IMPORT_LIMIT", "Workbook imports accept source files up to 64 MB.");
        var format = sourceFormat.TrimStart('.').ToLowerInvariant(); if (!IsImportPath("source." + format)) throw new ArgumentException("Unsupported spreadsheet import type.");
        var started = Stopwatch.GetTimestamp();
        void Check() { cancellationToken.ThrowIfCancellationRequested(); if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(120)) throw new DocumentOperationException("IMPORT_TIMEOUT", "Spreadsheet conversion exceeded the 120-second processing budget."); }
        using var output = new XLWorkbook(); output.Use1904DateSystem = false;
        var warnings = new List<string>(); var cells = 0; int? formulaFallbacks = null;
        if (format is "ods" or "ots") formulaFallbacks = ImportOpenDocument(sourceBytes, format, output, ref cells, warnings, Check);
        else if (format is "csv" or "tsv")
        {
            if (sourceBytes.Length > 16 * 1024 * 1024) throw new DocumentOperationException("IMPORT_LIMIT", "Delimited imports accept files up to 16 MB.");
            using var input = new MemoryStream(sourceBytes, false); using var reader = new StreamReader(input, new UTF8Encoding(false, true), true);
            var text = reader.ReadToEnd(); var rows = SpreadsheetDelimited.Parse(text, format == "tsv" ? '\t' : DetectDelimiter(text)); var sheet = output.Worksheets.Add("Sheet1");
            for (var r = 0; r < rows.Count; r++) { Check(); for (var c = 0; c < rows[r].Length; c++) { CountCell(ref cells); SetValue(sheet.Cell(r + 1, c + 1), SpreadsheetDelimited.Typed(rows[r][c])); } }
        }
        else
        {
            if (sourceBytes.Length >= 4 && sourceBytes[0] == 'P' && sourceBytes[1] == 'K') _ = ReadBoundedArchive(sourceBytes, false);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try
            {
                using var input = new MemoryStream(sourceBytes, false); using var reader = ExcelReaderFactory.CreateReader(input, new ExcelReaderConfiguration { LeaveOpen = false, FallbackEncoding = Encoding.GetEncoding(1252) });
                if (reader.ResultsCount > 256) throw new DocumentOperationException("IMPORT_LIMIT", "Import at most 256 worksheets per workbook.");
                long totalBoundingCells = 0;
                do
                {
                    Check(); if (reader.RowCount > 1048576 || reader.FieldCount > 16384 || (long)reader.RowCount * reader.FieldCount > MaximumSheetBoundingCells) throw new DocumentOperationException("IMPORT_LIMIT", "The source worksheet declares an oversized used range. Clear formatting far outside the data before importing.");
                    if ((totalBoundingCells += (long)reader.RowCount * reader.FieldCount) > 30_000_000) throw new DocumentOperationException("IMPORT_LIMIT", "The workbook exceeds the total worksheet bounding-box conversion budget.");
                    var sheet = output.Worksheets.Add(SafeSheetName(reader.Name, output.Worksheets.Select(s => s.Name)));
                    for (var column = 0; column < reader.FieldCount; column++) { var width = reader.GetColumnWidth(column); if (double.IsFinite(width) && width > 0 && width <= 255) sheet.Column(column + 1).Width = width; else if (width == 0) sheet.Column(column + 1).Hide(); }
                    var row = 0;
                    while (reader.Read())
                    {
                        Check(); row++; if (row > 1048576) throw new DocumentOperationException("IMPORT_LIMIT", "The source has too many rows.");
                        if (reader.RowHeight == 0) sheet.Row(row).Hide(); else if (reader.RowHeight is > 0 and <= 409) sheet.Row(row).Height = reader.RowHeight;
                        for (var column = 0; column < reader.FieldCount; column++)
                        {
                            var value = reader.GetValue(column); if (value is null) continue; CountCell(ref cells); var cell = sheet.Cell(row, column + 1); SetValue(cell, value);
                            var numberFormat = reader.GetNumberFormatString(column); if (!string.IsNullOrEmpty(numberFormat) && numberFormat.Length <= 255) cell.Style.NumberFormat.Format = numberFormat;
                        }
                    }
                    foreach (var merge in reader.MergeCells ?? []) if (merge.FromRow >= 0 && merge.ToRow >= merge.FromRow && merge.ToRow < 1048576 && merge.FromColumn >= 0 && merge.ToColumn >= merge.FromColumn && merge.ToColumn < 16384 && (long)(merge.ToRow - merge.FromRow + 1) * (merge.ToColumn - merge.FromColumn + 1) <= MaximumSheetBoundingCells)
                    {
                        var range = sheet.Range(merge.FromRow + 1, merge.FromColumn + 1, merge.ToRow + 1, merge.ToColumn + 1);
                        // Malformed legacy merges sometimes contain real values outside
                        // the anchor. Keep those values instead of clearing them on merge.
                        if (range.CellsUsed(XLCellsUsedOptions.Contents).Any(c => c.Address.RowNumber != merge.FromRow + 1 || c.Address.ColumnNumber != merge.FromColumn + 1))
                            warnings.Add("A legacy merged range contained additional cell values. Its cells were imported unmerged to retain all data.");
                        else range.Merge(false);
                    }
                } while (reader.NextResult());
            }
            catch (ExcelDataReader.Exceptions.InvalidPasswordException ex) { throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Password-encrypted legacy/binary spreadsheets cannot be imported without an unlocked copy. " + ex.Message); }
            warnings.Add("Binary spreadsheet formulas are imported as their saved calculated values because the native XLS/XLSB reader does not expose formula expressions. Recreate formulas that must remain editable; saved values may be stale.");
        }
        if (output.Worksheets.Count == 0) throw new InvalidDataException("The source contains no readable worksheets.");
        Check(); using var result = new MemoryStream(); output.SaveAs(result, new ClosedXML.Excel.SaveOptions { EvaluateFormulasBeforeSaving = true, ValidatePackage = true }); Check();
        if (result.Length > DocumentEngine.MaximumDocumentBytes) throw new DocumentOperationException("IMPORT_LIMIT", "The converted XLSX exceeds the 64 MB document limit.");
        if (format is not ("csv" or "tsv")) warnings.Insert(0, "Imported an editable XLSX copy. The source is unchanged. Cell data, supported number/date formats and simple merges are retained; charts, images, macros, named ranges and full source formatting are not imported.");
        else warnings.Add("Imported delimited data as an editable XLSX copy. The source file remains unchanged; workbook formatting and multiple sheets require XLSX.");
        return new(result.ToArray(), format, warnings, output.Worksheets.Count, cells, formulaFallbacks);
    }
    private static int ImportOpenDocument(byte[] bytes, string format, XLWorkbook output, ref int cellCount, List<string> warnings, Action check)
    {
        var parts = ReadBoundedArchive(bytes, true); var expectedMime = format == "ots" ? "application/vnd.oasis.opendocument.spreadsheet-template" : "application/vnd.oasis.opendocument.spreadsheet";
        if (!parts.TryGetValue("mimetype", out var mimeBytes) || Encoding.ASCII.GetString(mimeBytes) != expectedMime || !parts.TryGetValue("META-INF/manifest.xml", out var manifestBytes)) throw new InvalidDataException("The OpenDocument MIME/manifest metadata does not identify the requested spreadsheet type.");
        var manifest = ParseXml(manifestBytes); var rootEntry = manifest.Root?.Elements(Manifest + "file-entry").FirstOrDefault(e => e.Attribute(Manifest + "full-path")?.Value == "/");
        if (rootEntry?.Attribute(Manifest + "media-type")?.Value != expectedMime) throw new InvalidDataException("The OpenDocument manifest has inconsistent spreadsheet metadata.");
        if (manifest.Descendants(Manifest + "encryption-data").Any()) throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Encrypted OpenDocument spreadsheets must be unlocked before native import.");
        if (!parts.TryGetValue("content.xml", out var contentBytes)) throw new InvalidDataException("The OpenDocument spreadsheet has no content.xml.");
        var document = ParseXml(contentBytes); var tables = document.Root?.Element(Office + "body")?.Element(Office + "spreadsheet")?.Elements(Table + "table").ToArray() ?? [];
        if (tables.Length is < 1 or > 256) throw new DocumentOperationException("IMPORT_LIMIT", "Import 1–256 worksheets.");
        var names = new Dictionary<string, string>(StringComparer.Ordinal); var sheets = new List<(XElement Source, IXLWorksheet Target)>();
        foreach (var table in tables)
        {
            var originalName = table.Attribute(Table + "name")?.Value ?? "Sheet"; var name = SafeSheetName(originalName, output.Worksheets.Select(s => s.Name));
            if (!names.TryAdd(originalName, name)) throw new InvalidDataException("The source has duplicate worksheet names."); sheets.Add((table, output.Worksheets.Add(name)));
        }
        var pending = new List<(IXLCell Cell, string Formula, object? Cached)>(); var fallbacks = 0; long totalBounds = 0;
        foreach (var (table, sheet) in sheets)
        {
            var row = 1; var maximumColumn = 1;
            foreach (var rowElement in table.Descendants(Table + "table-row").Where(r => r.Ancestors(Table + "table").FirstOrDefault() == table))
            {
                check(); var repeats = Repeat(rowElement, "number-rows-repeated", 1048576); if ((long)row + repeats - 1 > 1048576) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument repeated rows exceed worksheet limits.");
                var sourceCells = new List<(XElement Element, int First, int Repeat)>(); var column = 1;
                foreach (var cell in rowElement.Elements().Where(e => e.Name == Table + "table-cell" || e.Name == Table + "covered-table-cell"))
                {
                    var repeat = Repeat(cell, "number-columns-repeated", 16384); if ((long)column + repeat - 1 > 16384) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument repeated columns exceed worksheet limits.");
                    sourceCells.Add((cell, column, repeat)); column += repeat;
                }
                maximumColumn = Math.Max(maximumColumn, column - 1); if ((long)(row + repeats - 1) * maximumColumn > MaximumSheetBoundingCells) throw new DocumentOperationException("IMPORT_LIMIT", "The OpenDocument worksheet declares an oversized used range.");
                foreach (var (element, firstColumn, repeat) in sourceCells)
                {
                    if (element.Name == Table + "covered-table-cell") continue; var formula = element.Attribute(Table + "formula")?.Value; var cached = OdsValue(element);
                    if (cached is null && string.IsNullOrEmpty(formula) && element.Attribute(Table + "number-columns-spanned") is null && element.Attribute(Table + "number-rows-spanned") is null) continue;
                    if ((long)repeats * repeat > MaximumStoredCells - cellCount) throw new DocumentOperationException("IMPORT_LIMIT", "Repeated cells exceed the one-million stored-cell conversion budget.");
                    for (var r = 0; r < repeats; r++) for (var c = 0; c < repeat; c++)
                    {
                        CountCell(ref cellCount); var cell = sheet.Cell(row + r, firstColumn + c); SetValue(cell, cached);
                        if (cached is DateTime) cell.Style.NumberFormat.Format = "yyyy-mm-dd hh:mm:ss"; else if (cached is TimeSpan) cell.Style.NumberFormat.Format = "[h]:mm:ss";
                        if (formula is not null)
                        {
                            if (TryTranslateFormula(formula, names, sheet.Name, out var translated))
                            {
                                try { if (r != 0 || c != 0) translated = SpreadsheetReferences.Copy(translated, c, r); pending.Add((cell, translated, cached)); }
                                catch (DocumentOperationException) { fallbacks++; }
                            }
                            else fallbacks++;
                        }
                        var spanColumns = Repeat(element, "number-columns-spanned", 16384); var spanRows = Repeat(element, "number-rows-spanned", 1048576);
                        if (spanColumns > 1 || spanRows > 1)
                        { if (row + r + (long)spanRows - 1 > 1048576 || firstColumn + c + (long)spanColumns - 1 > 16384 || (long)spanColumns * spanRows > MaximumSheetBoundingCells) throw new DocumentOperationException("IMPORT_LIMIT", "A merged range exceeds the worksheet conversion budget."); sheet.Range(row + r, firstColumn + c, row + r + spanRows - 1, firstColumn + c + spanColumns - 1).Merge(false); }
                    }
                }
                row += repeats;
            }
            totalBounds += (long)(row - 1) * maximumColumn; if (totalBounds > 30_000_000) throw new DocumentOperationException("IMPORT_LIMIT", "The workbook exceeds the total worksheet bounding-box conversion budget.");
        }
        foreach (var (cell, formula, cached) in pending) { check(); try { cell.FormulaA1 = formula; } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException) { SetValue(cell, cached); fallbacks++; } }
        foreach (var (cell, _, cached) in pending)
        {
            check(); if (!cell.HasFormula) continue;
            try { if (cell.Value.Type == XLDataType.Error && cell.Value.GetError() == XLError.NameNotRecognized) { cell.FormulaA1 = ""; SetValue(cell, cached); fallbacks++; } }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or NotImplementedException) { cell.FormulaA1 = ""; SetValue(cell, cached); fallbacks++; }
        }
        if (fallbacks > 0) warnings.Add($"{fallbacks} unsupported or unavailable OpenDocument formulas were retained as saved values. These values may be stale; the original formula expressions remain in the unchanged source.");
        return fallbacks;
    }
    private static object? OdsValue(XElement cell)
    {
        var type = cell.Attribute(Office + "value-type")?.Value;
        if (type is "float" or "currency" or "percentage") return double.TryParse(cell.Attribute(Office + "value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : throw new InvalidDataException("An OpenDocument numeric cell has no finite value.");
        if (type == "boolean") return cell.Attribute(Office + "boolean-value")?.Value is "true" or "1";
        if (type == "date") return DateTime.TryParse(cell.Attribute(Office + "date-value")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : throw new InvalidDataException("An OpenDocument date is invalid.");
        if (type == "time") { try { return XmlConvert.ToTimeSpan(cell.Attribute(Office + "time-value")?.Value ?? ""); } catch (FormatException) { throw new InvalidDataException("An OpenDocument duration is invalid."); } }
        if (cell.Attribute(Office + "string-value") is { } text) return text.Value;
        var paragraphs = cell.Elements(Text + "p").Select(p => OdsText(p)).ToArray(); return paragraphs.Length > 0 ? string.Join('\n', paragraphs) : type == "string" ? "" : null;
    }
    private static string OdsText(XElement element)
    {
        var result = new StringBuilder();
        void Append(XNode node)
        {
            if (node is XText text) result.Append(text.Value);
            else if (node is XElement child)
            {
                if (child.Name == Text + "s") { var count = int.TryParse(child.Attribute(Text + "c")?.Value, out var n) ? n : 1; if (count is < 1 or > 32767 || result.Length + count > 32767) throw new DocumentOperationException("IMPORT_LIMIT", "Expanded OpenDocument cell text exceeds 32767 characters."); result.Append(' ', count); }
                else if (child.Name == Text + "tab") result.Append('\t'); else if (child.Name == Text + "line-break") result.Append('\n'); else foreach (var nested in child.Nodes()) Append(nested);
            }
            if (result.Length > 32767) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument cell text exceeds 32767 characters.");
        }
        foreach (var node in element.Nodes()) Append(node); return result.ToString();
    }
    private static int Repeat(XElement element, string name, int maximum)
    { var text = element.Attribute(Table + name)?.Value; if (text is null) return 1; if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1 || count > maximum) throw new DocumentOperationException("IMPORT_LIMIT", "An OpenDocument repeat/span count exceeds its budget."); return count; }
    private static void CountCell(ref int cells) { if (++cells > MaximumStoredCells) throw new DocumentOperationException("IMPORT_LIMIT", "The conversion exceeds one million stored cells."); }
    private static void SetValue(IXLCell cell, object? value)
    {
        if (value is System.Text.Json.Nodes.JsonValue node) value = node.TryGetValue<bool>(out var b) ? b : node.TryGetValue<string>(out var text) ? text : node.TryGetValue<double>(out var n) ? n : node.ToString();
        cell.Value = value switch { null => Blank.Value, bool boolean => boolean, DateTime date => date, TimeSpan time => time, double number when double.IsFinite(number) => number, float number when float.IsFinite(number) => number, int integer => integer, long integer => integer, decimal number => (double)number, string text when text.Length <= 32767 => text, _ => throw new DocumentOperationException("IMPORT_VALUE", "An imported cell contains an unsupported or oversized value.") };
    }
    private static string SafeSheetName(string? name, IEnumerable<string> existing)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Sheet" : name; var invalid = new HashSet<char>(['[', ']', ':', '*', '?', '/', '\\']); name = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim('\''); if (name.Length == 0) name = "Sheet"; if (name.Length > 31) name = name[..31];
        var used = existing.ToHashSet(StringComparer.OrdinalIgnoreCase); var candidate = name; for (var suffix = 2; used.Contains(candidate); suffix++) { var tail = " " + suffix; candidate = name[..Math.Min(name.Length, 31 - tail.Length)] + tail; } return candidate;
    }
    internal static Dictionary<string, byte[]> ReadBoundedArchive(byte[] bytes, bool keepOpenDocumentParts, Func<string, bool>? includePart = null)
    {
        using var stream = new MemoryStream(bytes, false); using var zip = new ZipArchive(stream, ZipArchiveMode.Read); if (zip.Entries.Count > 20000) throw new DocumentOperationException("IMPORT_LIMIT", "The spreadsheet archive contains too many entries.");
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal); var names = new HashSet<string>(StringComparer.Ordinal); long total = 0, streamedTotal = 0; var buffer = new byte[65536];
        foreach (var entry in zip.Entries)
        {
            if (!names.Add(entry.FullName) || entry.FullName.StartsWith('/') || entry.FullName.Contains('\\') || entry.FullName.Split('/').Contains("..")) throw new InvalidDataException("The spreadsheet archive has an unsafe or duplicate entry path.");
            if (entry.Length > 64 * 1024 * 1024 || (total += entry.Length) > 256 * 1024 * 1024) throw new DocumentOperationException("IMPORT_LIMIT", "The spreadsheet archive exceeds the 64 MB per-part or 256 MB expanded-data budget.");
            var keep = (keepOpenDocumentParts && entry.FullName is ("mimetype" or "META-INF/manifest.xml" or "content.xml")) || includePart?.Invoke(entry.FullName) == true;
            using var input = entry.Open(); using var memory = keep ? new MemoryStream((int)entry.Length) : null; long streamed = 0; var checksum = uint.MaxValue; int read;
            // Count actual inflated bytes even when this importer does not keep the
            // part. Third-party binary readers must not receive an unchecked ZIP.
            while ((read = input.Read(buffer)) > 0)
            {
                streamed += read; streamedTotal += read;
                if (streamed > entry.Length) throw new InvalidDataException("The spreadsheet archive entry exceeds its declared length.");
                if (streamed > 64 * 1024 * 1024 || streamedTotal > 256 * 1024 * 1024) throw new DocumentOperationException("IMPORT_LIMIT", "The spreadsheet archive exceeds its streamed expanded-data budget.");
                checksum = ZipEntryIntegrity.Update(checksum,buffer.AsSpan(0,read));
                memory?.Write(buffer,0,read);
            }
            if (streamed != entry.Length) throw new InvalidDataException("The spreadsheet archive entry does not match its declared length.");
            if (~checksum != entry.Crc32) throw new InvalidDataException("The spreadsheet archive entry CRC-32 checksum does not match its declared content.");
            if (memory is not null) result[entry.FullName] = memory.ToArray();
        }
        return result;
    }
    internal static XDocument ParseXml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false); using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024, MaxCharactersFromEntities = 0 }); var document = XDocument.Load(reader);
        if (document.Descendants().Any(e => e.Ancestors().Take(65).Count() > 64)) throw new DocumentOperationException("IMPORT_LIMIT", "OpenDocument XML nesting exceeds the safe depth budget."); return document;
    }
    private static char DetectDelimiter(string text)
    {
        var first = text.Split(['\r', '\n'], 2)[0]; var separators = new[] { ',', ';', '\t' }; var counts = separators.ToDictionary(c => c, _ => 0); var quoted = false;
        for (var i = 0; i < first.Length; i++) { if (first[i] == '"') { if (quoted && i + 1 < first.Length && first[i + 1] == '"') i++; else quoted = !quoted; } else if (!quoted && counts.ContainsKey(first[i])) counts[first[i]]++; }
        return separators.OrderByDescending(c => counts[c]).First();
    }
    private static bool TryTranslateFormula(string formula, IReadOnlyDictionary<string, string> names, string currentSheet, out string translated)
    {
        translated = ""; if (formula.StartsWith("of:=", StringComparison.Ordinal)) formula = formula[4..]; else if (formula.StartsWith("oooc:=", StringComparison.Ordinal)) formula = formula[6..]; else return false;
        var valid = true;
        var result = SpreadsheetReferences.OutsideStrings(formula, part => Regex.Replace(part, @"\[([^\[\]]+)\]", match =>
        {
            var body = match.Groups[1].Value; if (body.Contains('#') || body.Contains("://", StringComparison.Ordinal)) { valid = false; return "#REF!"; }
            var ends = SplitRange(body); if (ends.Length is < 1 or > 2) { valid = false; return "#REF!"; }
            string Reference(string item, string? inheritedSheet)
            {
                var dot = item.LastIndexOf('.'); var rawSheet = dot >= 0 ? item[..dot].TrimStart('$') : ""; var cell = dot >= 0 ? item[(dot + 1)..] : item;
                if (!Regex.IsMatch(cell, @"^\$?[A-Za-z]{1,3}\$?[1-9][0-9]{0,6}$", RegexOptions.CultureInvariant)) { valid = false; return "#REF!"; }
                try { SpreadsheetDocumentFormat.ParseAddress(cell.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant()); } catch (ArgumentException) { valid = false; return "#REF!"; }
                if (rawSheet.Length == 0) return (inheritedSheet is null ? "" : inheritedSheet + "!") + cell;
                rawSheet = SpreadsheetReferences.SheetName(rawSheet); if (!names.TryGetValue(rawSheet, out var mapped)) { valid = false; return "#REF!"; }
                return SpreadsheetReferences.QuoteSheet(mapped) + "!" + cell;
            }
            var first = Reference(ends[0], null); if (ends.Length == 1) return first;
            var second = Reference(ends[1], null); var qualifier = first.Contains('!') ? first[..first.LastIndexOf('!')] : null;
            if (second.Contains('!')) { var other = second[..second.LastIndexOf('!')]; if (qualifier is null || other != qualifier) { valid = false; return "#REF!"; } second = second[(second.LastIndexOf('!') + 1)..]; }
            return first + ":" + second;
        }).Replace(';', ','));
        var allowed = new HashSet<string>("SUM AVERAGE COUNT COUNTA MIN MAX IF IFERROR AND OR NOT ROUND ROUNDUP ROUNDDOWN ABS INT MOD POWER SQRT PRODUCT SUMIF SUMIFS COUNTIF COUNTIFS AVERAGEIF AVERAGEIFS CONCATENATE LEFT RIGHT MID LEN TRIM UPPER LOWER SUBSTITUTE REPLACE FIND SEARCH DATE YEAR MONTH DAY TODAY NOW TIME HOUR MINUTE SECOND VLOOKUP HLOOKUP INDEX MATCH ISERROR ISBLANK VALUE TRUE FALSE".Split(' '), StringComparer.OrdinalIgnoreCase);
        SpreadsheetReferences.OutsideStrings(result, part => { foreach (Match call in Regex.Matches(part, @"([A-Za-z_][A-Za-z0-9_.]*)\s*\(", RegexOptions.CultureInvariant)) if (!allowed.Contains(call.Groups[1].Value)) valid = false; if (part.Contains('[') || part.Contains(']') || part.Contains('{') || part.Contains('}')) valid = false; return part; });
        if (!valid || result.Length > 8192) return false; translated = result; return true;
    }
    private static string[] SplitRange(string expression)
    {
        var quoted = false; for (var i = 0; i < expression.Length; i++) { if (expression[i] == '\'') { if (quoted && i + 1 < expression.Length && expression[i + 1] == '\'') i++; else quoted = !quoted; } else if (!quoted && expression[i] == ':') return [expression[..i], expression[(i + 1)..]]; } return [expression];
    }
}
