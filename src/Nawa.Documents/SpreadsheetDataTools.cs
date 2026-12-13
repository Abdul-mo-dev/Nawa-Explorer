using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static int? ApplyDataOperation(ArchivePackage package, string main, XDocument workbook, XElement selected, XDocument xml, string part, string operation, JsonObject args)
    {
        var id = selected.Attribute("sheetId")!.Value; var name = selected.Attribute("name")!.Value;
        if (operation is "set_named_range" or "delete_named_range")
        {
            var label = args.Required("name", 255);
            if (!Regex.IsMatch(label, @"^[\p{L}_\\][\p{L}\p{N}_.\\]{0,254}$", RegexOptions.CultureInvariant) || label.StartsWith("_xlnm.", StringComparison.OrdinalIgnoreCase) || label.Equals("R", StringComparison.OrdinalIgnoreCase) || label.Equals("C", StringComparison.OrdinalIgnoreCase) || AddressPattern().IsMatch(label.ToUpperInvariant())) throw new ArgumentException("Use a valid defined name, not a cell reference or reserved name.");
            var scope = args.Text("scopeSheetId"); var sheets = Sheets(workbook).ToArray(); var scopeIndex = scope.Length == 0 ? -1 : Array.FindIndex(sheets, s => s.Attribute("sheetId")?.Value == scope);
            if (scope.Length > 0 && scopeIndex < 0) throw new ArgumentException("Choose an existing sheet scope.");
            var names = workbook.Root!.Element(Sn + "definedNames"); var existing = names?.Elements(Sn + "definedName").FirstOrDefault(n => string.Equals(n.Attribute("name")?.Value, label, StringComparison.OrdinalIgnoreCase) && ((int?)n.Attribute("localSheetId") ?? -1) == scopeIndex);
            if (operation == "delete_named_range") { if (existing is null) throw new ArgumentException("The named range does not exist in that scope."); existing.Remove(); if (names is { HasElements: false }) names.Remove(); return 1; }
            var range = Range(args.Required("range", 50), 1_000_000); var definition = SpreadsheetReferences.QuoteSheet(name) + "!$" + ColumnName(range.C1) + "$" + range.R1 + ":$" + ColumnName(range.C2) + "$" + range.R2;
            if (names is null) { names = new XElement(Sn + "definedNames"); var next = workbook.Root.Elements().FirstOrDefault(n => n.Name.LocalName is "calcPr" or "oleSize" or "customWorkbookViews" or "pivotCaches" or "smartTagPr" or "smartTagTypes" or "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst"); if (next is null) workbook.Root.Add(names); else next.AddBeforeSelf(names); }
            if (existing is null) { existing = new XElement(Sn + "definedName", new XAttribute("name", label)); if (scopeIndex >= 0) existing.SetAttributeValue("localSheetId", scopeIndex); names.Add(existing); }
            existing.Value = definition; return 1;
        }
        if (operation == "copy_range")
        {
            var source = Range(args.Required("range", 50)); var start = ParseAddress(args.Required("address", 20).ToUpperInvariant()); var targetId = args.Text("destinationSheetId", id);
            var targetEntry = Sheets(workbook).FirstOrDefault(s => s.Attribute("sheetId")?.Value == targetId) ?? throw new ArgumentException("Choose an existing destination sheet.");
            var targetPart = SheetPart(package, main, targetEntry); var target = targetPart == part ? xml : package.Xml(targetPart); EditableWorksheet(target); NormalizeSharedFormulas(target);
            var destination = (C1: start.Column, R1: (int)start.Row, C2: start.Column + source.C2 - source.C1, R2: (int)start.Row + source.R2 - source.R1);
            ParseAddress(ColumnName(destination.C2) + destination.R2); GuardPivotOutput(package, targetPart, Addresses(destination));
            if (xml.Descendants(Sn + "mergeCell").Any(m => Overlaps(source, Range(m.Attribute("ref")!.Value))) || target.Descendants(Sn + "mergeCell").Any(m => Overlaps(destination, Range(m.Attribute("ref")!.Value)))) throw new ArgumentException("Unmerge source and destination cells before copying a range.");
            if (xml.Descendants(Sn + "f").Any(f => f.Attribute("t")?.Value is "array" or "dataTable") || target.Descendants(Sn + "f").Any(f => f.Attribute("t")?.Value is "array" or "dataTable")) throw new DocumentOperationException("UNSUPPORTED_FORMULA", "Range copying on sheets containing array/data-table formulas is refused.");
            var mode = args.Text("mode", "all"); if (mode is not ("all" or "values" or "format")) throw new ArgumentException("Choose all, values, or format copy mode.");
            var snapshot = xml.Descendants(Sn + "c").ToDictionary(c => c.Attribute("r")!.Value, c => new XElement(c)); var calculated = mode == "values" ? SpreadsheetCalculation.Evaluate(package, main, workbook) : null;
            var existing = target.Descendants(Sn + "c").ToDictionary(c => c.Attribute("r")!.Value);
            foreach (var from in Addresses(source))
            {
                var p = ParseAddress(from); var to = ColumnName(p.Column + destination.C1 - source.C1) + (p.Row + destination.R1 - source.R1);
                snapshot.TryGetValue(from, out var cell); existing.TryGetValue(to, out var old);
                if (mode == "format") { var value = EnsureCell(target, to); value.SetAttributeValue("s", cell?.Attribute("s")?.Value); continue; }
                if (mode == "values") { var value = calculated!.Cells.GetValueOrDefault((id, from)); if (value?.Error is not null) throw new DocumentOperationException("FORMULA_UNAVAILABLE", "A source formula cannot be calculated; its value was not copied."); SetCell(target, new() { ["address"] = to, ["value"] = value?.Value?.DeepClone() }); continue; }
                old?.Remove(); if (cell is null) continue; var copy = new XElement(cell); copy.SetAttributeValue("r", to);
                if (copy.Element(Sn + "f") is { } formula) { SpreadsheetReferences.OutsideStrings(formula.Value, s => { SpreadsheetReferences.RequireSafeReferences(s); return s; }); formula.Value = SpreadsheetReferences.Copy(formula.Value, destination.C1 - source.C1, destination.R1 - source.R1); }
                PutCell(target, copy);
            }
            package.SetXml(targetPart, target); return (source.C2 - source.C1 + 1) * (source.R2 - source.R1 + 1);
        }
        if (operation == "fill_series")
        {
            var range = Range(args.Required("range", 50)); GuardPivotOutput(package, part, Addresses(range)); var start = args.Number("start"); var step = args.Number("step", 1); var across = args.Text("direction", "down") == "across";
            foreach (var address in Addresses(range)) { var p = ParseAddress(address); var value = start + step * (across ? p.Column - range.C1 : (int)p.Row - range.R1); if (!double.IsFinite(value)) throw new ArgumentException("The series exceeds finite numeric limits."); SetCell(xml, new() { ["address"] = address, ["value"] = value }); }
            package.SetXml(part, xml); return (range.C2 - range.C1 + 1) * (range.R2 - range.R1 + 1);
        }
        if (operation == "replace_cells")
        {
            var range = Range(args.Required("range", 50)); var find = args.Required("find", 32767); var replace = args.Required("replace", 32767); if (find.Length == 0) throw new ArgumentException("Find text cannot be empty.");
            GuardPivotOutput(package, part, Addresses(range)); var comparison = args.Flag("matchCase") ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; var changed = 0;
            var calculated = SpreadsheetCalculation.Evaluate(package, main, workbook);
            foreach (var address in Addresses(range))
            {
                var cell = xml.Descendants(Sn + "c").FirstOrDefault(c => c.Attribute("r")?.Value == address); if (cell is null) continue;
                if (cell.Element(Sn + "f") is { } formula) { if (!args.Flag("includeFormulas") || !formula.Value.Contains(find, comparison)) continue; SetCell(xml, new() { ["address"] = address, ["formula"] = formula.Value.Replace(find, replace, comparison) }); changed++; }
                else if (calculated.Cells.GetValueOrDefault((id, address))?.Value is JsonValue value && value.TryGetValue<string>(out var text) && text.Contains(find, comparison)) { SetCell(xml, new() { ["address"] = address, ["value"] = text.Replace(find, replace, comparison) }); changed++; }
            }
            package.SetXml(part, xml); return changed;
        }
        if (operation == "remove_duplicates")
        {
            var range = Range(args.Required("range", 50)); GuardPivotOutput(package, part, Addresses(range)); var start = range.R1 + (args.Flag("headers", true) ? 1 : 0);
            if (xml.Descendants(Sn + "mergeCell").Any(m => Overlaps(range, Range(m.Attribute("ref")!.Value))) || xml.Descendants(Sn + "f").Any(f => f.Attribute("t") is not null)) throw new DocumentOperationException("UNSUPPORTED_CONTENT", "Unmerge cells and remove array/data-table formulas before removing duplicates.");
            var columns = (args["columns"] as JsonArray)?.Select(v => v!.GetValue<int>()).ToArray() ?? Enumerable.Range(1, range.C2 - range.C1 + 1).ToArray();
            if (columns.Length == 0 || columns.Any(c => c < 1 || c > range.C2 - range.C1 + 1)) throw new ArgumentException("Duplicate-key columns must be one-based positions in the selected range.");
            var calculated = SpreadsheetCalculation.Evaluate(package, main, workbook); var seen = new HashSet<string>(args.Flag("matchCase") ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase); var keep = new List<int>();
            for (var row = start; row <= range.R2; row++) { var key = new JsonArray(columns.Select(c => calculated.Cells.GetValueOrDefault((id, ColumnName(range.C1 + c - 1) + row))?.Value?.DeepClone()).ToArray()).ToJsonString(); if (seen.Add(key)) keep.Add(row); }
            var snapshot = xml.Descendants(Sn + "c").ToDictionary(c => c.Attribute("r")!.Value, c => new XElement(c));
            foreach (var cell in xml.Descendants(Sn + "c").ToArray()) { var p = ParseAddress(cell.Attribute("r")!.Value); if (p.Row >= start && p.Row <= range.R2 && p.Column >= range.C1 && p.Column <= range.C2) cell.Remove(); }
            for (var row = 0; row < keep.Count; row++) for (var c = range.C1; c <= range.C2; c++) if (snapshot.TryGetValue(ColumnName(c) + keep[row], out var source))
            { var cell = new XElement(source); cell.SetAttributeValue("r", ColumnName(c) + (start + row)); if (cell.Element(Sn + "f") is { } formula) formula.Value = SpreadsheetReferences.Copy(formula.Value, 0, start + row - keep[row]); PutCell(xml, cell); }
            package.SetXml(part, xml); return range.R2 - start + 1 - keep.Count;
        }
        if (operation == "goal_seek")
        {
            var target = args.Required("targetCell", 20).ToUpperInvariant(); var changing = args.Required("changingCell", 20).ToUpperInvariant(); ParseAddress(target); ParseAddress(changing);
            GuardPivotOutput(package, part, [changing]); if (target == changing || xml.Descendants(Sn + "c").FirstOrDefault(c => c.Attribute("r")?.Value == target)?.Element(Sn + "f") is null) throw new ArgumentException("Choose a formula target cell and a different numeric input cell.");
            if (xml.Descendants(Sn + "c").FirstOrDefault(c => c.Attribute("r")?.Value == changing)?.Element(Sn + "f") is not null) throw new ArgumentException("The changing cell must be an input value, not a formula.");
            var goal = args.Number("targetValue"); var tolerance = args.Number("tolerance", 1e-8); if (tolerance <= 0 || tolerance > 1) throw new ArgumentException("Tolerance must be greater than zero and no more than one.");
            var low = args.Number("minimum", -1e12); var high = args.Number("maximum", 1e12); if (low >= high) throw new ArgumentException("Minimum must be below maximum.");
            var first = SpreadsheetCalculation.Evaluate(package, main, workbook).Cells.GetValueOrDefault((id, changing))?.Value?.ToString(); var x0 = Math.Clamp(double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var initial) ? initial : 0, low, high);
            double Probe(double x)
            {
                SetCell(xml, new() { ["address"] = changing, ["value"] = x }); package.SetXml(part, xml); var result = SpreadsheetCalculation.Evaluate(package, main, workbook).Cells.GetValueOrDefault((id, target));
                if (result?.Error is not null || !double.TryParse(result?.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) throw new DocumentOperationException("GOAL_SEEK_FORMULA", "The target formula did not produce a finite numeric result.");
                return value - goal;
            }
            var y0 = Probe(x0); if (Math.Abs(y0) <= tolerance) return 1;
            var x1 = Math.Clamp(x0 + Math.Max(1, Math.Abs(x0) * .01), low, high); if (x1 == x0) x1 = Math.Clamp(x0 - 1, low, high); var y1 = Probe(x1);
            for (var attempt = 0; attempt < 64; attempt++)
            {
                if (Math.Abs(y1) <= tolerance) return 1;
                var slope = (y1 - y0) / (x1 - x0); var next = double.IsFinite(slope) && Math.Abs(slope) > 1e-15 ? x1 - y1 / slope : x1 + Math.Max(1, Math.Abs(x1) * .1) * (attempt % 2 == 0 ? 1 : -1);
                next = Math.Clamp(next, low, high); if (!double.IsFinite(next) || next == x1) break;
                x0 = x1; y0 = y1; x1 = next; y1 = Probe(x1);
            }
            throw new DocumentOperationException("GOAL_SEEK_NO_SOLUTION", "Goal Seek did not converge within the input bounds and 64 iterations. No input changes were committed.");
        }
        return null;
    }
}
