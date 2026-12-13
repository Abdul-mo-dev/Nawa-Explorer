using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Nawa.Desktop.Controls;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private readonly Canvas drawingOverlay = new() { Name = "NawaSheetDrawingLayer", ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight };
    private readonly List<SheetDrawing> drawingFrames = [];
    private sealed class SheetDrawing(string kind, JsonObject model, Border frame, Border title, Border handle)
    {
        public string Kind { get; } = kind;
        public JsonObject Model { get; } = model;
        public Border Frame { get; } = frame;
        public Border Title { get; } = title;
        public Border Handle { get; } = handle;
        public Point? DragStart;
        public SpreadsheetImageRectangle Original;
        public SpreadsheetImageRectangle? Preview;
        public bool Resize;
    }
    private JsonObject? CurrentFloatingObject() => (sheet[grid.State.SelectedDrawingKind == "chart" ? "charts" : "slicers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => S(o, "id") == grid.State.SelectedDrawingId);

    private void InitializeDrawings(Grid viewport)
    {
        viewport.Children.Add(drawingOverlay);
        foreach (var kind in new[] { "chart", "slicer" }) foreach (var model in (sheet[kind == "chart" ? "charts" : "slicers"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (!Flag(model, "positioned")) continue;
            var label = kind == "chart" ? S(model, "title", L("Chart", "グラフ", "مخطط")) : S(model, "caption");
            var title = new Border { Background = Brush.Parse("#F1F5F2"), Height = 24, Padding = new(7, 3), Child = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush.Parse("#232425"), FontWeight = FontWeight.SemiBold, FontSize = 11 } };
            var body = kind == "chart" ? (Control)new SpreadsheetChartPreview(model, vm.Text.Language) : InlineSlicer(model);
            var layout = new Grid(); layout.Children.Add(body);
            if (kind == "slicer") { layout.RowDefinitions = new("24,*"); Grid.SetRow(body, 1); } else title.VerticalAlignment = VerticalAlignment.Top;
            layout.Children.Add(title);
            var handle = new Border { Width = 9, Height = 9, BorderThickness = new(1), BorderBrush = Brush.Parse("#217346"), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
            if (kind == "slicer") Grid.SetRowSpan(handle, 2); layout.Children.Add(handle);
            var frame = new Border { Name = kind == "chart" ? "NawaSheetChartFrame" : "NawaSheetSlicerFrame", Tag = S(model, "id"), Child = layout, Focusable = true, BorderThickness = new(1), BorderBrush = Brush.Parse("#C9CDD1"), Background = Brushes.White };
            AutomationProperties.SetName(frame, label);
            var drawing = new SheetDrawing(kind, model, frame, title, handle); drawingFrames.Add(drawing); drawingOverlay.Children.Add(frame);
            frame.AddHandler(PointerPressedEvent, (_, e) => StartDrawing(drawing, e), RoutingStrategies.Tunnel);
            frame.PointerMoved += (_, e) => MoveDrawing(drawing, e);
            frame.PointerReleased += async (_, e) => await FinishDrawing(drawing, e);
            frame.PointerCaptureLost += (_, _) => { if (drawing.DragStart is null) return; drawing.DragStart = null; drawing.Preview = null; ArrangeDrawings(); };
            frame.KeyDown += async (_, e) => await DrawingKey(drawing, e);
            var context = new ContextMenu(); context.Opening += (_, _) =>
            {
                SelectDrawing(kind, S(model, "id"));
                context.ItemsSource = new object[] { ContextItem(L("Size and position…", "サイズと位置…", "الحجم والموضع…"), () => { new Flyout { Content = DrawingOptions(kind, model) }.ShowAt(frame); return Task.CompletedTask; }), ContextItem(kind == "chart" ? L("Delete chart", "グラフを削除", "حذف المخطط") : L("Delete slicer", "スライサーを削除", "حذف مقسم البيانات"), () => DeleteDrawing(kind, model)) };
            }; frame.ContextMenu = context;
        }
        grid.ViewportChanged += ArrangeDrawings; grid.SizeChanged += (_, _) => ArrangeDrawings(); AttachedToVisualTree += (_, _) => ArrangeDrawings();
    }
    private Control InlineSlicer(JsonObject slicer)
    {
        var items = (slicer["items"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var panel = new StackPanel { Margin = new(4), Spacing = 3 };
        foreach (var item in items)
        {
            var button = new Button { Content = S(item, "label"), Height = 25, MinHeight = 1, Padding = new(7, 2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                FontSize = 11, Background = Brush.Parse(Flag(item, "selected") ? "#E9F3ED" : "#F5F5F5"), BorderBrush = Brush.Parse(Flag(item, "selected") ? "#6DA883" : "#DDDDDD"), Foreground = Brush.Parse("#232425"), IsEnabled = !formula.IsReadOnly && Flag(slicer, "editable") };
            AutomationProperties.SetName(button, S(slicer, "caption") + ": " + S(item, "label")); var multi = false;
            button.AddHandler(PointerPressedEvent, (_, e) => multi = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta), RoutingStrategies.Tunnel);
            button.Click += async (_, _) => await Guard(async () =>
            {
                var values = multi ? items.Where(i => ReferenceEquals(i, item) ? !Flag(i, "selected") : Flag(i, "selected")).Select(i => i["value"]?.DeepClone()).ToArray() : [item["value"]?.DeepClone()];
                if (values.Length == 0) return;
                await Run("set_slicer_selection", new() { ["slicerId"] = S(slicer, "id"), ["selectedValues"] = new JsonArray(values) });
            }); panel.Children.Add(button);
        }
        if (S(slicer, "warning") is { Length: > 0 } warning) panel.Children.Add(new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#666666"), FontSize = 11 });
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }
    private void SelectDrawing(string? kind, string? id)
    {
        if (grid.State.SelectedDrawingId == id && grid.State.SelectedDrawingKind == kind) return;
        grid.State.SelectedDrawingId = id; grid.State.SelectedDrawingKind = kind;
        if (id is not null) { var hadEntry = editingCell; EndCellInput(); if (hadEntry && vm.HasLocalDraft) _ = Guard(Commit); grid.SelectImage(null); }
        ArrangeDrawings(); RefreshRibbonContext();
    }
    private void ArrangeDrawings()
    {
        if (grid is null) return;
        var zoom = grid.State.Zoom; var rowHeader = 52 * zoom; var columnHeader = 28 * zoom;
        drawingOverlay.Clip = new RectangleGeometry(new Rect(rowHeader, columnHeader, Math.Max(0, grid.Bounds.Width - rowHeader), Math.Max(0, grid.Bounds.Height - columnHeader)));
        var coordinates = new SpreadsheetImageLayout(sheet); var frozenColumns = int.TryParse(S(sheet, "frozenColumns"), out var columns) ? columns : 0; var frozenRows = int.TryParse(S(sheet, "frozenRows"), out var rows) ? rows : 0;
        var frozenWidth = coordinates.ColumnLeft(frozenColumns + 1); var frozenHeight = coordinates.RowTop(frozenRows + 1);
        foreach (var drawing in drawingFrames)
        {
            var bounds = drawing.Preview ?? coordinates.Bounds(drawing.Model); var selected = grid.State.SelectedDrawingId == S(drawing.Model, "id");
            var left = bounds.X < frozenWidth ? bounds.X : frozenWidth + bounds.X - coordinates.ColumnLeft(Math.Max(frozenColumns + 1, grid.State.FirstColumn));
            var top = bounds.Y < frozenHeight ? bounds.Y : frozenHeight + bounds.Y - coordinates.RowTop(Math.Max(frozenRows + 1, grid.State.FirstRow));
            Canvas.SetLeft(drawing.Frame, rowHeader + left * zoom); Canvas.SetTop(drawing.Frame, columnHeader + top * zoom);
            drawing.Frame.Width = Math.Max(20, bounds.Width * zoom); drawing.Frame.Height = Math.Max(20, bounds.Height * zoom);
            drawing.Frame.BorderThickness = new(selected ? 2 : 1); drawing.Frame.BorderBrush = Brush.Parse(selected ? "#217346" : "#C9CDD1");
            drawing.Title.IsVisible = drawing.Kind == "slicer" || selected; drawing.Handle.IsVisible = selected && !formula.IsReadOnly && Flag(drawing.Model, "positionEditable");
            drawing.Frame.ZIndex = selected ? 10 : 1;
        }
    }
    private void StartDrawing(SheetDrawing drawing, PointerPressedEventArgs e)
    {
        SelectDrawing(drawing.Kind, S(drawing.Model, "id"));
        var point = e.GetPosition(drawing.Frame); drawing.Resize = point.X >= drawing.Frame.Bounds.Width - 12 && point.Y >= drawing.Frame.Bounds.Height - 12;
        var inTitle = e.Source is Visual visual && (ReferenceEquals(visual, drawing.Title) || visual.GetVisualAncestors().Contains(drawing.Title));
        if (drawing.Kind == "chart" || inTitle || drawing.Resize) drawing.Frame.Focus();
        if (!e.GetCurrentPoint(drawing.Frame).Properties.IsLeftButtonPressed || formula.IsReadOnly || !Flag(drawing.Model, "positionEditable") || drawing.Kind == "slicer" && !inTitle && !drawing.Resize) return;
        drawing.DragStart = e.GetPosition(grid); drawing.Original = new SpreadsheetImageLayout(sheet).Bounds(drawing.Model); drawing.Preview = drawing.Original; e.Pointer.Capture(drawing.Frame); e.Handled = true;
    }
    private void MoveDrawing(SheetDrawing drawing, PointerEventArgs e)
    {
        if (drawing.DragStart is not { } start) return;
        var point = e.GetPosition(grid); var dx = (point.X - start.X) / grid.State.Zoom; var dy = (point.Y - start.Y) / grid.State.Zoom; var original = drawing.Original;
        if (drawing.Resize)
        {
            var width = Math.Clamp(original.Width + dx, 80, 8192); var height = Math.Clamp(original.Height + dy, 60, 8192);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) height = Math.Clamp(width * original.Height / Math.Max(1, original.Width), 60, 8192);
            drawing.Preview = new(original.X, original.Y, width, height);
        }
        else drawing.Preview = new(Math.Max(0, original.X + dx), Math.Max(0, original.Y + dy), original.Width, original.Height);
        ArrangeDrawings(); e.Handled = true;
    }
    private async Task FinishDrawing(SheetDrawing drawing, PointerReleasedEventArgs e)
    {
        if (drawing.DragStart is null) return;
        var bounds = drawing.Preview; drawing.DragStart = null; drawing.Preview = null; e.Pointer.Capture(null); e.Handled = true;
        if (bounds is { } next && next != drawing.Original) await Guard(async () => { try { await SetDrawingBounds(drawing.Kind, drawing.Model, next); } finally { ArrangeDrawings(); } }); else ArrangeDrawings();
    }
    private async Task DrawingKey(SheetDrawing drawing, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SelectDrawing(null, null); grid.Focus(); e.Handled = true; return; }
        if (e.Key is Key.Delete or Key.Back) { e.Handled = true; await Guard(() => DeleteDrawing(drawing.Kind, drawing.Model)); return; }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down) || formula.IsReadOnly || !Flag(drawing.Model, "positionEditable")) return;
        e.Handled = true; var bounds = new SpreadsheetImageLayout(sheet).Bounds(drawing.Model); var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        bounds = bounds with { X = Math.Max(0, bounds.X + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0)), Y = Math.Max(0, bounds.Y + (e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0)) };
        await Guard(() => SetDrawingBounds(drawing.Kind, drawing.Model, bounds));
    }
    private Task SetDrawingBounds(string kind, JsonObject model, SpreadsheetImageRectangle bounds)
    {
        var coordinates = new SpreadsheetImageLayout(sheet); var at = coordinates.CellAt(bounds.X, bounds.Y);
        return Run(kind == "chart" ? "set_chart_bounds" : "set_slicer_bounds", new() { [kind == "chart" ? "chartId" : "slicerId"] = S(model, "id"), ["address"] = SpreadsheetGrid.ColumnName(at.Column) + at.Row, ["offsetX"] = bounds.X - coordinates.ColumnLeft(at.Column), ["offsetY"] = bounds.Y - coordinates.RowTop(at.Row), ["width"] = bounds.Width, ["height"] = bounds.Height });
    }
    private Task DeleteDrawing(string kind, JsonObject model) => Run(kind == "chart" ? "delete_chart" : "delete_slicer", new() { [kind == "chart" ? "chartId" : "slicerId"] = S(model, "id") });
    private Control DrawingOptions(string kind, JsonObject model)
    {
        var coordinates = new SpreadsheetImageLayout(sheet); var bounds = coordinates.Bounds(model); var at = coordinates.CellAt(bounds.X, bounds.Y);
        var position = new TextBox { Text = SpreadsheetGrid.ColumnName(at.Column) + at.Row, Width = 130 };
        NumericUpDown Size(double value) => new() { Minimum = 1, Maximum = 8192, Value = (decimal)Math.Clamp(value, 1, 8192), Width = 110 };
        var width = Size(bounds.Width); var height = Size(bounds.Height);
        return NativeUi.Stack(Field(L("Top-left cell", "左上のセル", "الخلية العلوية اليسرى"), position), NativeUi.Row(Field(L("Width (px)", "幅 (px)", "العرض (px)"), width), Field(L("Height (px)", "高さ (px)", "الارتفاع (px)"), height)),
            Action(L("Apply size and position", "サイズと位置を適用", "تطبيق الحجم والموضع"), () => Run(kind == "chart" ? "set_chart_bounds" : "set_slicer_bounds", new() { [kind == "chart" ? "chartId" : "slicerId"] = S(model, "id"), ["address"] = position.Text, ["width"] = (double)(width.Value ?? 320), ["height"] = (double)(height.Value ?? 240) })));
    }
    private TabItem DrawingContextTab(string kind, JsonObject model)
    {
        var title = kind == "chart" ? L("Chart Format", "グラフの書式", "تنسيق المخطط") : L("Slicer", "スライサー", "مقسم البيانات");
        var groups = new List<Control>(); var position = BigMenu(L("Size & position", "サイズと位置", "الحجم والموضع"), "size", () => DrawingOptions(kind, model)); position.IsEnabled = !formula.IsReadOnly && Flag(model, "positionEditable");
        groups.Add(NativeRibbon.Section(L("Arrange", "配置", "ترتيب"), "arrange", position));
        if (kind == "slicer")
        {
            var clear = BigEdit(L("Clear filter", "フィルターを解除", "مسح عامل التصفية"), "filter", () => Run("set_slicer_selection", new() { ["slicerId"] = S(model, "id"), ["selectedValues"] = new JsonArray((model["items"] as JsonArray ?? []).OfType<JsonObject>().Select(i => i["value"]?.DeepClone()).ToArray()) })); clear.IsEnabled = !formula.IsReadOnly && Flag(model, "editable");
            groups.Add(NativeRibbon.Section(L("Filter", "フィルター", "تصفية"), "slicer", clear, BigMenu(L("Select members", "項目を選択", "اختيار العناصر"), "slicer", () => SlicerCard(model))));
        }
        groups.Add(NativeRibbon.Section(L("Actions", "操作", "إجراءات"), "delete", BigEdit(kind == "chart" ? L("Delete chart", "グラフを削除", "حذف المخطط") : L("Delete slicer", "スライサーを削除", "حذف مقسم البيانات"), "delete", () => DeleteDrawing(kind, model))));
        var tab = NativeRibbon.Tab(title, groups.ToArray()); tab.Name = kind == "chart" ? "NawaSheetChartFormat" : "NawaSheetSlicerTools"; tab.Classes.Add("ribbon-contextual"); return tab;
    }
}
