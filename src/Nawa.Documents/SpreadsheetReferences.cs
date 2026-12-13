using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nawa.Documents;

/// <summary>A1 rewriting skips quoted string literals and preserves absolute flags.</summary>
internal static partial class SpreadsheetReferences
{
    [GeneratedRegex(@"(?<![\w.\]\[])(?:(?<sheet>'(?:[^']|'')+'|[\p{L}_\\][\p{L}\p{N}_.]*)!)?(?<first>\$?[A-Za-z]{1,3}\$?[1-9][0-9]{0,6})(?::(?<last>\$?[A-Za-z]{1,3}\$?[1-9][0-9]{0,6}))?(?![\w.(])", RegexOptions.CultureInvariant)]
    private static partial Regex References();
    [GeneratedRegex(@"(?<![\w.\]\[])(?:(?<sheet>'(?:[^']|'')+'|[\p{L}_\\][\p{L}\p{N}_.]*)!)(?=\$?[A-Za-z]{1,3}(?:\$?[1-9]|:)|\$?[1-9][0-9]*:|[\p{L}_])", RegexOptions.CultureInvariant)]
    private static partial Regex Qualifiers();
    [GeneratedRegex(@"^(?<ca>\$?)(?<c>[A-Za-z]+)(?<ra>\$?)(?<r>[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Cell();
    [GeneratedRegex(@"(?<![\w.])(?:(?<sheet>'(?:[^']|'')+'|[\p{L}_\\][\p{L}\p{N}_.]*)!)?(?<a>\$?[A-Za-z]{1,3}):(?<b>\$?[A-Za-z]{1,3})(?![\w.])|(?<![\w.])(?:(?<rsheet>'(?:[^']|'')+'|[\p{L}_\\][\p{L}\p{N}_.]*)!)?(?<ra>\$?[1-9][0-9]*):(?<rb>\$?[1-9][0-9]*)(?![\w.])", RegexOptions.CultureInvariant)]
    private static partial Regex EntireRanges();
    internal static string SheetName(string raw) => raw.StartsWith('\'') ? raw[1..^1].Replace("''", "'", StringComparison.Ordinal) : raw;
    internal static string QuoteSheet(string name) => "'" + name.Replace("'", "''", StringComparison.Ordinal) + "'";
    internal static string RenameSheet(string expression, string oldName, string? newName) => OutsideReferences(expression, part =>
    {
        RequireSafeReferences(part);
        if (newName is null)
        {
            part = References().Replace(part, match => match.Groups["sheet"].Success && string.Equals(SheetName(match.Groups["sheet"].Value), oldName, StringComparison.OrdinalIgnoreCase) ? "#REF!" : match.Value);
            part = EntireRanges().Replace(part, match => string.Equals(SheetName(match.Groups[match.Groups["ra"].Success ? "rsheet" : "sheet"].Value), oldName, StringComparison.OrdinalIgnoreCase) ? "#REF!" : match.Value);
        }
        return Qualifiers().Replace(part, match => string.Equals(SheetName(match.Groups["sheet"].Value), oldName, StringComparison.OrdinalIgnoreCase) ? newName is null ? "#REF!" : QuoteSheet(newName) + "!" : match.Value);
    });

    internal static string Copy(string expression, int columnDelta, int rowDelta) => OutsideReferences(expression, part =>
    {
        RequireSafeReferences(part);
        var cells = References().Replace(part, match =>
        {
        string Transform(string address)
        {
            var parsed = Cell().Match(address); var source = SpreadsheetDocumentFormat.ParseAddress(address.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant());
            var column = source.Column + (parsed.Groups["ca"].Length == 0 ? columnDelta : 0); var row = (int)source.Row + (parsed.Groups["ra"].Length == 0 ? rowDelta : 0);
            return column is < 1 or > 16384 || row is < 1 or > 1048576 ? "#REF!" : parsed.Groups["ca"].Value + SpreadsheetDocumentFormat.ColumnName(column) + parsed.Groups["ra"].Value + row.ToString(CultureInfo.InvariantCulture);
        }
        var qualifier = match.Groups["sheet"].Success ? match.Groups["sheet"].Value + "!" : "";
        return qualifier + Transform(match.Groups["first"].Value) + (match.Groups["last"].Success ? ":" + Transform(match.Groups["last"].Value) : "");
        });
        return EntireRanges().Replace(cells, match =>
        {
            var rows = match.Groups["ra"].Success; var qualifier = match.Groups[rows ? "rsheet" : "sheet"].Value;
            string Translate(string value)
            {
                var absolute = value.StartsWith('$'); var stripped = value.TrimStart('$');
                var original = rows ? int.Parse(stripped, CultureInfo.InvariantCulture) : SpreadsheetDocumentFormat.ParseAddress(stripped.ToUpperInvariant() + "1").Column;
                var moved = original + (absolute ? 0 : rows ? rowDelta : columnDelta);
                return moved < 1 || moved > (rows ? 1048576 : 16384) ? "#REF!" : (absolute ? "$" : "") + (rows ? moved.ToString(CultureInfo.InvariantCulture) : SpreadsheetDocumentFormat.ColumnName(moved));
            }
            var first = Translate(match.Groups[rows ? "ra" : "a"].Value); var last = Translate(match.Groups[rows ? "rb" : "b"].Value);
            return first == "#REF!" || last == "#REF!" ? "#REF!" : (qualifier.Length == 0 ? "" : qualifier + "!") + first + ":" + last;
        });
    });

    internal static string Shift(string expression, string contextSheet, string targetSheet, bool rows, int at, int count, bool deleting) => OutsideReferences(expression, part =>
    {
        RequireSafeReferences(part);
        var rewritten = References().Replace(part, match =>
        {
            var sheet = match.Groups["sheet"].Success ? SheetName(match.Groups["sheet"].Value) : contextSheet;
            if (!string.Equals(sheet, targetSheet, StringComparison.OrdinalIgnoreCase)) return match.Value;
            var range = ShiftRange(match.Groups["first"].Value + (match.Groups["last"].Success ? ":" + match.Groups["last"].Value : ""), rows, at, count, deleting);
            return range == "#REF!" ? range : (match.Groups["sheet"].Success ? match.Groups["sheet"].Value + "!" : "") + range;
        });
        return EntireRanges().Replace(rewritten, match =>
        {
            var isRow = match.Groups["ra"].Success;
            if (isRow != rows) return match.Value;
            var qualifier = match.Groups[isRow ? "rsheet" : "sheet"].Value; var sheet = qualifier.Length == 0 ? contextSheet : SheetName(qualifier);
            if (!string.Equals(sheet, targetSheet, StringComparison.OrdinalIgnoreCase)) return match.Value;
            var a = match.Groups[isRow ? "ra" : "a"].Value; var b = match.Groups[isRow ? "rb" : "b"].Value;
            int Value(string s) => isRow ? int.Parse(s.TrimStart('$'), CultureInfo.InvariantCulture) : SpreadsheetDocumentFormat.ParseAddress(s.TrimStart('$').ToUpperInvariant() + "1").Column;
            var interval = ShiftInterval(Value(a), Value(b), at, count, deleting);
            if (interval is null) return "#REF!";
            string Render(int value, string original) => (original.StartsWith('$') ? "$" : "") + (isRow ? value.ToString(CultureInfo.InvariantCulture) : SpreadsheetDocumentFormat.ColumnName(value));
            return (qualifier.Length == 0 ? "" : qualifier + "!") + Render(interval.Value.First, a) + ":" + Render(interval.Value.Last, b);
        });
    });

    internal static string Qualify(string expression, string sheet) => OutsideReferences(expression, part =>
    {
        var prefix = QuoteSheet(sheet) + "!";
        part = EntireRanges().Replace(part, m => m.Groups[m.Groups["ra"].Success ? "rsheet" : "sheet"].Success ? m.Value : prefix + m.Value);
        return References().Replace(part, m => m.Groups["sheet"].Success ? m.Value : prefix + m.Value);
    });

    // A cut moves references even when the original address was absolute. A
    // partially overlapping range cannot be represented as one rectangle; fail
    // the transaction rather than silently change that formula's meaning.
    internal static string Move(string expression, string contextSheet, string sourceSheet, string destinationSheet,
        (int C1, int R1, int C2, int R2) source, int columnDelta, int rowDelta) => OutsideReferences(expression, part =>
    {
        RequireSafeReferences(part);
        return References().Replace(part, match =>
        {
            var qualifier = match.Groups["sheet"].Value; var sheet = qualifier.Length == 0 ? contextSheet : SheetName(qualifier);
            if (!string.Equals(sheet, sourceSheet, StringComparison.OrdinalIgnoreCase)) return match.Value;
            var first = SpreadsheetDocumentFormat.ParseAddress(match.Groups["first"].Value.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant());
            var last = match.Groups["last"].Success ? SpreadsheetDocumentFormat.ParseAddress(match.Groups["last"].Value.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant()) : first;
            var c1 = Math.Min(first.Column, last.Column); var c2 = Math.Max(first.Column, last.Column); var r1 = Math.Min(first.Row, last.Row); var r2 = Math.Max(first.Row, last.Row);
            if (c2 < source.C1 || c1 > source.C2 || r2 < source.R1 || r1 > source.R2) return match.Value;
            if (c1 < source.C1 || c2 > source.C2 || r1 < source.R1 || r2 > source.R2) throw new DocumentOperationException("PARTIAL_RANGE_MOVE", "A formula partially overlaps the cut range. Move its entire referenced range, or copy and paste instead.");
            string Moved(string address)
            {
                var flags = Cell().Match(address); var cell = SpreadsheetDocumentFormat.ParseAddress(address.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant());
                return flags.Groups["ca"].Value + SpreadsheetDocumentFormat.ColumnName(cell.Column + columnDelta) + flags.Groups["ra"].Value + ((int)cell.Row + rowDelta).ToString(CultureInfo.InvariantCulture);
            }
            var prefix = qualifier.Length == 0 && string.Equals(contextSheet, destinationSheet, StringComparison.OrdinalIgnoreCase) ? "" : QuoteSheet(destinationSheet) + "!";
            return prefix + Moved(match.Groups["first"].Value) + (match.Groups["last"].Success ? ":" + Moved(match.Groups["last"].Value) : "");
        });
    });

    internal static IReadOnlyList<(string Sheet, string Range)> Enumerate(string expression, string contextSheet)
    {
        var result = new List<(string, string)>();
        OutsideReferences(expression, part =>
        {
            RequireSafeReferences(part);
            foreach (Match match in References().Matches(part)) result.Add((match.Groups["sheet"].Success ? SheetName(match.Groups["sheet"].Value) : contextSheet, (match.Groups["first"].Value + (match.Groups["last"].Success ? ":" + match.Groups["last"].Value : "")).Replace("$", "", StringComparison.Ordinal).ToUpperInvariant()));
            foreach (Match match in EntireRanges().Matches(part))
            {
                var rows = match.Groups["ra"].Success; var qualifier = match.Groups[rows ? "rsheet" : "sheet"].Value;
                var first = match.Groups[rows ? "ra" : "a"].Value.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant(); var last = match.Groups[rows ? "rb" : "b"].Value.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant();
                result.Add((qualifier.Length == 0 ? contextSheet : SheetName(qualifier), rows ? "A" + first + ":XFD" + last : first + "1:" + last + "1048576"));
            }
            return part;
        });
        return result;
    }

    internal static void RequireSafeReferences(string expression)
    {
        _ = SpreadsheetTableReferences.OutsideStructured(expression, part => part);
        if (Regex.IsMatch(expression, @"(?:'[^']*:[^']*'|[\p{L}\p{N}_]+:[\p{L}\p{N}_]+)!", RegexOptions.CultureInvariant))
            throw new DocumentOperationException("UNSUPPORTED_REFERENCE_REWRITE", "Three-dimensional sheet references cannot be rewritten safely by this operation.");
    }
    private static string OutsideReferences(string expression, Func<string, string> rewrite) => OutsideStrings(expression, part => SpreadsheetTableReferences.OutsideStructured(part, rewrite));

    internal static string ShiftRange(string range, bool rows, int at, int count, bool deleting)
    {
        var pair = range.Split(':'); var first = Cell().Match(pair[0]); var last = Cell().Match(pair[^1]);
        if (!first.Success || !last.Success) return range;
        var a = SpreadsheetDocumentFormat.ParseAddress(pair[0].Replace("$", "", StringComparison.Ordinal).ToUpperInvariant()); var b = SpreadsheetDocumentFormat.ParseAddress(pair[^1].Replace("$", "", StringComparison.Ordinal).ToUpperInvariant());
        var interval = ShiftInterval(rows ? (int)a.Row : a.Column, rows ? (int)b.Row : b.Column, at, count, deleting);
        if (interval is null) return "#REF!";
        string Render(Match parsed, (int Column, uint Row) old, int value)
        {
            var column = rows ? old.Column : value; var row = rows ? value : (int)old.Row;
            if (column > 16384 || row > 1048576) throw new DocumentOperationException("WORKSHEET_LIMIT", "The insertion would move cells or references beyond the worksheet boundary.");
            return parsed.Groups["ca"].Value + SpreadsheetDocumentFormat.ColumnName(column) + parsed.Groups["ra"].Value + row.ToString(CultureInfo.InvariantCulture);
        }
        var output = Render(first, a, interval.Value.First);
        return pair.Length == 1 ? output : output + ":" + Render(last, b, interval.Value.Last);
    }
    internal static (int First, int Last)? ShiftInterval(int first, int last, int at, int count, bool deleting)
    {
        if (!deleting) return (first >= at ? first + count : first, last >= at ? last + count : last);
        var end = at + count - 1; if (last < at) return (first, last); if (first > end) return (first - count, last - count);
        var from = first >= at ? at : first; var to = last > end ? last - count : at - 1;
        return from > to ? null : (from, to);
    }
    internal static string OutsideStrings(string expression, Func<string, string> rewrite)
    {
        var result = new StringBuilder(); var start = 0; var quoted = false;
        for (var i = 0; i < expression.Length; i++)
        {
            if (expression[i] != '"') continue;
            if (quoted && i + 1 < expression.Length && expression[i + 1] == '"') { i++; continue; }
            if (!quoted) { result.Append(rewrite(expression[start..i])); start = i; quoted = true; }
            else { result.Append(expression[start..(i + 1)]); start = i + 1; quoted = false; }
        }
        result.Append(quoted ? expression[start..] : rewrite(expression[start..])); return result.ToString();
    }
    internal static bool RefersTo(string expression, string contextSheet, string targetSheet, string targetAddress)
    {
        var found = false; var targets = targetAddress.Split(':'); var target = SpreadsheetDocumentFormat.ParseAddress(targets[0].Replace("$", "", StringComparison.Ordinal)); var targetEnd = SpreadsheetDocumentFormat.ParseAddress(targets[^1].Replace("$", "", StringComparison.Ordinal));
        OutsideStrings(expression, part =>
        {
            if (Regex.IsMatch(part, @"\b(?:INDIRECT|OFFSET)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) { found = true; return part; }
            foreach (Match match in References().Matches(part))
            {
                var sheet = match.Groups["sheet"].Success ? SheetName(match.Groups["sheet"].Value) : contextSheet;
                if (!string.Equals(sheet, targetSheet, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var first = SpreadsheetDocumentFormat.ParseAddress(match.Groups["first"].Value.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant());
                    var last = match.Groups["last"].Success ? SpreadsheetDocumentFormat.ParseAddress(match.Groups["last"].Value.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant()) : first;
                    if (targetEnd.Column >= Math.Min(first.Column, last.Column) && target.Column <= Math.Max(first.Column, last.Column) && targetEnd.Row >= Math.Min(first.Row, last.Row) && target.Row <= Math.Max(first.Row, last.Row)) found = true;
                }
                catch (ArgumentException) { }
            }
            foreach (Match match in EntireRanges().Matches(part))
            {
                var rows = match.Groups["ra"].Success; var qualifier = match.Groups[rows ? "rsheet" : "sheet"].Value;
                if (!string.Equals(qualifier.Length == 0 ? contextSheet : SheetName(qualifier), targetSheet, StringComparison.OrdinalIgnoreCase)) continue;
                var a = match.Groups[rows ? "ra" : "a"].Value.TrimStart('$'); var b = match.Groups[rows ? "rb" : "b"].Value.TrimStart('$');
                var first = rows ? int.Parse(a, CultureInfo.InvariantCulture) : SpreadsheetDocumentFormat.ParseAddress(a.ToUpperInvariant() + "1").Column;
                var last = rows ? int.Parse(b, CultureInfo.InvariantCulture) : SpreadsheetDocumentFormat.ParseAddress(b.ToUpperInvariant() + "1").Column;
                var position = rows ? (int)target.Row : target.Column; var end = rows ? (int)targetEnd.Row : targetEnd.Column; if (end >= Math.Min(first, last) && position <= Math.Max(first, last)) found = true;
            }
            return part;
        });
        return found;
    }
}
