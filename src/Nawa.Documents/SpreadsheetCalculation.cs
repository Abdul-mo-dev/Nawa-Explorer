using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace Nawa.Documents;

/// <summary>Uses the managed calculation engine without serializing the original workbook through it.</summary>
internal static class SpreadsheetCalculation
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    internal sealed record CellResult(JsonNode? Value, string Formatted, string Type, string? Error = null, string? Formula = null, string? ArrayRange = null, string? ArrayAnchor = null);
    internal sealed record Result(Dictionary<(string SheetId, string Address), CellResult> Cells, List<string> Warnings);
    internal static Result Evaluate(ArchivePackage package, string main, XDocument workbook, bool writeCaches = false)
    {
        var results = new Dictionary<(string, string), CellResult>(); var warnings = new List<string>();
        using var calculation = new XLWorkbook();
        calculation.Use1904DateSystem = workbook.Root?.Element(S + "workbookPr")?.Attribute("date1904")?.Value is "1" or "true";
        var styles = new SpreadsheetStyles(package, main);
        var sharedPart = package.Names.FirstOrDefault(x => x.EndsWith("/sharedStrings.xml", StringComparison.Ordinal));
        var shared = sharedPart is null ? [] : package.Xml(sharedPart).Root?.Elements(S + "si").Select(x => string.Concat(x.Descendants(S + "t").Select(t => t.Value))).ToArray() ?? [];
        var sourceSheets = new List<(string Id, string Name, string Part, XDocument Xml, IXLWorksheet Sheet)>();
        var pending = new List<(string Id, string Address, XElement Source, IXLCell Cell)>();
        var unavailableRanges = new List<(string Sheet, string Range)>();
        var arrayRanges = new List<(string Sheet, string Range)>();
        var arrayCells = new Dictionary<(string SheetId, string Address), (string Formula, string Range, string Anchor)>();
        var formulaTexts = new Dictionary<(string SheetId, string Address), string>();
        var count = 0;
        foreach (var entry in workbook.Root?.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            var part = package.RelatedPart(main, (string?)entry.Attribute(R + "id") ?? ""); var xml = package.Xml(part);
            if (xml.Root?.Name != S + "worksheet") continue;
            var name = (string?)entry.Attribute("name") ?? "Sheet"; var id = (string?)entry.Attribute("sheetId") ?? "";
            var sheet = calculation.Worksheets.Add(name); sourceSheets.Add((id, name, part, xml, sheet));
            foreach (var cell in xml.Descendants(S + "c"))
            {
                if (++count > 1_000_000) throw new DocumentOperationException("WORKBOOK_LIMIT", "This workbook exceeds the one-million stored-cell calculation budget.");
                var address = (string?)cell.Attribute("r") ?? ""; SpreadsheetDocumentFormat.ParseAddress(address);
                var target = sheet.Cell(address); var type = (string?)cell.Attribute("t") ?? "n"; var raw = cell.Element(S + "v")?.Value;
                var format = styles.NumberFormat((int?)cell.Attribute("s") ?? 0); if (format.Length > 0) target.Style.NumberFormat.Format = format;
                if (cell.Element(S + "f") is not null) { pending.Add((id, address, cell, target)); continue; }
                if (type == "s" && int.TryParse(raw, out var index) && index >= 0 && index < shared.Length) target.Value = shared[index];
                else if (type == "inlineStr") target.Value = string.Concat(cell.Descendants(S + "t").Select(t => t.Value));
                else if (type == "b") target.Value = raw == "1";
                else if (type == "n" && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) target.Value = number;
                else if (type == "d" && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)) target.Value = date;
                else if (type == "e" && TryError(raw, out var error)) target.Value = error;
                else if (raw is not null) target.Value = raw;
            }
        }
        var tables = new SpreadsheetTableReferences(package, main, workbook);
        // Names and structured references are resolved in this disposable calculation
        // workbook. The source formula/table XML remains unchanged.
        foreach (var definition in workbook.Descendants(S + "definedName"))
        {
            var name = (string?)definition.Attribute("name"); if (string.IsNullOrEmpty(name) || name.StartsWith("_xlnm.", StringComparison.Ordinal)) continue;
            try
            {
                if ((int?)definition.Attribute("localSheetId") is { } index && index >= 0 && index < sourceSheets.Count) sourceSheets[index].Sheet.DefinedNames.Add(name, tables.Expand(definition.Value, sourceSheets[index].Name, "A1"));
                else calculation.DefinedNames.Add(name, tables.Expand(definition.Value, sourceSheets.FirstOrDefault().Name ?? "", "A1"));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or DocumentOperationException) { Warn(warnings, $"Named range '{name}' is not supported by the native calculator."); }
        }
        var formulaAddresses = pending.Select(p => (p.Id, p.Address)).ToHashSet();
        foreach (var item in pending)
        {
            var formula = item.Source.Element(S + "f")!;
            if (formula.Attribute("t")?.Value == "dataTable")
            {
                item.Cell.Value = XLError.NoValueAvailable;
                unavailableRanges.Add((item.Cell.Worksheet.Name, formula.Attribute("ref")?.Value ?? item.Address));
                arrayRanges.Add((item.Cell.Worksheet.Name, formula.Attribute("ref")?.Value ?? item.Address));
                results[(item.Id, item.Address)] = new(null, "", "n", "What-if data-table formula calculation is unavailable.");
                Warn(warnings, $"{item.Cell.Worksheet.Name}!{item.Address}: what-if data-table calculation is unavailable."); continue;
            }
            var expression = formula.Value;
            if (formula.Attribute("t")?.Value == "shared" && expression.Length == 0)
            {
                var master = item.Source.Document?.Descendants(S + "f").FirstOrDefault(x => x.Attribute("t")?.Value == "shared" && x.Attribute("si")?.Value == formula.Attribute("si")?.Value && x.Value.Length > 0);
                if (master?.Parent?.Attribute("r")?.Value is { } start)
                {
                    var origin = SpreadsheetDocumentFormat.ParseAddress(start); var at = SpreadsheetDocumentFormat.ParseAddress(item.Address);
                    try { expression = SpreadsheetReferences.Copy(master.Value, at.Column - origin.Column, (int)at.Row - (int)origin.Row); }
                    catch (DocumentOperationException ex) { item.Cell.Value = XLError.NoValueAvailable; results[(item.Id, item.Address)] = new(null, "", "n", ex.Message); Warn(warnings, $"{item.Cell.Worksheet.Name}!{item.Address}: {ex.Message}"); continue; }
                }
                else { item.Cell.Value = XLError.NoValueAvailable; results[(item.Id, item.Address)] = new(null, "", "n", "The shared formula has no anchor."); Warn(warnings, "A shared formula has no anchor and cannot be calculated."); continue; }
            }
            formulaTexts[(item.Id, item.Address)] = expression;
            try
            {
                var expanded = tables.Expand(expression, item.Cell.Worksheet.Name, item.Address);
                if (formula.Attribute("t")?.Value == "array")
                {
                    var reference = formula.Attribute("ref")?.Value ?? item.Address; var bounds = SpreadsheetPrintLayout.ParseRange(reference);
                    if ((long)(bounds.C2 - bounds.C1 + 1) * (bounds.R2 - bounds.R1 + 1) > 100_000) throw new NotSupportedException("The array formula exceeds the 100,000-cell calculation range budget.");
                    if (SpreadsheetDocumentFormat.ColumnName(bounds.C1) + bounds.R1.ToString(CultureInfo.InvariantCulture) != item.Address) throw new InvalidDataException("An array formula anchor must be its top-left cell.");
                    for (var row = bounds.R1; row <= bounds.R2; row++) for (var column = bounds.C1; column <= bounds.C2; column++)
                    {
                        var key = (item.Id, SpreadsheetDocumentFormat.ColumnName(column) + row.ToString(CultureInfo.InvariantCulture));
                        if (key.Item2 != item.Address && formulaAddresses.Contains(key)) throw new InvalidDataException("An array output range overlaps another formula.");
                        if (!arrayCells.TryAdd(key, (expression, reference, item.Address))) throw new InvalidDataException("Array formula ranges cannot overlap.");
                        if (arrayCells.Count + count > 1_100_000) throw new DocumentOperationException("WORKBOOK_LIMIT", "The workbook's array output exceeds the one-million-cell calculation budget.");
                    }
                    item.Cell.Worksheet.Range(reference).FormulaArrayA1 = expanded;
                }
                else item.Cell.FormulaA1 = expanded;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or DocumentOperationException)
            {
                if (!item.Cell.HasArrayFormula) item.Cell.Value = XLError.NoValueAvailable;
                results[(item.Id, item.Address)] = new(null, "", "n", ex.Message);
                if (formula.Attribute("t")?.Value == "array") { var reference = formula.Attribute("ref")?.Value ?? item.Address; unavailableRanges.Add((item.Cell.Worksheet.Name, reference)); arrayRanges.Add((item.Cell.Worksheet.Name, reference)); }
                Warn(warnings, $"{item.Cell.Worksheet.Name}!{item.Address}: {ex.Message}");
            }
        }
        foreach (var source in sourceSheets)
        {
            var addresses = source.Xml.Descendants(S + "c").Select(cell => cell.Attribute("r")!.Value).Concat(arrayCells.Keys.Where(key => key.SheetId == source.Id).Select(key => key.Address)).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var address in addresses)
            {
                var key = (source.Id, address);
                if (!results.ContainsKey(key))
                {
                    var target = source.Sheet.Cell(address);
                    try
                    {
                        var value = target.Value;
                        var typed = ToNode(value, calculation.Use1904DateSystem);
                        var formatted = target.GetFormattedString(CultureInfo.InvariantCulture);
                        results[key] = new(typed.Node, formatted, typed.Type);
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or NotImplementedException)
                    {
                        results[key] = new(null, "", "n", ex.Message);
                        Warn(warnings, $"{source.Name}!{address}: formula could not be calculated ({ex.Message}).");
                    }
                }
            }
        }
        // A suppressed error must not turn an unavailable dependency into a plausible
        // IFERROR result. Propagate unsupported results before writing any cache.
        foreach (var (key, result) in results.Where(p => p.Value.Error is not null).ToArray())
        {
            var sheet = sourceSheets.First(s => s.Id == key.Item1);
            if (arrayCells.TryGetValue(key, out var array)) { unavailableRanges.Add((sheet.Name, array.Range)); arrayRanges.Add((sheet.Name, array.Range)); }
            else unavailableRanges.Add((sheet.Name, key.Item2));
        }
        var definitions = workbook.Descendants(S + "definedName").Where(n => !string.IsNullOrEmpty(n.Attribute("name")?.Value)).ToArray();
        string ExpandNames(string expression, string context)
        {
            for (var depth = 0; depth < 8; depth++)
            {
                var before = expression;
                foreach (var name in definitions)
                {
                    var scope = (int?)name.Attribute("localSheetId"); if (scope is not null && (scope < 0 || scope >= sourceSheets.Count || sourceSheets[scope.Value].Name != context)) continue;
                    var token = name.Attribute("name")!.Value;
                    expression = SpreadsheetReferences.OutsideStrings(expression, part => Regex.Replace(part, @"(?<![\w.!])" + Regex.Escape(token) + @"(?![\w.(])", "(" + name.Value.Replace("$", "$$", StringComparison.Ordinal) + ")", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                }
                if (expression == before || expression.Length > 32768) break;
            }
            return expression;
        }
        var remaining = pending.Where(p => !results.TryGetValue((p.Id, p.Address), out var result) || result.Error is null).ToList();
        for (var pass = 0; pass <= Math.Min(64, pending.Count) && unavailableRanges.Count > 0; pass++)
        {
            if (pass == 64 || (long)remaining.Count * unavailableRanges.Count > 2_000_000)
            {
                foreach (var item in remaining) results[(item.Id, item.Address)] = new(null, "", "n", "Formula dependencies exceed the safe analysis budget after an unavailable formula was encountered.");
                Warn(warnings, "Some formula results were withheld because their unavailable-dependency analysis exceeded the safe budget."); break;
            }
            var added = false;
            foreach (var item in remaining.ToArray())
            {
                var expression = ExpandNames(item.Cell.FormulaA1, item.Cell.Worksheet.Name);
                if (!unavailableRanges.Any(bad => SpreadsheetReferences.RefersTo(expression, item.Cell.Worksheet.Name, bad.Sheet, bad.Range))) continue;
                results[(item.Id, item.Address)] = new(null, "", "n", "A formula dependency is unavailable; its result was not substituted with zero or a stale cache.");
                unavailableRanges.Add((item.Cell.Worksheet.Name, item.Address)); remaining.Remove(item); added = true;
                Warn(warnings, $"{item.Cell.Worksheet.Name}!{item.Address}: depends on a formula that could not be calculated.");
            }
            if (!added) break;
        }
        foreach (var source in sourceSheets)
        {
            var modified = false;
            if (writeCaches) SpreadsheetDocumentFormat.EnsureCalculationCells(source.Xml, arrayCells.Keys.Where(key => key.SheetId == source.Id).Select(key => key.Address));
            foreach (var cell in source.Xml.Descendants(S + "c"))
            {
                var address = cell.Attribute("r")!.Value; var key = (source.Id, address);
                if (cell.Element(S + "f") is null && arrayRanges.Any(bad => string.Equals(bad.Sheet, source.Name, StringComparison.OrdinalIgnoreCase) && SpreadsheetReferences.RefersTo(address, source.Name, bad.Sheet, bad.Range)))
                    results[key] = new(null, "", "n", "This cell belongs to an unavailable array or data-table calculation.");
                if (writeCaches && (cell.Element(S + "f") is not null || arrayCells.ContainsKey(key)))
                {
                    var result = results[key]; cell.Element(S + "v")?.Remove(); cell.Element(S + "is")?.Remove(); cell.Attribute("t")?.Remove();
                    if (result.Error is null && result.Value is not null)
                    {
                        if (result.Type != "n") cell.SetAttributeValue("t", result.Type);
                        var value = result.Type == "b" ? result.Value.GetValue<bool>() ? "1" : "0" : result.Value.ToString();
                        var cached = new XElement(S + "v", value); var extensions = cell.Element(S + "extLst"); if (extensions is null) cell.Add(cached); else extensions.AddBeforeSelf(cached);
                    }
                    modified = true;
                }
            }
            if (modified) package.SetXml(source.Part, source.Xml);
        }
        foreach (var (key, value) in results.ToArray())
        {
            formulaTexts.TryGetValue(key, out var expression);
            if (arrayCells.TryGetValue(key, out var array)) results[key] = value with { Formula = array.Formula, ArrayRange = array.Range, ArrayAnchor = array.Anchor };
            else if (expression is not null) results[key] = value with { Formula = expression };
        }
        return new(results, warnings);
    }
    private static (JsonNode? Node, string Type) ToNode(XLCellValue value, bool use1904) => value.Type switch
    {
        XLDataType.Blank => (null, "n"), XLDataType.Boolean => (JsonValue.Create(value.GetBoolean()), "b"),
        XLDataType.Number => (JsonValue.Create(value.GetNumber()), "n"), XLDataType.Text => (JsonValue.Create(value.GetText()), "str"),
        XLDataType.DateTime => (JsonValue.Create(value.GetDateTime().ToOADate() - (use1904 ? 1462 : 0)), "n"), XLDataType.TimeSpan => (JsonValue.Create(value.GetTimeSpan().TotalDays), "n"),
        XLDataType.Error => (JsonValue.Create(ErrorText(value.GetError())), "e"), _ => (null, "n")
    };
    private static string ErrorText(XLError error) => error switch { XLError.CellReference => "#REF!", XLError.DivisionByZero => "#DIV/0!", XLError.IncompatibleValue => "#VALUE!", XLError.NameNotRecognized => "#NAME?", XLError.NoValueAvailable => "#N/A", XLError.NullValue => "#NULL!", XLError.NumberInvalid => "#NUM!", _ => "#VALUE!" };
    private static bool TryError(string? value, out XLError error)
    {
        error = value switch { "#REF!" => XLError.CellReference, "#DIV/0!" => XLError.DivisionByZero, "#VALUE!" => XLError.IncompatibleValue, "#NAME?" => XLError.NameNotRecognized, "#N/A" => XLError.NoValueAvailable, "#NULL!" => XLError.NullValue, "#NUM!" => XLError.NumberInvalid, _ => XLError.IncompatibleValue };
        return value is "#REF!" or "#DIV/0!" or "#VALUE!" or "#NAME?" or "#N/A" or "#NULL!" or "#NUM!";
    }
    private static void Warn(List<string> warnings, string value) { if (warnings.Count < 50) warnings.Add(value.Length > 500 ? value[..500] : value); }
}
