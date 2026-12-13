using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static void GuardStructuralObjects(ArchivePackage package, string main, XDocument workbook, string sheetName, string sheetPart, bool rows, int at, int count, bool deleting)
    {
        bool Intersects(int first, int last) => deleting ? at <= last && at + count - 1 >= first : at > first && at <= last;
        foreach (var sheet in Sheets(workbook)) foreach (var (_, pivot) in PivotParts(package, SheetPart(package, main, sheet)))
        {
            if (SheetPart(package, main, sheet) == sheetPart && pivot.Root?.Element(Sn + "location")?.Attribute("ref")?.Value is { } range)
            {
                var bounds = Range(range, 1_000_000);
                if (Intersects(rows ? bounds.R1 : bounds.C1, rows ? bounds.R2 : bounds.C2)) throw new DocumentOperationException("PIVOT_OUTPUT", "Rows or columns cannot be inserted into or deleted through pivot output. Move the operation outside the pivot, or delete the pivot first.");
            }
        }
        foreach (var part in package.Names.Where(p => p.EndsWith(".xml", StringComparison.Ordinal) && p.Contains("pivotCache", StringComparison.Ordinal)).ToArray())
        {
            foreach (var source in package.Xml(part).Descendants(Sn + "worksheetSource").Where(s => string.Equals(s.Attribute("sheet")?.Value, sheetName, StringComparison.OrdinalIgnoreCase)))
            {
                if (source.Attribute("ref")?.Value is not { } range) continue; var bounds = Range(range, 1_000_000);
                if (!rows && Intersects(bounds.C1, bounds.C2) || rows && deleting && at <= bounds.R1 && at + count - 1 >= bounds.R1)
                    throw new DocumentOperationException("PIVOT_SOURCE", "This structural edit would change pivot source fields or remove its header. Delete/recreate the pivot before changing its source columns or header row.");
            }
        }
        foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(sheetPart))?.Root?.Elements() ?? [])
        {
            var type = relation.Attribute("Type")?.Value ?? "";
            if (type.EndsWith("/table", StringComparison.Ordinal))
            {
                var table = package.Xml(package.RelatedPart(sheetPart, relation.Attribute("Id")!.Value)); var bounds = Range(table.Root!.Attribute("ref")!.Value, 1_000_000);
                if (!rows && Intersects(bounds.C1, bounds.C2) || rows && deleting && (at <= bounds.R1 && at + count - 1 >= bounds.R1 || (int?)table.Root.Attribute("totalsRowCount") > 0 && at <= bounds.R2 && at + count - 1 >= bounds.R2))
                    throw new DocumentOperationException("TABLE_STRUCTURE", "This edit changes a structured table's fields, header, or totals row. Structural edits outside the table and inside its data rows remain supported; convert the table to a normal range before changing these fields.");
            }
            if (type.EndsWith("/vmlDrawing", StringComparison.Ordinal) || type.EndsWith("/threadedComment", StringComparison.Ordinal))
                throw new DocumentOperationException("UNSUPPORTED_REFERENCE_REWRITE", "This sheet has legacy drawing or threaded-comment anchors. Structural edits are refused so their cell locations remain intact.");
        }
    }
    private static void ShiftPivotReferences(ArchivePackage package, string main, XDocument workbook, string sheetName, string sheetId, bool rows, int at, int count, bool deleting)
    {
        foreach (var part in package.Names.Where(p => p.EndsWith(".xml", StringComparison.Ordinal) && p.Contains("pivotCache", StringComparison.Ordinal)).ToArray())
        {
            var xml = package.Xml(part); var changed = false;
            foreach (var source in xml.Descendants(Sn + "worksheetSource").Where(s => string.Equals(s.Attribute("sheet")?.Value, sheetName, StringComparison.OrdinalIgnoreCase)))
            {
                if (source.Attribute("ref") is not { } reference) continue; var shifted = SpreadsheetReferences.ShiftRange(reference.Value, rows, at, count, deleting);
                if (shifted == "#REF!") throw new DocumentOperationException("PIVOT_SOURCE", "This operation removes the complete pivot source. Delete the pivot first.");
                reference.Value = shifted; xml.Root!.SetAttributeValue("refreshOnLoad", "1"); changed = true;
            }
            if (changed) package.SetXml(part, xml);
        }
        foreach (var sheet in Sheets(workbook)) foreach (var (part, xml) in PivotParts(package, SheetPart(package, main, sheet)))
        {
            var changed = false;
            if (sheet.Attribute("sheetId")?.Value == sheetId && xml.Root?.Element(Sn + "location")?.Attribute("ref") is { } location) { location.Value = SpreadsheetReferences.ShiftRange(location.Value, rows, at, count, deleting); changed = true; }
            foreach (var metadata in xml.Descendants(Nawa + "pivot"))
            {
                var config = JsonNode.Parse(metadata.Value) as JsonObject ?? throw new InvalidDataException("Invalid native pivot metadata.");
                if (config.Text("sheetId") == sheetId) { config["range"] = SpreadsheetReferences.ShiftRange(config.Text("range"), rows, at, count, deleting); config["stale"] = true; changed = true; }
                if (config.Text("destinationSheetId") == sheetId) { config["address"] = SpreadsheetReferences.ShiftRange(config.Text("address"), rows, at, count, deleting); changed = true; }
                metadata.Value = config.ToJsonString();
            }
            if (changed) package.SetXml(part, xml);
        }
    }
    private static void MarkPivotsStale(ArchivePackage package, string main, XDocument workbook)
    {
        foreach (var sheet in Sheets(workbook)) foreach (var (part, xml) in PivotParts(package, SheetPart(package, main, sheet)))
        {
            var metadata = xml.Descendants(Nawa + "pivot").FirstOrDefault(); if (metadata is null) continue;
            var config = JsonNode.Parse(metadata.Value) as JsonObject; if (config is null) continue;
            config["stale"] = true; metadata.Value = config.ToJsonString(); package.SetXml(part, xml);
        }
    }
    private static void ShiftWorksheetMetadata(XDocument xml, bool rows, int at, int count, bool deleting)
    {
        if (!rows && xml.Root?.Element(Sn + "autoFilter") is { } filter && filter.Attribute("ref")?.Value is { } range)
        {
            var before = Range(range, long.MaxValue); var shifted = SpreadsheetReferences.ShiftRange(range, false, at, count, deleting);
            if (shifted != "#REF!")
            {
                var after = Range(shifted, long.MaxValue); var removedCondition = false;
                foreach (var field in filter.Elements(Sn + "filterColumn").ToArray())
                {
                    var absoluteColumn = before.C1 + ((int?)field.Attribute("colId") ?? 0);
                    var moved = SpreadsheetReferences.ShiftInterval(absoluteColumn, absoluteColumn, at, count, deleting);
                    if (moved is null) { removedCondition = true; field.Remove(); }
                    else field.SetAttributeValue("colId", moved.Value.First - after.C1);
                }
                // Native filters record precisely the rows they hide. Removing their
                // only filtered field restores those rows while retaining manual hides.
                if (removedCondition && !filter.Elements(Sn + "filterColumn").Any()) RestoreFilterHiddenRows(xml);
                else if (removedCondition) throw new DocumentOperationException("FILTER_STRUCTURE", "This deletion removes a field from a multi-column filter. Clear the filter before deleting its fields so row visibility can be recalculated safely.");
            }
            else RestoreFilterHiddenRows(xml);
        }
        if (rows) foreach (var filterRows in xml.Descendants(Nawa + "filterRows"))
        {
            filterRows.Value = string.Join(' ', filterRows.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => int.Parse(s, CultureInfo.InvariantCulture)).Select(i => SpreadsheetReferences.ShiftInterval(i, i, at, count, deleting)?.First).Where(i => i is not null));
        }
        foreach (var pane in xml.Descendants(Sn + "pane").Where(p => p.Attribute("state")?.Value is "frozen" or "frozenSplit"))
        {
            var key = rows ? "ySplit" : "xSplit"; var frozen = (int?)pane.Attribute(key) ?? 0;
            if (at <= frozen) pane.SetAttributeValue(key, Math.Max(0, deleting ? frozen - Math.Min(count, frozen - at + 1) : frozen + count));
        }
        foreach (var pageBreak in xml.Descendants(Sn + (rows ? "rowBreaks" : "colBreaks")).Elements(Sn + "brk").ToArray())
        {
            var id = (int?)pageBreak.Attribute("id") ?? 0; var moved = SpreadsheetReferences.ShiftInterval(id, id, at, count, deleting);
            if (moved is null) pageBreak.Remove(); else pageBreak.SetAttributeValue("id", moved.Value.First);
        }
    }
}
