using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Read-only direct formula references. Dynamic and external references are disclosed explicitly.</summary>
public static class SpreadsheetFormulaTrace
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private sealed record Sheet(string Id, string Name, XDocument Xml, int Index);
    public static JsonObject Trace(byte[] workbookBytes, string sheetId, string address, string direction = "precedents")
    {
        address = address.ToUpperInvariant(); SpreadsheetDocumentFormat.ParseAddress(address); if (direction is not ("precedents" or "dependents")) throw new ArgumentException("Choose precedents or dependents.");
        var package = new ArchivePackage(workbookBytes); var main = package.MainPart(); var workbook = package.Xml(main); if (workbook.Root?.Name != S + "workbook") throw new ArgumentException("Formula tracing requires a spreadsheet workbook.");
        var sheets = (workbook.Root.Element(S + "sheets")?.Elements(S + "sheet") ?? []).Select((s, i) => new Sheet(s.Attribute("sheetId")?.Value ?? "", s.Attribute("name")?.Value ?? "", package.Xml(package.RelatedPart(main, s.Attribute(ArchivePackage.RelationshipIds + "id")?.Value ?? "")), i)).ToArray();
        var selected = sheets.FirstOrDefault(s => s.Id == sheetId) ?? throw new ArgumentException("Choose an existing worksheet."); var tables = new SpreadsheetTableReferences(package, main, workbook); var warnings = new HashSet<string>(StringComparer.Ordinal); var references = new JsonArray(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var budget = 0;
        var definitions = workbook.Descendants(S + "definedName").Where(n => n.Attribute("name")?.Value is { Length: > 0 } name && !name.StartsWith("_xlnm.", StringComparison.Ordinal)).ToArray();
        string Expand(string source, Sheet context, string cellAddress)
        {
            var expression = tables.Expand(source, context.Name, cellAddress); var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string Names(string value, int depth, Sheet scope)
            {
                if (depth > 16) throw new DocumentOperationException("TRACE_DEPTH", "Defined-name tracing exceeded 16 levels; cyclic names are not expanded.");
                return SpreadsheetReferences.OutsideStrings(value, text => Regex.Replace(text, @"(?<![\w.])(?:(?<sheet>'(?:[^']|'')+'|[\p{L}_\\][\p{L}\p{N}_.\\]*)!)?(?<name>[\p{L}_\\][\p{L}\p{N}_.\\]*)(?![\w.(])", match =>
                {
                    var targetScope = match.Groups["sheet"].Success ? sheets.FirstOrDefault(s => string.Equals(s.Name, SpreadsheetReferences.SheetName(match.Groups["sheet"].Value), StringComparison.OrdinalIgnoreCase)) : scope;
                    if (targetScope is null) return match.Value;
                    var label = match.Groups["name"].Value;
                    var name = definitions.FirstOrDefault(n => string.Equals(n.Attribute("name")?.Value, label, StringComparison.OrdinalIgnoreCase) && (int?)n.Attribute("localSheetId") == targetScope.Index) ?? definitions.FirstOrDefault(n => string.Equals(n.Attribute("name")?.Value, label, StringComparison.OrdinalIgnoreCase) && n.Attribute("localSheetId") is null);
                    if (name is null) return match.Value; var key = targetScope.Id + ":" + label; if (!active.Add(key)) throw new DocumentOperationException("TRACE_CYCLE", "A cyclic defined name cannot be traced completely.");
                    try { return "(" + Names(SpreadsheetReferences.Qualify(tables.Expand(name.Value, targetScope.Name, cellAddress), targetScope.Name), depth + 1, targetScope) + ")"; } finally { active.Remove(key); }
                }, RegexOptions.CultureInvariant));
            }
            expression = Names(expression, 0, context);
            SpreadsheetReferences.OutsideStrings(expression, part => { SpreadsheetReferences.RequireSafeReferences(part); if (Regex.IsMatch(part, @"\b(?:INDIRECT|OFFSET)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) warnings.Add("INDIRECT/OFFSET can select references at runtime. Only explicit source ranges are listed."); return part; });
            return expression;
        }
        IEnumerable<(string Address, string Formula, string? ArrayRange)> Formulas(Sheet context)
        {
            var masters = context.Xml.Descendants(S + "f").Where(f => f.Attribute("t")?.Value == "shared" && f.Value.Length > 0).GroupBy(f => f.Attribute("si")?.Value ?? "").ToDictionary(g => g.Key, g => g.First());
            foreach (var cell in context.Xml.Descendants(S + "c"))
            {
                if (cell.Element(S + "f") is not { } formula) continue; if (++budget > 100000) throw new DocumentOperationException("TRACE_LIMIT", "Formula tracing is limited to 100,000 stored formulas.");
                var target = cell.Attribute("r")?.Value ?? ""; var expression = formula.Value;
                if (formula.Attribute("t")?.Value == "shared" && expression.Length == 0)
                {
                    if (!masters.TryGetValue(formula.Attribute("si")?.Value ?? "", out var master)) { warnings.Add(context.Name + "!" + target + ": missing shared-formula anchor."); continue; }
                    var first = SpreadsheetDocumentFormat.ParseAddress(master.Parent!.Attribute("r")!.Value); var at = SpreadsheetDocumentFormat.ParseAddress(target); expression = SpreadsheetReferences.Copy(master.Value, at.Column - first.Column, (int)at.Row - (int)first.Row);
                }
                if (formula.Attribute("t")?.Value == "dataTable") warnings.Add(context.Name + "!" + target + ": what-if data-table dependencies are retained but not resolved by this tracer.");
                yield return (target, expression, formula.Attribute("t")?.Value == "array" ? formula.Attribute("ref")?.Value : null);
            }
        }
        void Add(Sheet context, string range, string? formula = null)
        {
            if (!seen.Add(context.Id + ":" + range)) return; if (references.Count >= 10000) throw new DocumentOperationException("TRACE_LIMIT", "Formula tracing exceeds 10,000 direct reference ranges.");
            references.Add(new JsonObject { ["sheetId"] = context.Id, ["sheet"] = context.Name, ["range"] = range, ["formula"] = formula });
        }
        foreach (var sheet in direction == "precedents" ? new[] { selected } : sheets)
        {
            foreach (var formula in Formulas(sheet))
            {
                if (direction == "precedents" && formula.Address != address && (formula.ArrayRange is null || !SpreadsheetReferences.RefersTo(formula.ArrayRange, selected.Name, selected.Name, address))) continue;
                try
                {
                    var expanded = Expand(formula.Formula, sheet, formula.Address);
                    if (direction == "dependents") { if (SpreadsheetReferences.RefersTo(expanded, sheet.Name, selected.Name, address)) Add(sheet, formula.ArrayRange ?? formula.Address, formula.Formula); }
                    else foreach (var reference in SpreadsheetReferences.Enumerate(expanded, sheet.Name))
                    {
                        var referencedSheet = sheets.FirstOrDefault(s => string.Equals(s.Name, reference.Sheet, StringComparison.OrdinalIgnoreCase)); if (referencedSheet is null) { warnings.Add("A reference names a missing worksheet: " + reference.Sheet); continue; }
                        Add(referencedSheet, reference.Range);
                    }
                }
                catch (Exception error) when (error is DocumentOperationException or ArgumentException or InvalidDataException) { warnings.Add(sheet.Name + "!" + formula.Address + ": " + error.Message); }
            }
        }
        return new JsonObject { ["sheetId"] = sheetId, ["address"] = address, ["direction"] = direction, ["references"] = references, ["complete"] = warnings.Count == 0, ["warnings"] = new JsonArray(warnings.Take(100).Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()) };
    }
}
