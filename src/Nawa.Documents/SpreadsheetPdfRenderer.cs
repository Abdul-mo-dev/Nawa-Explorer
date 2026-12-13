using System.Globalization;
using System.Text.Json.Nodes;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Nawa.Documents;

/// <summary>Native paginated worksheet PDF with formatted values, cell styles and supported charts.</summary>
public static partial class SpreadsheetPdfRenderer
{
    private static readonly string[] Palette = ["#1469BC", "#E8663F", "#2D8C74", "#8064A2", "#C49A24", "#4BACC6", "#B14875"];
    public static byte[] Render(JsonObject structure, string? sheetId, string title, SpreadsheetPrintOptions? options = null, string language = "en", CancellationToken cancellationToken = default, byte[]? workbook = null)
    {
        options ??= new();
        var sheets = (structure["sheets"] as JsonArray)?.OfType<JsonObject>().Where(s => sheetId is null ? S(s, "state", "visible") == "visible" : S(s, "id") == sheetId).ToArray() ?? [];
        if (sheets.Length == 0) throw new ArgumentException("Choose an existing visible worksheet for PDF export.");
        using var assets = new ImageAssets(workbook, sheets);
        var plans = sheets.Select(s => (Sheet: s, Plan: SpreadsheetPrintLayout.Create(s, options))).ToArray();
        var total = plans.Sum(p => p.Plan.Pages.Count + (options.Charts ? (p.Sheet["charts"] as JsonArray)?.Count ?? 0 : 0));
        if (total > 1000) throw new DocumentOperationException("PRINT_LIMIT", "The workbook printout exceeds 1,000 pages. Select a worksheet or smaller range.");
        using var output = new MemoryStream(); using var document = SKDocument.CreatePdf(output); var number = 0;
        foreach (var (sheet, plan) in plans)
        {
            var worksheetPage = 0; var worksheetCount = plan.Pages.Count + (options.Charts ? (sheet["charts"] as JsonArray)?.Count ?? 0 : 0);
            var cells = (sheet["cells"] as JsonArray)?.OfType<JsonObject>().ToDictionary(c => S(c, "address"), StringComparer.OrdinalIgnoreCase) ?? [];
            var merges = ((sheet["mergedRanges"] as JsonArray) ?? []).Where(n => n is not null).Select(n => SpreadsheetPrintLayout.ParseRange(n!.ToString())).ToArray();
            foreach (var page in plan.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested(); var canvas = document.BeginPage((float)plan.Width, (float)plan.Height); canvas.Clear(SKColors.White);
                HeaderFooter(canvas, plan, title, ++number, total, language, plan.Warnings.Count > 0, ++worksheetPage, worksheetCount);
                var gridWidth = (plan.RowHeadingWidth + page.Columns.Sum(c => c.Points)) * page.Scale; var gridHeight = (plan.ColumnHeadingHeight + page.Rows.Sum(r => r.Points)) * page.Scale;
                var horizontalOffset = Flag(plan.WorkbookSettings, "centerHorizontal") ? Math.Max(0, (plan.Width - plan.Margin - plan.RightMargin - gridWidth) / 2) : 0;
                var verticalOffset = Flag(plan.WorkbookSettings, "centerVertical") ? Math.Max(0, (plan.Height - plan.TopMargin - plan.BottomMargin - gridHeight) / 2) : 0;
                canvas.Save(); canvas.Translate((float)(plan.Margin + horizontalOffset), (float)(plan.TopMargin + plan.TitleHeight + verticalOffset)); canvas.Scale((float)page.Scale);
                DrawGrid(canvas, plan, page, cells, merges, plan.Options, cancellationToken); DrawWorksheetImages(canvas, sheet, plan, page, assets, cancellationToken); canvas.Restore(); document.EndPage();
                if (output.Length > 64 * 1024 * 1024) throw new DocumentOperationException("PRINT_LIMIT", "The worksheet PDF exceeds 64 MiB. Export a smaller range.");
            }
            if (options.Charts) foreach (var chart in (sheet["charts"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested(); var canvas = document.BeginPage((float)plan.Width, (float)plan.Height); canvas.Clear(SKColors.White); HeaderFooter(canvas, plan, title, ++number, total, language, !Flag(chart, "nativePreview"), ++worksheetPage, worksheetCount);
                var rectangle = new SKRect((float)plan.Margin, (float)(plan.TopMargin + plan.TitleHeight), (float)(plan.Width - plan.RightMargin), (float)(plan.Height - plan.BottomMargin - plan.FooterHeight)); DrawChart(canvas, chart, rectangle, language); document.EndPage();
            }
        }
        document.Close(); if (output.Length > 64 * 1024 * 1024) throw new DocumentOperationException("PRINT_LIMIT", "The worksheet PDF exceeds 64 MiB. Export a smaller range."); return output.ToArray();
    }
    private static void HeaderFooter(SKCanvas canvas, SpreadsheetPrintPlan plan, string title, int page, int count, string language, bool warning, int worksheetPage, int worksheetCount)
    {
        if (plan.WorkbookSettings is { } settings)
        {
            var printedPage = worksheetPage + (int)Number(settings, "firstPageNumber", 1) - 1;
            foreach (var (collection, top) in new[] { ("headers", Number(settings, "headerMargin", 21.6)), ("footers", plan.Height - Number(settings, "footerMargin", 21.6) - 14) })
            {
                var fields = SpreadsheetPrintHeaders.Expand(SpreadsheetPrintHeaders.Select(settings, collection, worksheetPage), plan.SheetName, title, printedPage, worksheetCount, DateTimeOffset.Now);
                foreach (var (alignment, text) in fields)
                    DrawText(canvas, text, new((float)plan.Margin, (float)top, (float)(plan.Width - plan.RightMargin), (float)top + 14), new() { ["fontSize"] = 10, ["horizontalAlignment"] = alignment, ["verticalAlignment"] = "center" }, false);
            }
            return;
        }
        DrawText(canvas, title + " · " + plan.SheetName, new((float)plan.Margin, (float)plan.Margin - 3, (float)(plan.Width - plan.Margin), (float)(plan.Margin + plan.TitleHeight - 4)), new() { ["fontSize"] = 11, ["bold"] = true }, false);
        var label = language switch { "ja" => $"{page} / {count} ページ", "ar" => $"الصفحة {page} / {count}", _ => $"Page {page} / {count}" };
        if (warning) label += language switch { "ja" => " · 表示の制限を確認してください", "ar" => " · راجع حدود العرض", _ => " · Review rendering limits" };
        DrawText(canvas, label, new((float)plan.Margin, (float)(plan.Height - plan.Margin - 12), (float)(plan.Width - plan.Margin), (float)(plan.Height - plan.Margin + 4)), new() { ["fontSize"] = 8, ["foreground"] = "#555555", ["horizontalAlignment"] = "right" }, false);
    }
    private static void DrawGrid(SKCanvas canvas, SpreadsheetPrintPlan plan, SpreadsheetPrintPage page, Dictionary<string, JsonObject> cells, (int C1, int R1, int C2, int R2)[] merges, SpreadsheetPrintOptions options, CancellationToken cancellationToken)
    {
        var columns = Positions(page.Columns, plan.RowHeadingWidth); var rows = Positions(page.Rows, plan.ColumnHeadingHeight);
        using var grid = new SKPaint { Color = SKColor.Parse("#D4D7DC"), Style = SKPaintStyle.Stroke, StrokeWidth = .4f, IsAntialias = true };
        using var heading = new SKPaint { Color = SKColor.Parse("#EEF1F5") };
        if (options.Headings)
        {
            foreach (var column in columns)
            { var rect = new SKRect((float)column.Start, 0, (float)(column.Start + column.Size), (float)plan.ColumnHeadingHeight); canvas.DrawRect(rect, heading); canvas.DrawRect(rect, grid); DrawText(canvas, Column(column.Index), rect, new() { ["fontSize"] = 9, ["horizontalAlignment"] = "center", ["verticalAlignment"] = "center" }, false); }
            foreach (var row in rows)
            { var rect = new SKRect(0, (float)row.Start, (float)plan.RowHeadingWidth, (float)(row.Start + row.Size)); canvas.DrawRect(rect, heading); canvas.DrawRect(rect, grid); DrawText(canvas, row.Index.ToString(CultureInfo.InvariantCulture), rect, new() { ["fontSize"] = 8, ["horizontalAlignment"] = "right", ["verticalAlignment"] = "center" }, false); }
        }
        var paintedMerges = new HashSet<(int, int, int, int)>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var column in columns)
            {
                var address = Column(column.Index) + row.Index; var rect = new SKRect((float)column.Start, (float)row.Start, (float)(column.Start + column.Size), (float)(row.Start + row.Size));
                var merge = merges.FirstOrDefault(m => row.Index >= m.R1 && row.Index <= m.R2 && column.Index >= m.C1 && column.Index <= m.C2); var showText = true;
                if (merge != default)
                {
                    if (!paintedMerges.Add(merge)) continue;
                    var mergedColumns = columns.Where(c => c.Index >= merge.C1 && c.Index <= merge.C2).ToArray(); var mergedRows = rows.Where(r => r.Index >= merge.R1 && r.Index <= merge.R2).ToArray();
                    rect = new((float)mergedColumns[0].Start, (float)mergedRows[0].Start, (float)(mergedColumns[^1].Start + mergedColumns[^1].Size), (float)(mergedRows[^1].Start + mergedRows[^1].Size));
                    address = Column(merge.C1) + merge.R1; showText = columns.Any(c => c.Index == merge.C1) && rows.Any(r => r.Index == merge.R1);
                }
                var cell = cells.GetValueOrDefault(address); var style = cell?["style"] as JsonObject ?? new();
                if (S(style, "background") is { Length: > 0 } background && SKColor.TryParse(background, out var fillColor)) { using var fill = new SKPaint { Color = fillColor }; canvas.DrawRect(rect, fill); }
                if (options.Gridlines) canvas.DrawRect(rect, grid);
                Borders(canvas, rect, style["borders"] as JsonObject);
                if (cell is null || !showText) continue;
                var text = cell["calculationError"] is not null ? "#UNAVAILABLE" : S(cell, "formattedValue", S(cell, "value"));
                DrawText(canvas, text, rect, style, S(cell, "type") == "n" && double.TryParse(S(cell, "value"), NumberStyles.Float, CultureInfo.InvariantCulture, out _));
            }
        }
    }
    private static (int Index, double Start, double Size)[] Positions(IReadOnlyList<SpreadsheetPrintAxis> axis, double start)
    { var result = new List<(int, double, double)>(); foreach (var item in axis) { result.Add((item.Index, start, item.Points)); start += item.Points; } return result.ToArray(); }
    private static void Borders(SKCanvas canvas, SKRect rect, JsonObject? borders)
    {
        if (borders is null) return;
        foreach (var side in new[] { "left", "right", "top", "bottom" })
        {
            if (borders[side] is not JsonObject border || S(border, "style") is "" or "none") continue;
            var style = S(border, "style"); using var paint = new SKPaint { Color = Color(S(border, "color"), SKColors.Black), StrokeWidth = style is "thick" or "double" ? 1.8f : style.StartsWith("medium", StringComparison.Ordinal) ? 1.2f : .6f, IsAntialias = true };
            if (style.Contains("dash", StringComparison.OrdinalIgnoreCase) || style == "dotted") paint.PathEffect = SKPathEffect.CreateDash(style == "dotted" ? [1, 2] : [3, 2], 0);
            var (a, b) = side switch { "left" => (new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Left, rect.Bottom)), "right" => (new SKPoint(rect.Right, rect.Top), new SKPoint(rect.Right, rect.Bottom)), "top" => (new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Top)), _ => (new SKPoint(rect.Left, rect.Bottom), new SKPoint(rect.Right, rect.Bottom)) }; canvas.DrawLine(a, b, paint);
        }
    }
    private static void DrawText(SKCanvas canvas, string text, SKRect rect, JsonObject style, bool numeric)
    {
        if (text.Length == 0 || rect.Width <= 4 || rect.Height <= 2) return;
        var fontStyle = new SKFontStyle(Flag(style, "bold") ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, Flag(style, "italic") ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        var nonLatin = text.EnumerateRunes().FirstOrDefault(r => r.Value > 127).Value; var family = S(style, "fontFamily", "Arial");
        using var typeface = nonLatin > 127 ? SKFontManager.Default.MatchCharacter(family, fontStyle, null, nonLatin) ?? SKTypeface.FromFamilyName(family, fontStyle) : SKTypeface.FromFamilyName(family, fontStyle);
        using var font = new SKFont(typeface, Math.Clamp((float)Number(style, "fontSize", 11), 1, 409)); using var shaper = new SKShaper(typeface);
        using var paint = new SKPaint { Color = Color(S(style, "foreground"), SKColors.Black), IsAntialias = true };
        var lineHeight = font.Size * 1.18f; var lineLimit = Math.Clamp((int)Math.Ceiling(rect.Height / Math.Max(1, lineHeight)), 1, 100);
        var lines = Wrap(text, shaper, font, Math.Max(1, rect.Width - 6), Flag(style, "wrapText"), lineLimit);
        var y = S(style, "verticalAlignment", "bottom") switch { "top" => rect.Top + font.Size + 1, "center" => rect.MidY - lines.Count * lineHeight / 2 + font.Size, _ => rect.Bottom - (lines.Count - 1) * lineHeight - 3 };
        var alignment = S(style, "horizontalAlignment", "general"); var rtl = text.Any(c => c is >= '\u0590' and <= '\u08FF');
        var align = alignment == "center" ? SKTextAlign.Center : alignment == "right" || alignment == "general" && (numeric || rtl) ? SKTextAlign.Right : SKTextAlign.Left;
        var x = align == SKTextAlign.Center ? rect.MidX : align == SKTextAlign.Right ? rect.Right - 3 : rect.Left + 3;
        canvas.Save(); canvas.ClipRect(rect);
        foreach (var line in lines)
        {
            canvas.DrawShapedText(shaper, line, x, y, align, font, paint);
            if (Flag(style, "underline") || Flag(style, "strike"))
            {
                var width = shaper.Shape(line, font).Width; var left = align == SKTextAlign.Right ? x - width : align == SKTextAlign.Center ? x - width / 2 : x;
                using var stroke = new SKPaint { Color = paint.Color, StrokeWidth = Math.Max(.5f, font.Size / 18), IsAntialias = true };
                if (Flag(style, "underline")) canvas.DrawLine(left, y + 1.5f, left + width, y + 1.5f, stroke);
                if (Flag(style, "strike")) canvas.DrawLine(left, y - font.Size * .3f, left + width, y - font.Size * .3f, stroke);
            }
            y += lineHeight;
        }
        canvas.Restore();
    }
    private static List<string> Wrap(string text, SKShaper shaper, SKFont font, float width, bool wrap, int maximumLines)
    {
        var result = new List<string>();
        foreach (var paragraph in text.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            var remaining = paragraph;
            while (remaining.Length > 0)
            {
                if (result.Count >= maximumLines) return result;
                if (!wrap || shaper.Shape(remaining, font).Width <= width) { result.Add(remaining); break; }
                var low = 1; var high = remaining.Length;
                while (low < high) { var middle = (low + high + 1) / 2; if (shaper.Shape(remaining[..middle], font).Width <= width) low = middle; else high = middle - 1; }
                if (low < remaining.Length && char.IsHighSurrogate(remaining[low - 1])) low = Math.Max(1, low - 1);
                var space = remaining.LastIndexOf(' ', Math.Max(0, low - 1), low); if (space > low / 2) low = space + 1;
                result.Add(remaining[..low].TrimEnd()); remaining = remaining[low..];
            }
            if (paragraph.Length == 0) result.Add(""); if (result.Count >= maximumLines) return result;
        }
        return result.Count == 0 ? [""] : result;
    }
    private static void DrawChart(SKCanvas canvas, JsonObject chart, SKRect area, string language)
        => NativeChartRenderer.Draw(canvas, chart, area, language);
    private static string Column(int value) { var result = ""; while (value > 0) { value--; result = (char)('A' + value % 26) + result; value /= 26; } return result; }
    private static string S(JsonObject node, string key, string fallback = "") => node[key]?.ToString() ?? fallback;
    private static double Number(JsonObject node, string key, double fallback = 0) => double.TryParse(node[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    private static bool Flag(JsonObject? node, string key) => node?[key]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
    private static SKColor Color(string value, SKColor fallback) => SKColor.TryParse(value, out var color) ? color : fallback;
}
