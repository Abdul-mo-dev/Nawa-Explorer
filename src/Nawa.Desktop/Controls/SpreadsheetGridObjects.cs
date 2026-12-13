using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Nawa.Documents;

namespace Nawa.Desktop.Controls;

internal sealed partial class SpreadsheetGrid
{
    private Point? imageDragStart;
    private SpreadsheetImageRectangle imageDragOriginal;
    private SpreadsheetImageRectangle? imageDragPreview;
    private bool resizeImage;
    public event Action? ObjectSelectionChanged;
    public event Action<string, JsonObject>? ImageBoundsChanged;
    public event Action<string>? DeleteImageRequested;
    public JsonObject? SelectedImage => (sheet["images"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(i => i["id"]?.ToString() == State.SelectedImageId && i["kind"]?.ToString() == "drawing");

    private Point LogicalPoint(Point point)
    {
        imageLayout ??= new(sheet);
        var left = 52 * State.Zoom; var top = 28 * State.Zoom;
        var frozenWidth = imageLayout.ColumnLeft(frozenColumns + 1); var frozenHeight = imageLayout.RowTop(frozenRows + 1);
        var x = (point.X - left) / State.Zoom; var y = (point.Y - top) / State.Zoom;
        if (x >= frozenWidth) x += imageLayout.ColumnLeft(Math.Max(frozenColumns + 1, State.FirstColumn)) - frozenWidth;
        if (y >= frozenHeight) y += imageLayout.RowTop(Math.Max(frozenRows + 1, State.FirstRow)) - frozenHeight;
        return new(Math.Max(0, x), Math.Max(0, y));
    }
    public void SelectImage(string? id)
    {
        if (State.SelectedImageId == id) return;
        State.SelectedImageId = id; ObjectSelectionChanged?.Invoke(); InvalidateVisual();
    }
    private bool StartImageInteraction(PointerPressedEventArgs e)
    {
        var screen = e.GetPosition(this); if (screen.X < 52 * State.Zoom || screen.Y < 28 * State.Zoom) return false;
        var point = LogicalPoint(screen);
        foreach (var image in ((sheet["images"] as JsonArray)?.OfType<JsonObject>() ?? []).Reverse())
        {
            if (image["kind"]?.ToString() != "drawing") continue;
            var bounds = imageLayout!.Bounds(image); var rect = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            var unrotated = point;
            if (Numeric(image, "rotation") != 0) unrotated = (Matrix.CreateTranslation(-rect.Center.X, -rect.Center.Y) * Matrix.CreateRotation(-Numeric(image, "rotation") * Math.PI / 180) * Matrix.CreateTranslation(rect.Center.X, rect.Center.Y)).Transform(point);
            if (!rect.Inflate(5 / State.Zoom).Contains(unrotated)) continue;
            SelectImage(image["id"]?.ToString());
            if (CanEdit && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                imageDragOriginal = bounds; imageDragStart = point; imageDragPreview = bounds;
                resizeImage = Math.Abs(unrotated.X - rect.Right) <= 8 / State.Zoom && Math.Abs(unrotated.Y - rect.Bottom) <= 8 / State.Zoom;
                e.Pointer.Capture(this);
            }
            e.Handled = true; return true;
        }
        SelectImage(null); return false;
    }
    private bool MoveImageInteraction(PointerEventArgs e)
    {
        if (imageDragStart is not { } start) return false;
        var current = LogicalPoint(e.GetPosition(this)); var dx = current.X - start.X; var dy = current.Y - start.Y;
        var original = imageDragOriginal;
        if (resizeImage)
        {
            var width = Math.Clamp(original.Width + dx, 8, 8192); var height = Math.Clamp(original.Height + dy, 8, 8192);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && original.Height > 0) height = Math.Clamp(width * original.Height / original.Width, 8, 8192);
            imageDragPreview = new(original.X, original.Y, width, height);
        }
        else imageDragPreview = new(Math.Max(0, original.X + dx), Math.Max(0, original.Y + dy), original.Width, original.Height);
        InvalidateVisual(); e.Handled = true; return true;
    }
    private bool EndImageInteraction(PointerReleasedEventArgs e)
    {
        if (imageDragStart is null) return false;
        var next = imageDragPreview; imageDragStart = null; imageDragPreview = null; e.Pointer.Capture(null); e.Handled = true;
        if (next is { } bounds && bounds != imageDragOriginal && State.SelectedImageId is { } id) ImageBoundsChanged?.Invoke(id, ImageArguments(bounds));
        InvalidateVisual(); return true;
    }
    private JsonObject ImageArguments(SpreadsheetImageRectangle bounds)
    {
        imageLayout ??= new(sheet); var at = imageLayout.CellAt(bounds.X, bounds.Y);
        return new() { ["address"] = ColumnName(at.Column) + at.Row, ["offsetX"] = bounds.X - imageLayout.ColumnLeft(at.Column), ["offsetY"] = bounds.Y - imageLayout.RowTop(at.Row), ["width"] = bounds.Width, ["height"] = bounds.Height };
    }
    private bool ImageKey(KeyEventArgs e)
    {
        if (SelectedImage is not { } image) return false;
        if (e.Key == Key.Escape) { SelectImage(null); e.Handled = true; return true; }
        if (e.Key is Key.Delete or Key.Back) { if (CanEdit) DeleteImageRequested?.Invoke(image["id"]!.ToString()); e.Handled = true; return true; }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return false;
        if (CanEdit)
        {
            imageLayout ??= new(sheet); var bounds = imageLayout.Bounds(image); var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
            bounds = bounds with { X = Math.Max(0, bounds.X + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0)), Y = Math.Max(0, bounds.Y + (e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0)) };
            ImageBoundsChanged?.Invoke(image["id"]!.ToString(), ImageArguments(bounds));
        }
        e.Handled = true; return true;
    }
    private void DrawImageSelection(DrawingContext context, JsonObject image, Rect target)
    {
        if (image["id"]?.ToString() != State.SelectedImageId) return;
        var pen = new Pen(Avalonia.Media.Brush.Parse("#217346"), 1.5); context.DrawRectangle(null, pen, target);
        foreach (var point in new[] { target.TopLeft, target.TopRight, target.BottomLeft, target.BottomRight }) context.DrawRectangle(Brushes.White, pen, new Rect(point.X - 3, point.Y - 3, 6, 6));
    }
}
