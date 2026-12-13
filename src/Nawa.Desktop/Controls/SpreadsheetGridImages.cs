using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nawa.Documents;

namespace Nawa.Desktop.Controls;

internal sealed partial class SpreadsheetGrid
{
    private readonly Dictionary<string, Bitmap> imageAssets = new(StringComparer.Ordinal);
    private SpreadsheetImageLayout? imageLayout;
    internal void LoadImages(IReadOnlyDictionary<string, byte[]> assets)
    {
        ClearImages();
        try { foreach (var (part, bytes) in assets) { using var input = new MemoryStream(bytes, false); imageAssets.Add(part, new Bitmap(input)); } imageLayout = new(sheet); InvalidateVisual(); }
        catch { ClearImages(); throw; }
    }
    internal void ClearImages() { foreach (var bitmap in imageAssets.Values) bitmap.Dispose(); imageAssets.Clear(); imageLayout = null; }
    private bool DrawCellImage(DrawingContext context, string address, Rect rect)
    {
        var image = (sheet["images"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(i => i["kind"]?.ToString() == "cell" && i["address"]?.ToString() == address);
        if (image is null || cells.GetValueOrDefault(address)?.IsChanged == true) return false;
        if (image["imagePart"]?.ToString() is not { } part || !imageAssets.TryGetValue(part, out var bitmap)) return false;
        var ratio = Math.Min((rect.Width - 4) / bitmap.Size.Width, (rect.Height - 4) / bitmap.Size.Height); if (ratio <= 0) return true;
        var target = new Rect(rect.Center.X - bitmap.Size.Width * ratio / 2, rect.Center.Y - bitmap.Size.Height * ratio / 2, bitmap.Size.Width * ratio, bitmap.Size.Height * ratio);
        using (context.PushClip(rect.Deflate(1))) context.DrawImage(bitmap, new Rect(bitmap.Size), target); return true;
    }
    private void DrawImages(DrawingContext context, double rowHeader, double columnHeader)
    {
        if (imageAssets.Count == 0 || imageLayout is null) return;
        var frozenWidth = imageLayout.ColumnLeft(frozenColumns + 1); var frozenHeight = imageLayout.RowTop(frozenRows + 1);
        var scrollLeft = imageLayout.ColumnLeft(Math.Max(frozenColumns + 1, State.FirstColumn)); var scrollTop = imageLayout.RowTop(Math.Max(frozenRows + 1, State.FirstRow));
        var xRegions = new[] { (Clip: new Rect(rowHeader, columnHeader, Math.Min(Math.Max(0, Bounds.Width - rowHeader), frozenWidth * State.Zoom), Math.Max(0, Bounds.Height - columnHeader)), Origin: 0d, At: rowHeader), (Clip: new Rect(rowHeader + frozenWidth * State.Zoom, columnHeader, Math.Max(0, Bounds.Width - rowHeader - frozenWidth * State.Zoom), Math.Max(0, Bounds.Height - columnHeader)), Origin: scrollLeft, At: rowHeader + frozenWidth * State.Zoom) };
        var yRegions = new[] { (Clip: new Rect(rowHeader, columnHeader, Math.Max(0, Bounds.Width - rowHeader), Math.Min(Math.Max(0, Bounds.Height - columnHeader), frozenHeight * State.Zoom)), Origin: 0d, At: columnHeader), (Clip: new Rect(rowHeader, columnHeader + frozenHeight * State.Zoom, Math.Max(0, Bounds.Width - rowHeader), Math.Max(0, Bounds.Height - columnHeader - frozenHeight * State.Zoom)), Origin: scrollTop, At: columnHeader + frozenHeight * State.Zoom) };
        foreach (var image in (sheet["images"] as JsonArray)?.OfType<JsonObject>().Where(i => i["kind"]?.ToString() == "drawing") ?? [])
        {
            if (image["imagePart"]?.ToString() is not { } part || !imageAssets.TryGetValue(part, out var bitmap)) continue;
            var source = new Rect(bitmap.Size); var crop = image["crop"] as JsonObject;
            source = new Rect(source.Width * Math.Clamp(Numeric(crop, "left"), 0, .99), source.Height * Math.Clamp(Numeric(crop, "top"), 0, .99), source.Width * Math.Max(.01, 1 - Numeric(crop, "left") - Numeric(crop, "right")), source.Height * Math.Max(.01, 1 - Numeric(crop, "top") - Numeric(crop, "bottom")));
            var bounds = image["id"]?.ToString() == State.SelectedImageId && imageDragPreview is { } preview ? preview : imageLayout.Bounds(image); if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            foreach (var x in xRegions) foreach (var y in yRegions)
            {
                var clip = x.Clip.Intersect(y.Clip); if (clip.Width <= 0 || clip.Height <= 0) continue;
                var target = new Rect(x.At + (bounds.X - x.Origin) * State.Zoom, y.At + (bounds.Y - y.Origin) * State.Zoom, bounds.Width * State.Zoom, bounds.Height * State.Zoom);
                var transform = Matrix.CreateTranslation(-target.Center.X, -target.Center.Y) * Matrix.CreateScale(Flag(image, "flipH") ? -1 : 1, Flag(image, "flipV") ? -1 : 1) * Matrix.CreateRotation(Numeric(image, "rotation") * Math.PI / 180) * Matrix.CreateTranslation(target.Center.X, target.Center.Y);
                using (context.PushClip(clip)) using (context.PushTransform(transform)) { context.DrawImage(bitmap, source, target); DrawImageSelection(context, image, target); }
            }
        }
    }
}
