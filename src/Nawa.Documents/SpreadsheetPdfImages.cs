using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

public static partial class SpreadsheetPdfRenderer
{
    private sealed class ImageAssets : IDisposable
    {
        internal readonly Dictionary<string, SKBitmap> Items = new(StringComparer.Ordinal);
        internal ImageAssets(byte[]? workbook, IEnumerable<JsonObject> sheets)
        {
            var parts = sheets.SelectMany(s => (s["images"] as JsonArray)?.OfType<JsonObject>() ?? []).Where(i => Flag(i, "previewSupported")).Select(i => S(i, "imagePart")).Where(p => p.Length > 0).Distinct().ToArray();
            if (parts.Length == 0) return; if (workbook is null) throw new DocumentOperationException("IMAGE_SOURCE_REQUIRED", "This worksheet contains pictures. Supply the workbook bytes when exporting its PDF so pictures are not silently omitted.");
            try { foreach (var (part, bytes) in SpreadsheetImages.ReadAssets(workbook, parts)) { var image = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("A worksheet picture could not be decoded."); Items.Add(part, image); } }
            catch { Dispose(); throw; }
        }
        public void Dispose() { foreach (var bitmap in Items.Values) bitmap.Dispose(); Items.Clear(); }
    }
    private static void DrawWorksheetImages(SKCanvas canvas, JsonObject sheet, SpreadsheetPrintPlan plan, SpreadsheetPrintPage page, ImageAssets assets, CancellationToken cancellationToken)
    {
        if (assets.Items.Count == 0) return; var layout = new SpreadsheetImageLayout(sheet); var columns = Positions(page.Columns, plan.RowHeadingWidth); var rows = Positions(page.Rows, plan.ColumnHeadingHeight);
        var merges = ((sheet["mergedRanges"] as JsonArray) ?? []).Where(n => n is not null).Select(n => SpreadsheetPrintLayout.ParseRange(n!.ToString())).ToArray();
        foreach (var image in (sheet["images"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested(); if (!assets.Items.TryGetValue(S(image, "imagePart"), out var bitmap)) continue;
            var source = new SKRect(0, 0, bitmap.Width, bitmap.Height); var crop = image["crop"] as JsonObject ?? new();
            if (S(image, "kind") == "cell")
            {
                var point = SpreadsheetDocumentFormat.ParseAddress(S(image, "address")); var row = rows.FirstOrDefault(r => r.Index == point.Row); var column = columns.FirstOrDefault(c => c.Index == point.Column); if (row.Size <= 0 || column.Size <= 0) continue;
                var merge = merges.FirstOrDefault(m => m.C1 == point.Column && m.R1 == point.Row); var width = merge == default ? column.Size : columns.Where(c => c.Index >= merge.C1 && c.Index <= merge.C2).Sum(c => c.Size); var height = merge == default ? row.Size : rows.Where(r => r.Index >= merge.R1 && r.Index <= merge.R2).Sum(r => r.Size);
                var ratio = Math.Min((width - 3) / bitmap.Width, (height - 3) / bitmap.Height); if (ratio <= 0) continue;
                var x = column.Start + (width - bitmap.Width * ratio) / 2; var y = row.Start + (height - bitmap.Height * ratio) / 2;
                canvas.Save(); canvas.ClipRect(new((float)column.Start, (float)row.Start, (float)(column.Start + width), (float)(row.Start + height))); canvas.DrawBitmap(bitmap, source, new SKRect((float)x, (float)y, (float)(x + bitmap.Width * ratio), (float)(y + bitmap.Height * ratio))); canvas.Restore(); continue;
            }
            source = new((float)(bitmap.Width * Math.Clamp(Number(crop, "left"), 0, .99)), (float)(bitmap.Height * Math.Clamp(Number(crop, "top"), 0, .99)), (float)(bitmap.Width * Math.Clamp(1 - Number(crop, "right"), .01, 1)), (float)(bitmap.Height * Math.Clamp(1 - Number(crop, "bottom"), .01, 1)));
            var bounds = layout.Bounds(image); if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            foreach (var horizontal in Segments(columns, layout.ColumnLeft)) foreach (var vertical in Segments(rows, layout.RowTop))
            {
                var target = new SKRect((float)(horizontal.Offset + bounds.X * .75), (float)(vertical.Offset + bounds.Y * .75), (float)(horizontal.Offset + (bounds.X + bounds.Width) * .75), (float)(vertical.Offset + (bounds.Y + bounds.Height) * .75));
                var clip = new SKRect((float)horizontal.Start, (float)vertical.Start, (float)horizontal.End, (float)vertical.End); if (Number(image, "rotation") == 0 && !target.IntersectsWith(clip)) continue;
                canvas.Save(); canvas.ClipRect(clip); canvas.Translate(target.MidX, target.MidY); canvas.RotateDegrees((float)Number(image, "rotation")); canvas.Scale(Flag(image, "flipH") ? -1 : 1, Flag(image, "flipV") ? -1 : 1); canvas.Translate(-target.MidX, -target.MidY); canvas.DrawBitmap(bitmap, source, target); canvas.Restore();
            }
        }
    }
    private static IEnumerable<(double Start, double End, double Offset)> Segments((int Index, double Start, double Size)[] positions, Func<int, double> global)
    {
        if (positions.Length == 0) yield break; var first = positions[0]; var last = first;
        foreach (var item in positions.Skip(1))
        {
            // Repeated print titles and a page's body are distinct coordinate runs.
            if (Math.Abs((global(item.Index) - global(last.Index)) * .75 - last.Size) > .01) { yield return (first.Start, last.Start + last.Size, first.Start - global(first.Index) * .75); first = item; }
            last = item;
        }
        yield return (first.Start, last.Start + last.Size, first.Start - global(first.Index) * .75);
    }
}
