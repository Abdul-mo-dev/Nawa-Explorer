using System.Globalization;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

public readonly record struct SpreadsheetImageRectangle(double X, double Y, double Width, double Height);

/// <summary>Worksheet image positions in logical pixels, including custom sizes and hidden cells.</summary>
public sealed class SpreadsheetImageLayout
{
    private sealed class Axis
    {
        private readonly double normal;
        private readonly int[] indexes;
        private readonly double[] deltas;
        internal Axis(double normal, Dictionary<int, double> sizes)
        {
            this.normal = normal; var sorted = sizes.OrderBy(p => p.Key).ToArray(); indexes = sorted.Select(p => p.Key).ToArray(); deltas = new double[sorted.Length + 1];
            for (var i = 0; i < sorted.Length; i++) deltas[i + 1] = deltas[i] + sorted[i].Value - normal;
        }
        internal double Position(int cell)
        {
            cell = Math.Max(1, cell); var count = Array.BinarySearch(indexes, cell); if (count < 0) count = ~count;
            return (cell - 1d) * normal + deltas[count];
        }
        internal int Cell(double position, int limit)
        {
            var first = 1; var last = limit; while (first < last) { var middle = first + (last - first + 1) / 2; if (Position(middle) <= position) first = middle; else last = middle - 1; } return first;
        }
    }
    private readonly Axis rows, columns;
    public SpreadsheetImageLayout(JsonObject sheet)
    {
        var rowSizes = new Dictionary<int, double>(); var columnSizes = new Dictionary<int, double>();
        foreach (var row in (sheet["rows"] as JsonArray)?.OfType<JsonObject>() ?? []) { var index = (int)N(row, "index"); if (index is < 1 or > 1048576) continue; rowSizes[index] = B(row, "hidden") ? 0 : Math.Max(0, N(row, "height", 18.75) * 96 / 72); }
        foreach (var column in (sheet["columns"] as JsonArray)?.OfType<JsonObject>() ?? []) for (var c = Math.Max(1, (int)N(column, "first")); c <= Math.Min(16384, (int)N(column, "last")); c++) columnSizes[c] = B(column, "hidden") ? 0 : Math.Max(0, N(column, "width", 15) * 7 + 5);
        rows = new(25, rowSizes); columns = new(110, columnSizes);
    }
    public double RowTop(int row) => rows.Position(row);
    public double ColumnLeft(int column) => columns.Position(column);
    public (int Row, int Column) CellAt(double x, double y) => (rows.Cell(Math.Max(0, y), 1048576), columns.Cell(Math.Max(0, x), 16384));
    public SpreadsheetImageRectangle Bounds(JsonObject image)
    {
        if (image["kind"]?.ToString() == "cell")
        {
            var at = SpreadsheetDocumentFormat.ParseAddress(image["address"]?.ToString() ?? "A1"); var x = ColumnLeft(at.Column); var y = RowTop((int)at.Row);
            return new(x, y, ColumnLeft(at.Column + 1) - x, RowTop((int)at.Row + 1) - y);
        }
        var from = image["from"] as JsonObject; var to = image["to"] as JsonObject;
        var left = from is null ? N(image, "x") : ColumnLeft((int)N(from, "column", 1)) + N(from, "x"); var top = from is null ? N(image, "y") : RowTop((int)N(from, "row", 1)) + N(from, "y");
        var right = to is null ? left + N(image, "width") : ColumnLeft((int)N(to, "column", 1)) + N(to, "x"); var bottom = to is null ? top + N(image, "height") : RowTop((int)N(to, "row", 1)) + N(to, "y");
        if (new[] { left, top, right, bottom }.Any(n => !double.IsFinite(n) || Math.Abs(n) > 1e10)) throw new InvalidDataException("The worksheet image has invalid coordinates.");
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
    private static double N(JsonObject value, string name, double fallback = 0) => double.TryParse(value[name]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : fallback;
    private static bool B(JsonObject value, string name) => value[name]?.ToString() is "true";
}
