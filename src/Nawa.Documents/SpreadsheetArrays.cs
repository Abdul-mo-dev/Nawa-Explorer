using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Nawa.Documents;

internal sealed partial class SpreadsheetDocumentFormat
{
    private static void GuardArrayStructure(XDocument xml, bool rows, int at, int count, bool deleting)
    {
        foreach (var formula in xml.Descendants(Sn + "f").Where(f => f.Attribute("t")?.Value is "array" or "dataTable"))
        {
            if (formula.Attribute("t")?.Value == "dataTable") throw new DocumentOperationException("UNSUPPORTED_FORMULA", "What-if data-table input/output references must remain intact; remove the data table before structural edits.");
            var bounds = Range(formula.Attribute("ref")?.Value ?? formula.Parent!.Attribute("r")!.Value, long.MaxValue);
            var first = rows ? bounds.R1 : bounds.C1; var last = rows ? bounds.R2 : bounds.C2;
            var crosses = deleting ? at <= last && at + count - 1 >= first && !(at <= first && at + count - 1 >= last) : at > first && at <= last;
            if (crosses) throw new DocumentOperationException("ARRAY_RANGE", "An array formula is one calculation range. Insert outside it or delete its entire row/column extent; a partial structural edit would split the array.");
        }
    }

    private static int? ApplyArrayOperation(ArchivePackage package, string main, XDocument workbook, XElement selected, XDocument xml, string part, string operation, JsonObject args)
    {
        if (operation is not ("set_array_formula" or "clear_array_formula")) return null;
        var bounds = Range(args.Required("range", 50)); var reference = ColumnName(bounds.C1) + bounds.R1 + ":" + ColumnName(bounds.C2) + bounds.R2;
        var addresses = Addresses(bounds).ToArray(); GuardPivotOutput(package, part, addresses);
        var affected = xml.Descendants(Sn + "f").Where(f => f.Attribute("t")?.Value is "array" or "dataTable")
            .Where(f => Overlaps(bounds, Range(f.Attribute("ref")?.Value ?? f.Parent!.Attribute("r")!.Value, long.MaxValue))).ToArray();
        foreach (var formula in affected)
        {
            var existing = Range(formula.Attribute("ref")?.Value ?? formula.Parent!.Attribute("r")!.Value, long.MaxValue);
            if (formula.Attribute("t")?.Value == "dataTable" || existing.C1 < bounds.C1 || existing.C2 > bounds.C2 || existing.R1 < bounds.R1 || existing.R2 > bounds.R2)
                throw new DocumentOperationException("ARRAY_RANGE", "Select the complete array range. What-if data tables cannot be replaced with ordinary array formulas.");
        }
        if (operation == "clear_array_formula" && affected.Length == 0) throw new ArgumentException("The selection contains no complete array formula.");
        if (xml.Descendants(Sn + "mergeCell").Any(m => Overlaps(bounds, Range(m.Attribute("ref")!.Value, long.MaxValue))))
            throw new DocumentOperationException("ARRAY_RANGE", "Array formulas cannot overlap merged cells.");
        foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(part))?.Root?.Elements() ?? [])
            if (relation.Attribute("Type")?.Value.EndsWith("/table", StringComparison.Ordinal) == true && Overlaps(bounds, Range(package.Xml(package.RelatedPart(part, relation.Attribute("Id")!.Value)).Root!.Attribute("ref")!.Value, long.MaxValue)))
                throw new DocumentOperationException("ARRAY_RANGE", "Array formula output cannot overlap a structured table.");
        var expression = operation == "set_array_formula" ? args.Required("formula", 8192).TrimStart('=') : "";
        if (operation == "set_array_formula" && expression.Length == 0) throw new ArgumentException("Supply an array formula.");
        EnsureCalculationCells(xml, addresses); var cells = xml.Descendants(Sn + "c").ToDictionary(c => c.Attribute("r")!.Value, StringComparer.Ordinal);
        foreach (var address in addresses)
        {
            var cell = cells[address]; cell.Elements().Where(n => n.Name == Sn + "f" || n.Name == Sn + "v" || n.Name == Sn + "is").Remove(); cell.Attribute("t")?.Remove();
        }
        if (operation == "set_array_formula")
        {
            var anchor = cells[addresses[0]]; var formula = new XElement(Sn + "f", new XAttribute("t", "array"), new XAttribute("ref", reference), expression);
            var extensions = anchor.Element(Sn + "extLst"); if (extensions is null) anchor.Add(formula); else extensions.AddBeforeSelf(formula);
        }
        package.SetXml(part, xml); return addresses.Length;
    }
}
