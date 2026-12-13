using System.Globalization;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>One native vector chart renderer for worksheet previews, slide canvases and PDF export.</summary>
public static partial class NativeChartRenderer
{
    public static void Draw(SKCanvas canvas, JsonObject chart, SKRect bounds, string language = "en")
    {
        if (bounds.Width < 30 || bounds.Height < 30 || !float.IsFinite(bounds.Width + bounds.Height)) return;
        canvas.Save();
        try
        {
            canvas.ClipRect(bounds); Fill(canvas, bounds, Color(S(chart, "fill", "#FFFFFF"), SKColors.White));
            var rows = Rows(chart).Take(OfficeChartReader.MaximumSeries).ToArray(); var type = S(chart, "type", "column");
            if (chart["nativePreview"]?.ToString().Equals("false", StringComparison.OrdinalIgnoreCase) == true || rows.Length == 0)
            { Text(canvas, language switch { "ja" => "このグラフのプレビューは利用できません。元のグラフはファイルに保持されています。", "ar" => "معاينة هذا المخطط غير متاحة. المخطط الأصلي محفوظ في الملف.", _ => "This chart preview is unavailable. The original chart is preserved in the file." }, bounds, 12); return; }
            var title = S(chart, "title", S(chart, "chartTitle")); var unit = Math.Clamp(Math.Min(bounds.Width / 500, bounds.Height / 320), .6f, 2);
            var top = bounds.Top + 8 * unit; if (title.Length > 0) { Text(canvas, title, new(bounds.Left + 10, top, bounds.Right - 10, top + 24 * unit), 14 * unit, true, "ctr"); top += 28 * unit; }
            var legend = B(chart, "legend", true); var bottom = bounds.Bottom - (legend ? Math.Min(60, 18 * Math.Ceiling(rows.Length / 4d)) * unit : 8 * unit);
            var content = new SKRect(bounds.Left + 8 * unit, top, bounds.Right - 8 * unit, (float)bottom);
            var tableHeight = B(chart, "dataTable") ? Math.Min(content.Height * .43f, (rows.Length + 1) * 19 * unit) : 0;
            var tableBounds = new SKRect(content.Left, content.Bottom - tableHeight, content.Right, content.Bottom);
            if (tableHeight > 0) content.Bottom -= tableHeight + 3 * unit;
            switch (type)
            {
                case "pie": case "doughnut": Pie(canvas, rows, content, type == "doughnut", unit); break;
                case "radar": Radar(canvas, rows, content, unit); break;
                case "treemap": case "sunburst": Hierarchy(canvas, rows[0], content, type == "sunburst", unit); break;
                case "funnel": Funnel(canvas, rows[0], content, unit); break;
                case "boxWhisker": Boxes(canvas, rows, content, unit); break;
                case "surface": Surface(canvas, rows, content, unit); break;
                default:
                    if (type == "histogram" || type == "pareto") { chart = Histogram(chart, type == "pareto"); rows = Rows(chart).ToArray(); }
                    Cartesian(canvas, chart, rows, content, unit); break;
            }
            if (tableHeight > 0) DataTable(canvas, chart, rows, tableBounds, unit);
            if (legend && type is not ("pie" or "doughnut" or "treemap" or "sunburst"))
            {
                var columns = Math.Min(4, rows.Length); var width = bounds.Width / columns;
                for (var i = 0; i < rows.Length; i++)
                { var x = bounds.Left + i % columns * width + 8; var y = (float)bottom + 3 + i / columns * 17 * unit; Fill(canvas, new(x, y + 5, x + 8, y + 13), SeriesColor(rows[i], i)); Text(canvas, S(rows[i], "name"), new(x + 12, y, x + width - 8, y + 17 * unit), 9 * unit); }
            }
        }
        finally { canvas.Restore(); }
    }
    public static byte[] RenderPng(JsonObject chart, int width = 800, int height = 500, string language = "en")
    {
        if (width is < 30 or > 4096 || height is < 30 or > 4096) throw new ArgumentOutOfRangeException(nameof(width));
        using var surface = SKSurface.Create(new SKImageInfo(width, height)) ?? throw new InvalidOperationException("Cannot create chart surface."); Draw(surface.Canvas, chart, new(0, 0, width, height), language); using var image = surface.Snapshot(); using var data = image.Encode(SKEncodedImageFormat.Png, 100); return data.ToArray();
    }
    private sealed class Scale(double minimum, double maximum, bool reverse, double logBase)
    {
        public double Minimum { get; } = minimum;
        public double Maximum { get; } = maximum;
        public double Log { get; } = logBase;
        public double Fraction(double value)
        { var a = Log > 1 ? Math.Log(Minimum, Log) : Minimum; var b = Log > 1 ? Math.Log(Maximum, Log) : Maximum; var n = Log > 1 ? value > 0 ? Math.Log(value, Log) : double.NaN : value; var f = (n - a) / (b - a); return reverse ? 1 - f : f; }
        public IEnumerable<double> Ticks(JsonObject? axis)
        {
            if (Log > 1) { var start = Math.Ceiling(Math.Log(Minimum, Log)); var end = Math.Floor(Math.Log(Maximum, Log)); var stride = Math.Max(1, Math.Ceiling((end - start) / 10)); for (var i = start; i <= end; i += stride) yield return Math.Pow(Log, i); yield break; }
            var step = D(axis, "majorUnit"); if (step <= 0 || (Maximum - Minimum) / step > 100)
            { var raw = (Maximum - Minimum) / 5; var factor = Math.Pow(10, Math.Floor(Math.Log10(raw))); var n = raw / factor; step = (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * factor; }
            var first = Math.Ceiling(Minimum / step) * step; for (var i = 0; i < 102; i++) { var value = first + i * step; if (value > Maximum + step * .001) break; yield return value; }
        }
    }
    private static Scale Range(IEnumerable<double> source, JsonObject? axis = null, bool includeZero = true)
    {
        var log = D(axis, "logBase"); if (log is < 2 or > 1000) log = 0; var values = source.Where(n => double.IsFinite(n) && (log <= 1 || n > 0)).ToArray();
        var min = values.DefaultIfEmpty(log > 1 ? 1 : 0).Min(); var max = values.DefaultIfEmpty(log > 1 ? 10 : 1).Max();
        if (includeZero && log == 0) { min = Math.Min(0, min); max = Math.Max(0, max); }
        if (min == max) { if (log > 1) { min /= log; max *= log; } else { var pad = Math.Max(1, Math.Abs(min) * .1); min -= pad; max += pad; } }
        if (log == 0) { var raw = (max - min) / 5; var factor = Math.Pow(10, Math.Floor(Math.Log10(raw))); var n = raw / factor; var step = (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * factor; min = Math.Floor(min / step) * step; max = Math.Ceiling(max / step) * step; }
        if (Number(axis?["min"]) is { } userMin && (log == 0 || userMin > 0)) min = userMin;
        if (Number(axis?["max"]) is { } userMax && userMax > min) max = userMax;
        if (max <= min) max = log > 1 ? min * log : min + Math.Max(1, Math.Abs(min) * .1);
        return new(min, max, B(axis, "reversed"), log);
    }
    private static void Cartesian(SKCanvas canvas, JsonObject chart, JsonObject[] series, SKRect content, float unit)
    {
        var axes = chart["axes"] as JsonObject; var xa = axes?["x"] as JsonObject; var ya = axes?["y"] as JsonObject; var y2a = axes?["y2"] as JsonObject;
        var horizontal = series.All(s => S(s, "type", S(chart, "type")) == "bar"); var numericX = series.Any(s => S(s, "type") is "scatter" or "bubble"); var count = series.Select(s => Values(s).Length).DefaultIfEmpty().Max(); if (count == 0) return;
        var category = (series.FirstOrDefault(s => (s["categories"] as JsonArray)?.Count > 0)?["categories"] as JsonArray)?.Select(n => n?.ToString() ?? "").ToArray() ?? [];
        var data = series.Select(Values).ToArray(); var start = series.Select(s => new double[Values(s).Length]).ToArray(); var end = data.Select(d => d.Select(n => n ?? double.NaN).ToArray()).ToArray();
        var stacked = new Dictionary<string, (double[] Positive, double[] Negative)>();
        for (var s = 0; s < series.Length; s++)
        {
            var grouping = S(series[s], "grouping"); var kind = S(series[s], "type", S(chart, "type"));
            if (kind == "waterfall") { var sum = 0d; var totals = (series[s]["subtotals"] as JsonArray)?.Select(v => (int)D(v)).ToHashSet() ?? []; for (var i = 0; i < data[s].Length; i++) { var n = data[s][i] ?? 0; start[s][i] = totals.Contains(i) ? 0 : sum; end[s][i] = totals.Contains(i) ? n : sum + n; sum = end[s][i]; } continue; }
            if (grouping is not ("stacked" or "percentStacked")) continue; var key = S(series[s], "axis", "primary") + ":" + kind + ":" + grouping;
            if (!stacked.TryGetValue(key, out var stack)) stacked[key] = stack = (new double[count], new double[count]);
            for (var i = 0; i < data[s].Length; i++)
            {
                if (data[s][i] is not { } n) continue;
                if (grouping == "percentStacked") { var total = Enumerable.Range(0, series.Length).Where(t => S(series[t], "axis", "primary") == S(series[s], "axis", "primary") && S(series[t], "type") == kind && S(series[t], "grouping") == grouping).Sum(t => i < data[t].Length ? Math.Abs(data[t][i] ?? 0) : 0); n = total > 0 ? n / total : 0; }
                var values = n < 0 ? stack.Negative : stack.Positive; start[s][i] = values[i]; end[s][i] = values[i] += n;
            }
        }
        var ys = Range(Enumerable.Range(0, series.Length).Where(i => S(series[i], "axis") != "secondary").SelectMany(i => end[i].Concat(start[i])), ya);
        var secondary = Range(Enumerable.Range(0, series.Length).Where(i => S(series[i], "axis") == "secondary").SelectMany(i => end[i].Concat(start[i])), y2a);
        var xs = Range(series.SelectMany(s => (s["xValues"] as JsonArray ?? []).Select(Number).Where(n => n.HasValue).Select(n => n!.Value)), xa, false);
        var labelRotation = (float)Math.Clamp(D(xa, "labelRotation"), -90, 90);
        var labelHeight = (36 + MathF.Abs(MathF.Sin(labelRotation * MathF.PI / 180)) * 48) * unit;
        var hasSecondary = series.Any(s => S(s, "axis") == "secondary"); var plot = new SKRect(content.Left + 48 * unit, content.Top + 5 * unit, content.Right - (hasSecondary ? 48 : 12) * unit, content.Bottom - labelHeight);
        if (plot.Width < 10 || plot.Height < 10) return; Fill(canvas, plot, Color(S(chart, "plotFill", "transparent"), SKColors.Transparent));
        float Value(double n, Scale scale) => horizontal ? plot.Left + (float)scale.Fraction(n) * plot.Width : plot.Bottom - (float)scale.Fraction(n) * plot.Height;
        float Category(int i) { var f = (i + .5f) / count; if (B(xa, "reversed")) f = 1 - f; return horizontal ? plot.Top + plot.Height * f : plot.Left + plot.Width * f; }
        using var grid = new SKPaint { Color = new SKColor(210, 215, 221), StrokeWidth = .7f * unit, IsAntialias = true };
        void ValueAxis(Scale scale, JsonObject? axis, bool right)
        {
            if (B(axis, "hidden")) return; foreach (var n in scale.Ticks(axis))
            {
                var p = Value(n, scale); if (!float.IsFinite(p)) continue; if (!right && (axis is null || B(axis, "grid", true))) { if (horizontal) canvas.DrawLine(p, plot.Top, p, plot.Bottom, grid); else canvas.DrawLine(plot.Left, p, plot.Right, p, grid); }
                if (B(axis, "labelsHidden")) continue; var text = Format(n, S(axis, "format", "General"));
                Text(canvas, text, horizontal ? new(p - 30 * unit, plot.Bottom + 2, p + 30 * unit, plot.Bottom + 17 * unit) : right ? new(plot.Right + 4, p - 8 * unit, content.Right, p + 9 * unit) : new(content.Left, p - 8 * unit, plot.Left - 5, p + 9 * unit), 8 * unit, false, horizontal ? "ctr" : right ? "l" : "r");
            }
        }
        ValueAxis(ys, ya, false); if (hasSecondary) ValueAxis(secondary, y2a, true);
        if (numericX)
        { foreach (var n in xs.Ticks(xa)) { var p = plot.Left + (float)xs.Fraction(n) * plot.Width; canvas.DrawLine(p, plot.Top, p, plot.Bottom, grid); AxisText(canvas, Format(n, S(xa, "format", "General")), new(p - 30 * unit, plot.Bottom + 2, p + 30 * unit, plot.Bottom + labelHeight - 17 * unit), 8 * unit, labelRotation); } }
        else if (!B(xa, "hidden") && !B(xa, "labelsHidden"))
        { var step = Math.Max(1, (int)Math.Ceiling(count / Math.Max(2, (horizontal ? plot.Height : plot.Width) / (65 * unit)))); for (var i = 0; i < count; i += step) { var p = Category(i); var label = i < category.Length ? category[i] : (i + 1).ToString(CultureInfo.InvariantCulture); if (horizontal) Text(canvas, label, new(content.Left, p - 10 * unit, plot.Left - 4, p + 10 * unit), 8 * unit, false, "r"); else AxisText(canvas, label, new(p - 35 * unit, plot.Bottom + 3, p + 35 * unit, plot.Bottom + labelHeight - 17 * unit), 8 * unit, labelRotation); } }
        Text(canvas, S(xa, "title"), new(plot.Left, content.Bottom - 17 * unit, plot.Right, content.Bottom), 9 * unit, false, "ctr");
        if (S(ya, "title").Length > 0) { canvas.Save(); canvas.RotateDegrees(-90, content.Left + 9 * unit, plot.MidY); Text(canvas, S(ya, "title"), new(content.Left + 9 * unit - plot.Height / 2, plot.MidY - 9 * unit, content.Left + 9 * unit + plot.Height / 2, plot.MidY + 9 * unit), 9 * unit, false, "ctr"); canvas.Restore(); }
        var barIndices = Enumerable.Range(0, series.Length).Where(i => S(series[i], "type", S(chart, "type")) is "bar" or "column" or "waterfall").ToArray(); var clusters = barIndices.Select(i => S(series[i], "grouping") is "stacked" or "percentStacked" ? "stack:" + S(series[i], "axis") + S(series[i], "grouping") : "series:" + i).Distinct().ToArray();
        canvas.Save(); canvas.ClipRect(plot);
        for (var s = 0; s < series.Length; s++)
        {
            var row = series[s]; var type = S(row, "type", S(chart, "type", "column")); if (type == "stock") continue; var scale = S(row, "axis") == "secondary" ? secondary : ys; var color = SeriesColor(row, s);
            using var paint = new SKPaint { Color = color, IsAntialias = true, StrokeWidth = (float)D(row, "lineWidth", 1.5) * unit };
            if (S(row, "dash") is not ("" or "solid")) paint.PathEffect = SKPathEffect.CreateDash([5 * unit, 3 * unit], 0);
            var xValues = Numbers(row["xValues"]); var bubble = Numbers(row["bubbleSizes"]); var bubbleMax = bubble.Where(n => n > 0).Select(n => n!.Value).DefaultIfEmpty(1).Max();
            var points = new List<SKPoint>(); var bases = new List<SKPoint>();
            void Flush()
            {
                if (points.Count == 0) return;
                using var path = LinePath(points, B(row, "smooth"));
                if (type == "area" && !B(row, "noFill")) { for (var i = bases.Count - 1; i >= 0; i--) path.LineTo(bases[i]); path.Close(); paint.Style = SKPaintStyle.Fill; var old = paint.Color; paint.Color = color.WithAlpha(170); canvas.DrawPath(path, paint); paint.Color = old; }
                if (!B(row, "noLine") && (type is "line" or "area" || type == "scatter" && S(row, "scatterStyle") != "marker")) { paint.Style = SKPaintStyle.Stroke; canvas.DrawPath(path, paint); }
                points.Clear(); bases.Clear();
            }
            for (var i = 0; i < data[s].Length; i++)
            {
                var n = end[s][i]; if (!double.IsFinite(n)) { if (S(chart, "blanks") == "zero") n = 0; else { if (S(chart, "blanks") != "span") Flush(); continue; } }
                var value = Value(n, scale); if (!float.IsFinite(value)) { Flush(); continue; }
                var xx = type is "scatter" or "bubble" ? plot.Left + (float)xs.Fraction(i < xValues.Length && xValues[i] is { } xv ? xv : i + 1) * plot.Width : Category(i); var point = horizontal ? new SKPoint(value, xx) : new SKPoint(xx, value);
                if (!float.IsFinite(point.X + point.Y)) continue; var baseValue = Value(scale.Log > 1 ? scale.Minimum : start[s][i], scale); var style = row["pointStyles"]?[i.ToString(CultureInfo.InvariantCulture)] as JsonObject; var currentColor = Color(S(style, "color"), color); paint.Color = currentColor;
                if (type is "column" or "bar" or "waterfall")
                {
                    var cluster = Array.IndexOf(clusters, S(row, "grouping") is "stacked" or "percentStacked" ? "stack:" + S(row, "axis") + S(row, "grouping") : "series:" + s); var band = (horizontal ? plot.Height : plot.Width) / count; var usable = band * (float)(100 / (100 + D(row, "gapWidth", 100))); var width = usable / Math.Max(1, clusters.Length); var offset = -usable / 2 + cluster * width;
                    var rectangle = horizontal ? new SKRect(Math.Min(baseValue, value), xx + offset, Math.Max(baseValue, value), xx + offset + width) : new SKRect(xx + offset, Math.Min(baseValue, value), xx + offset + width, Math.Max(baseValue, value));
                    if (type == "waterfall") paint.Color = style is null ? n >= start[s][i] ? new SKColor(45, 140, 116) : new SKColor(232, 102, 63) : currentColor;
                    paint.Style = SKPaintStyle.Fill; if (!B(row, "noFill") && !B(style, "noFill")) { canvas.DrawRect(rectangle, paint); if (B(row, "depth")) Depth(canvas, rectangle, paint.Color, Math.Min(8 * unit, width * .3f)); }
                    if (type == "waterfall" && i > 0) { using var connector = new SKPaint { Color = SKColors.Gray, StrokeWidth = .7f * unit, IsAntialias = true }; canvas.DrawLine(Category(i - 1) + usable / 2, Value(start[s][i], scale), xx - usable / 2, Value(start[s][i], scale), connector); }
                }
                else if (type == "bubble") { var size = i < bubble.Length ? bubble[i] ?? 0 : 0; if (size > 0) { paint.Style = SKPaintStyle.Fill; paint.Color = currentColor.WithAlpha(150); canvas.DrawCircle(point, Math.Max(2 * unit, (float)Math.Sqrt(size / bubbleMax) * Math.Min(plot.Width, plot.Height) * .12f), paint); } }
                else { points.Add(point); bases.Add(horizontal ? new(baseValue, xx) : new(xx, baseValue)); if (S(row, "marker", type == "scatter" ? "circle" : "none") != "none") Marker(canvas, point, S(row, "marker", "circle"), (float)D(row, "markerSize", 5) * unit, currentColor); }
                if (i < 500) DataLabel(canvas, row, style, i, data[s][i] ?? 0, point, unit);
            }
            Flush();
            if (type is "line" or "scatter" or "column" or "area" or "bubble") Decorations(canvas, row, data[s], plot, scale, xs, count, numericX, unit);
        }
        if (series.Any(s => S(s, "type") == "stock")) Stock(canvas, series.Where(s => S(s, "type") == "stock").ToArray(), plot, ys, unit);
        canvas.Restore();
    }
    private static void Pie(SKCanvas canvas, JsonObject[] rows, SKRect bounds, bool doughnut, float unit)
    {
        var radius = Math.Min(bounds.Width * .45f, bounds.Height * .40f); var center = new SKPoint(bounds.MidX, bounds.MidY - 8 * unit); var ringCount = doughnut ? rows.Length : 1;
        for (var r = 0; r < ringCount; r++)
        {
            var values = Values(rows[r]); var total = values.Sum(v => Math.Abs(v ?? 0)); if (total <= 0) continue; var hole = doughnut ? (float)D(rows[r], "hole", .5) : 0; var ringWidth = radius * (1 - hole) / ringCount; var outer = radius - r * ringWidth; var inner = doughnut ? outer - ringWidth : 0; var angle = (float)D(rows[r], "firstAngle") - 90;
            for (var i = 0; i < values.Length; i++)
            {
                var sweep = (float)(Math.Abs(values[i] ?? 0) / total * 360); if (sweep <= 0) continue; var style = rows[r]["pointStyles"]?[i.ToString(CultureInfo.InvariantCulture)] as JsonObject; var midpoint = (angle + sweep / 2) * MathF.PI / 180; var explosion = (float)D(style, "explosion", D(rows[r], "explosion")) * radius * .5f; var c = new SKPoint(center.X + MathF.Cos(midpoint) * explosion, center.Y + MathF.Sin(midpoint) * explosion);
                using var path = Annulus(c, outer, inner, angle, sweep); using var paint = new SKPaint { Color = Color(S(style, "color"), Color(OfficeChartReader.Palette[i % OfficeChartReader.Palette.Length], SKColors.Blue)), IsAntialias = true, Style = B(style, "noFill") ? SKPaintStyle.Stroke : SKPaintStyle.Fill, StrokeWidth = unit }; canvas.DrawPath(path, paint);
                using var line = new SKPaint { Color = SKColors.White, IsAntialias = true, StrokeWidth = .7f * unit, Style = SKPaintStyle.Stroke }; canvas.DrawPath(path, line);
                var labelPoint = new SKPoint(c.X + MathF.Cos(midpoint) * outer * .72f, c.Y + MathF.Sin(midpoint) * outer * .72f); if (values.Length <= 50) DataLabel(canvas, rows[r], style, i, values[i] ?? 0, labelPoint, unit, total);
                if (r == 0 && i < 12) { var x = bounds.Left + i % 4 * bounds.Width / 4; var y = bounds.Bottom - 14 * unit * (3 - i / 4); Fill(canvas, new(x, y + 4, x + 7, y + 11), paint.Color); Text(canvas, CategoryLabel(rows[r], i), new(x + 11, y, x + bounds.Width / 4 - 4, y + 16 * unit), 8 * unit); }
                angle += sweep;
            }
        }
    }
    private static void Radar(SKCanvas canvas, JsonObject[] rows, SKRect bounds, float unit)
    {
        var count = rows.Max(s => Values(s).Length); if (count < 3) return; var radius = Math.Min(bounds.Width, bounds.Height) * .37f; var center = new SKPoint(bounds.MidX, bounds.MidY); var scale = Range(rows.SelectMany(s => Values(s).Where(n => n.HasValue).Select(n => n!.Value)));
        SKPoint Point(int i, double fraction) { var a = i * Math.Tau / count - Math.PI / 2; return new(center.X + (float)Math.Cos(a) * radius * (float)fraction, center.Y + (float)Math.Sin(a) * radius * (float)fraction); }
        using var grid = new SKPaint { Color = SKColors.LightGray, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = unit };
        for (var ring = 1; ring <= 5; ring++) { using var path = new SKPath(); for (var i = 0; i < count; i++) { var p = Point(i, ring / 5d); if (i == 0) path.MoveTo(p); else path.LineTo(p); } path.Close(); canvas.DrawPath(path, grid); }
        for (var i = 0; i < count; i++) { canvas.DrawLine(center, Point(i, 1), grid); if (i % Math.Max(1, count / 20) == 0) { var p = Point(i, 1.16); Text(canvas, CategoryLabel(rows[0], i), new(p.X - 40 * unit, p.Y - 9 * unit, p.X + 40 * unit, p.Y + 9 * unit), 8 * unit, false, "ctr"); } }
        for (var r = 0; r < rows.Length; r++) { using var path = new SKPath(); var values = Values(rows[r]); var color = SeriesColor(rows[r], r); for (var i = 0; i < count; i++) { var p = Point(i, scale.Fraction(i < values.Length ? values[i] ?? 0 : 0)); if (i == 0) path.MoveTo(p); else path.LineTo(p); if (S(rows[r], "radarStyle") == "marker") Marker(canvas, p, "circle", 4 * unit, color); } path.Close(); if (S(rows[r], "radarStyle") == "filled") { using var fill = new SKPaint { Color = color.WithAlpha(70), IsAntialias = true }; canvas.DrawPath(path, fill); } using var paint = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * unit }; canvas.DrawPath(path, paint); }
    }
    private static SKPath LinePath(IReadOnlyList<SKPoint> points, bool smooth)
    {
        var path = new SKPath(); if (points.Count == 0) return path; path.MoveTo(points[0]); for (var i = 1; i < points.Count; i++) { if (!smooth || points.Count < 3) path.LineTo(points[i]); else { var a = points[Math.Max(0, i - 2)]; var b = points[i - 1]; var c = points[i]; var d = points[Math.Min(points.Count - 1, i + 1)]; path.CubicTo(b.X + (c.X - a.X) / 6, b.Y + (c.Y - a.Y) / 6, c.X - (d.X - b.X) / 6, c.Y - (d.Y - b.Y) / 6, c.X, c.Y); } } return path;
    }
    private static SKPath Annulus(SKPoint center, float outer, float inner, float start, float sweep)
    { var path = new SKPath(); var a = start * MathF.PI / 180; path.MoveTo(center.X + MathF.Cos(a) * outer, center.Y + MathF.Sin(a) * outer); path.ArcTo(new(center.X - outer, center.Y - outer, center.X + outer, center.Y + outer), start, Math.Min(359.9999f, sweep), false); if (inner <= 0) path.LineTo(center); else { var end = (start + sweep) * MathF.PI / 180; path.LineTo(center.X + MathF.Cos(end) * inner, center.Y + MathF.Sin(end) * inner); path.ArcTo(new(center.X - inner, center.Y - inner, center.X + inner, center.Y + inner), start + sweep, -Math.Min(359.9999f, sweep), false); } path.Close(); return path; }
    private static void Depth(SKCanvas canvas, SKRect r, SKColor color, float d)
    { using var p = new SKPath(); p.MoveTo(r.Left, r.Top); p.LineTo(r.Left + d, r.Top - d); p.LineTo(r.Right + d, r.Top - d); p.LineTo(r.Right, r.Top); p.Close(); using var paint = new SKPaint { Color = new((byte)(color.Red * .8), (byte)(color.Green * .8), (byte)(color.Blue * .8)), IsAntialias = true }; canvas.DrawPath(p, paint); p.Reset(); p.MoveTo(r.Right, r.Top); p.LineTo(r.Right + d, r.Top - d); p.LineTo(r.Right + d, r.Bottom - d); p.LineTo(r.Right, r.Bottom); p.Close(); canvas.DrawPath(p, paint); }
    private static void Marker(SKCanvas c, SKPoint p, string shape, float size, SKColor color)
    { using var paint = new SKPaint { Color = color, IsAntialias = true, StrokeWidth = Math.Max(1, size / 5) }; var r = size / 2; if (shape is "x" or "plus" or "star") { c.DrawLine(p.X - r, p.Y, p.X + r, p.Y, paint); c.DrawLine(p.X, p.Y - r, p.X, p.Y + r, paint); if (shape != "plus") { c.DrawLine(p.X - r, p.Y - r, p.X + r, p.Y + r, paint); c.DrawLine(p.X - r, p.Y + r, p.X + r, p.Y - r, paint); } } else if (shape == "square") c.DrawRect(p.X - r, p.Y - r, size, size, paint); else if (shape is "triangle" or "diamond") { using var path = new SKPath(); path.MoveTo(p.X, p.Y - r); path.LineTo(p.X + r, shape == "triangle" ? p.Y + r : p.Y); if (shape == "diamond") path.LineTo(p.X, p.Y + r); path.LineTo(p.X - r, shape == "triangle" ? p.Y + r : p.Y); path.Close(); c.DrawPath(path, paint); } else c.DrawCircle(p, r, paint); }
    private static void DataLabel(SKCanvas canvas, JsonObject series, JsonObject? point, int index, double value, SKPoint p, float unit, double total = 0)
    { var settings = point?["label"] as JsonObject ?? series["labels"] as JsonObject; if (settings is null || B(settings, "hidden")) return; var pieces = new List<string>(); if (S(settings, "text").Length > 0) pieces.Add(S(settings, "text")); else { if (B(settings, "category")) pieces.Add(CategoryLabel(series, index)); if (B(settings, "series")) pieces.Add(S(series, "name")); if (B(settings, "value")) pieces.Add(Format(value, S(settings, "format", S(series, "valueFormat", "General")))); if (B(settings, "percent") && total > 0) pieces.Add((Math.Abs(value) / total).ToString("P0", CultureInfo.InvariantCulture)); } if (pieces.Count == 0) return; var y = S(settings, "position") == "ctr" ? p.Y - 8 * unit : p.Y - 20 * unit; Text(canvas, string.Join(" · ", pieces), new(p.X - 45 * unit, y, p.X + 45 * unit, y + 20 * unit), 8 * unit, false, "ctr"); }
    private static void Text(SKCanvas canvas, string text, SKRect bounds, float size, bool bold = false, string align = "l")
    { if (text.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return; if (text.Length > 300) text = text[..299] + "…"; SlideRenderer.DrawText(canvas, new JsonObject { ["text"] = text, ["baseFontSize"] = size * .75, ["insetLeft"] = 0, ["insetRight"] = 0, ["insetTop"] = 0, ["insetBottom"] = 0, ["paragraphs"] = new JsonArray(new JsonObject { ["text"] = text, ["alignment"] = align, ["runs"] = new JsonArray(new JsonObject { ["text"] = text, ["fontSize"] = size * .75, ["fontFamily"] = "Arial", ["color"] = "#26303B", ["bold"] = bold }) }) }, bounds); }
    private static void Fill(SKCanvas canvas, SKRect rect, SKColor color) { if (color.Alpha == 0) return; using var paint = new SKPaint { Color = color, IsAntialias = true }; canvas.DrawRect(rect, paint); }
    private static IEnumerable<JsonObject> Rows(JsonObject chart) => (chart["series"] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static double?[] Values(JsonObject row) => Numbers(row["values"]);
    private static double?[] Numbers(JsonNode? values) => (values as JsonArray)?.Take(OfficeChartReader.MaximumPoints).Select(Number).ToArray() ?? [];
    private static double? Number(JsonNode? n) => double.TryParse(n?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && Math.Abs(v) <= 1e100 ? v : null;
    private static string S(JsonObject? node, string key, string fallback = "") => node?[key]?.ToString() ?? fallback;
    private static double D(JsonObject? node, string key, double fallback = 0) => Number(node?[key]) ?? fallback;
    private static double D(JsonNode? n) => Number(n) ?? 0;
    private static bool B(JsonObject? node, string key, bool fallback = false) => node?[key] is { } n ? n.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) || n.ToString() == "1" : fallback;
    private static SKColor Color(string text, SKColor fallback) => SKColor.TryParse(text, out var color) ? color : fallback;
    private static SKColor SeriesColor(JsonObject series, int index) => Color(S(series, "color"), Color(OfficeChartReader.Palette[index % OfficeChartReader.Palette.Length], SKColors.Blue));
    private static string CategoryLabel(JsonObject row, int index) => row["categories"] is JsonArray a && index < a.Count ? a[index]?.ToString() ?? "" : (index + 1).ToString(CultureInfo.InvariantCulture);
    private static string Format(double number, string format) { if (format is "" or "General") return number.ToString("G4", CultureInfo.InvariantCulture); try { return new ExcelNumberFormat.NumberFormat(format).Format(number, CultureInfo.InvariantCulture); } catch (FormatException) { return number.ToString("G4", CultureInfo.InvariantCulture); } }
}
