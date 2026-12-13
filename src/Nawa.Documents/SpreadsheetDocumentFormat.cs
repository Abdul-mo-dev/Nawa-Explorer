using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat : IDocumentFormat
{
    private static readonly XNamespace Sn = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    public string Kind => "sheets";
    public byte[] Create(string title, string content)
    {
        using var memory = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(memory, SpreadsheetDocumentType.Workbook, true))
        {
            document.PackageProperties.Title = title;
            var workbook = document.AddWorkbookPart(); workbook.Workbook = new S.Workbook();
            var sheet = workbook.AddNewPart<WorksheetPart>(); var data = new S.SheetData();
            if (content.Length > 0)
            {
                var rows = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var row = 0; row < rows.Length; row++)
                {
                    var element = new S.Row { RowIndex = (uint)row + 1 };
                    var values = rows[row].Split('\t');
                    for (var column = 0; column < values.Length; column++) element.Append(new S.Cell { CellReference = ColumnName(column + 1) + (row + 1).ToString(CultureInfo.InvariantCulture), DataType = S.CellValues.InlineString, InlineString = new S.InlineString(new S.Text(values[column]) { Space = SpaceProcessingModeValues.Preserve }) });
                    data.Append(element);
                }
            }
            sheet.Worksheet = new S.Worksheet(data);
            workbook.Workbook.Append(new S.Sheets(new S.Sheet { Id = workbook.GetIdOfPart(sheet), SheetId = 1, Name = "Sheet1" })); workbook.Workbook.Save();
        }
        return memory.ToArray();
    }
    private static (ArchivePackage Package, string Main, XDocument Workbook) Open(byte[] bytes)
    {
        var package = new ArchivePackage(bytes); var main = package.MainPart(); var workbook = package.Xml(main);
        if (workbook.Root?.Name != Sn + "workbook") throw new DocumentOperationException("UNSUPPORTED_FORMAT", "The spreadsheet is not a supported transitional XLSX document.");
        return (package, main, workbook);
    }
    private static IEnumerable<XElement> Sheets(XDocument workbook) => workbook.Root?.Element(Sn + "sheets")?.Elements(Sn + "sheet") ?? [];
    public DocumentContent Read(byte[] bytes)
    {
        var (package, main, workbook) = Open(bytes); var warnings = new List<string>();
        if (package.Signed) warnings.Add("The workbook contains digital signatures and is read-only.");
        var calculated = SpreadsheetCalculation.Evaluate(package, main, workbook, writeCaches: true);
        SpreadsheetCharts.RefreshCaches(package, main, workbook, calculated);
        warnings.AddRange(calculated.Warnings);
        var styles = new SpreadsheetStyles(package, main);
        var sharedPart = package.Names.FirstOrDefault(x => x.EndsWith("/sharedStrings.xml", StringComparison.Ordinal));
        var shared = sharedPart is null ? [] : package.Xml(sharedPart).Root?.Elements(Sn + "si").Select(x => string.Concat(x.Descendants(Sn + "t").Select(t => t.Value))).ToArray() ?? [];
        var sheets = new JsonArray(); var text = new List<string>();
        foreach (var sheet in Sheets(workbook))
        {
            var id = (string?)sheet.Attribute("sheetId") ?? ""; var name = (string?)sheet.Attribute("name") ?? "";
            var part = package.RelatedPart(main, (string?)sheet.Attribute(R + "id") ?? ""); var xml = package.Xml(part); var cells = new JsonArray();
            if (xml.Root?.Name != Sn + "worksheet") { warnings.Add($"'{name}' is not a normal worksheet and is not editable in the native cell editor."); continue; }
            var images = SpreadsheetImages.Read(package, main, part, xml, warnings); var cellImages = images.OfType<JsonObject>().Where(i => i.Text("kind") == "cell").ToDictionary(i => i.Text("address"), StringComparer.OrdinalIgnoreCase);
            foreach (var cell in xml.Descendants(Sn + "c"))
            {
                var type = (string?)cell.Attribute("t") ?? "n"; var raw = cell.Element(Sn + "v")?.Value; JsonNode? value = null;
                if (type == "s" && int.TryParse(raw, out var index) && index >= 0 && index < shared.Length) value = JsonValue.Create(shared[index]);
                else if (type == "inlineStr") value = JsonValue.Create(string.Concat(cell.Element(Sn + "is")?.Descendants(Sn + "t").Select(t => t.Value) ?? []));
                else if (type == "b" && raw is not null) value = JsonValue.Create(raw == "1");
                else if (type == "n" && raw is not null && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) value = JsonValue.Create(number);
                else if (type == "n" && raw is not null && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var large) && double.IsFinite(large)) value = JsonValue.Create(large);
                else if (raw is not null) value = JsonValue.Create(raw);
                var address = (string?)cell.Attribute("r") ?? "";
                calculated.Cells.TryGetValue((id, address), out var result);
                if (result?.Error is not null) value = null;
                if ((cell.Element(Sn + "f") is not null || result?.ArrayRange is not null) && result?.Value is not null) value = result.Value.DeepClone();
                var effectiveStyle = ConditionalStyle(xml, address, value, styles.Describe((int?)cell.Attribute("s") ?? 0), styles);
                var formatted = result?.Formatted ?? value?.ToString() ?? "";
                if (effectiveStyle.Text("numberFormat") != styles.NumberFormat((int?)cell.Attribute("s") ?? 0) && value is JsonValue scalar)
                { object primitive = scalar.TryGetValue<string>(out var str) ? str : scalar.TryGetValue<bool>(out var flag) ? flag : double.TryParse(scalar.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var numberValue) ? numberValue : scalar.ToString(); formatted = new ExcelNumberFormat.NumberFormat(effectiveStyle.Text("numberFormat")).Format(primitive, CultureInfo.InvariantCulture); }
                var image = cellImages.GetValueOrDefault(address); if (image is not null) { formatted = ""; type = "image"; value = null; }
                cells.Add(new JsonObject { ["address"] = address, ["value"] = value, ["formula"] = result?.Formula ?? cell.Element(Sn + "f")?.Value, ["arrayRange"] = result?.ArrayRange, ["arrayAnchor"] = result?.ArrayAnchor, ["imagePart"] = image?["imagePart"]?.DeepClone(), ["imageAltText"] = image?["altText"]?.DeepClone(), ["styleIndex"] = (string?)cell.Attribute("s"), ["type"] = type, ["formattedValue"] = formatted, ["calculationError"] = result?.Error, ["style"] = effectiveStyle });
            }
            var merges = Input.Strings(xml.Descendants(Sn + "mergeCell").Select(x => (string?)x.Attribute("ref") ?? ""));
            var rows = new JsonArray(xml.Descendants(Sn + "row").Where(x => x.Attribute("ht") is not null || x.Attribute("hidden") is not null).Select(x => (JsonNode)new JsonObject { ["index"] = (int?)x.Attribute("r"), ["height"] = (double?)x.Attribute("ht"), ["hidden"] = IsTrue(x.Attribute("hidden")) }).ToArray());
            var columns = new JsonArray(xml.Descendants(Sn + "col").Select(x => (JsonNode)new JsonObject { ["first"] = (int?)x.Attribute("min"), ["last"] = (int?)x.Attribute("max"), ["width"] = (double?)x.Attribute("width"), ["hidden"] = IsTrue(x.Attribute("hidden")) }).ToArray());
            var pane = xml.Descendants(Sn + "pane").FirstOrDefault();
            sheets.Add(new JsonObject { ["id"] = id, ["name"] = name, ["cells"] = cells, ["mergedRanges"] = merges, ["protected"] = xml.Root.Element(Sn + "sheetProtection") is not null, ["state"] = (string?)sheet.Attribute("state") ?? "visible", ["rows"] = rows, ["columns"] = columns, ["autoFilter"] = (string?)xml.Root.Element(Sn + "autoFilter")?.Attribute("ref"), ["frozenRows"] = (int?)pane?.Attribute("ySplit") ?? 0, ["frozenColumns"] = (int?)pane?.Attribute("xSplit") ?? 0, ["dataValidations"] = ReadValidationRules(xml), ["images"] = images, ["slicers"] = ReadSlicers(package, main, workbook, part), ["charts"] = SpreadsheetCharts.Read(package, part), ["pivots"] = ReadPivots(package, part), ["printSettings"] = ReadPrintSettings(workbook, sheet, xml) });
            text.Add($"[{name}]\n" + string.Join('\n', cells.Select(x => $"{x!["address"]}: {x["value"]?.ToString() ?? (x["formula"] is null ? "" : "=" + x["formula"])}")));
        }
        var names = new JsonArray(workbook.Descendants(Sn + "definedName").Select(n => (JsonNode)new JsonObject { ["name"] = (string?)n.Attribute("name"), ["formula"] = n.Value, ["scopeIndex"] = (int?)n.Attribute("localSheetId"), ["hidden"] = IsTrue(n.Attribute("hidden")) }).ToArray());
        return new(string.Join("\n\n", text), new JsonObject { ["sheets"] = sheets, ["namedRanges"] = names, ["calculationSupported"] = true, ["calculationEngine"] = "ClosedXML", ["calculationComplete"] = calculated.Warnings.Count == 0 }, warnings, package.Signed);
    }
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments)
    {
        var (package, main, workbook) = Open(bytes); package.RequireEditable(); var changed = 1;
        XElement Selected()
        {
            var id = arguments.Text("sheetId"); var name = arguments.Text("sheet");
            return Sheets(workbook).FirstOrDefault(x => id.Length > 0 ? (string?)x.Attribute("sheetId") == id : string.Equals((string?)x.Attribute("name"), name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("Choose a sheetId or sheet name returned by documents.read.");
        }
        if (operation is "set_cell" or "set_cells")
        {
            var sheet = Selected(); var part = package.RelatedPart(main, (string?)sheet.Attribute(R + "id") ?? ""); var xml = package.Xml(part);
            if (xml.Root?.Name != Sn + "worksheet") throw new DocumentOperationException("UNSUPPORTED_CONTENT", "This sheet is not a standard worksheet.");
            if (xml.Root.Element(Sn + "sheetProtection") is not null) throw new DocumentOperationException("PROTECTED_DOCUMENT", "This worksheet is protected and cannot be edited here.");
            NormalizeSharedFormulas(xml);
            var edits = operation == "set_cell" ? new[] { arguments } : (arguments["cells"] as JsonArray ?? throw new ArgumentException("cells must be an array.")).Select(x => x as JsonObject ?? throw new ArgumentException("Each cell edit must be an object.")).ToArray();
            if (edits.Length is < 1 or > 10_000) throw new ArgumentException("Supply between 1 and 10000 cell edits.");
            GuardPivotOutput(package, part, edits.Select(e => e.Required("address", 20).ToUpperInvariant()));
            foreach (var edit in edits) SetCell(xml, edit);
            changed = edits.Length; package.SetXml(part, xml);
        }
        else if (operation == "add_sheet")
        {
            RequireStructureEdit(workbook); var name = ValidateSheetName(arguments.Required("name", 31), workbook);
            var id = Sheets(workbook).Select(x => uint.TryParse((string?)x.Attribute("sheetId"), out var value) ? value : 0U).DefaultIfEmpty(0U).Max() + 1;
            var folder = main[..(main.LastIndexOf('/') + 1)]; var part = folder + "worksheets/nawa-" + Guid.NewGuid().ToString("N") + ".xml"; var rid = "rNawa" + Guid.NewGuid().ToString("N");
            package.SetXml(part, new XDocument(new XElement(Sn + "worksheet", new XElement(Sn + "sheetData"))));
            package.AddRelationship(main, rid, R.NamespaceName + "/worksheet", part[folder.Length..]); package.AddContentType(part, "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
            var list = workbook.Root!.Element(Sn + "sheets") ?? throw new InvalidDataException("The workbook has no sheets list.");
            list.Add(new XElement(Sn + "sheet", new XAttribute("name", name), new XAttribute("sheetId", id), new XAttribute(R + "id", rid)));
        }
        else if (operation == "rename_sheet")
        {
            RequireStructureEdit(workbook); var sheet = Selected(); var currentName = (string?)sheet.Attribute("name"); var desired = arguments.Required("name", 31);
            if (desired == currentName) return new(bytes, "The sheet name is unchanged.", 0);
            var name = ValidateSheetName(desired, workbook, sheet);
            RewriteWorkbookReferences(package, main, workbook, currentName!, (formula, context) => SpreadsheetReferences.RenameSheet(formula, currentName!, name));
            foreach (var cache in package.Names.Where(p => p.Contains("pivotCache", StringComparison.Ordinal) && p.EndsWith(".xml", StringComparison.Ordinal)).ToArray())
            {
                var cacheXml = package.Xml(cache); var modified = false;
                foreach (var source in cacheXml.Descendants(Sn + "worksheetSource").Where(s => string.Equals(s.Attribute("sheet")?.Value, currentName, StringComparison.OrdinalIgnoreCase))) { source.SetAttributeValue("sheet", name); modified = true; }
                if (modified) package.SetXml(cache, cacheXml);
            }
            sheet.SetAttributeValue("name", name);
        }
        else if (operation != "recalculate") changed = ApplyExtended(package, main, workbook, operation, arguments, Selected);
        if (operation is "set_cell" or "set_cells" or "clear_cells" or "set_array_formula" or "clear_array_formula" or "import_delimited" or "sort_range" or "insert_rows" or "delete_rows" or "insert_columns" or "delete_columns" or "delete_sheet" or "copy_range" or "fill_series" or "autofill_range" or "paste_cells" or "move_range" or "replace_cells" or "remove_duplicates" or "goal_seek" or "insert_image" or "delete_image") MarkPivotsStale(package, main, workbook);
        package.SetXml(main, workbook);
        InvalidateFormulaCaches(package, main, workbook);
        package.SetXml(main, workbook);
        var calculation = SpreadsheetCalculation.Evaluate(package, main, workbook, writeCaches: true);
        ValidateEditedValues(package, main, workbook, operation, arguments, calculation);
        SpreadsheetCharts.RefreshCaches(package, main, workbook, calculation);
        return new(package.Build(), $"Applied {operation}." + (calculation.Warnings.Count > 0 ? " Some formulas require an external spreadsheet engine; inspect calculation warnings." : " Formula results recalculated."), changed);
    }
    private static void RequireStructureEdit(XDocument workbook)
    {
        var protection = workbook.Root?.Element(Sn + "workbookProtection");
        if (protection is not null && (string?)protection.Attribute("lockStructure") is not ("0" or "false")) throw new DocumentOperationException("PROTECTED_DOCUMENT", "The workbook structure is protected.");
    }
    private static string ValidateSheetName(string name, XDocument workbook, XElement? except = null)
    {
        if (name.Length is < 1 or > 31 || name.IndexOfAny(['[', ']', ':', '*', '?', '/', '\\']) >= 0 || name.StartsWith('\'') || name.EndsWith('\'')) throw new ArgumentException("A worksheet name must contain 1–31 characters and cannot contain []:*?/\\ or leading/trailing apostrophes.");
        if (Sheets(workbook).Any(x => x != except && string.Equals((string?)x.Attribute("name"), name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("A worksheet with this name already exists.");
        return name;
    }
    private static void SetCell(XDocument xml, JsonObject edit)
    {
        if (!edit.ContainsKey("value") && !edit.ContainsKey("formula")) throw new ArgumentException("Supply value (including null to clear a cell) or formula.");
        var address = edit.Required("address", 20).ToUpperInvariant(); var (column, rowNumber) = ParseAddress(address);
        foreach (var formula in xml.Descendants(Sn + "f").Where(x => (string?)x.Attribute("t") is "array" or "dataTable"))
        {
            if ((string?)formula.Attribute("ref") is not { } range) continue;
            var bounds = range.Split(':'); var first = ParseAddress(bounds[0]); var last = ParseAddress(bounds[^1]);
            if (column >= first.Column && column <= last.Column && rowNumber >= first.Row && rowNumber <= last.Row) throw new DocumentOperationException("UNSUPPORTED_FORMULA", "Cells inside an array or data-table formula range cannot be overwritten here.");
        }
        foreach (var merge in xml.Descendants(Sn + "mergeCell")) if ((string?)merge.Attribute("ref") is { } range && range.Contains(':'))
        {
            var pair = range.Split(':'); var first = ParseAddress(pair[0]); var last = ParseAddress(pair[1]);
            if (column >= first.Column && column <= last.Column && rowNumber >= first.Row && rowNumber <= last.Row && address != pair[0]) throw new DocumentOperationException("MERGED_CELL", "Edit the top-left cell of a merged range.");
        }
        var data = xml.Root!.Element(Sn + "sheetData") ?? throw new InvalidDataException("The worksheet has no cell data.");
        var row = data.Elements(Sn + "row").FirstOrDefault(x => (uint?)x.Attribute("r") == rowNumber);
        if (row is null) { row = new XElement(Sn + "row", new XAttribute("r", rowNumber)); var next = data.Elements(Sn + "row").FirstOrDefault(x => (uint?)x.Attribute("r") > rowNumber); if (next is null) data.Add(row); else next.AddBeforeSelf(row); }
        var cell = row.Elements(Sn + "c").FirstOrDefault(x => (string?)x.Attribute("r") == address);
        if (cell?.Element(Sn + "f")?.Attribute("t") is not null) throw new DocumentOperationException("UNSUPPORTED_FORMULA", "Shared, array, and data-table formulas cannot be overwritten by this cell editor.");
        if (cell is null) { cell = new XElement(Sn + "c", new XAttribute("r", address)); var next = row.Elements(Sn + "c").FirstOrDefault(x => ParseAddress((string?)x.Attribute("r") ?? "A1").Column > column); if (next is null) row.Add(cell); else next.AddBeforeSelf(cell); }
        cell.Elements().Where(x => x.Name == Sn + "v" || x.Name == Sn + "f" || x.Name == Sn + "is").Remove(); cell.Attribute("t")?.Remove(); cell.Attribute("vm")?.Remove();
        void AddValue(XElement element) { var extensions = cell.Element(Sn + "extLst"); if (extensions is null) cell.Add(element); else extensions.AddBeforeSelf(element); }
        if (edit["formula"] is not null)
        {
            var formula = edit.Required("formula", 8192).TrimStart('='); if (formula.Length == 0) throw new ArgumentException("A formula cannot be empty."); AddValue(new XElement(Sn + "f", formula));
        }
        else if (edit["value"] is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var boolean)) { cell.SetAttributeValue("t", "b"); AddValue(new XElement(Sn + "v", boolean ? "1" : "0")); }
            else if (value.TryGetValue<string>(out var text)) { if (text.Length > 32767) throw new ArgumentException("Excel cell text cannot exceed 32767 characters."); cell.SetAttributeValue("t", "inlineStr"); AddValue(new XElement(Sn + "is", new XElement(Sn + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text))); }
            else if (decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric)) AddValue(new XElement(Sn + "v", numeric.ToString(CultureInfo.InvariantCulture)));
            else if (double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var floating) && double.IsFinite(floating)) AddValue(new XElement(Sn + "v", floating.ToString("R", CultureInfo.InvariantCulture)));
            else throw new ArgumentException("Cell values must be text, finite numbers, booleans, or null.");
        }
        else if (edit["value"] is not null) throw new ArgumentException("Cell values must be scalar values.");
        xml.Root.Element(Sn + "dimension")?.Remove();
    }
    private static void InvalidateFormulaCaches(ArchivePackage package, string main, XDocument workbook)
    {
        foreach (var sheet in Sheets(workbook))
        {
            var part = package.RelatedPart(main, (string?)sheet.Attribute(R + "id") ?? ""); var xml = package.Xml(part); var changed = false;
            foreach (var cell in xml.Descendants(Sn + "c").Where(x => x.Element(Sn + "f") is not null)) { cell.Element(Sn + "v")?.Remove(); changed = true; }
            if (changed) package.SetXml(part, xml);
        }
        var calc = workbook.Root!.Element(Sn + "calcPr");
        if (calc is null) { calc = new XElement(Sn + "calcPr"); var next = workbook.Root.Elements().FirstOrDefault(x => x.Name.LocalName is "oleSize" or "customWorkbookViews" or "pivotCaches" or "smartTagPr" or "smartTagTypes" or "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst"); if (next is null) workbook.Root.Add(calc); else next.AddBeforeSelf(calc); }
        calc.SetAttributeValue("calcMode", "auto"); calc.SetAttributeValue("fullCalcOnLoad", "1"); calc.SetAttributeValue("forceFullCalc", "1");
        var relsPath = ArchivePackage.RelationshipsPart(main); var rels = package.OptionalXml(relsPath);
        foreach (var relationship in rels?.Root?.Elements().Where(x => ((string?)x.Attribute("Type"))?.EndsWith("/calcChain", StringComparison.Ordinal) == true).ToList() ?? [])
        {
            var part = ArchivePackage.ResolvePart(main, (string?)relationship.Attribute("Target") ?? ""); package.Remove(part); relationship.Remove();
            var contentTypes = package.Xml("[Content_Types].xml"); contentTypes.Root!.Elements().Where(x => (string?)x.Attribute("PartName") == "/" + part).Remove(); package.SetXml("[Content_Types].xml", contentTypes);
        }
        if (rels is not null) package.SetXml(relsPath, rels);
    }
    [GeneratedRegex("^([A-Z]{1,3})([1-9][0-9]{0,6})$", RegexOptions.CultureInvariant)] private static partial Regex AddressPattern();
    internal static (int Column, uint Row) ParseAddress(string address)
    {
        var match = AddressPattern().Match(address); if (!match.Success) throw new ArgumentException("Use an A1 cell address such as B12.");
        var column = match.Groups[1].Value.Aggregate(0, (value, c) => value * 26 + c - 'A' + 1); var row = uint.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (column > 16384 || row > 1048576) throw new ArgumentException("The cell is outside Excel's worksheet limits."); return (column, row);
    }
    internal static string ColumnName(int value) { var name = ""; while (value > 0) { value--; name = (char)('A' + value % 26) + name; value /= 26; } return name; }
    private static bool IsTrue(XAttribute? value) => value?.Value is "1" or "true";
}
