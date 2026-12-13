using System.Globalization;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

public static partial class NativeChartRenderer
{
    private static void Funnel(SKCanvas canvas, JsonObject row, SKRect area, float unit)
    {
        var values = Values(row); var max = values.Where(v => v > 0).Select(v => v!.Value).DefaultIfEmpty(1).Max(); var height = area.Height / Math.Max(1, values.Length);
        for (var i = 0; i < values.Length; i++)
        { var width = (float)Math.Max(0, (values[i] ?? 0) / max) * area.Width * .75f; var y = area.Top + height * i; Fill(canvas, new(area.MidX - width / 2, y + unit, area.MidX + width / 2, y + height - unit), Color(OfficeChartReader.Palette[i % OfficeChartReader.Palette.Length], SKColors.Blue)); if (height >= 14) Text(canvas, CategoryLabel(row, i) + "  " + Format(values[i] ?? 0, "General"), new(area.Left, y + 2, area.Right, y + height), 10 * unit, false, "ctr"); }
    }
    private sealed class HierarchyNode(string name, int index)
    {
        public string Name { get; } = name; public int Index { get; } = index; public double Value { get; set; } public List<HierarchyNode> Children { get; } = [];
        public double Sum => Children.Count == 0 ? Math.Max(0, Value) : Children.Sum(n => n.Sum);
    }
    private static void Hierarchy(SKCanvas canvas, JsonObject row, SKRect area, bool sunburst, float unit)
    {
        var root = new HierarchyNode("", 0); var levels = (row["levels"] as JsonArray)?.OfType<JsonArray>().Take(12).ToArray() ?? []; var values = Values(row);
        for (var i = 0; i < values.Length; i++)
        {
            var current = root; for (var level = 0; level < Math.Max(1, levels.Length); level++)
            { var name = levels.Length == 0 ? CategoryLabel(row, i) : i < levels[level].Count ? levels[level][i]?.ToString() ?? "" : ""; if (name.Length == 0) continue; var child = current.Children.FirstOrDefault(n => n.Name == name); if (child is null) { child = new(name, level == 0 ? current.Children.Count : current.Index); current.Children.Add(child); } current = child; } current.Value += Math.Max(0, values[i] ?? 0);
        }
        if (root.Sum <= 0) return;
        SKColor NodeColor(HierarchyNode node, int depth) { var color = Color(OfficeChartReader.Palette[node.Index % OfficeChartReader.Palette.Length], SKColors.Blue); var tint = Math.Min(.55, depth * .12); return new((byte)(color.Red + (255 - color.Red) * tint), (byte)(color.Green + (255 - color.Green) * tint), (byte)(color.Blue + (255 - color.Blue) * tint)); }
        if (sunburst)
        {
            var depth = Math.Max(1, levels.Length); var radius = Math.Min(area.Width, area.Height) * .48f; var center = new SKPoint(area.MidX, area.MidY);
            void Ring(HierarchyNode parent, float start, float sweep, int level)
            { if (level >= 12) return; var angle = start; foreach (var node in parent.Children) { var size = (float)(node.Sum / parent.Sum) * sweep; using var path = Annulus(center, radius * (level + 1) / depth, radius * level / depth, angle, size); using var paint = new SKPaint { Color = NodeColor(node, level), IsAntialias = true }; canvas.DrawPath(path, paint); using var line = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = unit }; canvas.DrawPath(path, line); if (size > 20 && level > 0) { var mid = (angle + size / 2) * MathF.PI / 180; var r = radius * (level + .5f) / depth; var p = new SKPoint(center.X + MathF.Cos(mid) * r, center.Y + MathF.Sin(mid) * r); Text(canvas, node.Name, new(p.X - 32 * unit, p.Y - 9 * unit, p.X + 32 * unit, p.Y + 9 * unit), 8 * unit, false, "ctr"); } if (node.Children.Count > 0) Ring(node, angle, size, level + 1); angle += size; } }
            Ring(root, -90, 360, 0);
        }
        else
        {
            void Tiles(HierarchyNode node, SKRect bounds, int depth)
            {
                if (depth > 12 || bounds.Width < 1 || bounds.Height < 1) return;
                if (node.Children.Count == 0) { Fill(canvas, bounds, NodeColor(node, depth)); if (bounds.Width > 30 && bounds.Height > 16) Text(canvas, node.Name + " " + Format(node.Sum, "General"), new(bounds.Left + 4, bounds.Top + 3, bounds.Right - 3, bounds.Bottom - 3), 9 * unit); return; }
                var children = node.Children.Where(c => c.Sum > 0).OrderByDescending(c => c.Sum).ToArray();
                void Split(int first, int last, SKRect rect)
                {
                    if (last - first == 1) { var child = children[first]; var inner = new SKRect(rect.Left + 1, rect.Top + 1, rect.Right - 1, rect.Bottom - 1); if (child.Children.Count > 0 && inner.Height > 35) { Fill(canvas, inner, NodeColor(child, depth)); Text(canvas, child.Name, new(inner.Left + 3, inner.Top, inner.Right - 3, inner.Top + 15 * unit), 9 * unit, true); inner.Top += 16 * unit; } Tiles(child, inner, depth + 1); return; }
                    var sum = children.Skip(first).Take(last - first).Sum(c => c.Sum); var subtotal = 0d; var middle = first; while (middle < last - 1 && subtotal < sum / 2) subtotal += children[middle++].Sum; if (middle == first) middle++; var fraction = (float)(subtotal / sum);
                    if (rect.Width >= rect.Height) { var x = rect.Left + rect.Width * fraction; Split(first, middle, new(rect.Left, rect.Top, x, rect.Bottom)); Split(middle, last, new(x, rect.Top, rect.Right, rect.Bottom)); } else { var y = rect.Top + rect.Height * fraction; Split(first, middle, new(rect.Left, rect.Top, rect.Right, y)); Split(middle, last, new(rect.Left, y, rect.Right, rect.Bottom)); }
                }
                if (children.Length > 0) Split(0, children.Length, bounds);
            }
            Tiles(root, area, 0);
        }
    }
    private static JsonObject Histogram(JsonObject source, bool pareto)
    {
        var result = (JsonObject)source.DeepClone(); var original = Rows(source).First(); var observations = Values(original).Where(n => n.HasValue).Select(n => n!.Value).ToArray(); var labels = new List<string>(); var counts = new List<double>();
        if (pareto && original["categories"] is JsonArray cats && cats.Count == observations.Length && cats.Any(c => c?.ToString().Length > 0))
        { foreach (var item in observations.Select((v, i) => (Value: v, Label: cats[i]?.ToString() ?? "")).OrderByDescending(x => x.Value)) { labels.Add(item.Label); counts.Add(item.Value); } }
        else if (observations.Length > 0)
        {
            var minimum = observations.Min(); var maximum = observations.Max(); var number = Math.Clamp((int)D(original, "binCount", Math.Ceiling(Math.Sqrt(observations.Length))), 1, 1000); var width = D(original, "binWidth"); if (width <= 0 || (maximum - minimum) / width > 1000) width = maximum > minimum ? (maximum - minimum) / number : 1;
            number = Math.Clamp((int)Math.Ceiling((maximum - minimum) / width), 1, 1000); var bins = new double[number]; var underflow = Number(original["underflow"]); var overflow = Number(original["overflow"]); var under = 0d; var over = 0d;
            foreach (var value in observations) { if (underflow.HasValue && value <= underflow) { under++; continue; } if (overflow.HasValue && value > overflow) { over++; continue; } var scaled = (value - minimum) / width; var index = B(original, "closedRight", true) && scaled > 0 && Math.Abs(scaled - Math.Round(scaled)) < 1e-10 ? (int)Math.Round(scaled) - 1 : (int)Math.Floor(scaled); bins[Math.Clamp(index, 0, number - 1)]++; }
            if (underflow.HasValue) { labels.Add("≤ " + Format(underflow.Value, "General")); counts.Add(under); }
            for (var i = 0; i < number; i++) { labels.Add(Format(minimum + i * width, "General") + "–" + Format(minimum + (i + 1) * width, "General")); counts.Add(bins[i]); }
            if (overflow.HasValue) { labels.Add("> " + Format(overflow.Value, "General")); counts.Add(over); }
            if (pareto) { var sorted = counts.Select((v, i) => (Value: v, Label: labels[i])).OrderByDescending(x => x.Value).ToArray(); counts = sorted.Select(x => x.Value).ToList(); labels = sorted.Select(x => x.Label).ToList(); }
        }
        var rows = new JsonArray(new JsonObject { ["type"] = "column", ["name"] = S(original, "name", "Frequency"), ["values"] = new JsonArray(counts.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()), ["categories"] = new JsonArray(labels.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()), ["gapWidth"] = 5, ["color"] = S(original, "color", OfficeChartReader.Palette[0]), ["labels"] = original["labels"]?.DeepClone() });
        if (pareto) { var total = counts.Sum(); var sum = 0d; rows.Add(new JsonObject { ["type"] = "line", ["name"] = "Cumulative %", ["values"] = new JsonArray(counts.Select(v => (JsonNode?)JsonValue.Create(total > 0 ? (sum += v) / total : 0)).ToArray()), ["axis"] = "secondary", ["color"] = OfficeChartReader.Palette[1], ["marker"] = "circle" }); result["axes"] = new JsonObject { ["y2"] = new JsonObject { ["min"] = 0, ["max"] = 1, ["format"] = "0%" } }; }
        result["series"] = rows; result["type"] = pareto ? "combo" : "column"; return result;
    }
    private static void Boxes(SKCanvas canvas, JsonObject[] rows, SKRect bounds, float unit)
    {
        var data = rows.Select(s => Values(s).Where(v => v.HasValue).Select(v => v!.Value).Order().ToArray()).ToArray(); var range = Range(data.SelectMany(v => v), null, false); var plot = new SKRect(bounds.Left + 45 * unit, bounds.Top + 10, bounds.Right - 15, bounds.Bottom - 30 * unit); float Y(double v) => plot.Bottom - (float)range.Fraction(v) * plot.Height;
        using var line = new SKPaint { Color = SKColors.Gray, IsAntialias = true, StrokeWidth = unit, Style = SKPaintStyle.Stroke };
        foreach (var tick in range.Ticks(null)) { var y = Y(tick); canvas.DrawLine(plot.Left, y, plot.Right, y, line); Text(canvas, Format(tick, "General"), new(bounds.Left, y - 8, plot.Left - 4, y + 9), 8 * unit, false, "r"); }
        for (var i = 0; i < data.Length; i++)
        {
            var values = data[i]; if (values.Length == 0) continue; double Quantile(double p) { var index = B(rows[i], "exclusive", true) ? (values.Length + 1) * p - 1 : (values.Length - 1) * p; index = Math.Clamp(index, 0, values.Length - 1); var low = (int)Math.Floor(index); return values[low] + (values[Math.Min(values.Length - 1, low + 1)] - values[low]) * (index - low); }
            var q1 = Quantile(.25); var median = Quantile(.5); var q3 = Quantile(.75); var iqr = q3 - q1; var lowFence = q1 - iqr * 1.5; var highFence = q3 + iqr * 1.5; var low = values.First(v => v >= lowFence); var high = values.Last(v => v <= highFence); var x = plot.Left + plot.Width * (i + .5f) / rows.Length; var width = plot.Width / rows.Length * .5f;
            var color = SeriesColor(rows[i], i); Fill(canvas, new(x - width / 2, Y(q3), x + width / 2, Y(q1)), color.WithAlpha(170)); canvas.DrawRect(new(x - width / 2, Y(q3), x + width / 2, Y(q1)), line); canvas.DrawLine(x - width / 2, Y(median), x + width / 2, Y(median), line); canvas.DrawLine(x, Y(high), x, Y(q3), line); canvas.DrawLine(x, Y(q1), x, Y(low), line); canvas.DrawLine(x - width / 4, Y(low), x + width / 4, Y(low), line); canvas.DrawLine(x - width / 4, Y(high), x + width / 4, Y(high), line);
            if (B(rows[i], "showMean", true)) Marker(canvas, new(x, Y(values.Average())), "x", 6 * unit, SKColors.Black); if (B(rows[i], "showOutliers", true)) foreach (var v in values.Where(v => v < lowFence || v > highFence)) Marker(canvas, new(x, Y(v)), "circle", 3 * unit, color); Text(canvas, S(rows[i], "name", (i + 1).ToString(CultureInfo.InvariantCulture)), new(x - 45 * unit, plot.Bottom + 3, x + 45 * unit, bounds.Bottom), 8 * unit, false, "ctr");
        }
    }
    private static void Stock(SKCanvas canvas, JsonObject[] rows, SKRect plot, Scale scale, float unit)
    {
        if (rows.Length < 3) return; var data = rows.TakeLast(4).Select(Values).ToArray(); var count = data.Max(v => v.Length); var offset = data.Length == 4 ? 1 : 0; float Y(double n) => plot.Bottom - (float)scale.Fraction(n) * plot.Height;
        using var line = new SKPaint { Color = SKColors.DarkSlateGray, IsAntialias = true, StrokeWidth = unit };
        for (var i = 0; i < count; i++) { double? At(int s) => i < data[s].Length ? data[s][i] : null; var high = At(offset); var low = At(offset + 1); var close = At(offset + 2); if (high is null || low is null || close is null) continue; var x = plot.Left + plot.Width * (i + .5f) / count; var width = plot.Width / count * .55f; canvas.DrawLine(x, Y(high.Value), x, Y(low.Value), line); if (offset == 1 && At(0) is { } open) { var rect = new SKRect(x - width / 2, Math.Min(Y(open), Y(close.Value)), x + width / 2, Math.Max(Y(open), Y(close.Value))); Fill(canvas, rect, close >= open ? new SKColor(45, 140, 116) : new SKColor(232, 102, 63)); } else canvas.DrawLine(x, Y(close.Value), x + width / 2, Y(close.Value), line); }
    }
    private static void Surface(SKCanvas canvas, JsonObject[] rows, SKRect area, float unit)
    {
        var data = rows.Select(Values).ToArray(); var columns = data.Select(d => d.Length).DefaultIfEmpty().Max(); if (columns < 2 || data.Length < 2) return; var range = Range(data.SelectMany(d => d).Where(v => v.HasValue).Select(v => v!.Value), null, false); var step = Math.Max(1, (int)Math.Ceiling(columns / 100d));
        SKPoint Point(int row, int column, double value) { var x = column / (float)(columns - 1); var y = row / (float)(data.Length - 1); var z = (float)range.Fraction(value); return new(area.Left + area.Width * (.1f + x * .65f + y * .22f), area.Bottom - area.Height * (.12f + y * .3f + z * .5f)); }
        for (var r = data.Length - 2; r >= 0; r--) for (var c = 0; c < columns - 1; c += step)
        { var next = Math.Min(columns - 1, c + step); if (next >= data[r].Length || next >= data[r + 1].Length || data[r][c] is not { } a || data[r][next] is not { } b || data[r + 1][next] is not { } d || data[r + 1][c] is not { } e) continue; using var path = new SKPath(); path.MoveTo(Point(r, c, a)); path.LineTo(Point(r, next, b)); path.LineTo(Point(r + 1, next, d)); path.LineTo(Point(r + 1, c, e)); path.Close(); var f = (float)Math.Clamp(range.Fraction((a + b + d + e) / 4), 0, 1); using var paint = new SKPaint { Color = new((byte)(50 + 190 * f), (byte)(170 - 100 * f), (byte)(220 - 160 * f)), IsAntialias = true }; canvas.DrawPath(path, paint); paint.Style = SKPaintStyle.Stroke; paint.Color = new SKColor(35, 45, 55, 100); paint.StrokeWidth = .5f * unit; canvas.DrawPath(path, paint); }
        Text(canvas, Format(range.Minimum, "General") + " — " + Format(range.Maximum, "General"), new(area.Left, area.Bottom - 20 * unit, area.Right, area.Bottom), 9 * unit, false, "ctr");
    }
    private static void Decorations(SKCanvas canvas, JsonObject row, double?[] values, SKRect plot, Scale ys, Scale xs, int count, bool numericX, float unit)
    {
        var x = Numbers(row["xValues"]); double XValue(int i) => numericX && i < x.Length && x[i] is { } n ? n : i + 1;
        SKPoint Point(double xv, double yv) => new(numericX ? plot.Left + (float)xs.Fraction(xv) * plot.Width : plot.Left + (float)((xv - .5) / count) * plot.Width, plot.Bottom - (float)ys.Fraction(yv) * plot.Height);
        var points = values.Select((v, i) => (X: XValue(i), Y: v)).Where(p => p.Y.HasValue).Select(p => (p.X, Y: p.Y!.Value)).ToArray(); if (points.Length == 0) return;
        foreach (var errors in (row["errorBars"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var average = points.Average(p => p.Y); var deviation = Math.Sqrt(points.Sum(p => Math.Pow(p.Y - average, 2)) / Math.Max(1, points.Length - 1)); var plus = Numbers(errors["plus"]); var minus = Numbers(errors["minus"]); using var paint = new SKPaint { Color = SKColors.DarkSlateGray, IsAntialias = true, StrokeWidth = unit };
            for (var i = 0; i < values.Length; i++)
            { if (values[i] is not { } value) continue; var amount = D(errors, "value", 1); var length = S(errors, "valueType") switch { "percentage" => Math.Abs(value) * amount / 100, "stdDev" => deviation * amount, "stdErr" => deviation / Math.Sqrt(points.Length), "cust" => 0, _ => amount }; var p = S(errors, "valueType") == "cust" && i < plus.Length ? plus[i] ?? 0 : length; var m = S(errors, "valueType") == "cust" && i < minus.Length ? minus[i] ?? 0 : length; if (S(errors, "type") == "plus") m = 0; if (S(errors, "type") == "minus") p = 0; var horizontal = S(errors, "direction") == "x"; var a = Point(XValue(i) - (horizontal ? m : 0), value - (horizontal ? 0 : m)); var b = Point(XValue(i) + (horizontal ? p : 0), value + (horizontal ? 0 : p)); if (!float.IsFinite(a.X + a.Y + b.X + b.Y)) continue; canvas.DrawLine(a, b, paint); if (!B(errors, "noEndCap")) { if (horizontal) { canvas.DrawLine(a.X, a.Y - 3 * unit, a.X, a.Y + 3 * unit, paint); canvas.DrawLine(b.X, b.Y - 3 * unit, b.X, b.Y + 3 * unit, paint); } else { canvas.DrawLine(a.X - 3 * unit, a.Y, a.X + 3 * unit, a.Y, paint); canvas.DrawLine(b.X - 3 * unit, b.Y, b.X + 3 * unit, b.Y, paint); } } }
        }
        foreach (var trend in (row["trendlines"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var type = S(trend, "type"); using var path = new SKPath(); var started = false;
            if (type == "movingAvg") { var period = Math.Clamp((int)D(trend, "period", 2), 2, 1000); for (var i = period - 1; i < points.Length; i++) { var p = Point(points[i].X, points.Skip(i - period + 1).Take(period).Average(p => p.Y)); if (started) path.LineTo(p); else path.MoveTo(p); started = true; } }
            else
            {
                var transformed = points.Where(p => type is not ("log" or "power") || p.X > 0).Where(p => type is not ("exp" or "power") || p.Y > 0).Select(p => (X: type is "log" or "power" ? Math.Log(p.X) : p.X, Y: type is "exp" or "power" ? Math.Log(p.Y) : p.Y)).ToArray();
                if (transformed.Length < 2) continue; var degree = type == "poly" ? Math.Clamp((int)D(trend, "order", 2), 2, 6) : 1; var coefficients = Fit(transformed, degree); if (coefficients is null) continue;
                var min = points.Min(p => p.X) - Math.Max(0, D(trend, "backward")); var max = points.Max(p => p.X) + Math.Max(0, D(trend, "forward"));
                for (var i = 0; i <= 128; i++) { var raw = min + (max - min) * i / 128; if (type is "log" or "power" && raw <= 0) { started = false; continue; } var tx = type is "log" or "power" ? Math.Log(raw) : raw; var y = Polynomial(coefficients.Value.Coefficients, (tx - coefficients.Value.Center) / coefficients.Value.Scale); if (type is "exp" or "power") y = Math.Exp(y); var p = Point(raw, y); if (!float.IsFinite(p.X + p.Y)) { started = false; continue; } if (started) path.LineTo(p); else path.MoveTo(p); started = true; }
            }
            using var paint = new SKPaint { Color = Color(S(trend, "color"), SeriesColor(row, 0)), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f * unit, PathEffect = SKPathEffect.CreateDash([5 * unit, 3 * unit], 0) }; canvas.DrawPath(path, paint);
        }
    }
    private static (double[] Coefficients, double Center, double Scale)? Fit((double X, double Y)[] points, int degree)
    {
        degree = Math.Min(degree, points.Length - 1); var center = points.Average(p => p.X); var scale = points.Max(p => Math.Abs(p.X - center)); if (scale == 0) return null; var n = degree + 1; var matrix = new double[n, n + 1];
        foreach (var p in points) { var x = (p.X - center) / scale; for (var i = 0; i < n; i++) { for (var j = 0; j < n; j++) matrix[i, j] += Math.Pow(x, i + j); matrix[i, n] += p.Y * Math.Pow(x, i); } }
        for (var pivot = 0; pivot < n; pivot++) { var best = pivot; for (var i = pivot + 1; i < n; i++) if (Math.Abs(matrix[i, pivot]) > Math.Abs(matrix[best, pivot])) best = i; if (Math.Abs(matrix[best, pivot]) < 1e-12) return null; for (var j = pivot; j <= n; j++) (matrix[pivot, j], matrix[best, j]) = (matrix[best, j], matrix[pivot, j]); var divisor = matrix[pivot, pivot]; for (var j = pivot; j <= n; j++) matrix[pivot, j] /= divisor; for (var i = 0; i < n; i++) if (i != pivot) { var factor = matrix[i, pivot]; for (var j = pivot; j <= n; j++) matrix[i, j] -= factor * matrix[pivot, j]; } }
        return (Enumerable.Range(0, n).Select(i => matrix[i, n]).ToArray(), center, scale);
    }
    private static double Polynomial(double[] coefficients, double x) { var y = 0d; for (var i = coefficients.Length - 1; i >= 0; i--) y = y * x + coefficients[i]; return y; }
}
