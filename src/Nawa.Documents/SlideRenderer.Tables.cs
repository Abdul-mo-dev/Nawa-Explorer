using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

public sealed partial class SlideRenderer
{
    private static void DrawTable(SKCanvas canvas, JsonObject shape, SKRect rect)
    {
        var textRows = (shape["rows"] as JsonArray)?.OfType<JsonArray>().ToArray() ?? []; var styleRows = (shape["tableCells"] as JsonArray)?.OfType<JsonArray>().ToArray() ?? [];
        var rowCount = Math.Max(textRows.Length, styleRows.Length); if (rowCount == 0) return;
        var columnCount = (shape["columnWidths"] as JsonArray)?.Count ?? textRows.Select(r => r.Count).DefaultIfEmpty().Max(); if (columnCount == 0) return;
        if (rowCount > 2048 || columnCount > 512 || (long)rowCount * columnCount > 100000) throw new DocumentOperationException("TABLE_LIMIT", "The table exceeds the bounded native table layout budget.");
        static double[] Coordinates(JsonArray? input, int count, float size)
        {
            var measures = Enumerable.Range(0, count).Select(i => input is not null && i < input.Count && double.TryParse(input[i]?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0 ? n : 1).ToArray(); var total = measures.Sum(); var offsets = new double[count + 1];
            for (var i = 0; i < count; i++) offsets[i + 1] = offsets[i] + size * measures[i] / total; return offsets;
        }
        var xs = Coordinates(shape["columnWidths"] as JsonArray, columnCount, rect.Width); var ys = Coordinates(shape["rowHeights"] as JsonArray, rowCount, rect.Height); var rtl = shape.Bool("tableRtl"); var covered = new bool[rowCount, columnCount];
        using (var background = new SKPaint { Color = Color(shape.Text("tableBackground", "transparent"), SKColors.Transparent) }) canvas.DrawRect(rect, background);
        var boxes = new List<(JsonObject Style, SKRect Rect)>();
        for (var r = 0; r < rowCount; r++)
        {
            var texts = r < textRows.Length ? textRows[r] : new JsonArray(); var styles = r < styleRows.Length ? styleRows[r] : new JsonArray(); var entries = Math.Max(texts.Count, styles.Count);
            for (var c = 0; c < entries; c++)
            {
                var source = c < styles.Count ? styles[c] as JsonObject : null; var column = (int)(source?.Number("gridColumn", c) ?? c); if (column < 0 || column >= columnCount || covered[r, column] || source?.Bool("horizontalMerge") == true || source?.Bool("verticalMerge") == true) continue;
                var columns = Math.Clamp((int)(source?.Number("columnSpan", 1) ?? 1), 1, columnCount - column); var rows = Math.Clamp((int)(source?.Number("rowSpan", 1) ?? 1), 1, rowCount - r);
                for (var y = r; y < r + rows; y++) for (var x = column; x < column + columns; x++) covered[y, x] = true;
                var x1 = rtl ? rect.Width - xs[column + columns] : xs[column]; var x2 = rtl ? rect.Width - xs[column] : xs[column + columns]; var cell = new SKRect(rect.Left + (float)x1, rect.Top + (float)ys[r], rect.Left + (float)x2, rect.Top + (float)ys[r + rows]);
                var style = source is null ? new JsonObject { ["text"] = c < texts.Count ? texts[c]?.ToString() ?? "" : "", ["baseFontSize"] = 13, ["paragraphs"] = new JsonArray(new JsonObject { ["text"] = c < texts.Count ? texts[c]?.ToString() ?? "" : "", ["runs"] = new JsonArray(new JsonObject { ["text"] = c < texts.Count ? texts[c]?.ToString() ?? "" : "", ["fontSize"] = 13 }) }) } : (JsonObject)source.DeepClone();
                using var fill = new SKPaint { Color = Color(style.Text("fill", "transparent"), SKColors.Transparent), IsAntialias = true };
                if (style["gradient"] is JsonObject gradient && gradient["stops"] is JsonArray stops && stops.Count > 1)
                {
                    var ordered = stops.OfType<JsonObject>().OrderBy(s => s.Number("position")).ToArray(); var colors = ordered.Select(s => Color(s.Text("color"), SKColors.Transparent)).ToArray(); var positions = ordered.Select(s => (float)Math.Clamp(s.Number("position"), 0, 1)).ToArray(); var radians = gradient.Number("angle") * Math.PI / 180; var dx = (float)Math.Cos(radians) * cell.Width / 2; var dy = (float)Math.Sin(radians) * cell.Height / 2;
                    fill.Color = SKColors.White; fill.Shader = gradient.Bool("radial") ? SKShader.CreateRadialGradient(new(cell.MidX, cell.MidY), Math.Max(cell.Width, cell.Height) / 2, colors, positions, SKShaderTileMode.Clamp) : SKShader.CreateLinearGradient(new(cell.MidX - dx, cell.MidY - dy), new(cell.MidX + dx, cell.MidY + dy), colors, positions, SKShaderTileMode.Clamp);
                }
                canvas.DrawRect(cell, fill); boxes.Add((style, cell));
            }
        }
        // Paint each merged area once, then all borders, then rich text. Adjacent
        // fills cannot cover half of an already-painted shared edge.
        foreach (var (style, cell) in boxes)
        {
            foreach (var (name, value) in style["borders"] as JsonObject ?? new())
            {
                if (value is not JsonObject border) continue; var side = rtl ? name switch { "left" => "right", "right" => "left", _ => name } : name;
                var (start, end) = side switch { "left" => (new SKPoint(cell.Left, cell.Top), new SKPoint(cell.Left, cell.Bottom)), "right" => (new SKPoint(cell.Right, cell.Top), new SKPoint(cell.Right, cell.Bottom)), "top" => (new SKPoint(cell.Left, cell.Top), new SKPoint(cell.Right, cell.Top)), "bottom" => (new SKPoint(cell.Left, cell.Bottom), new SKPoint(cell.Right, cell.Bottom)), "diagonalDown" => (new SKPoint(cell.Left, cell.Top), new SKPoint(cell.Right, cell.Bottom)), "diagonalUp" => (new SKPoint(cell.Left, cell.Bottom), new SKPoint(cell.Right, cell.Top)), _ => (default(SKPoint), default(SKPoint)) };
                var width = Math.Clamp((float)border.Number("width", 1), 0, 50); if (width <= 0) continue; using var pen = new SKPaint { Color = Color(border.Text("color", "transparent"), SKColors.Transparent), StrokeWidth = width, IsAntialias = true, Style = SKPaintStyle.Stroke };
                var dash = border.Text("dash", "solid"); using var pattern = dash switch { "dot" or "sysDot" => SKPathEffect.CreateDash([width, width * 2], 0), "dash" or "sysDash" or "lgDash" => SKPathEffect.CreateDash([width * 4, width * 2], 0), "dashDot" or "sysDashDot" => SKPathEffect.CreateDash([width * 4, width * 2, width, width * 2], 0), _ => null }; pen.PathEffect = pattern;
                if (border.Text("compound") == "dbl" && side is "left" or "right" or "top" or "bottom")
                { var vertical = side is "left" or "right"; var offset = width / 3; pen.StrokeWidth = offset; canvas.DrawLine(start.X + (vertical ? -offset : 0), start.Y + (vertical ? 0 : -offset), end.X + (vertical ? -offset : 0), end.Y + (vertical ? 0 : -offset), pen); canvas.DrawLine(start.X + (vertical ? offset : 0), start.Y + (vertical ? 0 : offset), end.X + (vertical ? offset : 0), end.Y + (vertical ? 0 : offset), pen); }
                else canvas.DrawLine(start, end, pen);
            }
        }
        foreach (var (style, cell) in boxes) DrawText(canvas, style, cell);
    }
}
