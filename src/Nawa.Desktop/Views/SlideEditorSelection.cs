using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using ShapeRectangle = Avalonia.Controls.Shapes.Rectangle;
using ShapeEllipse = Avalonia.Controls.Shapes.Ellipse;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private static readonly DataFormat<byte[]> SlideObjectClipboard = DataFormat.CreateBytesApplicationFormat("nawa.slides.objects.v1");
    private readonly HashSet<string> selectedShapeIds = new(StringComparer.Ordinal);
    private readonly Canvas selectionAdorners = new() { IsHitTestVisible = false };
    private readonly List<Bitmap> thumbnailBitmaps = [];
    private JsonObject[] gestureShapes = [];
    private JsonArray? gestureTransforms;
    private string gesture = "";
    private long gestureRevision, gestureGeneration;
    private string gestureSlide = "";
    private Point? thumbnailStart;
    private int thumbnailIndex = -1;
    private bool draggingThumbnail;

    private IEnumerable<JsonObject> EditableObjects() => (Current?["shapes"].Objects() ?? []).Concat(Current?["groups"].Objects() ?? []).Where(s => s.Bool("editable")).OrderBy(s => s.Number("zOrder"));
    private JsonObject[] SelectedObjects()
    {
        if (selectedShape.Length > 0 && selectedShapeIds.Count == 0) selectedShapeIds.Add(selectedShape);
        return EditableObjects().Where(s => selectedShapeIds.Contains(s.Text("id"))).ToArray();
    }
    private JsonArray SelectedIds() => new(SelectedObjects().Select(s => (JsonNode?)JsonValue.Create(s.Text("id"))).ToArray());
    private void ClearObjectSelection() { selectedShapeIds.Clear(); selectedShape = ""; selectedTableRow = selectedTableColumn = 0; }
    private static Rect ObjectBounds(JsonObject shape) => new(shape.Number("x") * 96, shape.Number("y") * 96, Math.Max(.1, shape.Number("width", 1) * 96), Math.Max(.1, shape.Number("height", 1) * 96));
    private static Rect Enclosing(IEnumerable<Rect> rectangles)
    {
        var list = rectangles.ToArray(); if (list.Length == 0) return default;
        var x = list.Min(r => r.Left); var y = list.Min(r => r.Top); return new(x, y, list.Max(r => r.Right) - x, list.Max(r => r.Bottom) - y);
    }
    private static (string Name, Point Point)[] Handles(Rect box) => [("nw", box.TopLeft), ("n", new(box.Center.X, box.Top)), ("ne", box.TopRight), ("e", new(box.Right, box.Center.Y)), ("se", box.BottomRight), ("s", new(box.Center.X, box.Bottom)), ("sw", box.BottomLeft), ("w", new(box.Left, box.Center.Y)), ("rotate", new(box.Center.X, box.Top - 24))];
    private void RefreshObjectAdorners(JsonArray? preview = null)
    {
        selectionAdorners.Children.Clear(); if (slideTextEditor is not null) return;
        var items = preview?.Objects().ToArray() ?? SelectedObjects(); if (items.Length == 0) { RefreshContextTabs(); return; }
        var pen = Brush.Parse("#C05A3D"); var boxes = items.Select(ObjectBounds).ToArray();
        foreach (var (shape, box) in items.Zip(boxes))
        {
            var outline = new ShapeRectangle { Width = box.Width, Height = box.Height, Stroke = pen, StrokeThickness = 1.5,
                RenderTransform = new RotateTransform(shape.Number("rotation")), RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative) };
            Canvas.SetLeft(outline, box.X); Canvas.SetTop(outline, box.Y); selectionAdorners.Children.Add(outline);
        }
        var group = Enclosing(boxes);
        foreach (var handle in Handles(group))
        {
            Control marker = handle.Name == "rotate" ? new ShapeEllipse { Width = 8, Height = 8, Fill = Brushes.White, Stroke = pen, StrokeThickness = 1.5 } : new ShapeRectangle { Width = 7, Height = 7, Fill = Brushes.White, Stroke = pen, StrokeThickness = 1 };
            Canvas.SetLeft(marker, handle.Point.X - marker.Width / 2); Canvas.SetTop(marker, handle.Point.Y - marker.Height / 2); selectionAdorners.Children.Add(marker);
        }
        RefreshContextTabs();
    }
    private void ObjectPressed(PointerPressedEventArgs args)
    {
        if (Current is null || args.Source is Visual source && slideTextFrame is not null && (source == slideTextFrame || slideTextFrame.IsVisualAncestorOf(source))) return;
        var properties = args.GetCurrentPoint(surface).Properties; var point = args.GetPosition(surface);
        if (properties.IsRightButtonPressed)
        {
            var target = HitObject(point); if (target is not null && !selectedShapeIds.Contains(target.Text("id"))) SelectObject(target, false);
            OpenObjectMenu(); args.Handled = true; return;
        }
        if (!properties.IsLeftButtonPressed) return;
        if (BeginInk(args)) { EndShapeText(); ClearObjectSelection(); return; }
        var selected = SelectedObjects(); var bounds = Enclosing(selected.Select(ObjectBounds));
        var handle = selected.Length > 0 ? Handles(bounds).FirstOrDefault(h => Math.Abs(point.X - h.Point.X) < 8 && Math.Abs(point.Y - h.Point.Y) < 8).Name : null;
        if (!string.IsNullOrEmpty(handle) && vm.CanSave) { EndShapeText(); BeginGesture(handle, point, selected, bounds, args); return; }
        var shape = HitObject(point); EndShapeText();
        var extend = args.KeyModifiers.HasFlag(KeyModifiers.Control) || args.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (shape is null)
        {
            if (!extend) ClearObjectSelection(); UpdateSelection(); UpdateInspector();
            gesture = "marquee"; dragStart = point; args.Pointer.Capture(surface); surface.Focus(); args.Handled = true; return;
        }
        if (extend && selectedShapeIds.Contains(shape.Text("id"))) { selectedShapeIds.Remove(shape.Text("id")); selectedShape = selectedShapeIds.LastOrDefault() ?? ""; UpdateSelection(); return; }
        if (!selectedShapeIds.Contains(shape.Text("id")) || extend) SelectObject(shape, extend);
        else { selectedShape = shape.Text("id"); UpdateInspector(); }
        SelectTableCell(shape, point);
        if (args.ClickCount == 2)
        {
            if (HasTextShape) _ = Guard(BeginShapeTextAsync);
            else { RefreshContextTabs(true); formatPane.IsExpanded = true; }
            args.Handled = true; return;
        }
        if (vm.CanSave) BeginGesture("move", point, SelectedObjects(), Enclosing(SelectedObjects().Select(ObjectBounds)), args);
    }
    private JsonObject? HitObject(Point point)
    {
        foreach (var shape in EditableObjects().Reverse())
        {
            var box = ObjectBounds(shape); var angle = -shape.Number("rotation") * Math.PI / 180; var dx = point.X - box.Center.X; var dy = point.Y - box.Center.Y;
            var local = new Point(box.Center.X + dx * Math.Cos(angle) - dy * Math.Sin(angle), box.Center.Y + dx * Math.Sin(angle) + dy * Math.Cos(angle));
            if (box.Contains(local)) return shape;
        }
        return null;
    }
    private void SelectObject(JsonObject shape, bool extend)
    {
        if (!extend) selectedShapeIds.Clear(); if (selectedShape != shape.Text("id")) selectedTableRow = selectedTableColumn = 0; selectedShape = shape.Text("id"); selectedShapeIds.Add(selectedShape); UpdateSelection(); UpdateInspector();
    }
    private void BeginGesture(string kind, Point point, JsonObject[] shapes, Rect bounds, PointerPressedEventArgs args)
    {
        gesture = kind; dragStart = point; dragBounds = bounds; gestureShapes = shapes.Select(s => s.Copy()).ToArray(); gestureTransforms = null;
        gestureRevision = vm.Revision; gestureGeneration = vm.DraftGeneration; gestureSlide = selectedSlide;
        surface.Focus(); args.Pointer.Capture(surface); args.Handled = true;
    }
    private void ObjectMoved(PointerEventArgs args)
    {
        if (MoveInk(args)) return; if (dragStart is not { } start) return; var point = args.GetPosition(surface); var delta = (Vector)(point - start);
        if (gesture == "marquee")
        {
            selectionAdorners.Children.Clear(); var box = new ShapeRectangle { Width = Math.Abs(delta.X), Height = Math.Abs(delta.Y), Fill = Brush.Parse("#18C05A3D"), Stroke = Brush.Parse("#C05A3D"), StrokeThickness = 1 };
            Canvas.SetLeft(box, Math.Min(start.X, point.X)); Canvas.SetTop(box, Math.Min(start.Y, point.Y)); selectionAdorners.Children.Add(box); return;
        }
        var target = dragBounds; var rotation = 0d;
        if (gesture == "move")
        {
            if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) delta = Math.Abs(delta.X) > Math.Abs(delta.Y) ? new Vector(delta.X, 0) : new Vector(0, delta.Y);
            target = new Rect(dragBounds.Position + delta, dragBounds.Size);
            if (!args.KeyModifiers.HasFlag(KeyModifiers.Alt)) target = SnapObjectBounds(target);
        }
        else if (gesture == "rotate")
        {
            rotation = (Math.Atan2(point.Y - dragBounds.Center.Y, point.X - dragBounds.Center.X) - Math.Atan2(start.Y - dragBounds.Center.Y, start.X - dragBounds.Center.X)) * 180 / Math.PI;
            if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) rotation = Math.Round(rotation / 15) * 15;
        }
        else
        {
            var left = dragBounds.Left; var right = dragBounds.Right; var top = dragBounds.Top; var bottom = dragBounds.Bottom;
            if (gesture.Contains('w')) left = Math.Min(right - 8, left + delta.X); if (gesture.Contains('e')) right = Math.Max(left + 8, right + delta.X);
            if (gesture.Contains('n')) top = Math.Min(bottom - 8, top + delta.Y); if (gesture.Contains('s')) bottom = Math.Max(top + 8, bottom + delta.Y);
            if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) { var ratio = dragBounds.Width / Math.Max(1, dragBounds.Height); bottom = top + (right - left) / ratio; }
            target = new Rect(left, top, right - left, bottom - top);
        }
        gestureTransforms = new JsonArray();
        foreach (var shape in gestureShapes)
        {
            var box = ObjectBounds(shape); var sx = target.Width / Math.Max(.1, dragBounds.Width); var sy = target.Height / Math.Max(.1, dragBounds.Height);
            var x = target.Left + (box.Left - dragBounds.Left) * sx; var y = target.Top + (box.Top - dragBounds.Top) * sy;
            if (gesture == "rotate") { var angle = rotation * Math.PI / 180; var dx = box.Center.X - dragBounds.Center.X; var dy = box.Center.Y - dragBounds.Center.Y; x = dragBounds.Center.X + dx * Math.Cos(angle) - dy * Math.Sin(angle) - box.Width / 2; y = dragBounds.Center.Y + dx * Math.Sin(angle) + dy * Math.Cos(angle) - box.Height / 2; }
            gestureTransforms.Add(new JsonObject { ["shapeId"] = shape.Text("id"), ["x"] = x / 96, ["y"] = y / 96, ["width"] = box.Width * sx / 96, ["height"] = box.Height * sy / 96, ["rotation"] = shape.Number("rotation") + rotation });
        }
        Render(); RefreshObjectAdorners(gestureTransforms); args.Handled = true;
    }
    private Rect SnapObjectBounds(Rect box)
    {
        var candidates = EditableObjects().Where(s => !selectedShapeIds.Contains(s.Text("id"))).Select(ObjectBounds).Append(new Rect(0, 0, slideWidth, slideHeight)).ToArray();
        var x = box.X; var y = box.Y;
        foreach (var target in candidates)
        {
            foreach (var edge in new[] { target.Left, target.Center.X, target.Right }) foreach (var own in new[] { box.Left, box.Center.X, box.Right }) if (Math.Abs(edge - own) < 5) { x = box.X + edge - own; goto FoundX; }
        }
        FoundX:
        foreach (var target in candidates)
        {
            foreach (var edge in new[] { target.Top, target.Center.Y, target.Bottom }) foreach (var own in new[] { box.Top, box.Center.Y, box.Bottom }) if (Math.Abs(edge - own) < 5) { y = box.Y + edge - own; goto FoundY; }
        }
        FoundY: return new Rect(new Point(x, y), box.Size);
    }
    private async Task ObjectReleased(PointerReleasedEventArgs args)
    {
        if (await FinishInk(args)) return; if (dragStart is not { } start) return;
        var point = args.GetPosition(surface); var kind = gesture; dragStart = null; gesture = ""; args.Pointer.Capture(null);
        if (kind == "marquee")
        {
            var rect = new Rect(Math.Min(start.X, point.X), Math.Min(start.Y, point.Y), Math.Abs(point.X - start.X), Math.Abs(point.Y - start.Y));
            foreach (var shape in EditableObjects().Where(s => rect.Contains(ObjectBounds(s)))) selectedShapeIds.Add(shape.Text("id"));
            selectedShape = selectedShapeIds.LastOrDefault() ?? ""; UpdateSelection(); UpdateInspector(); return;
        }
        var changes = gestureTransforms; gestureTransforms = null;
        if (changes is { Count: > 0 } && Math.Abs(point.X - start.X) + Math.Abs(point.Y - start.Y) >= 2)
            await Guard(async () => { if (vm.Revision != gestureRevision || vm.DraftGeneration != gestureGeneration || selectedSlide != gestureSlide) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]); await Run("transform_shapes", new() { ["shapes"] = changes.DeepClone() }); });
        Render(); UpdateSelection();
    }
    private void ApplyGesturePreview(JsonObject slide)
    {
        if (gestureTransforms is null) return;
        foreach (var change in gestureTransforms.Objects())
        {
            var original = gestureShapes.FirstOrDefault(s => s.Text("id") == change.Text("shapeId")); if (original is null) continue;
            if (original.Text("kind") != "group")
            {
                if (slide["shapes"].Objects().FirstOrDefault(s => s.Text("id") == change.Text("shapeId")) is not { } shape) continue;
                foreach (var key in new[] { "x", "y", "width", "height", "rotation" }) shape[key] = change[key]?.DeepClone();
                foreach (var (source, target) in new[] { ("x", "renderX"), ("y", "renderY"), ("width", "renderWidth"), ("height", "renderHeight") }) shape[target] = change[source]?.DeepClone();
                continue;
            }
            var oldAngle = original.Number("rotation") * Math.PI / 180; var newAngle = change.Number("rotation") * Math.PI / 180;
            var sx = change.Number("width") / Math.Max(.001, original.Number("width")); var sy = change.Number("height") / Math.Max(.001, original.Number("height"));
            var co = Math.Cos(oldAngle); var so = Math.Sin(oldAngle); var cn = Math.Cos(newAngle); var sn = Math.Sin(newAngle);
            var a = cn * sx * co + sn * sy * so; var b = sn * sx * co - cn * sy * so; var c = cn * sx * so - sn * sy * co; var d = sn * sx * so + cn * sy * co;
            var ox = original.Number("x") + original.Number("width") / 2; var oy = original.Number("y") + original.Number("height") / 2;
            var x = change.Number("x") + change.Number("width") / 2 - a * ox - c * oy; var y = change.Number("y") + change.Number("height") / 2 - b * ox - d * oy;
            foreach (var child in slide["shapes"].Objects().Where(s => (s["ancestorIds"] as JsonArray)?.Any(id => id?.ToString() == original.Text("id")) == true))
            {
                var matrix = child["matrix"] as JsonArray; if (matrix is not { Count: 6 }) continue;
                double M(int index) => double.Parse(matrix[index]!.ToString(), System.Globalization.CultureInfo.InvariantCulture);
                child["matrix"] = new JsonArray(a * M(0) + c * M(1), b * M(0) + d * M(1), a * M(2) + c * M(3), b * M(2) + d * M(3), a * M(4) + c * M(5) + x, b * M(4) + d * M(5) + y);
            }
        }
    }
    private async void SlideKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Handled || slideTextEditor is not null) return;
        var shortcut = args.KeyModifiers.HasFlag(KeyModifiers.Control) || args.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (args.Key == Key.Escape) { ClearObjectSelection(); UpdateSelection(); args.Handled = true; return; }
        if (shortcut && args.Key == Key.A) { foreach (var shape in EditableObjects()) selectedShapeIds.Add(shape.Text("id")); selectedShape = selectedShapeIds.LastOrDefault() ?? ""; UpdateSelection(); args.Handled = true; return; }
        if (shortcut && args.Key is Key.C or Key.X or Key.V) { args.Handled = true; await Guard(args.Key == Key.V ? PasteObjectsAsync : () => CopyObjectsAsync(args.Key == Key.X)); return; }
        if (!vm.CanSave) return;
        if (shortcut && args.Key == Key.D) { args.Handled = true; await Guard(() => SelectionOperation("duplicate_shapes")); return; }
        if (shortcut && args.Key == Key.G) { args.Handled = true; await Guard(args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? UngroupAsync : GroupAsync); return; }
        if (args.Key is Key.Delete or Key.Back) { args.Handled = true; await Guard(() => SelectionOperation("delete_shapes")); return; }
        if (args.Key is Key.Enter or Key.F2 && HasTextShape) { args.Handled = true; await Guard(BeginShapeTextAsync); return; }
        if (args.Key is not (Key.Left or Key.Right or Key.Up or Key.Down) || SelectedObjects().Length == 0) return;
        args.Handled = true; var step = args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10d : 1d;
        var changes = new JsonArray(); foreach (var shape in SelectedObjects())
        {
            var value = new JsonObject { ["shapeId"] = shape.Text("id") };
            if (args.KeyModifiers.HasFlag(KeyModifiers.Alt)) value["rotation"] = shape.Number("rotation") + (args.Key is Key.Left or Key.Down ? -step : step);
            else { value["x"] = shape.Number("x") + (args.Key == Key.Left ? -step : args.Key == Key.Right ? step : 0) / 96; value["y"] = shape.Number("y") + (args.Key == Key.Up ? -step : args.Key == Key.Down ? step : 0) / 96; }
            changes.Add(value);
        }
        await Guard(() => Run("transform_shapes", new() { ["shapes"] = changes }));
    }
    private async Task SelectionOperation(string operation, string? direction = null)
    {
        var ids = SelectedIds(); if (ids.Count == 0) return; var prior = EditableObjects().Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
        var args = new JsonObject { ["shapeIds"] = ids }; if (direction is not null) args["direction"] = direction; await Run(operation, args);
        if (operation == "duplicate_shapes") { await Reload(); ClearObjectSelection(); foreach (var shape in EditableObjects().Where(s => !prior.Contains(s.Text("id")))) selectedShapeIds.Add(shape.Text("id")); selectedShape = selectedShapeIds.LastOrDefault() ?? ""; UpdateSelection(); UpdateInspector(); }
        else if (operation == "delete_shapes") { ClearObjectSelection(); UpdateSelection(); UpdateInspector(); }
    }
    private async Task GroupAsync()
    {
        if (SelectedObjects().Length < 2) return; var prior = EditableObjects().Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
        await SelectionOperation("group_shapes"); await Reload(); var group = EditableObjects().LastOrDefault(s => s.Text("kind") == "group" && !prior.Contains(s.Text("id"))); if (group is not null) SelectObject(group, false);
    }
    private async Task UngroupAsync()
    {
        if (Shape?.Text("kind") != "group") return; var children = (Shape["children"] as JsonArray)?.Select(s => s?.ToString() ?? "").ToArray() ?? [];
        await Run("ungroup_shape", new() { ["shapeId"] = selectedShape }); await Reload(); ClearObjectSelection(); foreach (var id in children) selectedShapeIds.Add(id); selectedShape = selectedShapeIds.LastOrDefault() ?? ""; UpdateSelection();
    }
    private async Task CopyObjectsAsync(bool cut)
    {
        if (slideTextEditor is { } rich) { if (cut && vm.CanSave) await rich.CutAsync(); else await rich.CopyAsync(); return; }
        var shapes = SelectedObjects(); if (shapes.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || cut && !vm.CanSave) return;
        var plainText = CaptureSelection().Text("text");
        if (vm.HasLocalDraft) await vm.ApplyDraftsAsync();
        var revision = vm.Revision; var slide = selectedSlide; var ids = shapes.Select(s => s.Text("id")).ToArray();
        var payload = PresentationShapeClipboard.Copy(await vm.ReadBytesAsync(), slide, ids);
        var item = DataTransferItem.CreateText(plainText); item.Set(SlideObjectClipboard, Encoding.UTF8.GetBytes(payload));
        var data = new DataTransfer(); data.Add(item); await clipboard.SetDataAsync(data);
        if (cut)
        {
            if (revision != vm.Revision || slide != selectedSlide || !ids.SequenceEqual(SelectedObjects().Select(s => s.Text("id")))) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]);
            await SelectionOperation("delete_shapes");
        }
    }
    private async Task PasteObjectsAsync()
    {
        if (!vm.CanSave || Current is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (slideTextEditor is { } rich) { await rich.PasteAsync(false); return; }
        var slide = selectedSlide; var selected = selectedShape; var revision = vm.Revision; var generation = vm.DraftGeneration;
        var payload = await clipboard.TryGetValueAsync(SlideObjectClipboard);
        EnsureClipboardTarget(slide, selected, revision, generation);
        if (payload is { Length: > 0 })
        {
            if (payload.Length > 96 * 1024 * 1024) throw new InvalidOperationException("The object clipboard exceeds 96 MB.");
            var previous = EditableObjects().Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
            await Run("paste_shapes", new() { ["payload"] = Encoding.UTF8.GetString(payload) }); await Reload(); ClearObjectSelection();
            foreach (var shape in EditableObjects().Where(s => !previous.Contains(s.Text("id")))) selectedShapeIds.Add(shape.Text("id")); selectedShape = selectedShapeIds.LastOrDefault() ?? ""; UpdateSelection(); return;
        }
        using var image = await clipboard.TryGetBitmapAsync();
        EnsureClipboardTarget(slide, selected, revision, generation);
        if (image is not null) { using var output = new MemoryStream(); image.Save(output, PngBitmapEncoderOptions.Default); await Run("insert_image", new() { ["base64"] = Convert.ToBase64String(output.ToArray()), ["x"] = 1, ["y"] = 1, ["width"] = Math.Min(8, image.Size.Width / 96), ["height"] = Math.Min(8, image.Size.Width / 96) * image.Size.Height / Math.Max(1, image.Size.Width) }); return; }
        await PasteSlideText();
    }
    private void OpenObjectMenu()
    {
        MenuItem Item(string text, Func<Task> action, bool enabled = true) { var item = new MenuItem { Header = text, IsEnabled = enabled }; item.Click += async (_, _) => await Guard(action); return item; }
        var has = SelectedObjects().Length > 0; var menu = new ContextMenu();
        menu.ItemsSource = new Control[] {
            Item(L("Cut", "切り取り", "قص"), () => CopyObjectsAsync(true), has && vm.CanSave), Item(L("Copy", "コピー", "نسخ"), () => CopyObjectsAsync(false), has), Item(L("Paste", "貼り付け", "لصق"), PasteObjectsAsync, vm.CanSave), new Separator(),
            Item(L("Edit text", "テキストを編集", "تحرير النص"), BeginShapeTextAsync, HasTextShape && vm.CanSave), Item(L("Duplicate", "複製", "تكرار"), () => SelectionOperation("duplicate_shapes"), has && vm.CanSave), Item(L("Delete", "削除", "حذف"), () => SelectionOperation("delete_shapes"), has && vm.CanSave), new Separator(),
            Item(L("Bring to front", "最前面へ", "إحضار إلى المقدمة"), () => SelectionOperation("order_shapes", "front"), has && vm.CanSave), Item(L("Send to back", "最背面へ", "إرسال إلى الخلف"), () => SelectionOperation("order_shapes", "back"), has && vm.CanSave),
            Item(L("Group", "グループ化", "تجميع"), GroupAsync, SelectedObjects().Length > 1 && vm.CanSave), Item(L("Ungroup", "グループ解除", "فك التجميع"), UngroupAsync, Shape?.Text("kind") == "group" && vm.CanSave), new Separator(),
            Item(L("Format object", "オブジェクトの書式", "تنسيق العنصر"), () => { formatPane.IsExpanded = true; return Task.CompletedTask; }, has),
            Item(L("Chat about selection", "選択範囲についてチャット", "الدردشة حول التحديد"), () => vm.StartEditorTaskAsync("Explain the selected slide objects.", true), has) };
        surface.ContextMenu = menu; menu.Open(surface);
    }
    private Control SlideThumbnail(JsonObject? slide)
    {
        if (slide is null) return new Border(); var root = new StackPanel { Spacing = 4, Margin = new(5) };
        using var stream = new MemoryStream(renderer.Png(slide, slideWidth, slideHeight, (float)(136 / Math.Max(1, slideWidth)))); var image = new Bitmap(stream); thumbnailBitmaps.Add(image);
        root.Children.Add(new Viewbox { MaxWidth = 136, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch, Child = new Border { Child = new Image { Source = image, Stretch = Stretch.Uniform, Width = 136, Height = 136 * slideHeight / Math.Max(1, slideWidth) }, BorderBrush = Brush.Parse("#C0C0C0"), BorderThickness = new(1), Background = Brushes.White } });
        root.Children.Add(new TextBlock { Text = $"{slide.Number("index") + 1}  {slide.Text("text").Split('\n').FirstOrDefault()}", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 136 });
        AutomationProperties.SetName(root, L("Slide", "スライド", "شريحة") + " " + (slide.Number("index") + 1)); return root;
    }
    private void ResetThumbnails() { foreach (var image in thumbnailBitmaps) image.Dispose(); thumbnailBitmaps.Clear(); }
    private void ConfigureSlideNavigation()
    {
        slideList.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.Source is not Visual visual) return; var item = visual.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault(); var slide = item?.DataContext as JsonObject ?? item?.Content as JsonObject;
            if (slide is null) return; thumbnailIndex = (int)slide.Number("index"); thumbnailStart = args.GetPosition(slideList); draggingThumbnail = false;
            EndShapeText(); selectedSlide = slide.Text("id"); ClearObjectSelection(); Render(); UpdateInspector(); UpdateNotes();
            if (args.GetCurrentPoint(slideList).Properties.IsRightButtonPressed) { if (slideList.SelectedItems?.Contains(slide) != true) slideList.SelectedItem = slide; OpenSlideMenu(); args.Handled = true; }
        }, RoutingStrategies.Bubble, true);
        slideList.PointerMoved += (_, args) => { if (thumbnailStart is { } start && args.GetCurrentPoint(slideList).Properties.IsLeftButtonPressed && Math.Abs(args.GetPosition(slideList).Y - start.Y) > 8) { draggingThumbnail = true; args.Pointer.Capture(slideList); } };
        slideList.PointerReleased += async (_, args) =>
        {
            if (draggingThumbnail && thumbnailIndex >= 0 && vm.CanSave)
            {
                var point = args.GetPosition(slideList); var item = slideList.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(i => i.TranslatePoint(new Point(), slideList) is { } origin && point.Y >= origin.Y && point.Y <= origin.Y + i.Bounds.Height);
                var target = item?.DataContext as JsonObject ?? item?.Content as JsonObject;
                if (target is not null && (int)target.Number("index") != thumbnailIndex)
                {
                    var ids = SelectedSlideIds().ToHashSet(StringComparer.Ordinal); var remaining = slides.Where(s => !ids.Contains(s.Text("id"))).ToArray(); var destination = Array.FindIndex(remaining, s => s.Text("id") == target.Text("id"));
                    if (destination >= 0) await Guard(() => MoveSelectedSlides(destination));
                }
            }
            thumbnailStart = null; draggingThumbnail = false; thumbnailIndex = -1; args.Pointer.Capture(null);
        };
        slideList.KeyDown += async (_, args) =>
        {
            if (!vm.CanSave || args.Handled) return; var control = args.KeyModifiers.HasFlag(KeyModifiers.Control) || args.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (args.Key is Key.Delete or Key.Back) { args.Handled = true; await Guard(() => SelectedSlidesCommand("delete_slides")); }
            else if (control && args.Key == Key.D) { args.Handled = true; await Guard(() => SelectedSlidesCommand("duplicate_slides")); }
            else if (args.KeyModifiers.HasFlag(KeyModifiers.Alt) && args.Key is Key.Up or Key.Down) { args.Handled = true; await Guard(() => NudgeSelectedSlides(args.Key == Key.Up ? -1 : 1)); }
        };
    }
    private string[] SelectedSlideIds() => slideList.SelectedItems?.OfType<JsonObject>().Select(s => s.Text("id")).Where(id => id.Length > 0).ToArray() is { Length: > 0 } selected ? selected : selectedSlide.Length > 0 ? [selectedSlide] : [];
    private async Task AddSlideAsync()
    {
        await Run("add_slide", new() { ["title"] = L("New slide", "新しいスライド", "شريحة جديدة"), ["text"] = "" }); selectedSlide = vm.Structure["slides"].Objects().LastOrDefault().Text("id");
        updating = true; slideList.SelectedItems?.Clear(); updating = false; ClearObjectSelection(); await Reload(); UpdateNotes();
    }
    private async Task SelectedSlidesCommand(string operation)
    {
        var ids = SelectedSlideIds(); if (ids.Length == 0) return; var before = slides.Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
        await Run(operation, new() { ["slideIds"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }); await Reload();
        if (operation != "duplicate_slides" || slideList.SelectedItems is not { } selection) return;
        updating = true; selection.Clear(); foreach (var slide in slides.Where(s => !before.Contains(s.Text("id")))) selection.Add(slide); selectedSlide = selection.OfType<JsonObject>().FirstOrDefault().Text("id"); updating = false;
        ClearObjectSelection(); Render(); UpdateInspector(); UpdateNotes();
    }
    private Task MoveSelectedSlides(int index) => Run("move_slides", new() { ["slideIds"] = new JsonArray(SelectedSlideIds().Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()), ["index"] = index });
    private Task NudgeSelectedSlides(int direction)
    {
        var ids = SelectedSlideIds().ToHashSet(StringComparer.Ordinal); var first = Array.FindIndex(slides, s => ids.Contains(s.Text("id"))); var remaining = slides.Length - ids.Count;
        return MoveSelectedSlides(Math.Clamp(first + direction, 0, Math.Max(0, remaining)));
    }
    private void OpenSlideMenu()
    {
        MenuItem Item(string title, Func<Task> action, bool enabled = true) { var item = new MenuItem { Header = title, IsEnabled = enabled }; item.Click += async (_, _) => await Guard(action); return item; }
        var menu = new ContextMenu { ItemsSource = new Control[] {
            Item(L("New slide", "新しいスライド", "شريحة جديدة"), AddSlideAsync, vm.CanSave),
            Item(L("Duplicate slide", "スライドを複製", "تكرار الشريحة"), () => SelectedSlidesCommand("duplicate_slides"), vm.CanSave),
            Item(L("Delete slide", "スライドを削除", "حذف الشريحة"), () => SelectedSlidesCommand("delete_slides"), vm.CanSave && SelectedSlideIds().Length < slides.Length), new Separator(),
            Item(L("Move up", "上へ移動", "نقل لأعلى"), () => NudgeSelectedSlides(-1), vm.CanSave),
            Item(L("Move down", "下へ移動", "نقل لأسفل"), () => NudgeSelectedSlides(1), vm.CanSave),
            Item(L("Present from this slide", "このスライドから開始", "العرض من هذه الشريحة"), Present) } };
        slideList.ContextMenu = menu; menu.Open(slideList);
    }
    private Task AlignSelection(string axis)
    {
        var shapes = SelectedObjects(); if (shapes.Length == 0) return Task.CompletedTask;
        var box = shapes.Length == 1 ? new Rect(0, 0, slideWidth, slideHeight) : Enclosing(shapes.Select(ObjectBounds));
        var changes = new JsonArray(); var sorted = axis == "distribute-h" ? shapes.OrderBy(s => s.Number("x")).ToArray() : shapes.OrderBy(s => s.Number("y")).ToArray();
        var cursor = axis == "distribute-h" ? box.Left : box.Top;
        var gap = shapes.Length > 2 ? (axis == "distribute-h" ? box.Width - shapes.Sum(s => ObjectBounds(s).Width) : box.Height - shapes.Sum(s => ObjectBounds(s).Height)) / (shapes.Length - 1) : 0;
        foreach (var shape in axis.StartsWith("distribute", StringComparison.Ordinal) ? sorted : shapes)
        {
            var b = ObjectBounds(shape); var x = axis switch { "left" => box.Left, "center" => box.Center.X - b.Width / 2, "right" => box.Right - b.Width, "distribute-h" when shapes.Length > 2 => cursor, _ => b.X };
            var y = axis switch { "top" => box.Top, "middle" => box.Center.Y - b.Height / 2, "bottom" => box.Bottom - b.Height, "distribute-v" when shapes.Length > 2 => cursor, _ => b.Y };
            changes.Add(new JsonObject { ["shapeId"] = shape.Text("id"), ["x"] = x / 96, ["y"] = y / 96 }); cursor += (axis == "distribute-h" ? b.Width : b.Height) + gap;
        }
        return Run("transform_shapes", new() { ["shapes"] = changes });
    }
}
