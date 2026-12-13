using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

public static partial class NativeChartRenderer
{
    private static void AxisText(SKCanvas canvas, string text, SKRect bounds, float size, float rotation)
    {
        if (Math.Abs(rotation) < .01f) { Text(canvas, text, bounds, size, false, "ctr"); return; }
        canvas.Save(); canvas.Translate(bounds.MidX, bounds.MidY); canvas.RotateDegrees(rotation);
        Text(canvas, text, new(-bounds.Width / 2, -size, bounds.Width / 2, size * 1.3f), size, false, "ctr");
        canvas.Restore();
    }

    private static void DataTable(SKCanvas canvas, JsonObject chart, JsonObject[] series, SKRect bounds, float unit)
    {
        var points = series.Select(s => Values(s).Length).DefaultIfEmpty().Max();
        if (points == 0 || bounds.Height < 15 || bounds.Width < 60) return;
        // A very dense table remains bounded and explicitly identifies omitted
        // columns; it never pretends that truncated source values do not exist.
        var columns = Math.Min(points, Math.Max(1, (int)(bounds.Width / (36 * unit)) - 1));
        var more = columns < points; var cells = columns + 1 + (more ? 1 : 0);
        var width = bounds.Width / cells; var height = bounds.Height / (series.Length + 1);
        var size = Math.Clamp(Math.Min(8 * unit, height * .64f), 3, 12);
        using var grid = new SKPaint { Color = new SKColor(167, 177, 189), StrokeWidth = .5f * unit, Style = SKPaintStyle.Stroke, IsAntialias = true };
        for (var row = 0; row <= series.Length; row++)
        for (var column = 0; column < cells; column++)
        {
            var rectangle = new SKRect(bounds.Left + column * width, bounds.Top + row * height, bounds.Left + (column + 1) * width, bounds.Top + (row + 1) * height);
            if (row == 0) Fill(canvas, rectangle, new SKColor(243, 245, 248));
            var options = chart["dataTableOptions"] as JsonObject;
            if (B(options, "horizontalBorders", true) && row > 0) canvas.DrawLine(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Top, grid);
            if (B(options, "verticalBorders", true) && column > 0) canvas.DrawLine(rectangle.Left, rectangle.Top, rectangle.Left, rectangle.Bottom, grid);
            string text;
            if (column == 0) text = row == 0 ? "" : S(series[row - 1], "name");
            else if (more && column == cells - 1) text = row == 0 ? "… +" + (points - columns) : "…";
            else if (row == 0) text = CategoryLabel(series[0], column - 1);
            else { var values = Values(series[row - 1]); text = column - 1 < values.Length && values[column - 1] is { } value ? Format(value, S(series[row - 1], "valueFormat", "General")) : ""; }
            var left = rectangle.Left + 3;
            if (row > 0 && column == 0 && B(chart["dataTableOptions"] as JsonObject, "legendKeys", true))
            { Fill(canvas, new(left, rectangle.MidY - 3, left + 6, rectangle.MidY + 3), SeriesColor(series[row - 1], row - 1)); left += 9; }
            Text(canvas, text, new(left, rectangle.Top + 1, rectangle.Right - 2, rectangle.Bottom), size, row == 0, column == 0 ? "l" : "ctr");
        }
        if (B(chart["dataTableOptions"] as JsonObject, "outline", true)) canvas.DrawRect(bounds, grid);
    }
}
