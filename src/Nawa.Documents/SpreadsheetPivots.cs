using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private const string PivotExtension = "{B2D66179-7388-4B89-B749-2BC05965A64B}";
    private static IEnumerable<(string Part, XDocument Xml)> PivotParts(ArchivePackage package, string worksheet)
    {
        foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(worksheet))?.Root?.Elements() ?? [])
        {
            if (relation.Attribute("Type")?.Value.EndsWith("/pivotTable", StringComparison.Ordinal) != true) continue;
            var part = package.RelatedPart(worksheet, relation.Attribute("Id")!.Value);
            yield return (part, package.Xml(part));
        }
    }
    private static JsonArray ReadPivots(ArchivePackage package, string worksheet)
    {
        var result = new JsonArray();
        foreach (var (part, xml) in PivotParts(package, worksheet))
        {
            var configuration = xml.Descendants(Nawa + "pivot").FirstOrDefault();
            result.Add(new JsonObject { ["id"] = part, ["name"] = (string?)xml.Root?.Attribute("name"), ["range"] = (string?)xml.Root?.Element(Sn + "location")?.Attribute("ref"), ["refreshSupported"] = configuration is not null, ["configuration"] = configuration is null ? null : JsonNode.Parse(configuration.Value) });
        }
        return result;
    }
    private static void GuardPivotOutput(ArchivePackage package, string worksheet, IEnumerable<string> addresses)
    {
        var ranges = PivotParts(package, worksheet).Select(p => p.Xml.Root?.Element(Sn + "location")?.Attribute("ref")?.Value).Where(x => x is not null).Select(x => Range(x!, 1_000_000)).ToArray();
        if (ranges.Length == 0) return;
        foreach (var address in addresses)
        {
            var p = ParseAddress(address);
            if (ranges.Any(r => p.Column >= r.C1 && p.Column <= r.C2 && p.Row >= r.R1 && p.Row <= r.R2)) throw new DocumentOperationException("PIVOT_OUTPUT", "Pivot output is calculated. Edit its source data and refresh the pivot, or delete the pivot before changing its output cells.");
        }
    }
    private static void CreatePivot(ArchivePackage package, string main, XDocument workbook, XElement sourceEntry, JsonObject args, string? replacePart = null)
    {
        var sourcePart = SheetPart(package, main, sourceEntry); var sourceName = sourceEntry.Attribute("name")!.Value; var sourceId = sourceEntry.Attribute("sheetId")!.Value;
        var sourceRange = Range(args.Required("range", 50)); if (sourceRange.R2 <= sourceRange.R1) throw new ArgumentException("A pivot source requires a header row and at least one data row.");
        var destinationId = args.Text("destinationSheetId", sourceId);
        var destinationEntry = Sheets(workbook).FirstOrDefault(x => x.Attribute("sheetId")?.Value == destinationId) ?? throw new ArgumentException("Choose an existing destination sheet.");
        var destinationName = destinationEntry.Attribute("name")!.Value; var destinationPart = SheetPart(package, main, destinationEntry); var destination = package.Xml(destinationPart); EditableWorksheet(destination);
        var origin = ParseAddress(args.Text("address", "A1").ToUpperInvariant()); var name = args.Text("name", "Pivot" + Guid.NewGuid().ToString("N")[..8]);
        if (!Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_.]{0,199}$", RegexOptions.CultureInvariant) || name.Equals("R", StringComparison.OrdinalIgnoreCase) || name.Equals("C", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Use a pivot name starting with a letter or underscore, without spaces.");
        if (Sheets(workbook).SelectMany(s => PivotParts(package, SheetPart(package, main, s))).Any(p => p.Part != replacePart && string.Equals(p.Xml.Root?.Attribute("name")?.Value, name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("That pivot name is already in use.");
        var calculation = SpreadsheetCalculation.Evaluate(package, main, workbook);
        JsonNode? Value(int row, int column)
        {
            var item = calculation.Cells.GetValueOrDefault((sourceId, ColumnName(column) + row));
            if (item?.Error is not null || item?.Type == "e") throw new DocumentOperationException("PIVOT_CALCULATION", "The pivot source contains a formula error or unavailable calculation: " + ColumnName(column) + row + ".");
            return item?.Value?.DeepClone();
        }
        var headers = Enumerable.Range(sourceRange.C1, sourceRange.C2 - sourceRange.C1 + 1).Select(c => Value(sourceRange.R1, c)?.ToString() ?? "").ToArray();
        if (headers.Any(string.IsNullOrWhiteSpace) || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length) throw new ArgumentException("Pivot headers must be nonempty and unique.");
        string[] Fields(string key) => (args[key] as JsonArray)?.Select(n => n?.GetValue<string>() ?? "").ToArray() ?? [];
        var rows = Fields("rowFields"); var columns = Fields("columnFields");
        if (rows.Length > 8 || columns.Length > 4 || rows.Concat(columns).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length + columns.Length || rows.Concat(columns).Any(f => !headers.Contains(f, StringComparer.OrdinalIgnoreCase))) throw new ArgumentException("Choose up to eight distinct row fields and four distinct column fields from the source headers.");
        int Header(string value) => Array.FindIndex(headers, x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        var values = (args["values"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        if (values.Length is < 1 or > 12) throw new ArgumentException("Choose 1–12 value fields.");
        var captions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (Header(value.Required("field", 32767)) < 0) throw new ArgumentException("A value field is not in the source headers.");
            _ = PivotSummary(value.Text("aggregate", "sum"));
            var caption = value.Text("name", value.Text("aggregate", "sum") + " " + value.Text("field"));
            if (caption.Length is < 1 or > 255 || !captions.Add(caption)) throw new ArgumentException("Value captions must be unique and contain 1–255 characters.");
            value["name"] = caption;
        }
        var allRecords = Enumerable.Range(sourceRange.R1 + 1, sourceRange.R2 - sourceRange.R1).Select(r => Enumerable.Range(sourceRange.C1, headers.Length).Select(c => Value(r, c)).ToArray()).ToArray();
        var filters = args["slicerFilters"] as JsonObject ?? new();
        foreach (var (field, selectedValues) in filters)
        {
            if (!rows.Concat(columns).Contains(field, StringComparer.OrdinalIgnoreCase) || selectedValues is not JsonArray { Count: > 0 and <= 10000 }) throw new ArgumentException("Slicers select one or more members of an existing pivot row/column field.");
        }
        var records = allRecords.Where(record => filters.All(filter => ((JsonArray)filter.Value!).Any(value => SlicerValueKey(value) == SlicerValueKey(record[Header(filter.Key)])))).ToArray();
        string Key(JsonNode?[] record, string[] fields) => new JsonArray(fields.Select(f => record[Header(f)]?.DeepClone()).ToArray()).ToJsonString();
        var rowGroups = records.GroupBy(r => Key(r, rows)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var columnGroups = columns.Length == 0 ? ["[]"] : records.Select(r => Key(r, columns)).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var totals = args.Flag("grandTotals", true); var totalColumn = totals && columns.Length > 0;
        var labelColumns = Math.Max(1, rows.Length); var outputWidth = labelColumns + (columnGroups.Length + (totalColumn ? 1 : 0)) * values.Length;
        var outputHeight = 1 + rowGroups.Length + (totals && rows.Length > 0 ? 1 : 0);
        if ((long)outputWidth * outputHeight > 100_000 || origin.Column + outputWidth - 1 > 16384 || origin.Row + outputHeight - 1 > 1048576) throw new ArgumentException("The pivot output exceeds the 100000-cell or worksheet boundary limit.");
        var outputRange = (C1: origin.Column, R1: (int)origin.Row, C2: origin.Column + outputWidth - 1, R2: (int)origin.Row + outputHeight - 1);
        if (sourcePart == destinationPart && Overlaps(sourceRange, outputRange)) throw new ArgumentException("The pivot destination overlaps its source data.");
        (int C1, int R1, int C2, int R2)? previousRange = null;
        if (replacePart is not null) previousRange = Range(package.Xml(replacePart).Root!.Element(Sn + "location")!.Attribute("ref")!.Value);
        foreach (var other in PivotParts(package, destinationPart).Where(p => p.Part != replacePart))
            if (Overlaps(Range(other.Xml.Root!.Element(Sn + "location")!.Attribute("ref")!.Value), outputRange)) throw new ArgumentException("The destination overlaps another pivot table.");
        foreach (var cell in destination.Descendants(Sn + "c"))
        {
            var p = ParseAddress(cell.Attribute("r")!.Value); var at = (p.Column, (int)p.Row, p.Column, (int)p.Row);
            if (Overlaps(outputRange, at) && !(previousRange is { } old && Overlaps(old, at)) && cell.Elements().Any(x => x.Name == Sn + "v" || x.Name == Sn + "is" || x.Name == Sn + "f")) throw new ArgumentException("The pivot output would overwrite existing cells. Choose an empty destination.");
        }
        if (destination.Descendants(Sn + "mergeCell").Any(m => Overlaps(outputRange, Range(m.Attribute("ref")!.Value)))) throw new ArgumentException("Unmerge cells in the pivot destination.");

        // ClosedXML produces the standard pivot/cache schema in a temporary workbook only.
        // The source package is never round-tripped through its serializer.
        using var generated = new XLWorkbook(); var temporarySource = generated.Worksheets.Add(sourceName);
        var temporaryDestination = sourceName == destinationName ? temporarySource : generated.Worksheets.Add(destinationName);
        for (var c = 0; c < headers.Length; c++) temporarySource.Cell(sourceRange.R1, sourceRange.C1 + c).Value = headers[c];
        for (var r = 0; r < allRecords.Length; r++) for (var c = 0; c < headers.Length; c++) temporarySource.Cell(sourceRange.R1 + r + 1, sourceRange.C1 + c).Value = PivotValue(allRecords[r][c]);
        var pivot = temporaryDestination.PivotTables.Add(name, temporaryDestination.Cell((int)origin.Row, origin.Column), temporarySource.Range(sourceRange.R1, sourceRange.C1, sourceRange.R2, sourceRange.C2));
        foreach (var field in rows) pivot.RowLabels.Add(headers[Header(field)]);
        foreach (var field in columns) pivot.ColumnLabels.Add(headers[Header(field)]);
        foreach (var value in values) pivot.Values.Add(headers[Header(value.Text("field"))], value.Text("name")).SetSummaryFormula(PivotSummary(value.Text("aggregate", "sum")));
        pivot.Layout = XLPivotLayout.Tabular; pivot.ShowGrandTotalsColumns = totals; pivot.ShowGrandTotalsRows = totals;
        pivot.PivotCache.RefreshDataOnOpen = true; pivot.PivotCache.SaveSourceData = true;
        using var generatedBytes = new MemoryStream(); generated.SaveAs(generatedBytes); var template = new ArchivePackage(generatedBytes.ToArray());
        var generatedPivot = template.Names.First(p => p.Contains("/pivotTables/", StringComparison.Ordinal) && p.EndsWith(".xml", StringComparison.Ordinal));
        var pivotXml = template.Xml(generatedPivot); var cacheRelationship = template.Xml(ArchivePackage.RelationshipsPart(generatedPivot)).Root!.Elements().Single(x => x.Attribute("Type")?.Value.EndsWith("/pivotCacheDefinition", StringComparison.Ordinal) == true);
        var generatedCache = template.RelatedPart(generatedPivot, cacheRelationship.Attribute("Id")!.Value); var cacheXml = template.Xml(generatedCache);
        var generatedRecords = template.RelatedPart(generatedCache, cacheXml.Root!.Attribute(R + "id")!.Value);
        var token = Guid.NewGuid().ToString("N"); var prefix = main[..(main.LastIndexOf('/') + 1)];
        var pivotPart = replacePart ?? prefix + "pivotTables/nawa-" + token + ".xml"; var cachePart = prefix + "pivotCache/nawa-" + token + ".xml"; var recordsPart = prefix + "pivotCache/nawa-" + token + "-records.xml";
        var cacheId = workbook.Descendants(Sn + "pivotCache").Select(x => (uint?)x.Attribute("cacheId") ?? 0).DefaultIfEmpty(0u).Max() + 1;
        var cacheRid = "rNawaPivotCache" + token; var pivotRid = "rNawaPivot" + token; var recordsRid = "rNawaRecords";
        if (replacePart is not null)
        {
            var oldPivot = package.Xml(replacePart); cacheId = (uint?)oldPivot.Root!.Attribute("cacheId") ?? throw new InvalidDataException("The pivot has no cache ID.");
            if (Sheets(workbook).SelectMany(s => PivotParts(package, SheetPart(package, main, s))).Any(p => p.Part != replacePart && (uint?)p.Xml.Root!.Attribute("cacheId") == cacheId)) throw new DocumentOperationException("SHARED_PIVOT_CACHE", "This pivot shares its cache with another pivot. Create an independent native pivot before refreshing its data.");
            var cache = workbook.Descendants(Sn + "pivotCache").Single(c => (uint?)c.Attribute("cacheId") == cacheId); cacheRid = cache.Attribute(R + "id")!.Value; cachePart = package.RelatedPart(main, cacheRid);
            var oldCache = package.Xml(cachePart); recordsRid = oldCache.Root!.Attribute(R + "id")?.Value ?? throw new InvalidDataException("The pivot cache has no records relationship."); recordsPart = package.RelatedPart(cachePart, recordsRid);
            if (oldCache.Root.Element(Sn + "extLst") is { } oldExtensions) { cacheXml.Root!.Element(Sn + "extLst")?.Remove(); cacheXml.Root.Add(new XElement(oldExtensions)); }
        }
        ApplyPivotMemberSelection(pivotXml, cacheXml, headers, filters);
        pivotXml.Root!.SetAttributeValue("cacheId", cacheId); var location = pivotXml.Root.Element(Sn + "location")!;
        var outputReference = ColumnName(outputRange.C1) + outputRange.R1 + ":" + ColumnName(outputRange.C2) + outputRange.R2;
        location.SetAttributeValue("ref", outputReference); location.SetAttributeValue("firstHeaderRow", 0); location.SetAttributeValue("firstDataRow", 1); location.SetAttributeValue("firstDataCol", labelColumns);
        var configuration = (JsonObject)args.DeepClone(); configuration["sheetId"] = sourceId; configuration["destinationSheetId"] = destinationId; configuration["name"] = name; configuration["address"] = ColumnName(origin.Column) + origin.Row; configuration["stale"] = false;
        var extensions = pivotXml.Root.Element(Sn + "extLst"); if (extensions is null) { extensions = new XElement(Sn + "extLst"); pivotXml.Root.Add(extensions); }
        extensions.Add(new XElement(Sn + "ext", new XAttribute("uri", PivotExtension), new XElement(Nawa + "pivot", configuration.ToJsonString())));
        cacheXml.Root.SetAttributeValue(R + "id", recordsRid);
        package.SetXml(pivotPart, pivotXml); package.SetXml(cachePart, cacheXml); package.SetXml(recordsPart, template.Xml(generatedRecords));
        if (replacePart is null)
        {
            package.AddRelationship(pivotPart, "rNawaCache", R.NamespaceName + "/pivotCacheDefinition", "/" + cachePart);
            package.AddRelationship(cachePart, recordsRid, R.NamespaceName + "/pivotCacheRecords", "/" + recordsPart);
            package.AddRelationship(destinationPart, pivotRid, R.NamespaceName + "/pivotTable", "/" + pivotPart);
            package.AddRelationship(main, cacheRid, R.NamespaceName + "/pivotCacheDefinition", "/" + cachePart);
            package.AddContentType(pivotPart, "application/vnd.openxmlformats-officedocument.spreadsheetml.pivotTable+xml");
            package.AddContentType(cachePart, "application/vnd.openxmlformats-officedocument.spreadsheetml.pivotCacheDefinition+xml");
            package.AddContentType(recordsPart, "application/vnd.openxmlformats-officedocument.spreadsheetml.pivotCacheRecords+xml");
            var caches = workbook.Root!.Element(Sn + "pivotCaches");
            if (caches is null) { caches = new XElement(Sn + "pivotCaches"); var next = workbook.Root.Elements().FirstOrDefault(x => x.Name.LocalName is "smartTagPr" or "smartTagTypes" or "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst"); if (next is null) workbook.Root.Add(caches); else next.AddBeforeSelf(caches); }
            caches.Add(new XElement(Sn + "pivotCache", new XAttribute("cacheId", cacheId), new XAttribute(R + "id", cacheRid)));
        }
        if (previousRange is { } previous) foreach (var address in Addresses(previous)) SetCell(destination, new() { ["address"] = address, ["value"] = null });
        void Put(int r, int c, JsonNode? value) => SetCell(destination, new() { ["address"] = ColumnName(origin.Column + c) + (origin.Row + r), ["value"] = value });
        for (var c = 0; c < labelColumns; c++) Put(0, c, JsonValue.Create(rows.Length == 0 ? "Values" : rows[c]));
        var allColumns = totalColumn ? columnGroups.Append("__grand_total__").ToArray() : columnGroups;
        for (var c = 0; c < allColumns.Length; c++) for (var v = 0; v < values.Length; v++)
        {
            var label = allColumns[c] == "__grand_total__" ? "Grand total" : string.Join(" / ", (JsonNode.Parse(allColumns[c]) as JsonArray)?.Select(n => n?.ToString() ?? "(blank)") ?? []);
            Put(0, labelColumns + c * values.Length + v, JsonValue.Create((label.Length > 0 ? label + " · " : "") + values[v].Text("name")));
        }
        void Fill(int outputRow, IEnumerable<JsonNode?[]> group)
        {
            var recordsInGroup = group.ToArray();
            for (var c = 0; c < allColumns.Length; c++)
            {
                var filtered = allColumns[c] == "__grand_total__" ? recordsInGroup : recordsInGroup.Where(r => Key(r, columns) == allColumns[c]).ToArray();
                for (var v = 0; v < values.Length; v++) Put(outputRow, labelColumns + c * values.Length + v, AggregatePivot(filtered.Select(r => r[Header(values[v].Text("field"))]), values[v].Text("aggregate", "sum")));
            }
        }
        for (var r = 0; r < rowGroups.Length; r++)
        {
            var labels = JsonNode.Parse(rowGroups[r].Key) as JsonArray;
            for (var c = 0; c < labelColumns; c++) Put(r + 1, c, rows.Length == 0 ? JsonValue.Create("Values") : labels?[c]?.DeepClone() ?? JsonValue.Create("(blank)"));
            Fill(r + 1, rowGroups[r]);
        }
        if (totals && rows.Length > 0) { Put(outputHeight - 1, 0, JsonValue.Create("Grand total")); Fill(outputHeight - 1, records); }
        var styles = new SpreadsheetStyles(package, main); var headerStyle = styles.Apply(0, new() { ["bold"] = true, ["background"] = "#E8EFF7", ["border"] = "thin" }); styles.Save();
        for (var c = 0; c < outputWidth; c++) EnsureCell(destination, ColumnName(origin.Column + c) + origin.Row).SetAttributeValue("s", headerStyle);
        package.SetXml(destinationPart, destination);
        RefreshNativeSlicers(package, main, workbook, destinationPart, pivotPart);
    }
    private static XLCellValue PivotValue(JsonNode? value)
    {
        if (value is not JsonValue scalar) return Blank.Value;
        if (scalar.TryGetValue<bool>(out var boolean)) return boolean;
        if (scalar.TryGetValue<double>(out var number) && double.IsFinite(number)) return number;
        if (scalar.TryGetValue<decimal>(out var dec)) return (double)dec;
        if (scalar.TryGetValue<int>(out var integer)) return integer;
        return scalar.ToString();
    }
    private static XLPivotSummary PivotSummary(string operation) => operation switch
    {
        "sum" => XLPivotSummary.Sum, "count" => XLPivotSummary.Count, "countNumbers" => XLPivotSummary.CountNumbers,
        "average" => XLPivotSummary.Average, "min" => XLPivotSummary.Minimum, "max" => XLPivotSummary.Maximum, "product" => XLPivotSummary.Product,
        "stdev" => XLPivotSummary.StandardDeviation, "stdevp" => XLPivotSummary.PopulationStandardDeviation,
        "variance" => XLPivotSummary.Variance, "variancep" => XLPivotSummary.PopulationVariance,
        _ => throw new ArgumentException("Unsupported pivot aggregation.")
    };
    private static JsonNode? AggregatePivot(IEnumerable<JsonNode?> source, string operation)
    {
        var items = source.ToArray(); var numbers = items.OfType<JsonValue>().Where(v => !v.TryGetValue<string>(out _) && !v.TryGetValue<bool>(out _)).Select(v => double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).Where(double.IsFinite).ToArray();
        if (operation == "count") return JsonValue.Create(items.Count(v => v is not null && v.ToString().Length > 0));
        if (operation == "countNumbers") return JsonValue.Create(numbers.Length);
        if (numbers.Length == 0) return operation == "sum" ? JsonValue.Create(0) : null;
        var sum = numbers.Sum(); var mean = sum / numbers.Length;
        var result = operation switch
        {
            "sum" => sum, "average" => mean, "min" => numbers.Min(), "max" => numbers.Max(), "product" => numbers.Aggregate(1d, (a, b) => a * b),
            "stdev" or "variance" when numbers.Length < 2 => double.NaN,
            "stdev" => Math.Sqrt(numbers.Sum(n => (n - mean) * (n - mean)) / (numbers.Length - 1)),
            "stdevp" => Math.Sqrt(numbers.Sum(n => (n - mean) * (n - mean)) / numbers.Length),
            "variance" => numbers.Sum(n => (n - mean) * (n - mean)) / (numbers.Length - 1),
            "variancep" => numbers.Sum(n => (n - mean) * (n - mean)) / numbers.Length, _ => double.NaN
        };
        return double.IsFinite(result) ? JsonValue.Create(result) : JsonValue.Create("#DIV/0!");
    }
    private static void RemovePivot(ArchivePackage package, string main, XDocument workbook, string worksheet, string part, bool clearOutput)
    {
        var pivot = PivotParts(package, worksheet).FirstOrDefault(p => p.Part == part); if (pivot.Xml is null) throw new ArgumentException("Choose an existing pivot table ID on this sheet.");
        if (WorkbookSlicerCaches(package, main).Any(c => c.Xml.Descendants(X14 + "pivotTable").Any(p => p.Attribute("name")?.Value == pivot.Xml.Root?.Attribute("name")?.Value))) throw new DocumentOperationException("PIVOT_SLICER", "Delete the pivot's connected slicer controls before deleting this pivot.");
        if (clearOutput)
        {
            var sheet = package.Xml(worksheet); foreach (var address in Addresses(Range(pivot.Xml.Root!.Element(Sn + "location")!.Attribute("ref")!.Value))) SetCell(sheet, new() { ["address"] = address, ["value"] = null }); package.SetXml(worksheet, sheet);
        }
        var relationships = package.Xml(ArchivePackage.RelationshipsPart(worksheet)); relationships.Root!.Elements().Where(x => x.Attribute("Type")?.Value.EndsWith("/pivotTable", StringComparison.Ordinal) == true && ArchivePackage.ResolvePart(worksheet, x.Attribute("Target")!.Value) == part).Remove(); package.SetXml(ArchivePackage.RelationshipsPart(worksheet), relationships);
        package.Remove(part); package.Remove(ArchivePackage.RelationshipsPart(part)); var removed = new List<string> { part };
        var cacheId = pivot.Xml.Root!.Attribute("cacheId")?.Value;
        var stillUsed = Sheets(workbook).SelectMany(s => PivotParts(package, SheetPart(package, main, s))).Any(p => p.Xml.Root?.Attribute("cacheId")?.Value == cacheId);
        if (!stillUsed && workbook.Descendants(Sn + "pivotCache").FirstOrDefault(x => x.Attribute("cacheId")?.Value == cacheId) is { } cache)
        {
            var rid = cache.Attribute(R + "id")!.Value; var cachePart = package.RelatedPart(main, rid); var cacheXml = package.Xml(cachePart);
            if (cacheXml.Root?.Attribute(R + "id")?.Value is { } recordsRid) { var recordsPart = package.RelatedPart(cachePart, recordsRid); package.Remove(recordsPart); removed.Add(recordsPart); }
            package.Remove(cachePart); package.Remove(ArchivePackage.RelationshipsPart(cachePart)); removed.Add(cachePart); cache.Remove();
            var rels = package.Xml(ArchivePackage.RelationshipsPart(main)); rels.Root!.Elements().Where(x => x.Attribute("Id")?.Value == rid).Remove(); package.SetXml(ArchivePackage.RelationshipsPart(main), rels);
        }
        if (workbook.Root!.Element(Sn + "pivotCaches") is { HasElements: false } empty) empty.Remove();
        var types = package.Xml("[Content_Types].xml"); types.Root!.Elements().Where(x => removed.Contains((x.Attribute("PartName")?.Value ?? "").TrimStart('/'))).Remove(); package.SetXml("[Content_Types].xml", types);
    }
}
