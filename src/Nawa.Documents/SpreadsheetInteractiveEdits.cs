using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    // One engine operation is one undo transaction, including styles and every
    // destination cell. Clipboard input never partially mutates the live package.
    private static int? ApplyInteractiveOperation(ArchivePackage package, string main, XDocument workbook, XElement selected, XDocument xml, string part, string operation, JsonObject args)
    {
        if (operation is "set_chart_bounds" or "set_slicer_bounds") return SetWorksheetObjectBounds(package, part, xml, operation, args);
        if (operation == "move_range") return MoveClipboardRange(package, main, workbook, selected, xml, part, args);
        if (operation == "paste_cells")
        {
            var edits = (args["cells"] as JsonArray ?? throw new ArgumentException("Provide clipboard cells.")).OfType<JsonObject>().ToArray();
            if (edits.Length is < 1 or > 10000) throw new ArgumentException("Paste between 1 and 10000 cells.");
            var mode = args.Text("mode", "all"); if (mode is not ("all" or "values" or "formulas" or "formats")) throw new ArgumentException("Choose all, values, formulas, or formats.");
            var addresses = edits.Select(e => e.Required("address", 20).ToUpperInvariant()).ToArray();
            if (addresses.Distinct(StringComparer.OrdinalIgnoreCase).Count() != addresses.Length) throw new ArgumentException("Each destination cell must occur once.");
            foreach (var address in addresses) ParseAddress(address);
            GuardPivotOutput(package, part, addresses);
            var written = addresses.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var merges = xml.Root!.Element(Sn + "mergeCells");
            foreach (var merge in merges?.Elements().ToArray() ?? [])
            {
                var members = Addresses(Range(merge.Attribute("ref")!.Value)).ToArray();
                if (!members.Any(written.Contains)) continue;
                if (!members.All(written.Contains)) throw new ArgumentException("The clipboard must cover the entire merged destination cell.");
                if (mode == "all") merge.Remove();
            }
            var styles = new SpreadsheetStyles(package, main); var styleCache = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var edit in edits)
            {
                var address = edit.Required("address", 20).ToUpperInvariant();
                if (args.Flag("skipBlanks") && string.IsNullOrEmpty(edit["value"]?.ToString()) && string.IsNullOrEmpty(edit.Text("formula"))) continue;
                if (mode != "formats")
                {
                    var value = new JsonObject { ["address"] = address };
                    if (mode != "values" && !string.IsNullOrEmpty(edit.Text("formula")))
                    {
                        var expression = edit.Required("formula", 8192);
                        if (!string.IsNullOrEmpty(edit.Text("sourceAddress")))
                        {
                            var from = ParseAddress(edit.Text("sourceAddress").ToUpperInvariant()); var to = ParseAddress(address);
                            expression = SpreadsheetReferences.Copy(expression, to.Column - from.Column, (int)to.Row - (int)from.Row);
                        }
                        value["formula"] = expression;
                    }
                    else value["value"] = edit["value"]?.DeepClone();
                    SetCell(xml, value);
                }
                if (mode is "all" or "formats" && edit["format"] is JsonObject format)
                {
                    var cell = EnsureCell(xml, address); var old = 0; var key = format.ToJsonString();
                    if (!styleCache.TryGetValue(key, out var style)) styleCache[key] = style = styles.Apply(old, format);
                    cell.SetAttributeValue("s", style);
                }
            }
            if (mode == "all") foreach (var reference in (args["mergedCells"] as JsonArray ?? []).Select(n => n?.ToString() ?? ""))
            {
                var mergedRange = Range(reference, 10000); var members = Addresses(mergedRange).ToArray();
                if (!members.All(written.Contains)) throw new ArgumentException("A pasted merged range extends beyond its clipboard cells.");
                if (merges?.Elements().Any(m => Overlaps(mergedRange, Range(m.Attribute("ref")!.Value))) == true) throw new ArgumentException("Pasted merged ranges overlap.");
                if (members.Skip(1).Any(address => xml.Descendants(Sn + "c").Any(c => c.Attribute("r")?.Value == address && (c.Element(Sn + "v") is not null || c.Element(Sn + "f") is not null || c.Element(Sn + "is") is not null)))) throw new ArgumentException("Only the first cell of a merged range may contain data.");
                if (merges is null) { merges = new XElement(Sn + "mergeCells"); InsertWorksheetElement(xml, merges); }
                merges.Add(new XElement(Sn + "mergeCell", new XAttribute("ref", reference)));
            }
            if (merges is not null) { if (!merges.HasElements) merges.Remove(); else merges.SetAttributeValue("count", merges.Elements().Count()); }
            styles.Save(); package.SetXml(part, xml); return edits.Length;
        }
        if (operation == "autofill_range")
        {
            var source = Range(args.Required("sourceRange", 50), 10000); var destination = Range(args.Required("range", 50), 10000);
            if (source.C1 < destination.C1 || source.C2 > destination.C2 || source.R1 < destination.R1 || source.R2 > destination.R2) throw new ArgumentException("The fill range must include the source cells.");
            var vertical = source.C1 == destination.C1 && source.C2 == destination.C2;
            var horizontal = source.R1 == destination.R1 && source.R2 == destination.R2;
            if (!vertical && !horizontal) throw new ArgumentException("Fill down/up or right/left along one axis.");
            var mode = args.Text("mode", "auto"); if (mode is not ("auto" or "copy" or "series")) throw new ArgumentException("Choose auto, copy, or series.");
            GuardPivotOutput(package, part, Addresses(destination));
            if (xml.Descendants(Sn + "mergeCell").Any(m => Overlaps(destination, Range(m.Attribute("ref")!.Value)))) throw new ArgumentException("Unmerge the fill range before dragging its fill handle.");
            var snapshot = xml.Descendants(Sn + "c").ToDictionary(c => c.Attribute("r")!.Value, c => new XElement(c), StringComparer.OrdinalIgnoreCase);
            var calculation = SpreadsheetCalculation.Evaluate(package, main, workbook); var sheetId = selected.Attribute("sheetId")!.Value;
            var count = vertical ? source.R2 - source.R1 + 1 : source.C2 - source.C1 + 1;
            var sourceStyles = new SpreadsheetStyles(package, main);
            var lanes = new Dictionary<int, (JsonNode?[] Values, bool Formulas, double?[] Numbers, Match[] Text)>();
            static int Mod(int value, int divisor) => (value % divisor + divisor) % divisor;
            var changed = 0;
            foreach (var address in Addresses(destination))
            {
                var at = ParseAddress(address); var row = (int)at.Row; var col = at.Column;
                if (row >= source.R1 && row <= source.R2 && col >= source.C1 && col <= source.C2) continue;
                var index = vertical ? row - source.R1 : col - source.C1; var offset = Mod(index, count);
                var original = ColumnName(vertical ? col : source.C1 + offset) + (vertical ? source.R1 + offset : row);
                snapshot.TryGetValue(original, out var sourceCell);
                // SetCell performs array-formula protection before replacing the
                // XML snapshot. Rich strings, styles and metadata then copy intact.
                SetCell(xml, new() { ["address"] = address, ["value"] = null });
                var target = EnsureCell(xml, address);
                if (sourceCell is null) { target.Remove(); changed++; continue; }
                var copy = new XElement(sourceCell); copy.SetAttributeValue("r", address);
                var laneKey = vertical ? col : row;
                if (!lanes.TryGetValue(laneKey, out var lane))
                {
                    var laneAddresses = Enumerable.Range(0, count).Select(i => ColumnName(vertical ? col : source.C1 + i) + (vertical ? source.R1 + i : row)).ToArray();
                    var laneValues = laneAddresses.Select(a => calculation.Cells.GetValueOrDefault((sheetId, a))?.Value).ToArray();
                    var laneFormulas = laneAddresses.Any(a => snapshot.GetValueOrDefault(a)?.Element(Sn + "f") is not null);
                    var laneNumbers = laneValues.Select(v => double.TryParse(v?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? (double?)n : null).ToArray();
                    var laneText = mode != "copy" && !laneFormulas && laneValues.All(v => v is JsonValue j && j.TryGetValue<string>(out _)) ? laneValues.Select(v => Regex.Match(v!.GetValue<string>(), @"^(.*?)([0-9]+)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).ToArray() : [];
                    lanes[laneKey] = lane = (laneValues, laneFormulas, laneNumbers, laneText);
                }
                var numbers = lane.Numbers; var series = mode != "copy" && !lane.Formulas;
                var dateSeries = new ExcelNumberFormat.NumberFormat(sourceStyles.NumberFormat((int?)sourceCell.Attribute("s") ?? 0)).IsDateTimeFormat;
                if (series && (count > 1 || mode == "series" || dateSeries) && numbers.All(n => n.HasValue))
                {
                    var start = numbers[0]!.Value; var step = count > 1 ? numbers[1]!.Value - start : 1;
                    if (numbers.Select((n, i) => Math.Abs(n!.Value - (start + i * step))).All(delta => delta < 1e-9))
                    {
                        var value = start + index * step; if (!double.IsFinite(value)) throw new ArgumentException("The series exceeds finite numeric values.");
                        SetCell(xml, new() { ["address"] = address, ["value"] = value }); EnsureCell(xml, address).SetAttributeValue("s", sourceCell.Attribute("s")?.Value); changed++; continue;
                    }
                }
                if (series && lane.Text.Length > 0)
                {
                    var matches = lane.Text;
                    if (matches.All(m => m.Success && m.Groups[1].Value == matches[0].Groups[1].Value) && matches.All(m => long.TryParse(m.Groups[2].Value, out _)))
                    {
                        var start = long.Parse(matches[0].Groups[2].Value, CultureInfo.InvariantCulture); var step = count > 1 ? long.Parse(matches[1].Groups[2].Value, CultureInfo.InvariantCulture) - start : 1;
                        if (matches.Select((m, i) => long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) == checked(start + i * step)).All(b => b))
                        {
                            var next = checked(start + index * step); var digits = matches[0].Groups[2].Value;
                            var text = matches[0].Groups[1].Value + next.ToString(digits.Length > 1 && digits[0] == '0' ? "D" + digits.Length : "D", CultureInfo.InvariantCulture);
                            SetCell(xml, new() { ["address"] = address, ["value"] = text }); EnsureCell(xml, address).SetAttributeValue("s", sourceCell.Attribute("s")?.Value); changed++; continue;
                        }
                    }
                }
                if (copy.Element(Sn + "f") is { } formula)
                {
                    if (formula.Attribute("t") is not null) throw new DocumentOperationException("UNSUPPORTED_FORMULA", "Fill ordinary formulas; array and data-table formulas must be edited as a whole.");
                    var from = ParseAddress(original); formula.Value = SpreadsheetReferences.Copy(formula.Value, col - from.Column, row - (int)from.Row);
                }
                target.ReplaceWith(copy); changed++;
            }
            package.SetXml(part, xml); return changed;
        }
        return null;
    }

    private static JsonArray ReadValidationRules(XDocument xml) => new(xml.Descendants(Sn + "dataValidation").Select(rule => (JsonNode)new JsonObject
    {
        ["range"] = rule.Attribute("sqref")?.Value, ["type"] = rule.Attribute("type")?.Value,
        ["formula1"] = rule.Element(Sn + "formula1")?.Value, ["formula2"] = rule.Element(Sn + "formula2")?.Value,
        ["operator"] = rule.Attribute("operator")?.Value, ["allowBlank"] = IsTrue(rule.Attribute("allowBlank")),
        ["showDropDown"] = !IsTrue(rule.Attribute("showDropDown")), ["prompt"] = rule.Attribute("prompt")?.Value,
        ["error"] = rule.Attribute("error")?.Value
    }).ToArray());
}
