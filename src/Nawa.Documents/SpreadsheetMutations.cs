using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static readonly XNamespace Nawa = "urn:nawa:spreadsheet:1";
    private static (int C1, int R1, int C2, int R2) Range(string range, long maximum = 100_000)
    {
        var ends = range.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant().Split(':'); if (ends.Length is < 1 or > 2) throw new ArgumentException("Use a rectangular A1 range.");
        var first = ParseAddress(ends[0]); var last = ParseAddress(ends[^1]);
        if (first.Column > last.Column || first.Row > last.Row || (long)(last.Column - first.Column + 1) * (last.Row - first.Row + 1) > maximum) throw new ArgumentException($"Choose an ordered range containing at most {maximum} cells.");
        return (first.Column, (int)first.Row, last.Column, (int)last.Row);
    }
    private static IEnumerable<string> Addresses((int C1, int R1, int C2, int R2) range)
    { for (var r = range.R1; r <= range.R2; r++) for (var c = range.C1; c <= range.C2; c++) yield return ColumnName(c) + r.ToString(CultureInfo.InvariantCulture); }
    private static string SheetPart(ArchivePackage package, string main, XElement sheet) => package.RelatedPart(main, (string?)sheet.Attribute(R + "id") ?? "");
    private static void EditableWorksheet(XDocument xml)
    {
        if (xml.Root?.Name != Sn + "worksheet") throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This is not an ordinary worksheet.");
        if (xml.Root.Element(Sn + "sheetProtection") is not null) throw new DocumentOperationException("PROTECTED_DOCUMENT", "Unprotect this sheet before editing it.");
    }
    private static void NormalizeSharedFormulas(XDocument xml)
    {
        var masters = xml.Descendants(Sn + "f").Where(x => x.Attribute("t")?.Value == "shared" && x.Value.Length > 0).ToDictionary(x => x.Attribute("si")?.Value ?? "", x => (Formula: x.Value, Address: x.Parent!.Attribute("r")!.Value));
        foreach (var formula in xml.Descendants(Sn + "f").Where(x => x.Attribute("t")?.Value == "shared").ToArray())
        {
            if (!masters.TryGetValue(formula.Attribute("si")?.Value ?? "", out var master)) throw new DocumentOperationException("INVALID_FORMULA", "A shared formula has no master cell.");
            var origin = ParseAddress(master.Address); var target = ParseAddress(formula.Parent!.Attribute("r")!.Value);
            formula.Value = SpreadsheetReferences.Copy(master.Formula, target.Column - origin.Column, (int)target.Row - (int)origin.Row); formula.RemoveAttributes();
        }
    }
    private static int ApplyExtended(ArchivePackage package, string main, XDocument workbook, string operation, JsonObject args, Func<XElement> selected)
    {
        if (operation is "delete_sheet" or "move_sheet" or "set_sheet_visibility")
        {
            RequireStructureEdit(workbook); var list = Sheets(workbook).ToList(); var sheet = selected();
            if (operation == "set_sheet_visibility")
            {
                var state = args.Text("state", "visible"); if (state is not ("visible" or "hidden")) throw new ArgumentException("Choose visible or hidden.");
                if (state != "visible" && list.Count(x => x.Attribute("state")?.Value is null or "visible") <= 1 && sheet.Attribute("state")?.Value is null or "visible") throw new ArgumentException("Keep at least one worksheet visible.");
                sheet.SetAttributeValue("state", state); return 1;
            }
            var oldIndex = list.IndexOf(sheet);
            if (operation == "delete_sheet")
            {
                if (list.Count <= 1 || list.Count(x => x.Attribute("state")?.Value is null or "visible") <= 1 && sheet.Attribute("state")?.Value is null or "visible") throw new ArgumentException("Keep at least one visible worksheet.");
                if (ReadSlicers(package, main, workbook, SheetPart(package, main, sheet)).Count > 0 || WorkbookSlicerCaches(package, main).Any(c => c.Xml.Descendants(X14 + "pivotTable").Any(p => p.Attribute("tabId")?.Value == sheet.Attribute("sheetId")?.Value))) throw new DocumentOperationException("SLICER_CONTROL", "Delete connected slicer controls before deleting their worksheet or bound pivot worksheet.");
                var name = (string?)sheet.Attribute("name") ?? "";
                foreach (var sourceUser in list.Where(s => s != sheet)) foreach (var (_, pivot) in PivotParts(package, SheetPart(package, main, sourceUser)))
                {
                    var cacheId = pivot.Root?.Attribute("cacheId")?.Value; var cache = workbook.Descendants(Sn + "pivotCache").FirstOrDefault(c => c.Attribute("cacheId")?.Value == cacheId);
                    if (cache?.Attribute(R + "id")?.Value is { } cacheRid && package.Xml(package.RelatedPart(main, cacheRid)).Descendants(Sn + "worksheetSource").Any(s => string.Equals(s.Attribute("sheet")?.Value, name, StringComparison.OrdinalIgnoreCase))) throw new DocumentOperationException("PIVOT_SOURCE", "Another sheet has a pivot using this worksheet. Delete or move that pivot before deleting its source sheet.");
                }
                foreach (var pivot in PivotParts(package, SheetPart(package, main, sheet)).ToArray()) RemovePivot(package, main, workbook, SheetPart(package, main, sheet), pivot.Part, false);
                RewriteWorkbookReferences(package, main, workbook, name, (formula, context) => SpreadsheetReferences.RenameSheet(formula, name, null));
                var part = SheetPart(package, main, sheet); var rid = sheet.Attribute(R + "id")?.Value; sheet.Remove();
                var rels = package.Xml(ArchivePackage.RelationshipsPart(main)); rels.Root!.Elements().Where(x => (string?)x.Attribute("Id") == rid).Remove(); package.SetXml(ArchivePackage.RelationshipsPart(main), rels);
                package.Remove(part); package.Remove(ArchivePackage.RelationshipsPart(part));
                var contentTypes = package.Xml("[Content_Types].xml"); contentTypes.Root!.Elements().Where(x => (string?)x.Attribute("PartName") == "/" + part).Remove(); package.SetXml("[Content_Types].xml", contentTypes);
                foreach (var definition in workbook.Descendants(Sn + "definedName").Where(x => (int?)x.Attribute("localSheetId") == oldIndex).ToArray()) definition.Remove();
                RemapSheetIndexes(workbook, list, Sheets(workbook).ToList()); return 1;
            }
            var index = args.Int("index", -1); if (index < 0 || index >= list.Count) throw new ArgumentException("Sheet position is outside the workbook.");
            if (index == oldIndex) return 0;
            sheet.Remove(); var other = Sheets(workbook).ToArray(); if (index >= other.Length) workbook.Root!.Element(Sn + "sheets")!.Add(sheet); else other[index].AddBeforeSelf(sheet);
            RemapSheetIndexes(workbook, list, Sheets(workbook).ToList()); return 1;
        }
        var selectedSheet = selected(); var sheetName = selectedSheet.Attribute("name")!.Value; var partName = SheetPart(package, main, selectedSheet); var xml = package.Xml(partName); EditableWorksheet(xml); NormalizeSharedFormulas(xml);
        if (operation is "insert_rows" or "delete_rows" or "insert_columns" or "delete_columns")
        {
            var rows = operation.EndsWith("rows", StringComparison.Ordinal); var deleting = operation.StartsWith("delete", StringComparison.Ordinal); var at = args.Int("index"); var count = args.Int("count", 1); var limit = rows ? 1048576 : 16384;
            if (at < 1 || count < 1 || count > 10000 || at > limit || at + (long)count - 1 > limit) throw new ArgumentException("Choose a valid one-based insertion/deletion index and a count of 1–10000.");
            GuardArrayStructure(xml, rows, at, count, deleting);
            GuardStructuralObjects(package, main, workbook, sheetName, partName, rows, at, count, deleting);
            ShiftWorksheetMetadata(xml, rows, at, count, deleting);
            foreach (var cell in xml.Descendants(Sn + "c").ToArray())
            {
                var address = cell.Attribute("r")?.Value ?? "A1"; var moved = SpreadsheetReferences.ShiftRange(address, rows, at, count, deleting);
                if (moved == "#REF!") cell.Remove(); else cell.SetAttributeValue("r", moved);
            }
            if (rows)
            {
                foreach (var row in xml.Descendants(Sn + "row").ToArray())
                {
                    var index = (int?)row.Attribute("r") ?? 1; var shift = SpreadsheetReferences.ShiftInterval(index, index, at, count, deleting);
                    if (shift is null) row.Remove(); else { if (shift.Value.First > 1048576) throw new ArgumentException("Rows would move beyond the worksheet boundary."); row.SetAttributeValue("r", shift.Value.First); row.Attribute("spans")?.Remove(); }
                }
            }
            else foreach (var col in xml.Descendants(Sn + "col").ToArray())
            {
                var shift = SpreadsheetReferences.ShiftInterval((int?)col.Attribute("min") ?? 1, (int?)col.Attribute("max") ?? 1, at, count, deleting);
                if (shift is null) col.Remove(); else { if (shift.Value.Last > 16384) throw new ArgumentException("Columns would move beyond the worksheet boundary."); col.SetAttributeValue("min", shift.Value.First); col.SetAttributeValue("max", shift.Value.Last); }
            }
            foreach (var attribute in xml.Descendants().Attributes().Where(x => x.Name.LocalName is "ref" or "sqref" or "topLeftCell").ToArray())
            {
                var values = attribute.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(value => SpreadsheetReferences.ShiftRange(value, rows, at, count, deleting)).Where(value => value != "#REF!").ToArray();
                if (values.Length == 0) { if (attribute.Parent?.Name.LocalName is "mergeCell" or "hyperlink" or "dataValidation" or "conditionalFormatting" or "autoFilter") attribute.Parent.Remove(); else attribute.Remove(); }
                else attribute.Value = string.Join(' ', values);
            }
            xml.Root!.Element(Sn + "dimension")?.Remove(); FixCounts(xml); package.SetXml(partName, xml);
            RewriteWorkbookReferences(package, main, workbook, sheetName, (formula, context) => SpreadsheetReferences.Shift(formula, context, sheetName, rows, at, count, deleting));
            ShiftRelatedRanges(package, partName, rows, at, count, deleting);
            ShiftPivotReferences(package, main, workbook, sheetName, selectedSheet.Attribute("sheetId")!.Value, rows, at, count, deleting); return count;
        }
        if (operation is "format_cells" or "clear_cells")
        {
            var range = Range(args.Required("range", 50)); var styles = new SpreadsheetStyles(package, main); var mapped = new Dictionary<int, int>(); var format = args["format"] as JsonObject ?? new(); var changed = 0;
            if (operation == "clear_cells") GuardPivotOutput(package, partName, Addresses(range));
            foreach (var address in Addresses(range))
            {
                if (operation == "clear_cells") { SetCell(xml, new() { ["address"] = address, ["value"] = null }); if (args.Flag("clearFormatting")) xml.Descendants(Sn + "c").First(x => (string?)x.Attribute("r") == address).Attribute("s")?.Remove(); }
                else
                {
                    var cell = EnsureCell(xml, address); var old = (int?)cell.Attribute("s") ?? 0;
                    if (!mapped.TryGetValue(old, out var style)) { style = styles.Apply(old, format); mapped[old] = style; }
                    cell.SetAttributeValue("s", style);
                }
                changed++;
            }
            if (operation == "format_cells") styles.Save(); package.SetXml(partName, xml); return changed;
        }
        if (operation is "merge_cells" or "unmerge_cells")
        {
            var range = Range(args.Required("range", 50)); var reference = ColumnName(range.C1) + range.R1 + ":" + ColumnName(range.C2) + range.R2;
            GuardPivotOutput(package, partName, Addresses(range));
            var merges = xml.Root!.Element(Sn + "mergeCells");
            if (operation == "unmerge_cells") merges?.Elements(Sn + "mergeCell").Where(x => Overlaps(Range((string?)x.Attribute("ref") ?? "A1"), range)).Remove();
            else
            {
                if (range.C1 == range.C2 && range.R1 == range.R2) return 0;
                if (merges?.Elements().Any(x => Overlaps(Range((string?)x.Attribute("ref") ?? "A1"), range)) == true) throw new ArgumentException("The selection overlaps an existing merged range.");
                foreach (var address in Addresses(range).Skip(1))
                    if (xml.Descendants(Sn + "c").Any(x => (string?)x.Attribute("r") == address && (x.Element(Sn + "v") is not null || x.Element(Sn + "f") is not null || x.Element(Sn + "is") is not null))) throw new ArgumentException("Only the top-left cell may contain content when merging; clear or move the other values first.");
                if (merges is null) { merges = new XElement(Sn + "mergeCells"); InsertWorksheetElement(xml, merges); }
                merges.Add(new XElement(Sn + "mergeCell", new XAttribute("ref", reference)));
            }
            if (merges is not null) { if (!merges.HasElements) merges.Remove(); else merges.SetAttributeValue("count", merges.Elements().Count()); }
            package.SetXml(partName, xml); return 1;
        }
        if (operation == "freeze_panes")
        {
            var rowCount = args.Int("rows"); var columnCount = args.Int("columns"); if (rowCount is < 0 or > 1048575 || columnCount is < 0 or > 16383) throw new ArgumentException("Freeze counts are outside the worksheet.");
            var views = xml.Root!.Element(Sn + "sheetViews"); if (views is null) { views = new XElement(Sn + "sheetViews", new XElement(Sn + "sheetView", new XAttribute("workbookViewId", 0))); InsertWorksheetElement(xml, views); }
            var view = views.Elements(Sn + "sheetView").First(); view.Element(Sn + "pane")?.Remove();
            if (rowCount > 0 || columnCount > 0) view.AddFirst(new XElement(Sn + "pane", new XAttribute("xSplit", columnCount), new XAttribute("ySplit", rowCount), new XAttribute("topLeftCell", ColumnName(columnCount + 1) + (rowCount + 1)), new XAttribute("activePane", rowCount > 0 && columnCount > 0 ? "bottomRight" : rowCount > 0 ? "bottomLeft" : "topRight"), new XAttribute("state", "frozen")));
            package.SetXml(partName, xml); return 1;
        }
        if (operation is "set_row_height" or "set_column_width")
        {
            var index = args.Int("index"); var count = args.Int("count", 1); if (count is < 1 or > 10000) throw new ArgumentException("Choose 1–10000 rows or columns.");
            if (operation == "set_row_height")
            {
                var height = args.Number("height"); if (index < 1 || index + (long)count - 1 > 1048576 || height is < 0 or > 409) throw new ArgumentException("Row height must be 0–409 points at a valid row.");
                for (var r = index; r < index + count; r++) { var row = EnsureRow(xml, r); row.SetAttributeValue("ht", height); row.SetAttributeValue("customHeight", "1"); row.SetAttributeValue("hidden", height == 0 ? "1" : "0"); }
            }
            else
            {
                var width = args.Number("width"); if (index < 1 || index + (long)count - 1 > 16384 || width is < 0 or > 255) throw new ArgumentException("Column width must be 0–255 characters at a valid column.");
                var columns = xml.Root!.Element(Sn + "cols"); if (columns is null) { columns = new XElement(Sn + "cols"); InsertWorksheetElement(xml, columns); }
                var all = new Dictionary<int, XElement>();
                foreach (var col in columns.Elements(Sn + "col")) for (var c = (int?)col.Attribute("min") ?? 1; c <= ((int?)col.Attribute("max") ?? 1); c++) { var copy = new XElement(col); copy.SetAttributeValue("min", c); copy.SetAttributeValue("max", c); all[c] = copy; }
                for (var c = index; c < index + count; c++) { var value = all.GetValueOrDefault(c) ?? new XElement(Sn + "col", new XAttribute("min", c), new XAttribute("max", c)); value.SetAttributeValue("width", width); value.SetAttributeValue("customWidth", "1"); value.SetAttributeValue("hidden", width == 0 ? "1" : "0"); all[c] = value; }
                columns.ReplaceNodes(all.OrderBy(x => x.Key).Select(x => x.Value));
            }
            package.SetXml(partName, xml); return count;
        }
        if (operation == "sort_range")
        {
            var range = Range(args.Required("range", 50)); var column = args.Int("column", 1); if (column < 1 || range.C1 + column - 1 > range.C2) throw new ArgumentException("Sort column is one-based within the selected range.");
            GuardPivotOutput(package, partName, Addresses(range));
            if (xml.Descendants(Sn + "mergeCell").Any(x => Overlaps(Range((string?)x.Attribute("ref") ?? "A1"), range))) throw new ArgumentException("Unmerge the selected cells before sorting.");
            if (xml.Descendants(Sn + "f").Any(x => x.Attribute("t") is not null)) throw new DocumentOperationException("UNSUPPORTED_FORMULA", "Sorting across array/data-table formulas is refused.");
            var sheetId = selectedSheet.Attribute("sheetId")!.Value; var calculated = SpreadsheetCalculation.Evaluate(package, main, workbook);
            var map = xml.Descendants(Sn + "c").ToDictionary(x => x.Attribute("r")!.Value, x => new XElement(x)); var start = range.R1 + (args.Flag("headers", true) ? 1 : 0);
            var order = Enumerable.Range(start, Math.Max(0, range.R2 - start + 1)).Select((row, stable) => new { Row = row, Stable = stable, Value = calculated.Cells.GetValueOrDefault((sheetId, ColumnName(range.C1 + column - 1) + row))?.Value }).ToArray();
            Array.Sort(order, (a, b) => { var compared = CompareValues(a.Value, b.Value); return compared == 0 ? a.Stable.CompareTo(b.Stable) : args.Flag("descending") && a.Value is not null && b.Value is not null ? -compared : compared; });
            for (var i = 0; i < order.Length; i++) for (var c = range.C1; c <= range.C2; c++)
            {
                var target = ColumnName(c) + (start + i); xml.Descendants(Sn + "c").FirstOrDefault(x => x.Attribute("r")?.Value == target)?.Remove();
                if (!map.TryGetValue(ColumnName(c) + order[i].Row, out var cell)) continue;
                cell = new XElement(cell); cell.SetAttributeValue("r", target); if (cell.Element(Sn + "f") is { } formula) formula.Value = SpreadsheetReferences.Copy(formula.Value, 0, start + i - order[i].Row);
                PutCell(xml, cell);
            }
            package.SetXml(partName, xml); return order.Length;
        }
        if (operation is "set_filter" or "clear_filter")
        {
            RestoreFilterHiddenRows(xml); xml.Root!.Element(Sn + "autoFilter")?.Remove();
            if (operation == "clear_filter") { package.SetXml(partName, xml); return 1; }
            var range = Range(args.Required("range", 50)); var column = args.Int("column", 1); if (column < 1 || range.C1 + column - 1 > range.C2) throw new ArgumentException("Filter column is one-based within the range.");
            var op = args.Text("operator", "eq"); var value = args["value"]?.DeepClone(); var choices = args["values"] as JsonArray;
            if (!new[] { "eq", "ne", "gt", "gte", "lt", "lte", "contains", "startsWith", "endsWith", "blank", "notblank", "in" }.Contains(op)) throw new ArgumentException("Unsupported filter operator.");
            var filter = new XElement(Sn + "autoFilter", new XAttribute("ref", args.Text("range"))); var field = new XElement(Sn + "filterColumn", new XAttribute("colId", column - 1)); filter.Add(field);
            if (op is "eq" or "in" or "blank") field.Add(new XElement(Sn + "filters", op == "blank" ? new XAttribute("blank", "1") : null, (op == "in" ? choices?.Select(x => x?.ToString() ?? "") ?? [] : new[] { value?.ToString() ?? "" }).Where(x => x.Length > 0).Select(x => new XElement(Sn + "filter", new XAttribute("val", x)))));
            else { var text = value?.ToString() ?? ""; if (op == "contains") text = "*" + EscapeWildcard(text) + "*"; if (op == "startsWith") text = EscapeWildcard(text) + "*"; if (op == "endsWith") text = "*" + EscapeWildcard(text); field.Add(new XElement(Sn + "customFilters", new XElement(Sn + "customFilter", new XAttribute("operator", op switch { "ne" or "notblank" => "notEqual", "gt" => "greaterThan", "gte" => "greaterThanOrEqual", "lt" => "lessThan", "lte" => "lessThanOrEqual", _ => "equal" }), new XAttribute("val", text)))); }
            InsertWorksheetElement(xml, filter);
            var calculated = SpreadsheetCalculation.Evaluate(package, main, workbook); var id = selectedSheet.Attribute("sheetId")!.Value; var hidden = new List<int>();
            for (var row = range.R1 + 1; row <= range.R2; row++)
            {
                var cellValue = calculated.Cells.GetValueOrDefault((id, ColumnName(range.C1 + column - 1) + row))?.Value;
                if (Matches(cellValue, op, value, choices)) continue;
                var element = EnsureRow(xml, row); if (!IsTrue(element.Attribute("hidden"))) { hidden.Add(row); element.SetAttributeValue("hidden", "1"); }
            }
            var extensions = xml.Root.Element(Sn + "extLst"); if (extensions is null) { extensions = new XElement(Sn + "extLst"); xml.Root.Add(extensions); }
            extensions.Add(new XElement(Sn + "ext", new XAttribute("uri", "{7CB6C27F-CAAA-4B83-8C1D-BD95CB011DC9}"), new XElement(Nawa + "filterRows", string.Join(' ', hidden))));
            package.SetXml(partName, xml); return hidden.Count;
        }
        if (operation == "import_delimited")
        {
            var text = args.Required("content", 16 * 1024 * 1024); var delimiter = args.Text("delimiter", ","); if (delimiter is not ("," or "\t" or ";")) throw new ArgumentException("Choose comma, tab, or semicolon as delimiter.");
            var rows = SpreadsheetDelimited.Parse(text, delimiter[0]); var origin = ParseAddress(args.Text("address", "A1").ToUpperInvariant()); var changed = 0;
            GuardPivotOutput(package, partName, rows.SelectMany((fields, row) => fields.Select((_, column) => ColumnName(origin.Column + column) + (origin.Row + row))));
            foreach (var (fields, row) in rows.Select((fields, row) => (fields, row))) foreach (var (field, column) in fields.Select((field, column) => (field, column)))
            {
                var address = ColumnName(origin.Column + column) + (origin.Row + row); ParseAddress(address);
                var existing = xml.Descendants(Sn + "c").FirstOrDefault(x => x.Attribute("r")?.Value == address);
                if (!args.Flag("overwrite") && existing is not null && (existing.Element(Sn + "v") is not null || existing.Element(Sn + "is") is not null || existing.Element(Sn + "f") is not null)) throw new ArgumentException("The import destination contains data. Review the range and explicitly allow overwrite.");
                SetCell(xml, new() { ["address"] = address, ["value"] = SpreadsheetDelimited.Typed(field, args.Flag("inferTypes", true)) }); changed++;
            }
            package.SetXml(partName, xml); return changed;
        }
        if (operation == "create_pivot") { package.SetXml(partName, xml); CreatePivot(package, main, workbook, selectedSheet, args); return 1; }
        if (operation == "refresh_pivot")
        {
            var id = args.Required("pivotId", 1024); var pivot = PivotParts(package, partName).FirstOrDefault(p => p.Part == id);
            var metadata = pivot.Xml?.Descendants(Nawa + "pivot").FirstOrDefault() ?? throw new DocumentOperationException("PIVOT_LAYOUT", "This pivot uses an imported layout. Create a native pivot from its source to enable native refresh; the imported pivot is preserved.");
            var configuration = JsonNode.Parse(metadata.Value) as JsonObject ?? throw new InvalidDataException("Invalid pivot configuration.");
            var source = Sheets(workbook).FirstOrDefault(s => s.Attribute("sheetId")?.Value == configuration.Text("sheetId")) ?? throw new ArgumentException("The pivot source sheet is missing.");
            CreatePivot(package, main, workbook, source, configuration, id); return 1;
        }
        if (operation == "delete_pivot") { RemovePivot(package, main, workbook, partName, args.Required("pivotId", 1024), args.Flag("clearOutput", true)); return 1; }
        if (operation == "create_chart") { package.SetXml(partName, xml); SpreadsheetCharts.Create(package, main, workbook, selectedSheet, args); return 1; }
        if (operation == "delete_chart") { SpreadsheetCharts.Delete(package, partName, args.Required("chartId", 1024)); return 1; }
        if (ApplySlicerOperation(package, main, workbook, selectedSheet, xml, partName, operation, args) is { } slicerChanges) return slicerChanges;
        if (ApplyImageOperation(package, main, workbook, selectedSheet, xml, partName, operation, args) is { } imageChanges) return imageChanges;
        if (ApplyInteractiveOperation(package, main, workbook, selectedSheet, xml, partName, operation, args) is { } interactiveChanges) return interactiveChanges;
        if (ApplyDataOperation(package, main, workbook, selectedSheet, xml, partName, operation, args) is { } dataChanges) return dataChanges;
        if (ApplyRuleOperation(package, main, xml, partName, operation, args) is { } ruleChanges) return ruleChanges;
        if (ApplyArrayOperation(package, main, workbook, selectedSheet, xml, partName, operation, args) is { } formulaChanges) return formulaChanges;
        if (ApplyPrintSetup(package, main, workbook, selectedSheet, xml, partName, operation, args) is { } printChanges) return printChanges;
        Input.Unsupported("sheets", operation); return 0;
    }
    private static string EscapeWildcard(string text) => text.Replace("~", "~~", StringComparison.Ordinal).Replace("*", "~*", StringComparison.Ordinal).Replace("?", "~?", StringComparison.Ordinal);
    private static bool Matches(JsonNode? actual, string op, JsonNode? expected, JsonArray? choices)
    {
        var a = actual?.ToString() ?? ""; var b = expected?.ToString() ?? ""; var comparison = CompareValues(actual, expected);
        if (a.Length == 0 && op is "gt" or "gte" or "lt" or "lte") return false;
        return op switch { "eq" => comparison == 0, "ne" => comparison != 0, "gt" => comparison > 0, "gte" => comparison >= 0, "lt" => comparison < 0, "lte" => comparison <= 0, "contains" => a.Contains(b, StringComparison.OrdinalIgnoreCase), "startsWith" => a.StartsWith(b, StringComparison.OrdinalIgnoreCase), "endsWith" => a.EndsWith(b, StringComparison.OrdinalIgnoreCase), "blank" => a.Length == 0, "notblank" => a.Length > 0, "in" => choices?.Any(x => string.Equals(a, x?.ToString() ?? "", StringComparison.OrdinalIgnoreCase)) == true, _ => false };
    }
    private static int CompareValues(JsonNode? first, JsonNode? second)
    {
        if (first is null || first.ToString().Length == 0) return second is null || second.ToString().Length == 0 ? 0 : 1;
        if (second is null || second.ToString().Length == 0) return -1;
        if (double.TryParse(first.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(second.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var b)) return a.CompareTo(b);
        return string.Compare(first.ToString(), second.ToString(), StringComparison.OrdinalIgnoreCase);
    }
    private static void RestoreFilterHiddenRows(XDocument xml)
    {
        foreach (var metadata in xml.Descendants(Nawa + "filterRows").ToArray())
        {
            foreach (var value in metadata.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)) if (int.TryParse(value, out var index)) xml.Descendants(Sn + "row").FirstOrDefault(x => (int?)x.Attribute("r") == index)?.Attribute("hidden")?.Remove();
            metadata.Parent?.Remove();
        }
        if (xml.Root?.Element(Sn + "extLst") is { HasElements: false } empty) empty.Remove();
    }
    private static bool Overlaps((int C1, int R1, int C2, int R2) a, (int C1, int R1, int C2, int R2) b) => a.C1 <= b.C2 && a.C2 >= b.C1 && a.R1 <= b.R2 && a.R2 >= b.R1;
    private static XElement EnsureRow(XDocument xml, int index)
    {
        var data = xml.Root!.Element(Sn + "sheetData")!; var row = data.Elements(Sn + "row").FirstOrDefault(x => (int?)x.Attribute("r") == index);
        if (row is not null) return row;
        row = new XElement(Sn + "row", new XAttribute("r", index)); var next = data.Elements(Sn + "row").FirstOrDefault(x => (int?)x.Attribute("r") > index); if (next is null) data.Add(row); else next.AddBeforeSelf(row); return row;
    }
    private static XElement EnsureCell(XDocument xml, string address)
    {
        var cell = xml.Descendants(Sn + "c").FirstOrDefault(x => x.Attribute("r")?.Value == address); if (cell is not null) return cell;
        cell = new XElement(Sn + "c", new XAttribute("r", address)); PutCell(xml, cell); return cell;
    }
    internal static void EnsureCalculationCells(XDocument xml, IEnumerable<string> addresses)
    {
        var pending = addresses.ToArray(); if (pending.Length == 0) return;
        var data = xml.Root!.Element(Sn + "sheetData")!;
        var rows = data.Elements(Sn + "row").ToDictionary(r => (int)r.Attribute("r")!);
        var existing = data.Descendants(Sn + "c").Select(c => c.Attribute("r")!.Value).ToHashSet(StringComparer.Ordinal);
        var changed = new HashSet<int>();
        foreach (var address in pending)
        {
            if (!existing.Add(address)) continue; var position = ParseAddress(address); var index = (int)position.Row;
            if (!rows.TryGetValue(index, out var row)) { row = new XElement(Sn + "row", new XAttribute("r", index)); rows.Add(index, row); data.Add(row); }
            row.Add(new XElement(Sn + "c", new XAttribute("r", address))); changed.Add(index);
        }
        foreach (var index in changed) { var row = rows[index]; var cells = row.Elements(Sn + "c").OrderBy(c => ParseAddress(c.Attribute("r")!.Value).Column).ToArray(); cells.Remove(); if (row.Elements().FirstOrDefault() is { } next) next.AddBeforeSelf(cells); else row.Add(cells); }
        if (changed.Count > 0) { var sorted = data.Elements(Sn + "row").OrderBy(r => (int)r.Attribute("r")!).ToArray(); sorted.Remove(); data.Add(sorted); }
    }
    private static void PutCell(XDocument xml, XElement cell)
    {
        var address = ParseAddress(cell.Attribute("r")!.Value); var row = EnsureRow(xml, (int)address.Row); var next = row.Elements(Sn + "c").FirstOrDefault(x => ParseAddress(x.Attribute("r")!.Value).Column > address.Column);
        if (next is null) row.Add(cell); else next.AddBeforeSelf(cell);
    }
    private static void InsertWorksheetElement(XDocument xml, XElement element)
    {
        var order = new[] { "sheetPr", "dimension", "sheetViews", "sheetFormatPr", "cols", "sheetData", "sheetCalcPr", "sheetProtection", "protectedRanges", "scenarios", "autoFilter", "sortState", "dataConsolidate", "customSheetViews", "mergeCells", "phoneticPr", "conditionalFormatting", "dataValidations", "hyperlinks", "printOptions", "pageMargins", "pageSetup", "headerFooter", "rowBreaks", "colBreaks", "customProperties", "cellWatches", "ignoredErrors", "smartTags", "drawing", "legacyDrawing", "legacyDrawingHF", "picture", "oleObjects", "controls", "webPublishItems", "tableParts", "extLst" };
        var index = Array.IndexOf(order, element.Name.LocalName); var next = xml.Root!.Elements().FirstOrDefault(x => Array.IndexOf(order, x.Name.LocalName) > index); if (next is null) xml.Root.Add(element); else next.AddBeforeSelf(element);
    }
    private static void FixCounts(XDocument xml)
    { foreach (var name in new[] { "mergeCells", "dataValidations", "tableParts" }) if (xml.Root?.Element(Sn + name) is { } item) item.SetAttributeValue("count", item.Elements().Count()); }
    private static void RemapSheetIndexes(XDocument workbook, List<XElement> before, List<XElement> after)
    {
        foreach (var definition in workbook.Descendants(Sn + "definedName")) if ((int?)definition.Attribute("localSheetId") is { } old && old >= 0 && old < before.Count) definition.SetAttributeValue("localSheetId", Math.Max(0, after.IndexOf(before[old])));
        foreach (var view in workbook.Descendants(Sn + "workbookView")) foreach (var name in new[] { "activeTab", "firstSheet" }) if ((int?)view.Attribute(name) is { } old && old >= 0 && old < before.Count) view.SetAttributeValue(name, Math.Max(0, after.IndexOf(before[old])));
    }
    private static void RewriteWorkbookReferences(ArchivePackage package, string main, XDocument workbook, string targetSheet, Func<string, string, string> rewrite)
    {
        var sheets = Sheets(workbook).ToArray();
        foreach (var sheet in sheets)
        {
            var part = SheetPart(package, main, sheet); var xml = package.Xml(part); NormalizeSharedFormulas(xml); var name = sheet.Attribute("name")!.Value;
            foreach (var formula in xml.Descendants().Where(x => x.Name == Sn + "f" || x.Name == Sn + "formula" || x.Name == Sn + "formula1" || x.Name == Sn + "formula2")) formula.Value = rewrite(formula.Value, name);
            package.SetXml(part, xml);
            foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(part))?.Root?.Elements().Where(r => r.Attribute("Type")?.Value.EndsWith("/table", StringComparison.Ordinal) == true) ?? [])
            {
                var tablePart = package.RelatedPart(part, relation.Attribute("Id")!.Value); var table = package.Xml(tablePart);
                foreach (var formula in table.Descendants().Where(x => x.Name == Sn + "calculatedColumnFormula" || x.Name == Sn + "totalsRowFormula")) formula.Value = rewrite(formula.Value, name);
                package.SetXml(tablePart, table);
            }
        }
        foreach (var definition in workbook.Descendants(Sn + "definedName")) { var index = (int?)definition.Attribute("localSheetId") ?? -1; definition.Value = rewrite(definition.Value, index >= 0 && index < sheets.Length ? sheets[index].Attribute("name")!.Value : ""); }
        foreach (var part in package.Names.Where(x => x.Contains("/charts/", StringComparison.Ordinal) && x.EndsWith(".xml", StringComparison.Ordinal)).ToArray())
        { var chart = package.Xml(part); foreach (var formula in chart.Descendants().Where(x => x.Name.LocalName == "f")) formula.Value = rewrite(formula.Value, ""); package.SetXml(part, chart); }
    }
    private static void ShiftRelatedRanges(ArchivePackage package, string worksheet, bool rows, int at, int count, bool deleting)
    {
        foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(worksheet))?.Root?.Elements().ToArray() ?? [])
        {
            var type = relation.Attribute("Type")?.Value ?? ""; if (!type.EndsWith("/table", StringComparison.Ordinal) && !type.EndsWith("/drawing", StringComparison.Ordinal)) continue;
            var part = package.RelatedPart(worksheet, relation.Attribute("Id")!.Value); var xml = package.Xml(part);
            if (type.EndsWith("/table", StringComparison.Ordinal))
                foreach (var attribute in xml.Descendants().Attributes("ref")) { var moved = SpreadsheetReferences.ShiftRange(attribute.Value, rows, at, count, deleting); if (moved == "#REF!") throw new ArgumentException("This operation would remove an entire table; delete the table first."); attribute.Value = moved; }
            else foreach (var marker in xml.Descendants().Where(x => x.Name.LocalName == (rows ? "row" : "col")))
            { if (!int.TryParse(marker.Value, out var number)) continue; var moved = SpreadsheetReferences.ShiftInterval(number + 1, number + 1, at, count, deleting); marker.Value = Math.Max(0, (moved?.First ?? at) - 1).ToString(CultureInfo.InvariantCulture); }
            package.SetXml(part, xml);
        }
    }
}
