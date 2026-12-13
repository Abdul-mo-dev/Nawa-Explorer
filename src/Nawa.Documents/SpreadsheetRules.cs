using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static int? ApplyRuleOperation(ArchivePackage package, string main, XDocument xml, string part, string operation, JsonObject args)
    {
        if (operation is "set_conditional_format" or "clear_conditional_format")
        {
            var range = Range(args.Required("range", 50)); var reference = ColumnName(range.C1) + range.R1 + ":" + ColumnName(range.C2) + range.R2;
            if (operation == "clear_conditional_format") { foreach (var conditional in xml.Root!.Elements(Sn + "conditionalFormatting").Where(c => c.Attribute("sqref")?.Value == reference || c.Attribute("sqref")?.Value == args.Text("range")).ToArray()) conditional.Remove(); package.SetXml(part, xml); return 1; }
            var op = args.Text("operator", "greaterThan"); var values = (args["values"] as JsonArray)?.Select(n => n?.ToString() ?? "").ToArray() ?? [args["value"]?.ToString() ?? "0"];
            if (!new[] { "equal", "notEqual", "greaterThan", "greaterThanOrEqual", "lessThan", "lessThanOrEqual", "between", "notBetween", "containsText" }.Contains(op)) throw new ArgumentException("Choose a supported numeric comparison or containsText conditional format.");
            if (op != "containsText" && (values.Length != (op is "between" or "notBetween" ? 2 : 1) || values.Any(v => !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n)))) throw new ArgumentException("Numeric conditional formatting needs one threshold, or two thresholds for between.");
            var styles = new SpreadsheetStyles(package, main); var style = styles.AddDifferential(args["format"] as JsonObject ?? new() { ["background"] = "#FFF2CC" }); styles.Save();
            var priority = xml.Descendants(Sn + "cfRule").Select(r => (int?)r.Attribute("priority") ?? 0).DefaultIfEmpty(0).Max() + 1;
            var rule = new XElement(Sn + "cfRule", new XAttribute("type", op == "containsText" ? "containsText" : "cellIs"), new XAttribute("dxfId", style), new XAttribute("priority", priority), new XAttribute("operator", op));
            if (args.Flag("stopIfTrue")) rule.SetAttributeValue("stopIfTrue", "1");
            if (op == "containsText") { var text = values[0]; rule.SetAttributeValue("text", text); rule.Add(new XElement(Sn + "formula", "NOT(ISERROR(SEARCH(\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"," + ColumnName(range.C1) + range.R1 + ")))")); }
            else foreach (var threshold in values) rule.Add(new XElement(Sn + "formula", threshold));
            var createdConditional = new XElement(Sn + "conditionalFormatting", new XAttribute("sqref", reference), rule); InsertWorksheetElement(xml, createdConditional); package.SetXml(part, xml); return 1;
        }
        if (operation is "set_data_validation" or "clear_data_validation")
        {
            var range = Range(args.Required("range", 50)); var reference = ColumnName(range.C1) + range.R1 + ":" + ColumnName(range.C2) + range.R2;
            var validations = xml.Root!.Element(Sn + "dataValidations");
            var overlap = validations?.Elements(Sn + "dataValidation").Where(v => (v.Attribute("sqref")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(r => Overlaps(Range(r, long.MaxValue), range))).ToArray() ?? [];
            if (overlap.Any(v => v.Attribute("sqref")?.Value != reference && v.Attribute("sqref")?.Value != args.Text("range"))) throw new ArgumentException("The range partially overlaps another validation rule. Select that rule's full range before replacing or clearing it.");
            foreach (var validation in overlap) validation.Remove();
            if (operation == "clear_data_validation") { if (validations is not null) { if (!validations.HasElements) validations.Remove(); else validations.SetAttributeValue("count", validations.Elements().Count()); } package.SetXml(part, xml); return overlap.Length; }
            var type = args.Text("type", "list"); if (type is not ("list" or "whole" or "decimal" or "textLength" or "date" or "time")) throw new ArgumentException("Choose list, whole, decimal, textLength, date, or time validation.");
            var rule = new XElement(Sn + "dataValidation", new XAttribute("type", type), new XAttribute("allowBlank", args.Flag("allowBlank", true) ? "1" : "0"), new XAttribute("showErrorMessage", "1"), new XAttribute("errorStyle", "stop"), new XAttribute("sqref", reference));
            if (type == "list")
            {
                var items = (args["values"] as JsonArray)?.Select(n => n?.ToString() ?? "").ToArray() ?? [];
                if (items.Length == 0 || items.Any(v => v.Contains(',') || v.Contains('"') || v.Contains('\n')) || string.Join(',', items).Length > 253) throw new ArgumentException("Provide a list of values without commas, quotes or newlines, up to 253 combined characters.");
                rule.Add(new XElement(Sn + "formula1", "\"" + string.Join(',', items) + "\""));
            }
            else
            {
                var op = args.Text("operator", "between"); if (!new[] { "equal", "notEqual", "greaterThan", "greaterThanOrEqual", "lessThan", "lessThanOrEqual", "between", "notBetween" }.Contains(op)) throw new ArgumentException("Choose a valid comparison operator.");
                var first = args.Number("first"); var second = args.Number("second"); rule.SetAttributeValue("operator", op); rule.Add(new XElement(Sn + "formula1", first.ToString("R", CultureInfo.InvariantCulture))); if (op is "between" or "notBetween") rule.Add(new XElement(Sn + "formula2", second.ToString("R", CultureInfo.InvariantCulture)));
            }
            if (args.Text("error").Length > 0) rule.SetAttributeValue("error", args.Required("error", 255));
            if (validations is null) { validations = new XElement(Sn + "dataValidations"); InsertWorksheetElement(xml, validations); }
            validations.Add(rule); validations.SetAttributeValue("count", validations.Elements().Count()); package.SetXml(part, xml); return 1;
        }
        return null;
    }
    private static bool NumericCondition(double value, string op, double first, double second) => op switch
    { "equal" => value == first, "notEqual" => value != first, "greaterThan" => value > first, "greaterThanOrEqual" => value >= first, "lessThan" => value < first, "lessThanOrEqual" => value <= first, "between" => value >= first && value <= second, "notBetween" => value < first || value > second, _ => false };
    private static JsonObject ConditionalStyle(XDocument sheet, string address, JsonNode? value, JsonObject normal, SpreadsheetStyles styles)
    {
        var point = ParseAddress(address); var rules = sheet.Root!.Elements(Sn + "conditionalFormatting").Where(cf => (cf.Attribute("sqref")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(range => { var r = Range(range, long.MaxValue); return point.Column >= r.C1 && point.Column <= r.C2 && point.Row >= r.R1 && point.Row <= r.R2; })).SelectMany(cf => cf.Elements(Sn + "cfRule")).OrderBy(r => (int?)r.Attribute("priority") ?? int.MaxValue);
        var applied = new List<XElement>();
        foreach (var rule in rules)
        {
            var type = rule.Attribute("type")?.Value; var matched = false;
            if (type == "containsText") matched = (value?.ToString() ?? "").Contains(rule.Attribute("text")?.Value ?? "", StringComparison.OrdinalIgnoreCase);
            else if (type == "cellIs" && double.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                var thresholds = rule.Elements(Sn + "formula").Select(f => double.TryParse(f.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN).ToArray();
                var op = rule.Attribute("operator")?.Value ?? "equal";
                if (thresholds.Length > 0 && thresholds.All(double.IsFinite) && (op is not ("between" or "notBetween") || thresholds.Length > 1)) matched = NumericCondition(number, op, thresholds[0], thresholds.Length > 1 ? thresholds[1] : 0);
            }
            if (!matched) continue;
            applied.Add(rule); if (IsTrue(rule.Attribute("stopIfTrue"))) break;
        }
        // Higher-priority rules win only the style properties they define. A matching
        // stopIfTrue rule prevents all lower-priority rules from contributing.
        foreach (var rule in applied.AsEnumerable().Reverse()) normal = styles.ConditionalStyle(normal, rule);
        return normal;
    }
    private static void ValidateEditedValues(ArchivePackage package, string main, XDocument workbook, string operation, JsonObject args, SpreadsheetCalculation.Result calculation)
    {
        if (operation is not ("set_cell" or "set_cells" or "fill_series" or "autofill_range" or "paste_cells" or "move_range" or "import_delimited" or "copy_range" or "goal_seek")) return;
        if (operation == "paste_cells" && args.Text("mode") == "formats") return;
        var id = operation == "copy_range" ? args.Text("destinationSheetId", args.Text("sheetId")) : args.Text("sheetId"); var sheet = Sheets(workbook).FirstOrDefault(s => s.Attribute("sheetId")?.Value == id || s.Attribute("name")?.Value == args.Text("sheet")); if (sheet is null) return;
        id = sheet.Attribute("sheetId")!.Value; var xml = package.Xml(SheetPart(package, main, sheet)); var rules = xml.Root?.Element(Sn + "dataValidations")?.Elements(Sn + "dataValidation").ToArray() ?? []; if (rules.Length == 0) return;
        IEnumerable<string> addresses;
        if (operation == "set_cell") addresses = [args.Text("address").ToUpperInvariant()];
        else if (operation is "set_cells" or "paste_cells") addresses = (args["cells"] as JsonArray)?.OfType<JsonObject>().Select(c => c.Text("address").ToUpperInvariant()) ?? [];
        else if (operation == "goal_seek") addresses = [args.Text("changingCell").ToUpperInvariant()];
        else if (operation is "fill_series" or "autofill_range") addresses = Addresses(Range(args.Text("range")));
        else if (operation is "copy_range" or "move_range") { var source = Range(args.Text(operation == "move_range" ? "sourceRange" : "range")); var start = ParseAddress(args.Text("address").ToUpperInvariant()); addresses = Addresses((start.Column, (int)start.Row, start.Column + source.C2 - source.C1, (int)start.Row + source.R2 - source.R1)); }
        else { var rows = SpreadsheetDelimited.Parse(args.Text("content"), args.Text("delimiter", ",")[0]); var start = ParseAddress(args.Text("address", "A1").ToUpperInvariant()); addresses = rows.SelectMany((fields, r) => fields.Select((_, c) => ColumnName(start.Column + c) + (start.Row + r))); }
        foreach (var address in addresses)
        {
            var point = ParseAddress(address); var result = calculation.Cells.GetValueOrDefault((id, address));
            foreach (var rule in rules)
            {
                if (!(rule.Attribute("sqref")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(r => { var b = Range(r, long.MaxValue); return point.Column >= b.C1 && point.Column <= b.C2 && point.Row >= b.R1 && point.Row <= b.R2; })) continue;
                if (result?.Error is not null) throw new DocumentOperationException("VALIDATION_UNAVAILABLE", "Cannot validate the formula result in " + address + ".");
                var value = result?.Value; var text = value?.ToString() ?? ""; if (text.Length == 0 && IsTrue(rule.Attribute("allowBlank"))) continue;
                var type = rule.Attribute("type")?.Value ?? "none"; var firstText = rule.Element(Sn + "formula1")?.Value ?? ""; var valid = type == "none";
                if (type == "list")
                {
                    if (!firstText.StartsWith('"') || !firstText.EndsWith('"')) throw new DocumentOperationException("VALIDATION_UNSUPPORTED", "This cell uses a formula-based list validation. Native entry currently supports literal lists; the imported rule was preserved.");
                    valid = firstText[1..^1].Split(',').Any(v => string.Equals(v, text, StringComparison.OrdinalIgnoreCase));
                }
                else if (type is "whole" or "decimal" or "textLength" or "date" or "time")
                {
                    if (!double.TryParse(firstText, NumberStyles.Float, CultureInfo.InvariantCulture, out var first) || !double.IsFinite(first)) throw new DocumentOperationException("VALIDATION_UNSUPPORTED", "This cell uses formula-based validation thresholds, which are preserved but not evaluated by native entry.");
                    var op = rule.Attribute("operator")?.Value ?? "between";
                    var secondIsNumber = double.TryParse(rule.Element(Sn + "formula2")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var second) && double.IsFinite(second);
                    if ((op is "between" or "notBetween") && !secondIsNumber) throw new DocumentOperationException("VALIDATION_UNSUPPORTED", "This cell uses an unavailable second validation threshold. The imported rule and the original cell value were preserved.");
                    var numeric = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number); if (type == "textLength") { number = text.Length; numeric = true; }
                    valid = numeric && (type != "whole" || number == Math.Truncate(number)) && NumericCondition(number, op, first, second);
                }
                else if (type != "none") throw new DocumentOperationException("VALIDATION_UNSUPPORTED", "The imported validation rule in " + address + " cannot be safely evaluated; the edit was not committed.");
                if (!valid) throw new DocumentOperationException("VALIDATION_FAILED", address + ": " + (rule.Attribute("error")?.Value ?? "The value does not satisfy this cell's validation rule."));
            }
        }
    }
}
