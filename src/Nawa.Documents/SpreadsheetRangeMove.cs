using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static int MoveClipboardRange(ArchivePackage package, string main, XDocument workbook, XElement destinationSheet, XDocument destination, string destinationPart, JsonObject args)
    {
        var sourceSheet = Sheets(workbook).FirstOrDefault(s => s.Attribute("sheetId")?.Value == args.Required("sourceSheetId", 100)) ?? throw new ArgumentException("The cut worksheet no longer exists.");
        var sourcePart = SheetPart(package, main, sourceSheet); var sameSheet = sourcePart == destinationPart;
        var source = sameSheet ? destination : package.Xml(sourcePart); EditableWorksheet(source); NormalizeSharedFormulas(source);
        var range = Range(args.Required("sourceRange", 50), 10000); var at = ParseAddress(args.Required("address", 20).ToUpperInvariant());
        var target = (C1: at.Column, R1: (int)at.Row, C2: at.Column + range.C2 - range.C1, R2: (int)at.Row + range.R2 - range.R1);
        if (target.C2 > 16384 || target.R2 > 1048576) throw new ArgumentException("The cut range extends beyond the worksheet boundary.");
        if (sameSheet && range == target) return 0;
        var dx = target.C1 - range.C1; var dy = target.R1 - range.R1; var sourceName = sourceSheet.Attribute("name")!.Value; var destinationName = destinationSheet.Attribute("name")!.Value;
        var sourceAddresses = Addresses(range).ToHashSet(StringComparer.OrdinalIgnoreCase); var targetAddresses = Addresses(target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        GuardPivotOutput(package, sourcePart, sourceAddresses); GuardPivotOutput(package, destinationPart, targetAddresses);
        foreach (var (part, bounds) in new[] { (sourcePart, range), (destinationPart, target) })
            foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(part))?.Root?.Elements().Where(r => r.Attribute("Type")?.Value.EndsWith("/table", StringComparison.Ordinal) == true) ?? [])
            {
                var table = package.Xml(package.RelatedPart(part, relation.Attribute("Id")!.Value));
                if (table.Root?.Attribute("ref")?.Value is { } tableRange && Overlaps(bounds, Range(tableRange, long.MaxValue))) throw new DocumentOperationException("TABLE_RANGE_MOVE", "Copy cells in a structured table, or convert the table to an ordinary range before cutting its cells.");
            }
        // Relationships for notes and external hyperlinks are sheet-owned. Keep
        // those intact rather than strand them at their old cell addresses.
        foreach (var (xml, addresses) in new[] { (source, sourceAddresses), (destination, targetAddresses) })
            if (xml.Descendants(Sn + "hyperlink").Any(h => h.Attribute("ref") is { } reference && Addresses(Range(reference.Value, 10000)).Any(addresses.Contains))) throw new DocumentOperationException("LINK_RANGE_MOVE", "Move hyperlink cells with Copy, or remove their links before using Cut.");
        foreach (var (part, addresses) in new[] { (sourcePart, sourceAddresses), (destinationPart, targetAddresses) })
            foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(part))?.Root?.Elements().Where(r => r.Attribute("Type")?.Value.Contains("comment", StringComparison.OrdinalIgnoreCase) == true) ?? [])
            {
                var comments = package.Xml(package.RelatedPart(part, relation.Attribute("Id")!.Value));
                if (comments.Descendants().Attributes("ref").Any(reference => addresses.Contains(reference.Value))) throw new DocumentOperationException("COMMENT_RANGE_MOVE", "Copy annotated cells, or remove their notes/comments before cutting the range.");
            }
        var movedMerges = new List<string>();
        foreach (var merge in source.Descendants(Sn + "mergeCell").ToArray())
        {
            var bounds = Range(merge.Attribute("ref")!.Value); if (!Overlaps(bounds, range)) continue;
            if (bounds.C1 < range.C1 || bounds.C2 > range.C2 || bounds.R1 < range.R1 || bounds.R2 > range.R2) throw new ArgumentException("Cut the entire merged cell.");
            movedMerges.Add(ColumnName(bounds.C1 + dx) + (bounds.R1 + dy) + ":" + ColumnName(bounds.C2 + dx) + (bounds.R2 + dy)); merge.Remove();
        }
        foreach (var merge in destination.Descendants(Sn + "mergeCell").ToArray())
        {
            var bounds = Range(merge.Attribute("ref")!.Value); if (!Overlaps(bounds, target)) continue;
            if (bounds.C1 < target.C1 || bounds.C2 > target.C2 || bounds.R1 < target.R1 || bounds.R2 > target.R2) throw new ArgumentException("The destination partly overlaps a merged cell.");
            merge.Remove();
        }
        var snapshot = source.Descendants(Sn + "c").Where(c => sourceAddresses.Contains(c.Attribute("r")!.Value)).Select(c => new XElement(c)).ToArray();
        // SetCell is also the central array/data-table write guard. Evaluate all
        // source/destination cells before replacing any XML snapshots.
        foreach (var address in sourceAddresses) SetCell(source, new() { ["address"] = address, ["value"] = null });
        foreach (var address in targetAddresses) SetCell(destination, new() { ["address"] = address, ["value"] = null });
        source.Descendants(Sn + "c").Where(c => sourceAddresses.Contains(c.Attribute("r")!.Value)).Remove();
        destination.Descendants(Sn + "c").Where(c => targetAddresses.Contains(c.Attribute("r")!.Value)).Remove();
        foreach (var cell in snapshot)
        {
            var original = ParseAddress(cell.Attribute("r")!.Value); cell.SetAttributeValue("r", ColumnName(original.Column + dx) + ((int)original.Row + dy));
            if (!sameSheet && cell.Element(Sn + "f") is { } formula) formula.Value = SpreadsheetReferences.Qualify(formula.Value, sourceName);
            PutCell(destination, cell);
        }
        TransferCutRules(source, destination, range, target, dx, dy, sourceName, sameSheet, "dataValidation");
        TransferCutRules(source, destination, range, target, dx, dy, sourceName, sameSheet, "conditionalFormatting");
        if (movedMerges.Count > 0)
        {
            var merges = destination.Root!.Element(Sn + "mergeCells"); if (merges is null) { merges = new XElement(Sn + "mergeCells"); InsertWorksheetElement(destination, merges); }
            foreach (var reference in movedMerges) merges.Add(new XElement(Sn + "mergeCell", new XAttribute("ref", reference)));
        }
        foreach (var xml in new[] { source, destination }) if (xml.Root!.Element(Sn + "mergeCells") is { } merges) { if (merges.HasElements) merges.SetAttributeValue("count", merges.Elements().Count()); else merges.Remove(); }
        package.SetXml(sourcePart, source); package.SetXml(destinationPart, destination);
        RewriteWorkbookReferences(package, main, workbook, sourceName, (formula, context) => SpreadsheetReferences.Move(formula, context, sourceName, destinationName, range, dx, dy));
        return sourceAddresses.Count;
    }

    private static void TransferCutRules(XDocument source, XDocument destination, (int C1, int R1, int C2, int R2) range, (int C1, int R1, int C2, int R2) target,
        int dx, int dy, string sourceName, bool sameSheet, string kind)
    {
        var sourceParent = kind == "dataValidation" ? source.Root!.Element(Sn + "dataValidations") : source.Root;
        var destinationParent = kind == "dataValidation" ? destination.Root!.Element(Sn + "dataValidations") : destination.Root;
        var transferred = new List<XElement>();
        foreach (var rule in sourceParent?.Elements(Sn + kind).ToArray() ?? [])
        {
            var keep = new List<string>(); var moved = new List<string>();
            foreach (var reference in (rule.Attribute("sqref")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var bounds = Range(reference, long.MaxValue); if (!Overlaps(bounds, range)) { keep.Add(reference); continue; }
                var overlap = (C1: Math.Max(bounds.C1, range.C1), R1: Math.Max(bounds.R1, range.R1), C2: Math.Min(bounds.C2, range.C2), R2: Math.Min(bounds.R2, range.R2));
                keep.AddRange(RemainingRectangles(bounds, overlap).Select(RangeReference));
                moved.Add(RangeReference((overlap.C1 + dx, overlap.R1 + dy, overlap.C2 + dx, overlap.R2 + dy)));
            }
            if (moved.Count == 0) continue;
            GuardCutRule(rule, kind);
            var copy = new XElement(rule); copy.SetAttributeValue("sqref", string.Join(' ', moved));
            if (!sameSheet) foreach (var formula in copy.Descendants().Where(e => e.Name == Sn + "formula" || e.Name == Sn + "formula1" || e.Name == Sn + "formula2")) formula.Value = SpreadsheetReferences.Qualify(formula.Value, sourceName);
            transferred.Add(copy); if (keep.Count == 0) rule.Remove(); else rule.SetAttributeValue("sqref", string.Join(' ', keep));
        }
        foreach (var rule in destinationParent?.Elements(Sn + kind).ToArray() ?? [])
        {
            var keep = new List<string>();
            foreach (var reference in (rule.Attribute("sqref")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var bounds = Range(reference, long.MaxValue);
                if (!Overlaps(bounds, target)) keep.Add(reference);
                else { GuardCutRule(rule, kind); keep.AddRange(RemainingRectangles(bounds, (Math.Max(bounds.C1, target.C1), Math.Max(bounds.R1, target.R1), Math.Min(bounds.C2, target.C2), Math.Min(bounds.R2, target.R2))).Select(RangeReference)); }
            }
            if (keep.Count == 0) rule.Remove(); else rule.SetAttributeValue("sqref", string.Join(' ', keep));
        }
        if (transferred.Count > 0 && destinationParent is null) { destinationParent = new XElement(Sn + "dataValidations"); InsertWorksheetElement(destination, destinationParent); }
        foreach (var rule in transferred) { if (kind == "conditionalFormatting") InsertWorksheetElement(destination, rule); else destinationParent!.Add(rule); }
        foreach (var xml in new[] { source, destination })
        {
            if (xml.Root!.Element(Sn + "dataValidations") is { } rules) { if (rules.HasElements) rules.SetAttributeValue("count", rules.Elements().Count()); else rules.Remove(); }
            var priority = 1; foreach (var conditional in xml.Descendants(Sn + "cfRule").OrderBy(r => (int?)r.Attribute("priority") ?? int.MaxValue)) conditional.SetAttributeValue("priority", priority++);
        }
    }
    private static void GuardCutRule(XElement rule, string kind)
    {
        static bool Number(string value) => double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
        if (kind == "conditionalFormatting")
        {
            if (rule.Elements(Sn + "cfRule").Any(r => r.Attribute("type")?.Value != "cellIs" || r.Elements(Sn + "formula").Any(f => !Number(f.Value))))
                throw new DocumentOperationException("CONDITIONAL_RANGE_MOVE", "Copy cells with formula-based conditional formatting, or clear that rule before cutting them. Its relative rule must not be rewritten ambiguously.");
            return;
        }
        var type = rule.Attribute("type")?.Value ?? "none"; var first = rule.Element(Sn + "formula1")?.Value ?? "";
        var safe = type == "none" || type == "list" && first.StartsWith('"') && first.EndsWith('"') || type is "whole" or "decimal" or "date" or "time" or "textLength" && rule.Elements().Where(e => e.Name == Sn + "formula1" || e.Name == Sn + "formula2").All(f => Number(f.Value));
        if (!safe) throw new DocumentOperationException("VALIDATION_RANGE_MOVE", "Copy cells with formula-based validation, or remove that rule before cutting them. Literal lists and constant numeric validation can be moved safely.");
    }
    private static string RangeReference((int C1, int R1, int C2, int R2) range) => ColumnName(range.C1) + range.R1 + (range.C1 == range.C2 && range.R1 == range.R2 ? "" : ":" + ColumnName(range.C2) + range.R2);
    private static IEnumerable<(int C1, int R1, int C2, int R2)> RemainingRectangles((int C1, int R1, int C2, int R2) bounds, (int C1, int R1, int C2, int R2) removed)
    {
        if (bounds.R1 < removed.R1) yield return (bounds.C1, bounds.R1, bounds.C2, removed.R1 - 1);
        if (bounds.R2 > removed.R2) yield return (bounds.C1, removed.R2 + 1, bounds.C2, bounds.R2);
        if (bounds.C1 < removed.C1) yield return (bounds.C1, removed.R1, removed.C1 - 1, removed.R2);
        if (bounds.C2 > removed.C2) yield return (removed.C2 + 1, removed.R1, bounds.C2, removed.R2);
    }
}
