using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Resolves structured table references only in the transient calculation workbook.</summary>
internal sealed class SpreadsheetTableReferences
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private sealed record Table(string Name, string Sheet, int FirstColumn, int FirstRow, int LastColumn, int LastRow,
        int HeaderRows, int TotalRows, string[] Columns);
    private readonly List<Table> tables = [];

    internal SpreadsheetTableReferences(ArchivePackage package, string main, XDocument workbook)
    {
        foreach (var sheet in workbook.Root?.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            var owner = package.RelatedPart(main, sheet.Attribute(ArchivePackage.RelationshipIds + "id")!.Value);
            foreach (var relation in package.OptionalXml(ArchivePackage.RelationshipsPart(owner))?.Root?.Elements() ?? [])
            {
                if (relation.Attribute("Type")?.Value.EndsWith("/table", StringComparison.Ordinal) != true || relation.Attribute("TargetMode")?.Value == "External") continue;
                var root = package.Xml(package.RelatedPart(owner, relation.Attribute("Id")!.Value)).Root!;
                var bounds = SpreadsheetPrintLayout.ParseRange(root.Attribute("ref")?.Value ?? throw new InvalidDataException("A table has no range."));
                var name = root.Attribute("displayName")?.Value ?? root.Attribute("name")?.Value ?? throw new InvalidDataException("A table has no name.");
                var fields = root.Element(S + "tableColumns")?.Elements(S + "tableColumn").Select(c => c.Attribute("name")?.Value ?? "").ToArray() ?? [];
                if (fields.Length != bounds.C2 - bounds.C1 + 1 || fields.Any(string.IsNullOrEmpty) || fields.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Length)
                    throw new InvalidDataException("Table fields must be nonempty, unique, and match the table width.");
                if (tables.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("Workbook table names must be unique.");
                tables.Add(new(name, sheet.Attribute("name")!.Value, bounds.C1, bounds.R1, bounds.C2, bounds.R2,
                    (int?)root.Attribute("headerRowCount") ?? 1, (int?)root.Attribute("totalsRowCount") ?? 0, fields));
            }
        }
    }

    internal string Expand(string formula, string contextSheet, string address)
    {
        var position = SpreadsheetDocumentFormat.ParseAddress(address);
        return SpreadsheetReferences.OutsideStrings(formula, part =>
        {
            var result = new StringBuilder();
            bool QualifiedTable(int afterSheet, string sheetName, out int end, out string replacement)
            {
                end = afterSheet; replacement = ""; if (afterSheet >= part.Length || part[afterSheet] != '!') return false;
                var begin = afterSheet + 1; if (begin >= part.Length || !IdentifierStart(part[begin])) return false;
                end = begin + 1; while (end < part.Length && IdentifierPart(part[end])) end++;
                var identifier = part[begin..end]; var table = tables.FirstOrDefault(t => string.Equals(t.Name, identifier, StringComparison.OrdinalIgnoreCase)); if (table is null) return false;
                if (!string.Equals(table.Sheet, sheetName, StringComparison.OrdinalIgnoreCase)) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "The structured table is qualified by a different worksheet.");
                var selector = "[#Data]"; if (end < part.Length && part[end] == '[') { var stop = StructuredEnd(part, end); selector = part[end..stop]; end = stop; }
                replacement = Resolve(table, selector, (int)position.Row); return true;
            }
            for (var i = 0; i < part.Length;)
            {
                var start = i;
                if (part[i] == '\'')
                {
                    // A quoted worksheet qualifier can contain spaces and apostrophes.
                    i++; while (i < part.Length) { if (part[i++] != '\'') continue; if (i < part.Length && part[i] == '\'') { i++; continue; } break; }
                    if (part[start..i].Contains('[')) throw new DocumentOperationException("EXTERNAL_FORMULA", "External workbook references are never fetched or substituted with saved values.");
                    if (QualifiedTable(i, SpreadsheetReferences.SheetName(part[start..i]), out var qualifiedEnd, out var qualifiedReference)) { result.Append(qualifiedReference); i = qualifiedEnd; continue; }
                    result.Append(part.AsSpan(start, i - start)); continue;
                }
                if (IdentifierStart(part[i]))
                {
                    i++; while (i < part.Length && IdentifierPart(part[i])) i++;
                    var name = part[start..i];
                    if (QualifiedTable(i, name, out var qualifiedEnd, out var qualifiedReference)) { result.Append(qualifiedReference); i = qualifiedEnd; continue; }
                    var table = tables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (i < part.Length && part[i] == '[')
                    {
                        var end = StructuredEnd(part, i);
                        if (table is null) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "A structured reference names an unknown table: " + name);
                        result.Append(Resolve(table, part[i..end], (int)position.Row)); i = end; continue;
                    }
                    if (table is not null && (i >= part.Length || part[i] is not ('(' or '!')))
                    { result.Append(Resolve(table, "[#Data]", (int)position.Row)); continue; }
                    result.Append(name); continue;
                }
                if (part[i] == '[')
                {
                    var end = StructuredEnd(part, i);
                    if (end < part.Length && (IdentifierStart(part[end]) || part[end] == '!'))
                        throw new DocumentOperationException("EXTERNAL_FORMULA", "External workbook references are never fetched or substituted with saved values.");
                    var table = tables.FirstOrDefault(t => string.Equals(t.Sheet, contextSheet, StringComparison.OrdinalIgnoreCase)
                        && position.Column >= t.FirstColumn && position.Column <= t.LastColumn && position.Row >= t.FirstRow && position.Row <= t.LastRow);
                    if (table is null) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "An unqualified structured reference must be inside a table.");
                    result.Append(Resolve(table, part[i..end], (int)position.Row)); i = end; continue;
                }
                result.Append(part[i++]);
            }
            return result.ToString();
        });
    }

    private static bool IdentifierStart(char value) => char.IsLetter(value) || value is '_' or '\\';
    private static bool IdentifierPart(char value) => char.IsLetterOrDigit(value) || value is '_' or '.' or '\\';

    /// <returns>The first position after the matching structured-reference bracket.</returns>
    internal static int StructuredEnd(string value, int start)
    {
        var depth = 0;
        for (var i = start; i < value.Length; i++)
        {
            if (value[i] == '\'' && i + 1 < value.Length && value[i + 1] is '[' or ']' or '#' or '@' or '\'') { i++; continue; }
            if (value[i] == '[') depth++;
            else if (value[i] == ']' && --depth == 0) return i + 1;
            if (depth > 4) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "The structured reference has excessive nesting.");
        }
        throw new DocumentOperationException("INVALID_FORMULA", "A structured reference has an unmatched bracket.");
    }

    /// <summary>Keep column labels opaque during A1 structural rewrites.</summary>
    internal static string OutsideStructured(string value, Func<string, string> rewrite)
    {
        var result = new StringBuilder(); var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '[') continue;
            var end = StructuredEnd(value, i);
            if (end < value.Length && (IdentifierStart(value[end]) || value[end] == '!') || value[..i].LastIndexOf('\'') > value[..i].LastIndexOf('!'))
                throw new DocumentOperationException("UNSUPPORTED_REFERENCE_REWRITE", "External workbook references cannot be rewritten by the native editor.");
            result.Append(rewrite(value[start..i])); result.Append(value.AsSpan(i, end - i)); i = end - 1; start = end;
        }
        result.Append(rewrite(value[start..])); return result.ToString();
    }

    private static string Resolve(Table table, string selector, int row)
    {
        var body = selector[1..^1]; var parts = new List<string>(); var colon = false; var thisRow = false;
        if (!body.Contains('[') && !body.StartsWith('@')) parts.Add(body);
        for (var i = parts.Count == 0 ? 0 : body.Length; i < body.Length;)
        {
            if (body[i] is ',' or ' ' or '\t') { i++; continue; }
            if (body[i] == ':') { colon = true; i++; continue; }
            if (body[i] == '@') { thisRow = true; i++; continue; }
            if (body[i] == '[') { var end = StructuredEnd(body, i); parts.Add(body[(i + 1)..(end - 1)]); i = end; }
            else { parts.Add(body[i..]); break; }
        }
        var flags = parts.Where(p => p.StartsWith('#')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = parts.Where(p => !p.StartsWith('#')).Select(Unescape).ToArray();
        if (flags.Contains("#This Row")) thisRow = true;
        if (flags.Any(f => f is not ("#All" or "#Data" or "#Headers" or "#Totals" or "#This Row") && !new[] { "#all", "#data", "#headers", "#totals", "#this row" }.Contains(f.ToLowerInvariant(), StringComparer.Ordinal)))
            throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "The table reference uses an unknown region selector.");
        var firstRow = table.FirstRow + table.HeaderRows; var lastRow = table.LastRow - table.TotalRows;
        if (flags.Contains("#All")) { firstRow = table.FirstRow; lastRow = table.LastRow; }
        else if (flags.Contains("#Headers") && flags.Contains("#Totals")) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "A disjoint header/totals reference must be expressed as separate formula arguments.");
        else
        {
            if (flags.Contains("#Headers")) { if (table.HeaderRows == 0) return "#REF!"; firstRow = table.FirstRow; if (!flags.Contains("#Data")) lastRow = table.FirstRow + table.HeaderRows - 1; }
            if (flags.Contains("#Totals")) { if (table.TotalRows == 0) return "#REF!"; lastRow = table.LastRow; if (!flags.Contains("#Data")) firstRow = table.LastRow - table.TotalRows + 1; }
        }
        if (thisRow) { if (row < table.FirstRow + table.HeaderRows || row > table.LastRow - table.TotalRows) return "#VALUE!"; firstRow = lastRow = row; }
        if (lastRow < firstRow) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "An empty structured data region has no calculable cell range.");
        var firstColumn = table.FirstColumn; var lastColumn = table.LastColumn;
        if (columns.Length > 0)
        {
            if (columns.Length > 2 || columns.Length == 2 && !colon) throw new DocumentOperationException("UNSUPPORTED_REFERENCE", "Use one table field or a contiguous field range.");
            int Index(string name) => Array.FindIndex(table.Columns, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            var first = Index(columns[0]); var last = Index(columns[^1]);
            if (first < 0 || last < first) return "#REF!";
            firstColumn += first; lastColumn = table.FirstColumn + last;
        }
        string Cell(int column, int number) => "$" + SpreadsheetDocumentFormat.ColumnName(column) + "$" + number.ToString(CultureInfo.InvariantCulture);
        return SpreadsheetReferences.QuoteSheet(table.Sheet) + "!" + Cell(firstColumn, firstRow) + (firstColumn == lastColumn && firstRow == lastRow ? "" : ":" + Cell(lastColumn, lastRow));
    }
    private static string Unescape(string value)
    {
        var result = new StringBuilder();
        for (var i = 0; i < value.Length; i++) { if (value[i] == '\'' && i + 1 < value.Length && value[i + 1] is '[' or ']' or '#' or '@' or '\'') i++; result.Append(value[i]); }
        return result.ToString();
    }
}
