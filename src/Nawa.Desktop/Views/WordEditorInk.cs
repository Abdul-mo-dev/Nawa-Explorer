using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private readonly Canvas wordInkSurface = new() { Name = "NawaWordInkSurface", Background = Brushes.Transparent, IsHitTestVisible = false, Focusable = true, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Polyline wordInkPreview = new() { Name = "NawaWordInkPreview", IsHitTestVisible = false, IsVisible = false, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
    private readonly TextBox wordInkColor = new() { Name = "NawaWordInkColor", Text = "#2563EB", Width = 104, MaxLength = 7 };
    private readonly NumericUpDown wordInkWidth = new() { Name = "NawaWordInkWidth", Value = 2, Minimum = .25m, Maximum = 36, Increment = .5m, Width = 90 };
    private readonly TextBlock wordInkStatus = new() { Name = "NawaWordInkStatus", VerticalAlignment = VerticalAlignment.Center };
    private readonly List<DocPoint> wordInkPoints = [];
    private readonly HashSet<FloatingObject> wordInkErased = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Button> wordInkButtons = new(StringComparer.Ordinal);
    private string wordInkTool = "select", wordStrokeTool = "", wordStrokeColor = "";
    private float wordStrokeWidth, wordStrokeZoom, wordStrokeScrollX, wordStrokeScrollY;
    private long wordStrokeRevision, wordStrokeGeneration, wordStrokeVersion;
    private DocRect wordStrokePage;
    private Document? wordStrokeDocument;
    private IPointer? wordInkPointer;
    private bool wordInkDrawing;

    private TabItem WordInkRibbon()
    {
        wordInkStatus.Text = L("Select", "選択", "تحديد"); wordInkStatus.FontSize = 11;
        var clear = Action(L("Clear document ink", "文書のインクを消去", "مسح حبر المستند"), () => { CancelWordInk(); return WordInkAction(() => NativeWordInk.Clear(documentEditor.DocumentHost)); }); clear.Name = "NawaWordInk_clear";
        var color = WordPopup(L("Stroke color", "線の色", "لون الخط"), WordInkSwatches(), wordInkColor);
        var tab = NativeRibbon.Tab(L("Draw", "描画", "رسم"),
            NativeRibbon.Section(L("Tools", "ツール", "الأدوات"), "pen", WordInkTool("select", L("Select", "選択", "تحديد")), WordInkTool("pen", L("Pen", "ペン", "قلم")), WordInkTool("highlighter", L("Highlighter", "蛍光ペン", "قلم تمييز")), WordInkTool("eraser", L("Stroke eraser", "線を消す", "ممحاة الخط"))),
            NativeRibbon.Section(L("Pens", "ペンの設定", "إعدادات القلم"), "font-color", WordLarge(color, "font-color"), NativeRibbon.Column(new TextBlock { Text = L("Width (pt)", "太さ（pt）", "العرض (نقطة)"), FontSize = 11 }, NativeRibbon.Field(wordInkWidth, 74), wordInkStatus)),
            NativeRibbon.Section(L("Ink", "インク", "الحبر"), "eraser", WordLarge(clear, "eraser", available: () => !documentEditor.DocumentHost.Document.TrackChangesEnabled && NativeWordInk.Strokes(documentEditor.DocumentHost.Document).Count > 0)));
        tab.Name = "NawaWordDrawTab"; return tab;
    }
    private Button WordInkTool(string tool, string label)
    {
        var button = Action(label, () =>
        {
            CancelWordInk(); wordInkTool = tool;
            if (tool == "highlighter") { wordInkColor.Text = "#FFF100"; wordInkWidth.Value = 12; }
            else if (tool == "pen") { wordInkColor.Text = "#2563EB"; wordInkWidth.Value = 2; }
            wordInkStatus.Text = label; wordInkSurface.IsHitTestVisible = tool != "select"; wordInkSurface.Cursor = new Cursor(tool == "select" ? StandardCursorType.Arrow : StandardCursorType.Cross);
            foreach (var pair in wordInkButtons) pair.Value.FontWeight = pair.Key == tool ? FontWeight.Bold : FontWeight.Normal;
            if (tool == "select") documentEditor.Focus(); RefreshWordRibbon(); return Task.CompletedTask;
        });
        button.Name = "NawaWordInk_" + tool; wordInkButtons.Add(tool, button);
        ToolTip.SetTip(button, tool == "select" ? L("Return to text selection and editing", "テキストの選択と編集に戻る", "العودة إلى تحديد النص وتحريره")
            : L("Draw on one page. Escape cancels a gesture. Turn off Track changes first.", "1 ページ内に描画します。Esc で操作をキャンセルできます。変更履歴をオフにしてください。", "ارسم على صفحة واحدة. يلغي Escape الحركة. أوقف تعقّب التغييرات أولاً."));
        return WordButton(button, tool == "select" ? "select" : tool, 2, editing: tool != "select", selected: _ => wordInkTool == tool, available: () => tool == "select" || !documentEditor.DocumentHost.Document.TrackChangesEnabled);
    }
    private Control WordInkSwatches()
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (color, name) in new[] { ("#111827", L("Black", "黒", "أسود")), ("#2563EB", L("Blue", "青", "أزرق")), ("#DC2626", L("Red", "赤", "أحمر")), ("#15803D", L("Green", "緑", "أخضر")), ("#FFF100", L("Yellow", "黄", "أصفر")) })
        {
            var button = new Button { Width = 28, Height = 28, Padding = new(4), Content = new Border { Width = 16, Height = 16, Background = Brush.Parse(color), BorderBrush = Brushes.Gray, BorderThickness = new(1) } };
            ToolTip.SetTip(button, name); button.Click += (_, _) => { CancelWordInk(); wordInkColor.Text = color; }; swatches.Children.Add(button);
        }
        return swatches;
    }
    private Control WordInkViewport(ScrollViewer scroller)
    {
        // Preserve the editor as the ScrollViewer's direct logical-scroll child.
        // The overlay only covers the actual editor viewport, leaving scrollbars live.
        // The native document renderer performs paragraph bidi layout itself.
        // Mirroring the Skia surface with the UI chrome would mirror glyphs
        // and put ink coordinates on the opposite side of the page.
        var viewport = new Grid { ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight }; viewport.Children.Add(scroller); viewport.Children.Add(wordInkSurface); wordInkSurface.Children.Add(wordInkPreview);
        viewport.LayoutUpdated += (_, _) =>
        {
            if (documentEditor.TranslatePoint(default, viewport) is not { } offset) return;
            if (wordInkDrawing && (Math.Abs(wordInkSurface.Width - documentEditor.Bounds.Width) > .1 || Math.Abs(wordInkSurface.Height - documentEditor.Bounds.Height) > .1)) CancelWordInk();
            wordInkSurface.Width = Math.Max(0, documentEditor.Bounds.Width); wordInkSurface.Height = Math.Max(0, documentEditor.Bounds.Height); wordInkSurface.Margin = new(offset.X, offset.Y, 0, 0);
        };
        scroller.ScrollChanged += (_, _) => CancelWordInk();
        wordInkSurface.PointerPressed += BeginWordInk;
        wordInkSurface.PointerMoved += MoveWordInk;
        wordInkSurface.PointerReleased += FinishWordInk;
        wordInkSurface.PointerCaptureLost += (_, _) => CancelWordInk();
        wordInkSurface.PointerWheelChanged += (_, args) =>
        {
            CancelWordInk();
            if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) documentEditor.DocumentHost.ZoomToPercent(Math.Clamp(documentEditor.DocumentHost.Zoom + (float)args.Delta.Y * .1f, .25f, 2.5f) * 100);
            else scroller.Offset = new Vector(scroller.Offset.X - args.Delta.X * 48, scroller.Offset.Y - args.Delta.Y * 48);
            args.Handled = true;
        };
        wordInkSurface.AddHandler(KeyDownEvent, async (_, args) =>
        {
            if (args.Key == Key.Escape) { CancelWordInk(); args.Handled = true; }
            else if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && args.Key is Key.Z or Key.Y)
            {
                CancelWordInk(); args.Handled = true;
                try { await WordInkAction(() => documentEditor.DocumentHost.CommandRouter.ExecuteAsync(args.Key == Key.Y || args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? EditorHomeCommandIds.Editing.Redo : EditorHomeCommandIds.Editing.Undo).GetAwaiter().GetResult()); }
                catch (Exception error) { vm.ReportError(error); }
            }
        }, RoutingStrategies.Tunnel);
        return viewport;
    }
    private DocPoint WordInkPoint(PointerEventArgs args, bool clamp)
    {
        var screen = args.GetPosition(documentEditor); var point = documentEditor.DocumentHost.ScreenToDocument((float)screen.X, (float)screen.Y);
        return clamp ? new(Math.Clamp(point.X, wordStrokePage.X, wordStrokePage.Right), Math.Clamp(point.Y, wordStrokePage.Y, wordStrokePage.Bottom)) : point;
    }
    private void BeginWordInk(object? sender, PointerPressedEventArgs args)
    {
        if (wordInkTool == "select" || !args.GetCurrentPoint(wordInkSurface).Properties.IsLeftButtonPressed) return;
        args.Handled = true; if (!loaded || !vm.CanSave || mergeBusy || !documentEditor.IsEnabled) return;
        try
        {
            CancelWordInk(); var host = documentEditor.DocumentHost; var point = WordInkPoint(args, false);
            var page = host.Layout.Pages.FirstOrDefault(value => point.X >= value.Bounds.X && point.X <= value.Bounds.Right && point.Y >= value.Bounds.Y && point.Y <= value.Bounds.Bottom);
            if (page is null) return;
            if (host.Document.TrackChangesEnabled) throw new InvalidOperationException(L("Turn off Track changes before drawing or erasing ink.", "描画やインクの消去の前に、変更履歴をオフにしてください。", "أوقف تعقّب التغييرات قبل الرسم أو مسح الحبر."));
            wordStrokeColor = wordInkColor.Text ?? "";
            if (wordInkTool != "eraser" && (wordStrokeColor.Length != 7 || wordStrokeColor[0] != '#' || !wordStrokeColor.AsSpan(1).ToString().All(Uri.IsHexDigit))) throw new ArgumentException(L("Enter a color as #RRGGBB.", "色を #RRGGBB 形式で入力してください。", "أدخل اللون بصيغة #RRGGBB."));
            wordStrokeTool = wordInkTool; wordStrokeWidth = (float)(wordInkWidth.Value ?? 2); wordStrokePage = page.Bounds;
            wordStrokeDocument = host.Document; wordStrokeVersion = host.EditorSession.DirtyVersion; wordStrokeRevision = vm.Revision; wordStrokeGeneration = vm.DraftGeneration;
            wordStrokeZoom = host.Zoom; wordStrokeScrollX = host.ScrollX; wordStrokeScrollY = host.ScrollY;
            wordInkDrawing = true; wordInkPointer = args.Pointer; args.Pointer.Capture(wordInkSurface); wordInkSurface.Focus();
            if (wordStrokeTool == "eraser") { EraseWordInkAt(point); return; }
            wordInkPoints.Add(point); UpdateWordInkPreview();
        }
        catch (Exception error) { CancelWordInk(); vm.ReportError(error); }
    }
    private void MoveWordInk(object? sender, PointerEventArgs args)
    {
        if (!wordInkDrawing || !ReferenceEquals(args.Pointer, wordInkPointer)) return;
        args.Handled = true;
        if (!WordInkIsCurrent()) { CancelWordInk(); return; }
        var point = WordInkPoint(args, true);
        if (wordStrokeTool == "eraser") { EraseWordInkAt(point); return; }
        if (wordInkPoints.Count > 0 && Math.Pow(point.X - wordInkPoints[^1].X, 2) + Math.Pow(point.Y - wordInkPoints[^1].Y, 2) < .75 * .75) return;
        if (wordInkPoints.Count >= NativeWordInk.MaximumPoints)
        { CancelWordInk(); vm.ReportError(new InvalidOperationException(L("This stroke reached 4,096 points. Draw shorter strokes.", "1 本の線が 4,096 点に達しました。短い線に分けて描いてください。", "بلغ الخط 4096 نقطة. ارسم خطوطًا أقصر."))); return; }
        wordInkPoints.Add(point); UpdateWordInkPreview();
    }
    private async void FinishWordInk(object? sender, PointerReleasedEventArgs args)
    {
        if (!wordInkDrawing || !ReferenceEquals(args.Pointer, wordInkPointer)) return;
        args.Handled = true; MoveWordInk(sender, args); if (!wordInkDrawing) return;
        var current = WordInkIsCurrent(); var points = wordInkPoints.ToArray(); var erased = wordInkErased.ToArray(); var tool = wordStrokeTool; var color = wordStrokeColor; var width = wordStrokeWidth;
        CancelWordInk(); if (!current || tool == "eraser" && erased.Length == 0) return;
        try
        {
            await WordInkAction(() =>
            {
                if (tool == "eraser") NativeWordInk.Erase(documentEditor.DocumentHost, erased);
                else NativeWordInk.Add(documentEditor.DocumentHost, points, tool == "highlighter" ? NativeWordInkTool.Highlighter : NativeWordInkTool.Pen, color, width);
            });
        }
        catch (Exception error) { vm.ReportError(error); }
    }
    private Task WordInkAction(Action action)
    {
        if (!loaded || loading || !vm.CanSave || mergeBusy) throw new InvalidOperationException(L("The document is not ready for editing.", "この文書はまだ編集できません。", "المستند غير جاهز للتحرير."));
        var host = documentEditor.DocumentHost; var scrollX = host.ScrollX; var scrollY = host.ScrollY;
        action();
        // Focusing the text editor would bring its old caret into view and jump
        // away from a stroke on a later page. Ink keeps its own keyboard focus.
        if (wordInkTool == "select") documentEditor.Focus(); else wordInkSurface.Focus();
        host.SetScroll(scrollX, scrollY); UpdateStatus(); return Task.CompletedTask;
    }
    private bool WordInkIsCurrent()
    {
        var host = documentEditor.DocumentHost;
        return loaded && !loading && !mergeBusy && vm.CanSave && ReferenceEquals(wordStrokeDocument, host.Document)
            && wordStrokeVersion == host.EditorSession.DirtyVersion && wordStrokeRevision == vm.Revision && wordStrokeGeneration == vm.DraftGeneration
            && wordStrokeZoom == host.Zoom && wordStrokeScrollX == host.ScrollX && wordStrokeScrollY == host.ScrollY;
    }
    private void EraseWordInkAt(DocPoint point)
    { if (NativeWordInk.HitTest(documentEditor.DocumentHost, point) is { } hit) wordInkErased.Add(hit); }
    private void UpdateWordInkPreview()
    {
        wordInkPreview.Points = wordInkPoints.Select(point =>
        {
            var screen = documentEditor.DocumentHost.DocumentToScreen(point.X, point.Y);
            return documentEditor.TranslatePoint(new Point(screen.X, screen.Y), wordInkSurface) ?? new Point(screen.X, screen.Y);
        }).ToArray();
        wordInkPreview.Stroke = Brush.Parse(wordStrokeColor); wordInkPreview.StrokeThickness = wordStrokeWidth * 96 / 72 * documentEditor.DocumentHost.Zoom;
        wordInkPreview.Opacity = wordStrokeTool == "highlighter" ? .35 : 1; wordInkPreview.IsVisible = true;
    }
    private void CancelWordInk()
    {
        wordInkDrawing = false; wordInkPoints.Clear(); wordInkErased.Clear(); wordStrokeDocument = null; wordInkPreview.IsVisible = false; wordInkPreview.Points = Array.Empty<Point>();
        var pointer = wordInkPointer; wordInkPointer = null; pointer?.Capture(null);
    }
}
