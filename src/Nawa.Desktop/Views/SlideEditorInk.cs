using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using SkiaSharp;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private readonly Polyline inkPreview = new() { Name = "NawaSlideInkPreview", IsHitTestVisible = false, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, IsVisible = false };
    private readonly TextBox inkColor = new() { Name = "NawaSlideInkColor", Text = "#2563EB", Width = 110, MaxLength = 7 };
    private readonly NumericUpDown inkWidth = new() { Name = "NawaSlideInkWidth", Value = 2, Minimum = .25m, Maximum = 36, Increment = .5m, Width = 90 };
    private readonly TextBlock inkStatus = new() { Name = "NawaSlideInkStatus", Text = "Select", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly List<Point> inkPoints = [];
    private readonly HashSet<string> erasedInk = new(StringComparer.Ordinal);
    private string inkTool = "select", strokeSlide = "", strokeColor = "", strokeTool = "";
    private double strokeWidth;
    private long strokeRevision, strokeGeneration;
    private IPointer? inkPointer;
    private bool drawingInk;
    private TabItem InkRibbon()
    {
        NativeRibbon.Field(inkColor, 100); NativeRibbon.Field(inkWidth, 78);
        AutomationProperties.SetName(inkColor, L("Ink color", "インクの色", "لون الحبر")); AutomationProperties.SetName(inkWidth, L("Ink width in points", "インクの太さ（pt）", "عرض الحبر بالنقاط"));
        ToolTip.SetTip(inkColor, L("Ink color · RGB", "インクの色 · RGB", "لون الحبر · RGB")); ToolTip.SetTip(inkWidth, L("Width in points", "太さ（pt）", "العرض بالنقاط"));
        TrackRibbon(inkColor, () => vm.CanSave); TrackRibbon(inkWidth, () => vm.CanSave); inkStatus.FontSize = 11;
        var swatches = new[] { "#2563EB", "#111111", "#C00000", "#00B050", "#FFF100" }.Select(color =>
        {
            var button = Action(color, () => { inkColor.Text = color; return Task.CompletedTask; }); button.Width = 32; button.Height = 26; button.MinHeight = 26; button.Padding = new(4); button.Classes.Add("ribbon-gallery-item");
            button.Content = new Border { Width = 22, Height = 5, CornerRadius = new(2), Background = Brush.Parse(color) }; ToolTip.SetTip(button, color); return (Control)button;
        }).ToArray();
        return NativeRibbon.Tab(L("Draw", "描画", "رسم"),
            NativeRibbon.Section(L("Tools", "ツール", "الأدوات"), "pen", NativeRibbon.Large(InkTool("select", L("Select", "選択", "تحديد")), "select"), NativeRibbon.Large(InkTool("pen", L("Pen", "ペン", "قلم")), "pen"), NativeRibbon.Large(InkTool("highlighter", L("Highlighter", "蛍光ペン", "قلم تمييز")), "highlighter"), NativeRibbon.Large(InkTool("eraser", L("Stroke eraser", "線を消す", "ممحاة الخط")), "eraser")),
            NativeRibbon.Section(L("Color & width (pt)", "色と太さ（pt）", "اللون والعرض (نقطة)"), "font-color", NativeRibbon.Column(NativeRibbon.Row(inkColor, inkWidth), NativeRibbon.Row(swatches)), inkStatus),
            NativeRibbon.Section(L("Ink", "インク", "الحبر"), "clear", BigAction(L("Clear slide ink", "スライドのインクを消去", "مسح حبر الشريحة"), "clear", async () => { CancelInk(); await Run("erase_ink", new() { ["all"] = true }); })));
    }
    private Button InkTool(string tool, string label)
    {
        var button = Action(label, () =>
        {
            CancelInk(); inkTool = tool;
            if (tool == "highlighter") { inkColor.Text = "#FFF100"; inkWidth.Value = 12; }
            else if (tool == "pen") { inkColor.Text = "#2563EB"; inkWidth.Value = 2; }
            inkStatus.Text = label; surface.Cursor = new Cursor(tool == "select" ? StandardCursorType.Arrow : StandardCursorType.Cross);
            if (tool != "select") { EndShapeText(); ClearObjectSelection(); UpdateSelection(); UpdateInspector(); }
            RefreshRibbonSelection();
            return Task.CompletedTask;
        }, tool != "select"); button.Name = "NawaSlideInk_" + tool; return Checked(TrackRibbon(button, () => tool == "select" || vm.CanSave && Current is not null), () => inkTool == tool);
    }
    private Point InkPoint(PointerEventArgs args)
    { var point = args.GetPosition(surface); return new(Math.Clamp(point.X, 0, slideWidth), Math.Clamp(point.Y, 0, slideHeight)); }
    private bool BeginInk(PointerPressedEventArgs args)
    {
        if (inkTool == "select") return false;
        args.Handled = true; if (!vm.CanSave || Current is null) return true;
        try
        {
            CancelInk(); strokeColor = inkColor.Text ?? ""; _ = OfficeThemePresets.Color(strokeColor); strokeWidth = (double)(inkWidth.Value ?? 2); strokeTool = inkTool;
            strokeSlide = selectedSlide; strokeRevision = vm.Revision; strokeGeneration = vm.DraftGeneration; drawingInk = true; inkPointer = args.Pointer; args.Pointer.Capture(surface); surface.Focus();
            if (strokeTool == "eraser") { EraseAt(InkPoint(args)); return true; }
            inkPoints.Add(InkPoint(args)); inkPreview.Points = inkPoints.ToArray(); inkPreview.Stroke = Brush.Parse(strokeColor); inkPreview.StrokeThickness = strokeWidth * 96 / 72; inkPreview.Opacity = strokeTool == "highlighter" ? .35 : 1; inkPreview.IsVisible = true;
        }
        catch (Exception error) { CancelInk(); vm.ReportError(error); }
        return true;
    }
    private bool MoveInk(PointerEventArgs args)
    {
        if (!drawingInk) return false; args.Handled = true;
        if (strokeRevision != vm.Revision || strokeGeneration != vm.DraftGeneration || strokeSlide != selectedSlide) { CancelInk(); vm.ReportError(new InvalidOperationException(vm.Text["documentChangedDuringClose"])); return true; }
        var point = InkPoint(args); if (strokeTool == "eraser") { EraseAt(point); return true; }
        if (inkPoints.Count > 0 && Math.Pow(point.X - inkPoints[^1].X, 2) + Math.Pow(point.Y - inkPoints[^1].Y, 2) < .75 * .75) return true;
        if (inkPoints.Count == 4096) { CancelInk(); vm.ReportError(new InvalidOperationException(L("This stroke reached 4,096 points. Draw shorter strokes.", "1 本の線が 4,096 点に達しました。短い線に分けて描いてください。", "بلغ الخط 4096 نقطة. ارسم خطوطًا أقصر."))); return true; }
        inkPoints.Add(point); inkPreview.Points = inkPoints.ToArray(); return true;
    }
    private async Task<bool> FinishInk(PointerReleasedEventArgs args)
    {
        if (!drawingInk) return false; MoveInk(args); if (!drawingInk) return true;
        var changed = strokeRevision != vm.Revision || strokeGeneration != vm.DraftGeneration || strokeSlide != selectedSlide;
        var slide = strokeSlide; var tool = strokeTool;
        var arguments = tool == "eraser" ? new JsonObject { ["slideId"] = slide, ["shapeIds"] = new JsonArray(erasedInk.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }
            : new JsonObject { ["slideId"] = slide, ["tool"] = tool, ["width"] = strokeWidth, ["color"] = strokeColor, ["points"] = new JsonArray(inkPoints.Select(point => (JsonNode)new JsonObject { ["x"] = point.X / 96, ["y"] = point.Y / 96 }).ToArray()) };
        var empty = tool == "eraser" && erasedInk.Count == 0; CancelInk(); args.Handled = true;
        if (empty) return true;
        await Guard(async () => { if (changed) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]); await Run(tool == "eraser" ? "erase_ink" : "insert_ink", arguments); }); return true;
    }
    private void CancelInk()
    {
        var redraw = erasedInk.Count > 0; drawingInk = false; inkPoints.Clear(); erasedInk.Clear(); inkPreview.IsVisible = false; inkPreview.Points = Array.Empty<Point>();
        var pointer = inkPointer; inkPointer = null; pointer?.Capture(null); if (redraw) Render();
    }
    private void EraseAt(Point point)
    {
        if (Current is null) return;
        foreach (var shape in Current["shapes"].Objects().Reverse().Where(shape => shape.Bool("ink") && shape.Bool("editable") && !erasedInk.Contains(shape.Text("id"))))
        {
            var left = shape.Number("renderX", shape.Number("x")) * 96; var top = shape.Number("renderY", shape.Number("y")) * 96;
            var width = shape.Number("renderWidth", shape.Number("width")) * 96; var height = shape.Number("renderHeight", shape.Number("height")) * 96;
            var center = new Point(left + width / 2, top + height / 2); var angle = -shape.Number("rotation") * Math.PI / 180; var delta = point - center;
            var rotated = new Point(delta.X * Math.Cos(angle) - delta.Y * Math.Sin(angle), delta.X * Math.Sin(angle) + delta.Y * Math.Cos(angle));
            var local = new Point((shape.Bool("flipH") ? -rotated.X : rotated.X) + width / 2, (shape.Bool("flipV") ? -rotated.Y : rotated.Y) + height / 2);
            using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = (float)Math.Max(8, shape.Number("strokeWidth", 2) + 6), StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            foreach (var descriptor in shape["paths"].Objects())
            {
                using var path = SKPath.ParseSvgPathData(descriptor.Text("data")); if (path is null) continue;
                path.Transform(SKMatrix.CreateScale((float)(width / descriptor.Number("width", width)), (float)(height / descriptor.Number("height", height))));
                using var outline = new SKPath(); if (paint.GetFillPath(path, outline) && outline.Contains((float)local.X, (float)local.Y)) { erasedInk.Add(shape.Text("id")); Render(); return; }
            }
        }
    }
}
