using System.Globalization;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed record SpreadsheetPrintOptions(string Paper = "A4", bool Landscape = false, double Scale = 1, bool FitColumns = false, int RepeatHeaderRows = 0, bool Gridlines = true, bool Headings = true, string? Range = null, bool Charts = true, bool UseWorkbookSetup = true);
public sealed record SpreadsheetPrintAxis(int Index, double Points);
public sealed record SpreadsheetPrintPage(IReadOnlyList<SpreadsheetPrintAxis> Rows, IReadOnlyList<SpreadsheetPrintAxis> Columns, double Scale);
public sealed record SpreadsheetPrintPlan(string SheetId, string SheetName, double Width, double Height, double Margin, double TitleHeight, double FooterHeight, double RowHeadingWidth, double ColumnHeadingHeight, IReadOnlyList<SpreadsheetPrintPage> Pages, IReadOnlyList<string> Warnings)
{
    public double RightMargin { get; init; } = Margin;
    public double TopMargin { get; init; } = Margin;
    public double BottomMargin { get; init; } = Margin;
    public JsonObject? WorkbookSettings { get; init; }
    public SpreadsheetPrintOptions Options { get; init; } = new();
}

/// <summary>Deterministic worksheet pagination; never mutates workbook bytes or cell values.</summary>
public static class SpreadsheetPrintLayout
{
    public const int MaximumPrintedCells = 250_000;
    public static SpreadsheetPrintOptions OptionsFromJson(JsonObject? input)
    {
        if (input is null) return new();
        bool Boolean(string name, bool fallback) => input[name] is null ? fallback : input[name] is JsonValue value && value.TryGetValue<bool>(out var result) ? result : throw new ArgumentException(name + " must be a Boolean.");
        double Scalar(string name, double fallback) => input[name] is null ? fallback : input[name] is JsonValue value && value.TryGetValue<double>(out var result) && double.IsFinite(result) ? result : double.TryParse(input[name]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result) ? result : throw new ArgumentException(name + " must be a finite number.");
        var repeated = Scalar("repeatHeaderRows", 0); if (repeated != Math.Truncate(repeated) || repeated is < 0 or > 100) throw new ArgumentException("repeatHeaderRows must be an integer from 0 to 100.");
        var layoutOverride = new[] { "paper", "landscape", "scale", "fitColumns", "repeatHeaderRows", "gridlines", "headings" }.Any(input.ContainsKey);
        return new(input["paper"]?.ToString() ?? "A4", Boolean("landscape", false), Scalar("scale", 1), Boolean("fitColumns", false), (int)repeated, Boolean("gridlines", true), Boolean("headings", true), input["range"]?.ToString(), Boolean("charts", true), Boolean("useWorkbookSetup", !layoutOverride));
    }
    public static SpreadsheetPrintPlan Create(JsonObject sheet, SpreadsheetPrintOptions? options = null)
    {
        options ??= new(); var original = options.UseWorkbookSetup ? sheet["printSettings"] as JsonObject : null;
        if (!double.IsFinite(options.Scale) || options.Scale is < .1 or > 4 || options.RepeatHeaderRows is < 0 or > 100) throw new ArgumentException("Choose scale 10–400% and at most 100 repeated header rows.");
        var warnings = original?["warnings"] is JsonArray sourceWarnings ? sourceWarnings.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList() : [];
        var (width, height) = Paper(options.Paper);
        if (original is not null)
        {
            var paper = (int)Number(original, "paperSize", 9);
            (width, height) = paper switch { 1 or 2 => Paper("Letter"), 3 or 4 => Paper("Tabloid"), 5 => Paper("Legal"), 7 => (522, 756), 8 => Paper("A3"), 9 or 10 => Paper("A4"), 11 => Paper("A5"), 12 => (708.66, 1000.63), 13 => Paper("B5"), _ => Paper("A4") };
            if (paper is not (1 or 2 or 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12 or 13)) warnings.Add("The workbook paper size has no native mapping; A4 was used.");
            if (original["paperWidth"] is not null && original["paperHeight"] is not null) { width = PaperMeasure(original["paperWidth"]!.ToString()); height = PaperMeasure(original["paperHeight"]!.ToString()); }
            options = options with { Landscape = Flag(original, "landscape"), Scale = Number(original, "scale", 1), Gridlines = Flag(original, "gridlines"), Headings = Flag(original, "headings") };
        }
        if (options.Landscape) (width, height) = (height, width);
        var left = original is null ? 30 : Number(original, "left", 50.4); var right = original is null ? 30 : Number(original, "right", 50.4);
        var top = original is null ? 30 : Number(original, "top", 54); var bottom = original is null ? 30 : Number(original, "bottom", 54);
        var title = original is null ? 25d : 0; var footer = original is null ? 21d : 0;
        var rowHeading = options.Headings ? 35d : 0; var columnHeading = options.Headings ? 18d : 0;
        var contentWidth = width - left - right; var contentHeight = height - top - bottom - title - footer;
        if (contentWidth < 20 || contentHeight < 20) throw new DocumentOperationException("PRINT_LAYOUT", "The selected paper and margins leave no usable print area.");
        var cells = (sheet["cells"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var areas = new List<(int C1, int R1, int C2, int R2)>();
        if (!string.IsNullOrWhiteSpace(options.Range)) areas.Add(ParseRange(options.Range));
        else if (Flag(original, "unsupportedAreas")) throw new DocumentOperationException("PRINT_REFERENCE", "The workbook print area cannot be resolved. Choose an explicit range or turn off workbook page setup before exporting.");
        else if (original?["areas"] is JsonArray { Count: > 0 } definedAreas) areas.AddRange(definedAreas.Select(n => ParseRange(n!.ToString())));
        else
        {
            var bounds = (C1: 1, R1: 1, C2: 1, R2: 1);
            foreach (var cell in cells) { var point = Point(cell["address"]?.ToString() ?? "A1"); bounds.C2 = Math.Max(bounds.C2, point.Column); bounds.R2 = Math.Max(bounds.R2, point.Row); }
            foreach (var node in (sheet["mergedRanges"] as JsonArray) ?? []) { if (node is null) continue; var merge = ParseRange(node.ToString()); bounds.C2 = Math.Max(bounds.C2, merge.C2); bounds.R2 = Math.Max(bounds.R2, merge.R2); }
            var imageLayout = new SpreadsheetImageLayout(sheet);
            foreach (var image in (sheet["images"] as JsonArray)?.OfType<JsonObject>() ?? []) { var rectangle = imageLayout.Bounds(image); var end = imageLayout.CellAt(rectangle.X + Math.Max(0, rectangle.Width - .01), rectangle.Y + Math.Max(0, rectangle.Height - .01)); bounds.C2 = Math.Max(bounds.C2, end.Column); bounds.R2 = Math.Max(bounds.R2, end.Row); }
            areas.Add(bounds);
        }
        if (areas.Sum(b => (long)(b.C2 - b.C1 + 1) * (b.R2 - b.R1 + 1)) > MaximumPrintedCells) throw new DocumentOperationException("PRINT_LIMIT", "The printable ranges exceed 250,000 cells. Select a smaller print area.");
        var rowSizes = new Dictionary<int, double>(); var hiddenRows = new HashSet<int>();
        foreach (var row in (sheet["rows"] as JsonArray)?.OfType<JsonObject>() ?? [])
        { var index = (int)Number(row, "index"); if (Flag(row, "hidden")) hiddenRows.Add(index); if (row["height"] is not null) rowSizes[index] = Math.Clamp(Number(row, "height"), 1, 409); }
        var columnDefinitions = (sheet["columns"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        SpreadsheetPrintAxis? Row(int index) => hiddenRows.Contains(index) ? null : new(index, rowSizes.GetValueOrDefault(index, 18.75));
        SpreadsheetPrintAxis? Column(int index)
        {
            var definition = columnDefinitions.LastOrDefault(c => index >= Number(c, "first") && index <= Number(c, "last"));
            return Flag(definition, "hidden") ? null : new(index, definition?["width"] is null ? 82.5 : Math.Clamp(Number(definition, "width") * 5.25 + 3.75, 3.75, 1342.5));
        }
        var rowBreaks = Flag(original, "fitToPage") ? [] : Breaks(original?["rowBreaks"]);
        var columnBreaks = Flag(original, "fitToPage") ? [] : Breaks(original?["columnBreaks"]);
        var pages = new List<SpreadsheetPrintPage>();
        foreach (var bounds in areas)
        {
            var rows = Enumerable.Range(bounds.R1, bounds.R2 - bounds.R1 + 1).Select(Row).OfType<SpreadsheetPrintAxis>().ToArray();
            var columns = Enumerable.Range(bounds.C1, bounds.C2 - bounds.C1 + 1).Select(Column).OfType<SpreadsheetPrintAxis>().ToArray();
            var repeatedRows = original?["repeatRows"] is JsonValue rowTitle ? Repeated(rowTitle.ToString(), true).Select(Row).OfType<SpreadsheetPrintAxis>().ToArray() : rows.Take(options.RepeatHeaderRows).ToArray();
            var repeatedColumns = original?["repeatColumns"] is JsonValue columnTitle ? Repeated(columnTitle.ToString(), false).Select(Column).OfType<SpreadsheetPrintAxis>().ToArray() : [];
            var repeatHeight = repeatedRows.Sum(r => r.Points); var repeatWidth = repeatedColumns.Sum(c => c.Points);
            var bodyRows = rows.Where(row => !repeatedRows.Any(repeated => repeated.Index == row.Index)).ToArray();
            var bodyColumns = columns.Where(column => !repeatedColumns.Any(repeated => repeated.Index == column.Index)).ToArray();
            var scale = options.Scale; if (!double.IsFinite(scale) || scale is < .1 or > 4) throw new DocumentOperationException("PRINT_LAYOUT", "The workbook print scale is outside 10–400 percent.");
            var fitWidth = Flag(original, "fitToPage") ? (int)Number(original, "fitWidth", 1) : options.FitColumns ? 1 : 0;
            var fitHeight = Flag(original, "fitToPage") ? (int)Number(original, "fitHeight", 1) : 0;
            if (fitWidth > 0 || fitHeight > 0)
            {
                scale = Math.Min(scale, 1);
                if (fitWidth > 0) scale = Math.Min(scale, contentWidth * fitWidth / Math.Max(1, bodyColumns.Sum(c => c.Points) + fitWidth * (repeatWidth + rowHeading)));
                if (fitHeight > 0) scale = Math.Min(scale, contentHeight * fitHeight / Math.Max(1, bodyRows.Sum(r => r.Points) + fitHeight * (repeatHeight + columnHeading)));
                if (scale < .1) throw new DocumentOperationException("PRINT_LAYOUT", "The selected fit dimensions require a scale below 10 percent. Increase the page count or narrow the print area.");
            }
            var availableWidth = contentWidth / scale - rowHeading; var availableHeight = contentHeight / scale - columnHeading;
            if (repeatHeight >= availableHeight * .75 || repeatWidth >= availableWidth * .75) throw new DocumentOperationException("PRINT_LAYOUT", "Repeated titles must leave room for worksheet data on each page.");
            var columnBands = Pack(bodyColumns, availableWidth - repeatWidth, columnBreaks, warnings).Select(band => repeatedColumns.Concat(band).ToArray()).ToArray();
            var rowBands = Pack(bodyRows, availableHeight - repeatHeight, rowBreaks, warnings).Select(band => repeatedRows.Concat(band).ToArray()).ToArray();
            IEnumerable<SpreadsheetPrintPage> ordered = original?["pageOrder"]?.ToString() == "downThenOver"
                ? columnBands.SelectMany(column => rowBands.Select(row => new SpreadsheetPrintPage(row, column, scale)))
                : rowBands.SelectMany(row => columnBands.Select(column => new SpreadsheetPrintPage(row, column, scale)));
            pages.AddRange(ordered); if (pages.Count > 500) throw new DocumentOperationException("PRINT_LIMIT", "The worksheet would produce more than 500 pages. Choose a smaller print area.");
        }
        if (cells.Any(c => c["calculationError"] is not null)) warnings.Add("Unavailable formula results are printed as #UNAVAILABLE. Resolve the source formula before relying on the printout.");
        return new(sheet["id"]?.ToString() ?? "", sheet["name"]?.ToString() ?? "Sheet", width, height, left, title, footer, rowHeading, columnHeading, pages, warnings.Distinct().ToArray())
        { RightMargin = right, TopMargin = top, BottomMargin = bottom, WorkbookSettings = original, Options = options };
    }
    private static HashSet<int> Breaks(JsonNode? node) => node is JsonArray array ? array.Select(n => int.TryParse(n?.ToString(), out var value) ? value : -1).Where(n => n >= 0).ToHashSet() : [];
    private static IEnumerable<int> Repeated(string reference, bool rows)
    {
        var parts = reference.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant().Split(':'); if (parts.Length != 2) throw new DocumentOperationException("PRINT_LAYOUT", "A print title must be a row or column range.");
        var first = rows ? int.Parse(parts[0], CultureInfo.InvariantCulture) : Point(parts[0] + "1").Column;
        var last = rows ? int.Parse(parts[1], CultureInfo.InvariantCulture) : Point(parts[1] + "1").Column;
        if (first < 1 || last < first || last - first >= 100 || last > (rows ? 1048576 : 16384)) throw new DocumentOperationException("PRINT_LAYOUT", "Repeat a valid range of at most 100 rows or columns.");
        return Enumerable.Range(first, last - first + 1);
    }
    private static IReadOnlyList<SpreadsheetPrintAxis[]> Pack(SpreadsheetPrintAxis[] items, double capacity, HashSet<int> manualBreaks, List<string> warnings)
    {
        if (capacity <= 0) throw new DocumentOperationException("PRINT_LAYOUT", "The page layout leaves no space for worksheet cells.");
        var result = new List<SpreadsheetPrintAxis[]>(); var current = new List<SpreadsheetPrintAxis>(); var used = 0d;
        foreach (var item in items)
        {
            if (current.Count > 0 && (used + item.Points > capacity || manualBreaks.Any(index => index >= current[^1].Index && index < item.Index))) { result.Add(current.ToArray()); current.Clear(); used = 0; }
            var size = Math.Min(item.Points, capacity); if (size < item.Points) warnings.Add("An oversized row or column was limited to the printable page area; its content may be clipped.");
            current.Add(item with { Points = size }); used += size;
        }
        if (current.Count > 0 || result.Count == 0) result.Add(current.ToArray()); return result;
    }
    private static (double Width, double Height) Paper(string paper) => paper switch { "Letter" => (612, 792), "Legal" => (612, 1008), "Tabloid" => (792, 1224), "A3" => (841.89, 1190.55), "A4" => (595.28, 841.89), "A5" => (419.53, 595.28), "B5" => (515.91, 728.5), _ => throw new ArgumentException("Choose Letter, Legal, Tabloid, A3, A4, A5 or B5 paper.") };
    private static double PaperMeasure(string measure)
    {
        var units = measure.EndsWith("mm", StringComparison.Ordinal) ? 72 / 25.4 : measure.EndsWith("cm", StringComparison.Ordinal) ? 72 / 2.54 : measure.EndsWith("in", StringComparison.Ordinal) ? 72 : measure.EndsWith("pt", StringComparison.Ordinal) ? 1 : 0;
        if (units == 0 || !double.TryParse(measure[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value * units is < 72 or > 4032) throw new DocumentOperationException("PRINT_LAYOUT", "The custom paper dimension is not supported.");
        return value * units;
    }
    public static (int C1, int R1, int C2, int R2) ParseRange(string reference)
    {
        var parts = reference.Replace("$", "", StringComparison.Ordinal).ToUpperInvariant().Split(':'); if (parts.Length is < 1 or > 2) throw new ArgumentException("Use a cell address or rectangular range such as A1:F50.");
        var first = Point(parts[0]); var last = Point(parts[^1]); if (first.Column > last.Column || first.Row > last.Row) throw new ArgumentException("Use an ordered rectangular range such as A1:F50."); return (first.Column, first.Row, last.Column, last.Row);
    }
    private static (int Column, int Row) Point(string address) { var point = SpreadsheetDocumentFormat.ParseAddress(address); return (point.Column, (int)point.Row); }
    private static double Number(JsonObject? node, string key, double fallback = 0) => double.TryParse(node?[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    private static bool Flag(JsonObject? node, string key) => node?[key]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
}
