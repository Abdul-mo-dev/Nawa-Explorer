using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class PdfEditorView
{
    private ToggleButton? objectMode;
    private PdfNativeObjectPage? objectInventory;
    private long objectRevision = -1;
    private int objectRequest;
    private readonly HashSet<string> selectedObjectIds = new(StringComparer.Ordinal);
    private Canvas? objectOverlay;
    private Image? objectImage;
    private double objectViewWidth, objectViewHeight;
    private TextBlock? objectSelectionLabel;
    private PdfOcrBounds? pendingObjectBounds;

    private IReadOnlyList<PdfNativeObject> SelectedObjects => objectInventory?.Objects.Where(item => selectedObjectIds.Contains(item.Id)).ToArray() ?? [];
    private bool IsActivePdfView => state.ActiveView?.TryGetTarget(out var active) == true && ReferenceEquals(active, this) && !lifetime.IsCancellationRequested;

    private Control ObjectTools()
    {
        objectSelectionLabel = Label(SelectionLabel());
        var panel = NativeUi.Stack(
            Label(L("Select an actual page object, then drag to move it. Drag its lower-right handle to resize. Shift-click selects several objects; arrow keys move by one point (Shift: ten).",
                "ページのオブジェクトを選択し、ドラッグして移動します。右下のハンドルでサイズを変更します。Shift を押して複数選択、矢印キーで 1 ポイント移動（Shift: 10）できます。",
                "حدّد عنصرًا فعليًا ثم اسحبه لنقله. اسحب المقبض السفلي الأيمن لتغيير حجمه. يتيح Shift مع النقر تحديد عدة عناصر، وتحركها الأسهم نقطة واحدة (Shift: عشر نقاط).")),
            objectSelectionLabel,
            new Expander { Header = L("Position and size", "位置とサイズ", "الموضع والحجم"), Content = NativeUi.Stack(AreaControls(), new Button { Content = L("Apply to selected objects", "選択オブジェクトに適用", "تطبيق على العناصر المحددة"), Command = vm.CreateEditCommand(() => Run(() => TransformObjectsAsync(new(state.X, state.Y, state.Width, state.Height), preserveTextGeometry: false))) }) },
            Label(L("Right-click for stacking order, copy text or delete. Delete is an ordinary edit; use Redact for sensitive information. Form groups move together.",
                "右クリックで重なり順、文字のコピー、削除を選択します。削除は通常の編集です。機密情報には墨消しを使用してください。フォーム内のグループはまとめて移動します。",
                "انقر بزر الفأرة الأيمن لترتيب التراكب أو نسخ النص أو الحذف. الحذف تحرير عادي؛ استخدم التنقيح للمعلومات الحساسة. تتحرك عناصر المجموعات معًا.")));
        panel.IsVisible = state.EditObjects;
        return panel;
    }

    private string SelectionLabel()
    {
        var selected = SelectedObjects;
        if (selected.Count == 0) return L("No objects selected.", "オブジェクトが選択されていません。", "لم تُحدّد عناصر.");
        var text = string.Join(" ", selected.Select(item => item.Text).Where(value => value.Length > 0));
        if (text.Length > 240) text = text[..240] + "…";
        var label = L($"{selected.Count} object(s) selected", $"{selected.Count} 個のオブジェクトを選択", $"تم تحديد {selected.Count} عنصر") + " · " + string.Join(", ", selected.Select(item => ObjectKind(item.Kind)).Distinct());
        return text.Length == 0 ? label : label + "\n" + text;
    }
    private string ObjectKind(string kind) => kind switch
    {
        "text" => L("Text", "文字", "نص"), "image" => L("Image", "画像", "صورة"), "path" => L("Vector", "ベクター", "متجه"),
        "group" => L("Group", "グループ", "مجموعة"), "shading" => L("Shading", "塗り", "تظليل"), _ => kind
    };
    private void ClearObjectSelection(bool preserveNextSelection = false)
    {
        selectedObjectIds.Clear(); pendingObjectBounds = null;
        if (!preserveNextSelection && IsActivePdfView) { state.SelectedObjectIndices = []; state.SelectedObjectRevision = -1; state.SelectedObjectPage = state.Page; }
        if (objectSelectionLabel is not null) objectSelectionLabel.Text = SelectionLabel();
        DrawObjectSelection();
    }

    private async Task RefreshObjectsAsync(byte[]? bytes = null, int? capturedPage = null, long? capturedRevision = null)
    {
        var request = ++objectRequest;
        if (objectMode?.IsChecked != true) { if (objectOverlay is not null) objectOverlay.IsVisible = false; return; }
        if (objectImage is null) return;
        var page = capturedPage ?? state.Page; var revision = capturedRevision ?? vm.Revision;
        try
        {
            bytes ??= await vm.ReadBytesAsync(lifetime.Token);
            var inventory = await PdfNativeObjects.ReadAsync(bytes, page, lifetime.Token);
            if (request != objectRequest || !IsActivePdfView || page != state.Page || revision != vm.Revision || objectMode?.IsChecked != true) return;
            objectInventory = inventory; objectRevision = revision; selectedObjectIds.RemoveWhere(id => !inventory.Objects.Any(item => item.Id == id));
            // Save may apply the live text draft without going through the page
            // pointer handlers. Confirm its known text/index before rebinding
            // selection to the new hash; unrelated revisions never reuse IDs.
            if (state.TextDraftRevision >= 0 && revision > state.TextDraftRevision && page == state.TextDraftPage
                && vm.PendingOperation(TextObjectDraft) is null
                && inventory.Objects.Any(item => item.Index == state.TextDraftIndex && item.Kind == "text" && item.Text == state.TextDraftValue))
            {
                if (state.SelectedObjectRevision == state.TextDraftRevision && state.SelectedObjectPage == page) state.SelectedObjectRevision = revision;
                state.TextDraftRevision = -1; state.TextDraftValue = null;
            }
            if (state.SelectedObjectRevision == revision && state.SelectedObjectPage == page)
            {
                selectedObjectIds.Clear(); foreach (var item in inventory.Objects.Where(item => state.SelectedObjectIndices.Contains(item.Index))) selectedObjectIds.Add(item.Id);
            }
            if (objectOverlay is not null) objectOverlay.IsVisible = true;
            status.Text = L("Click a page object to select it. Shift-click adds to the selection.", "ページ上のオブジェクトをクリックして選択します。Shift を押して追加選択できます。", "انقر عنصرًا في الصفحة لتحديده. يضيف Shift مع النقر إلى التحديد.");
            UpdateSelectedArea(); DrawObjectSelection(); if (selectedObjectIds.Count > 0) objectImage.Focus(); RestoreTextObjectInteraction();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!lifetime.IsCancellationRequested) { vm.ReportError(error); status.Text = error.Message; } }
    }

    private Rect DisplayBounds(PdfOcrBounds bounds)
    {
        if (objectInventory is null) return default;
        var first = OcrGeometry.PdfToImagePoint(new(bounds.X, bounds.Y), objectViewWidth, objectViewHeight, objectInventory.CropBox, objectInventory.Rotation);
        var last = OcrGeometry.PdfToImagePoint(new(bounds.Right, bounds.Top), objectViewWidth, objectViewHeight, objectInventory.CropBox, objectInventory.Rotation);
        return new(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y), Math.Abs(first.X - last.X), Math.Abs(first.Y - last.Y));
    }
    private PdfOcrBounds PageBounds(Rect bounds)
    {
        var inventory = objectInventory ?? throw new InvalidOperationException("PDF objects are not loaded.");
        var first = OcrGeometry.ImageToPdfPoint(new(bounds.Left, bounds.Top), objectViewWidth, objectViewHeight, inventory.CropBox, inventory.Rotation);
        var last = OcrGeometry.ImageToPdfPoint(new(bounds.Right, bounds.Bottom), objectViewWidth, objectViewHeight, inventory.CropBox, inventory.Rotation);
        return new(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y), Math.Abs(first.X - last.X), Math.Abs(first.Y - last.Y));
    }
    private void DrawObjectSelection()
    {
        if (objectOverlay is null) return;
        objectOverlay.Children.Clear(); objectOverlay.IsVisible = objectMode?.IsChecked == true;
        if (objectSelectionLabel is not null) objectSelectionLabel.Text = SelectionLabel();
        if (!objectOverlay.IsVisible) return;
        var selected = SelectedObjects; if (selected.Count == 0) return;
        var bounds = pendingObjectBounds ?? PdfNativeObjects.Union(selected.Select(item => item.Bounds)); var display = DisplayBounds(bounds);
        var outline = new Avalonia.Controls.Shapes.Rectangle { Width = Math.Max(1, display.Width), Height = Math.Max(1, display.Height), Stroke = Brushes.DodgerBlue, StrokeThickness = 1.5, Fill = new SolidColorBrush(Color.FromArgb(20, 40, 100, 220)), IsHitTestVisible = false };
        Canvas.SetLeft(outline, display.Left); Canvas.SetTop(outline, display.Top); objectOverlay.Children.Add(outline);
        var handle = new Border { Name = "pdf-object-resize-handle", Width = 10, Height = 10, Background = Brushes.White, BorderBrush = Brushes.DodgerBlue, BorderThickness = new(2), IsHitTestVisible = false };
        Canvas.SetLeft(handle, display.Right - 5); Canvas.SetTop(handle, display.Bottom - 5); objectOverlay.Children.Add(handle);
    }

    private PdfNativeObject? HitObject(Point point) => objectInventory?.Objects.Reverse().FirstOrDefault(item => item.Visible && DisplayBounds(item.Bounds).Inflate(3).Contains(point));

    private void InstallObjectInteractions(Image image, Canvas canvas, double width, double height)
    {
        objectImage = image; objectViewWidth = width; objectViewHeight = height;
        objectOverlay = new Canvas { Width = width, Height = height, IsHitTestVisible = false }; canvas.Children.Add(objectOverlay);
        textOverlay = new Canvas { Width = width, Height = height, Background = null }; canvas.Children.Add(textOverlay);
        Point? origin = null; Rect originalDisplay = default; bool resizing = false, moved = false;
        var menu = new ContextMenu();
        MenuItem Item(string label, Func<Task> action, bool edit = true)
        {
            var item = new MenuItem { Header = label };
            item.Command = edit ? vm.CreateEditCommand(() => Run(action)) : new AsyncCommand(action, onError: vm.ReportError);
            return item;
        }
        var copy = Item(L("Copy selected text", "選択した文字をコピー", "نسخ النص المحدد"), async () =>
        {
            var text = string.Join("\n", SelectedObjects.Select(item => item.Text).Where(text => text.Length > 0));
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && text.Length > 0) await clipboard.SetTextAsync(text);
        }, false);
        var front = Item(L("Bring to front", "最前面へ", "إحضار إلى الأمام"), () => ObjectOperationAsync("reorder_objects", new() { ["position"] = "front" }));
        var back = Item(L("Send to back", "最背面へ", "إرسال إلى الخلف"), () => ObjectOperationAsync("reorder_objects", new() { ["position"] = "back" }));
        var remove = Item(L("Delete selected objects", "選択したオブジェクトを削除", "حذف العناصر المحددة"), () => ObjectOperationAsync("delete_objects", new()));
        var editText = Item(L("Edit selected text", "選択した文字を編集", "تحرير النص المحدد"), async () => { if (SelectedObjects is [{ Kind: "text" } item]) await BeginTextObjectEditAsync(item); });
        menu.Items.Add(editText); menu.Items.Add(copy); menu.Items.Add(front); menu.Items.Add(back); menu.Items.Add(new Separator()); menu.Items.Add(remove);
        image.ContextMenu = menu;
        menu.Opening += (_, e) =>
        {
            if (objectMode?.IsChecked != true || SelectedObjects.Count == 0) { e.Cancel = true; return; }
            copy.IsEnabled = SelectedObjects.Any(item => item.Text.Length > 0);
            editText.IsVisible = SelectedObjects is [{ Kind: "text" }];
        };

        image.PointerPressed += async (_, e) =>
        {
            if (objectMode?.IsChecked != true || objectInventory is null || objectRevision != vm.Revision || busy || state.CommittingText) return;
            try
            {
            var point = e.GetPosition(image); var selected = SelectedObjects;
            var selectionBounds = selected.Count > 0 ? DisplayBounds(PdfNativeObjects.Union(selected.Select(item => item.Bounds))) : default;
            var handle = selected.Count > 0 && Math.Abs(point.X - selectionBounds.Right) <= 10 && Math.Abs(point.Y - selectionBounds.Bottom) <= 10;
            var hit = HitObject(point); var properties = e.GetCurrentPoint(image).Properties;
            if (properties.IsRightButtonPressed)
            {
                if (hit is not null && !selectedObjectIds.Contains(hit.Id)) { selectedObjectIds.Clear(); selectedObjectIds.Add(hit.Id); }
                else if (hit is null) selectedObjectIds.Clear();
                UpdateSelectedArea(); DrawObjectSelection();
                if (vm.PendingOperation(TextObjectDraft) is not null)
                {
                    e.Handled = true; await CommitTextObjectEditAsync();
                    if (state.ActiveView?.TryGetTarget(out var active) == true && active.objectImage is { ContextMenu: { } currentMenu } currentImage) currentMenu.Open(currentImage);
                }
                return;
            }
            if (!properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2 && hit is { Kind: "text" })
            {
                selectedObjectIds.Clear(); selectedObjectIds.Add(hit.Id); UpdateSelectedArea(); DrawObjectSelection(); e.Handled = true; await BeginTextObjectEditAsync(hit); return;
            }
            CloseTextObjectEditor(false);
            image.Focus();
            if (!handle)
            {
                if (hit is null) { ClearObjectSelection(); if (vm.PendingOperation(TextObjectDraft) is not null) await CommitTextObjectEditAsync([]); return; }
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    if (!selectedObjectIds.Add(hit.Id)) selectedObjectIds.Remove(hit.Id);
                    UpdateSelectedArea(); DrawObjectSelection(); e.Handled = true; if (vm.PendingOperation(TextObjectDraft) is not null) await CommitTextObjectEditAsync(); return;
                }
                if (!selectedObjectIds.Contains(hit.Id)) { selectedObjectIds.Clear(); selectedObjectIds.Add(hit.Id); }
            }
            selected = SelectedObjects; if (selected.Count == 0) return;
            originalDisplay = DisplayBounds(PdfNativeObjects.Union(selected.Select(item => item.Bounds))); origin = point; resizing = handle; moved = false;
            image.Cursor = new Cursor(resizing ? StandardCursorType.BottomRightCorner : StandardCursorType.SizeAll);
            UpdateSelectedArea(); DrawObjectSelection(); e.Pointer.Capture(image); e.Handled = true;
            }
            catch (Exception error) { vm.ReportError(error); status.Text = error.Message; }
        };
        image.PointerMoved += (_, e) =>
        {
            if (origin is not { } start || objectMode?.IsChecked != true) return;
            var point = e.GetPosition(image); var dx = point.X - start.X; var dy = point.Y - start.Y;
            if (Math.Abs(dx) + Math.Abs(dy) < 2 && !moved) return;
            moved = true; Rect target;
            if (resizing)
            {
                var w = Math.Clamp(originalDisplay.Width + dx, 2, Math.Max(2, width - originalDisplay.Left));
                var h = Math.Clamp(originalDisplay.Height + dy, 2, Math.Max(2, height - originalDisplay.Top));
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && originalDisplay.Width > 0 && originalDisplay.Height > 0)
                {
                    var scale = Math.Min(w / originalDisplay.Width, h / originalDisplay.Height); w = originalDisplay.Width * scale; h = originalDisplay.Height * scale;
                }
                target = new(originalDisplay.X, originalDisplay.Y, w, h);
            }
            else target = new(Math.Clamp(originalDisplay.X + dx, 0, Math.Max(0, width - originalDisplay.Width)), Math.Clamp(originalDisplay.Y + dy, 0, Math.Max(0, height - originalDisplay.Height)), originalDisplay.Width, originalDisplay.Height);
            pendingObjectBounds = PageBounds(target); UpdateSelectedArea(pendingObjectBounds); DrawObjectSelection(); e.Handled = true;
        };
        image.PointerReleased += async (_, e) =>
        {
            if (origin is null) return;
            var target = pendingObjectBounds; var changed = moved && target is not null;
            origin = null; moved = false; e.Pointer.Capture(null); image.Cursor = Cursor.Default; e.Handled = true;
            try { if (changed) await Run(() => TransformObjectsAsync(target!)); else if (vm.PendingOperation(TextObjectDraft) is not null) await CommitTextObjectEditAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { vm.ReportError(error); status.Text = error.Message; }
            finally { pendingObjectBounds = null; DrawObjectSelection(); }
        };
        image.PointerCaptureLost += (_, _) => { origin = null; pendingObjectBounds = null; image.Cursor = Cursor.Default; DrawObjectSelection(); };
        image.KeyDown += async (_, e) =>
        {
            if (objectMode?.IsChecked != true || SelectedObjects.Count == 0 || busy || state.CommittingText || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
            if (e.Key == Key.Escape) { ClearObjectSelection(); e.Handled = true; return; }
            try
            {
                if (e.Key is Key.F2 or Key.Enter && SelectedObjects is [{ Kind: "text" } text]) { e.Handled = true; await BeginTextObjectEditAsync(text); return; }
                if (e.Key is Key.Delete or Key.Back) { e.Handled = true; await Run(() => ObjectOperationAsync("delete_objects", new())); return; }
                if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
                e.Handled = true; var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
                var display = DisplayBounds(PdfNativeObjects.Union(SelectedObjects.Select(item => item.Bounds)));
                var scale = width / (objectInventory!.Rotation is 90 or 270 ? objectInventory.CropBox.Height : objectInventory.CropBox.Width);
                var dx = e.Key == Key.Left ? -step * scale : e.Key == Key.Right ? step * scale : 0;
                var dy = e.Key == Key.Up ? -step * scale : e.Key == Key.Down ? step * scale : 0;
                var target = new Rect(Math.Clamp(display.X + dx, 0, Math.Max(0, width - display.Width)), Math.Clamp(display.Y + dy, 0, Math.Max(0, height - display.Height)), display.Width, display.Height);
                await Run(() => TransformObjectsAsync(PageBounds(target)));
            }
            catch (Exception error) { vm.ReportError(error); status.Text = error.Message; }
        };
    }

    private void UpdateSelectedArea(PdfOcrBounds? bounds = null)
    {
        // The text commit and its following transform each refresh the view.
        // An inventory for the intermediate revision can finish while the next
        // operation is awaiting the backend. It must not overwrite the carried
        // selection intended for that next revision, even before vm.Revision
        // has advanced. Detached views likewise cannot publish shared state.
        if (!IsActivePdfView || objectRevision != vm.Revision || objectInventory?.Page != state.Page || state.SelectedObjectRevision > objectRevision) return;
        var selected = SelectedObjects; if (selected.Count == 0) { state.SelectedObjectIndices = []; state.SelectedObjectRevision = -1; return; }
        state.SelectedObjectIndices = selected.Select(item => item.Index).ToArray(); state.SelectedObjectRevision = objectRevision; state.SelectedObjectPage = state.Page;
        bounds ??= PdfNativeObjects.Union(selected.Select(item => item.Bounds));
        state.X = bounds.X; state.Y = bounds.Y; state.Width = bounds.Width; state.Height = bounds.Height; SynchronizeAreas();
    }
    private Task TransformObjectsAsync(PdfOcrBounds bounds, bool preserveTextGeometry = true) => ObjectOperationAsync("transform_objects", new() { ["x"] = bounds.X, ["y"] = bounds.Y, ["width"] = bounds.Width, ["height"] = bounds.Height }, preserveTextGeometry);
    private async Task ObjectOperationAsync(string operation, JsonObject args, bool preserveTextGeometry = false)
    {
        if (objectInventory is null || objectRevision != vm.Revision || objectInventory.Page != state.Page || selectedObjectIds.Count == 0)
            throw new InvalidOperationException(L("The selected PDF objects changed. Select them again before editing.", "選択した PDF オブジェクトが変更されました。もう一度選択してください。", "تغيّرت عناصر PDF المحددة. حدّدها مرة أخرى قبل التحرير."));
        var page = state.Page; var beforeRevision = vm.Revision; var before = SelectedObjects.ToArray(); var indices = before.Select(item => item.Index).ToArray();
        var inventory = objectInventory;
        await CommitTextObjectEditAsync(indices);
        var revision = vm.Revision;
        if (revision != beforeRevision) inventory = await PdfNativeObjects.ReadAsync(await vm.ReadBytesAsync(), page);
        if (vm.Revision != revision || state.Page != page) throw new InvalidOperationException(L("The selected PDF page changed during the edit.", "編集中に選択した PDF ページが変わりました。", "تغيّرت صفحة PDF المحددة أثناء التحرير."));
        var current = inventory.Objects.Where(item => indices.Contains(item.Index)).ToArray();
        if (current.Length != indices.Length) throw new InvalidOperationException(L("Select the PDF objects again before editing.", "PDF オブジェクトをもう一度選択してください。", "حدّد عناصر PDF مجددًا قبل التحرير."));
        if (preserveTextGeometry && revision != beforeRevision && operation == "transform_objects")
        {
            // Apply the user's drag/resize matrix to the freshly committed text
            // bounds. A move must not squeeze new text back into its old width.
            var oldBounds = PdfNativeObjects.Union(before.Select(item => item.Bounds)); var freshBounds = PdfNativeObjects.Union(current.Select(item => item.Bounds));
            var sx = args.Number("width") / oldBounds.Width; var sy = args.Number("height") / oldBounds.Height;
            args["x"] = args.Number("x") + (freshBounds.X - oldBounds.X) * sx; args["y"] = args.Number("y") + (freshBounds.Y - oldBounds.Y) * sy;
            args["width"] = freshBounds.Width * sx; args["height"] = freshBounds.Height * sy;
        }
        args["page"] = page; args["objectIds"] = new JsonArray(current.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray());
        var preserveSelection = operation == "transform_objects";
        if (preserveSelection) { state.SelectedObjectIndices = indices; state.SelectedObjectRevision = revision + 1; state.SelectedObjectPage = page; }
        else { state.SelectedObjectIndices = []; state.SelectedObjectRevision = -1; }
        try { await vm.ExecuteAsync(operation, args); ClearObjectSelection(preserveSelection); }
        catch
        {
            state.SelectedObjectIndices = indices; state.SelectedObjectRevision = vm.Revision; state.SelectedObjectPage = page;
            if (state.ActiveView?.TryGetTarget(out var active) == true && !active.lifetime.IsCancellationRequested && active.state.Page == page) await active.RefreshObjectsAsync();
            throw;
        }
    }
}
