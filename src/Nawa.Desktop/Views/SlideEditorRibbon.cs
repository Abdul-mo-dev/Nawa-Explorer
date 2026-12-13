using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private readonly List<(WeakReference<Control> Control, Func<bool> Enabled)> ribbonCommands = [];
    private readonly List<(Button Button, Func<bool> Selected)> ribbonChecks = [];
    private readonly NativeRibbon.State ribbonState = new();
    private ComboBox? ribbonFont, ribbonSize;
    private bool refreshingRibbon;
    private bool HasEditableShape => Shape?.Bool("editable") == true;
    private bool HasTextShape => HasEditableShape && (Shape?.Text("kind") == "table" || vm.Elements.Any(element => element.ParentId == selectedSlide && element.Id == selectedShape));
    private JsonObject[] TextParagraphs
    {
        get
        {
            var shape = Shape;
            if (shape?.Text("kind") != "table") return shape?["paragraphs"].Objects().ToArray() ?? [];
            if (shape["tableCells"] is not JsonArray rows || selectedTableRow < 0 || selectedTableRow >= rows.Count || rows[selectedTableRow] is not JsonArray cells || selectedTableColumn < 0 || selectedTableColumn >= cells.Count) return [];
            return cells[selectedTableColumn]?["paragraphs"].Objects().ToArray() ?? [];
        }
    }
    private JsonObject[] TextRuns => TextParagraphs.SelectMany(paragraph => paragraph["runs"].Objects()).Where(run => run.Text("text").Length > 0).ToArray();

    private Control BuildRibbon()
    {
        ribbonFont = NativeRibbon.Field(new ComboBox { Name = "NawaSlideFont" }, 136); AutomationProperties.SetName(ribbonFont, L("Font", "フォント", "الخط"));
        ribbonSize = NativeRibbon.Field(new ComboBox { Name = "NawaSlideFontSize" }, 62); AutomationProperties.SetName(ribbonSize, L("Font size", "フォント サイズ", "حجم الخط"));
        ribbonFont.SelectionChanged += async (_, _) => { if (!refreshingRibbon && ribbonFont.SelectedItem is string font) await Guard(() => FormatText("fontFamily", font)); };
        ribbonSize.SelectionChanged += async (_, _) => { if (!refreshingRibbon && double.TryParse(ribbonSize.SelectedItem?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var size)) await Guard(() => FormatText("fontSize", size)); };
        TrackRibbon(ribbonFont, () => vm.CanSave && HasTextShape); TrackRibbon(ribbonSize, () => vm.CanSave && HasTextShape);
        var paste = BigAction(L("Paste", "貼り付け", "لصق"), "paste", PasteObjectsAsync); paste.Name = "NawaSlidePasteText";
        ToolTip.SetTip(paste, L("Paste rich text at the caret, slide objects, or a picture. Ctrl+V", "カーソル位置に書式付き文字、スライドのオブジェクト、画像を貼り付けます。Ctrl+V", "لصق نص منسق عند المؤشر أو عناصر الشرائح أو صورة. Ctrl+V"));
        var copy = NativeRibbon.Small(SelectionAction(L("Copy", "コピー", "نسخ"), () => CopyObjectsAsync(false), mutating: false), "copy"); copy.Name = "NawaSlideCopyText";
        var cut = NativeRibbon.Small(SelectionAction(L("Cut", "切り取り", "قص"), () => CopyObjectsAsync(true)), "cut"); cut.Name = "NawaSlideCutText";
        ToolTip.SetTip(copy, L("Copy selected text or slide objects. Ctrl+C", "選択した文字またはオブジェクトをコピーします。Ctrl+C", "نسخ النص أو عناصر الشريحة المحددة. Ctrl+C"));
        ToolTip.SetTip(cut, L("Cut selected text or slide objects. Ctrl+X", "選択した文字またはオブジェクトを切り取ります。Ctrl+X", "قص النص أو عناصر الشريحة المحددة. Ctrl+X"));
        var ribbon = NativeRibbon.Create("NawaSlidesRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"), ribbonState,
        [
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"),
                NativeRibbon.AiGroup(vm),
                NativeRibbon.Section(L("Clipboard", "クリップボード", "الحافظة"), "paste", paste, NativeRibbon.Column(cut, copy)),
                NativeRibbon.Section(L("Slides", "スライド", "الشرائح"), "new-slide",
                    BigAction(L("New slide", "新しいスライド", "شريحة جديدة"), "new-slide", AddSlideAsync, requiresSlide: false),
                    NativeRibbon.Column(SmallMenu(L("Layout", "レイアウト", "التخطيط"), "layout", LayoutMenu), SmallAction(L("Duplicate slide", "スライドを複製", "تكرار الشريحة"), "duplicate", () => SelectedSlidesCommand("duplicate_slides")), SmallAction(L("Delete slide", "スライドを削除", "حذف الشريحة"), "delete", () => SelectedSlidesCommand("delete_slides")))),
                NativeRibbon.Section(L("Font", "フォント", "الخط"), "font", NativeRibbon.Rows([ribbonFont, ribbonSize], [
                    TextToggle(L("Bold", "太字", "عريض"), "bold", "bold"), TextToggle(L("Italic", "斜体", "مائل"), "italic", "italic"), TextToggle(L("Underline", "下線", "تسطير"), "underline", "underline"), TextToggle(L("Strikethrough", "取り消し線", "يتوسطه خط"), "strikethrough", "strike"),
                    NativeRibbon.Icon(SelectionMenu(L("Font color", "フォントの色", "لون الخط"), () => ShapeColorMenu("color"), true), "font-color"),
                    NativeRibbon.Icon(TextAction(L("Increase font size", "文字を大きく", "زيادة حجم الخط"), "font-grow", () => ResizeShapeFont(true)), "font-grow"),
                    NativeRibbon.Icon(TextAction(L("Decrease font size", "文字を小さく", "تقليل حجم الخط"), "font-shrink", () => ResizeShapeFont(false)), "font-shrink")])),
                NativeRibbon.Section(L("Paragraph", "段落", "فقرة"), "paragraph", NativeRibbon.Column(NativeRibbon.Row(
                    ParagraphAlign(L("Align left", "左揃え", "محاذاة يسار"), "align-left", "l"), ParagraphAlign(L("Center", "中央揃え", "توسيط"), "align-center", "ctr"), ParagraphAlign(L("Align right", "右揃え", "محاذاة يمين"), "align-right", "r"), ParagraphAlign(L("Justify", "両端揃え", "ضبط"), "align-justify", "just")),
                    NativeRibbon.Row(NativeRibbon.Icon(TextAction(L("Bullets", "箇条書き", "تعداد نقطي"), "bullets", () => FormatText("bullet", true)), "bullets"),
                        NativeRibbon.Icon(TextAction(L("Numbering", "段落番号", "ترقيم"), "numbering", () => FormatText("number", true)), "numbering"),
                        NativeRibbon.Icon(TextAction(L("Decrease indent", "インデントを減らす", "تقليل المسافة البادئة"), "outdent", () => FormatText("indent", -24d)), "outdent"),
                        NativeRibbon.Icon(TextAction(L("Increase indent", "インデントを増やす", "زيادة المسافة البادئة"), "indent", () => FormatText("indent", 24d)), "indent"),
                        NativeRibbon.Icon(TextAction(L("Clear formatting", "書式をクリア", "مسح التنسيق"), "clear", () => FormatText("clear", true)), "clear")))),
                NativeRibbon.Section(L("Drawing", "描画", "رسم"), "shapes",
                    NativeRibbon.Gallery(ShapePreviewButton("rect", L("Rectangle", "四角形", "مستطيل"), 44, 56), ShapePreviewButton("ellipse", L("Oval", "楕円", "شكل بيضوي"), 44, 56), ShapePreviewButton("rightArrow", L("Right arrow", "右矢印", "سهم لليمين"), 44, 56)),
                    NativeRibbon.Column(SmallMenu(L("Shapes", "図形", "أشكال"), "shapes", ShapeGallery), NativeRibbon.Small(SelectionMenu(L("Arrange", "配置", "ترتيب"), ArrangeMenu), "arrange"), NativeRibbon.Small(SelectionMenu(L("Shape styles", "図形のスタイル", "أنماط الأشكال"), ShapeStylesMenu), "fill-color"))),
                NativeRibbon.Section(L("Editing", "編集", "تحرير"), "find", NativeRibbon.Column(SmallMenu(L("Find & replace", "検索と置換", "بحث واستبدال"), "find", SlideFindMenu), NativeRibbon.Small(SelectionAction(L("Delete object", "オブジェクトを削除", "حذف العنصر"), () => SelectionOperation("delete_shapes")), "delete")))),
            NativeRibbon.Tab(L("Insert", "挿入", "إدراج"),
                NativeRibbon.Section(L("Text", "文字", "النص"), "text-box", BigAction(L("Text box", "テキストボックス", "مربع نص"), "text-box", () => InsertTextBox(L("Type here", "ここに入力", "اكتب هنا")))),
                NativeRibbon.Section(L("Tables", "表", "جداول"), "table", BigMenu(L("Table", "表", "جدول"), "table", TableMenu)),
                NativeRibbon.Section(L("Images", "画像", "صور"), "picture", BigAction(L("Picture", "画像", "صورة"), "picture", InsertPicture)),
                NativeRibbon.Section(L("Illustrations", "図", "الرسومات"), "shapes", BigMenu(L("Shapes", "図形", "أشكال"), "shapes", ShapeGallery), BigMenu(L("Chart", "グラフ", "مخطط"), "chart", () => ChartMenu(false)), BigAction(L("3D model", "3D モデル", "نموذج ثلاثي الأبعاد"), "model-3d", InsertModel)),
                NativeRibbon.Section(L("Media", "メディア", "وسائط"), "video", BigAction(L("Video", "動画", "فيديو"), "video", () => InsertMedia("video")), BigAction(L("Audio", "音声", "صوت"), "audio", () => InsertMedia("audio")))),
            InkRibbon(),
            NativeRibbon.Tab(L("Design", "デザイン", "تصميم"),
                NativeRibbon.Section(L("Themes", "テーマ", "الأنساق"), "theme", NativeRibbon.Gallery(OfficeThemePresets.All.Select(preset => (Control)ThemePreviewButton(preset)).ToArray()), BigMenu(L("Themes", "テーマ", "الأنساق"), "theme", SlideThemeMenu)),
                NativeRibbon.Section(L("Customize", "ユーザー設定", "تخصيص"), "background", BigMenu(L("Background / size / order", "背景／サイズ／順序", "الخلفية والحجم والترتيب"), "background", SlideMenu)),
                NativeRibbon.Section(L("Master", "マスター", "الشريحة الرئيسية"), "master", BigMenu(L("Master layout", "マスターレイアウト", "التخطيط الرئيسي"), "layout", LayoutMenu), BigMenu(L("Edit slide master", "スライドマスターを編集", "تحرير الشريحة الرئيسية"), "master", SlideMasterMenu))),
            NativeRibbon.Tab(L("Transitions", "画面切り替え", "الانتقالات"),
                NativeRibbon.Section(L("Transition to this slide", "画面切り替え", "الانتقال إلى هذه الشريحة"), "transition", NativeRibbon.Gallery(
                    TransitionPreview("none", L("None", "なし", "بلا")), TransitionPreview("fade", L("Fade", "フェード", "تلاشي")), TransitionPreview("push", L("Push", "プッシュ", "دفع")), TransitionPreview("wipe", L("Wipe", "ワイプ", "مسح")))),
                NativeRibbon.Section(L("Timing & effects", "タイミングと効果", "التوقيت والتأثيرات"), "transition", BigMenu(L("Transition settings", "切り替えの設定", "إعدادات الانتقال"), "transition", TransitionMenu))),
            NativeRibbon.Tab(L("Animations", "アニメーション", "الحركات"),
                NativeRibbon.Section(L("Selected object", "選択したオブジェクト", "العنصر المحدد"), "animation", NativeRibbon.Large(SelectionMenu(L("Animation and trigger", "動きと開始条件", "الحركة والمشغّل"), AnimationMenu), "animation"), NativeRibbon.Large(SelectionAction(L("Remove animations", "アニメーションを削除", "إزالة الحركات"), () => SelectedShapeCommand("clear_shape_animations")), "clear"))),
            NativeRibbon.Tab(L("Slide Show", "スライドショー", "عرض الشرائح"),
                NativeRibbon.Section(L("Start show", "スライドショーの開始", "بدء العرض"), "present", BigAction(L("From beginning", "最初から", "من البداية"), "present", async () => { var previous = selectedSlide; try { selectedSlide = slides.FirstOrDefault().Text("id"); await Present(); } finally { selectedSlide = previous; } }, false), BigAction(L("From current slide", "現在のスライドから", "من الشريحة الحالية"), "present", Present, false)),
                NativeRibbon.Section(L("Record", "記録", "التسجيل"), "record", BigMenu(L("Narration and timing", "ナレーションとタイミング", "التعليق الصوتي والتوقيت"), "record", NarrationMenu))),
            NativeRibbon.Tab(L("Review", "校閲", "مراجعة"),
                NativeRibbon.Section(L("Editing", "編集", "تحرير"), "find", BigMenu(L("Find and replace", "検索と置換", "البحث والاستبدال"), "find", SlideFindMenu)),
                NativeRibbon.Section(L("Notes", "ノート", "ملاحظات"), "notes", BigAction(L("Speaker notes", "発表者ノート", "ملاحظات المتحدث"), "notes", () => { if (notesBox.Parent is Expander expander) expander.IsExpanded = true; notesBox.Focus(); return Task.CompletedTask; }, false))),
            NativeRibbon.Tab(L("View", "表示", "عرض"),
                NativeRibbon.Section(L("Panels", "パネル", "اللوحات"), "settings", BigAction(L("Format pane", "書式パネル", "لوحة التنسيق"), "settings", () => { formatPane.IsExpanded = !formatPane.IsExpanded; return Task.CompletedTask; }, false)),
                NativeRibbon.Section(L("Export", "出力", "تصدير"), "pdf", BigAction("PDF", "pdf", ExportSlidesPdf, false), BigAction(L("Current slide PNG", "現在のスライドを PNG に", "الشريحة الحالية كصورة PNG"), "image", ExportSlidePng, false)),
                NativeRibbon.Section(L("Picture", "画像", "صورة"), "crop", NativeRibbon.Large(TrackRibbon(Menu(L("Crop picture", "画像をトリミング", "اقتصاص الصورة"), CropMenu), () => vm.CanSave && HasEditableShape && Shape?.Text("kind") == "image"), "crop"))),
            .. ContextTabs()
        ]);
        slideRibbonTabs = (ribbon as Border)?.Child as TabControl; RefreshContextTabs(); RefreshRibbonSelection(); return ribbon;
    }

    private T TrackRibbon<T>(T control, Func<bool> enabled) where T : Control
    { ribbonCommands.Add((new WeakReference<Control>(control), enabled)); control.IsEnabled = enabled(); return control; }
    private Button RibbonAction(string title, Func<Task> action, bool mutating = true, bool requiresSlide = true) => TrackRibbon(Action(title, action, mutating), () => (!mutating || vm.CanSave) && (!requiresSlide || Current is not null));
    private Button BigAction(string title, string icon, Func<Task> action, bool mutating = true, bool requiresSlide = true) => NativeRibbon.Large(RibbonAction(title, action, mutating, requiresSlide), icon);
    private Button SmallAction(string title, string icon, Func<Task> action, bool mutating = true) => NativeRibbon.Small(RibbonAction(title, action, mutating), icon);
    private Button BigMenu(string title, string icon, Func<Control> content) => NativeRibbon.Large(TrackRibbon(Menu(title, content), () => vm.CanSave && Current is not null), icon);
    private Button SmallMenu(string title, string icon, Func<Control> content) => NativeRibbon.Small(TrackRibbon(Menu(title, content), () => vm.CanSave && Current is not null), icon);
    private Button SelectionAction(string title, Func<Task> action, bool text = false, bool mutating = true) => TrackRibbon(Action(title, action, mutating), () => (!mutating || vm.CanSave) && (text ? HasTextShape : HasEditableShape));
    private Button SelectionMenu(string title, Func<Control> content, bool text = false) => TrackRibbon(Menu(title, content), () => vm.CanSave && (text ? HasTextShape : HasEditableShape));
    private Button TextAction(string title, string icon, Func<Task> action, bool mutating = true) => NativeRibbon.Small(SelectionAction(title, action, true, mutating), icon);
    private Button Checked(Button button, Func<bool> selected) { ribbonChecks.Add((button, selected)); return button; }
    private Button TextToggle(string title, string icon, string property) => Checked(NativeRibbon.Icon(SelectionAction(title, () => ToggleShapeTextStyle(property), true), icon), () => IsTextStyle(property));
    private bool IsTextStyle(string property)
    {
        if (slideTextEditor is { } rich) { var caret = rich.GetCaretFormat(); return property switch { "bold" => caret.Bold, "italic" => caret.Italic, "underline" => caret.Underline, "strike" => caret.Strike, _ => false }; }
        return TextRuns is { Length: > 0 } runs && runs.All(run => run.Bool(property));
    }
    private Button ParagraphAlign(string title, string icon, string value) => Checked(NativeRibbon.Icon(SelectionAction(title, () => FormatText("alignment", value), true), icon), () => slideTextEditor is { } rich ? Alignment(rich.GetCaretFormat().Align) == value : TextParagraphs is { Length: > 0 } paragraphs && paragraphs.All(paragraph => paragraph.Text("alignment", "l") == value));

    private void RefreshRibbonSelection()
    {
        for (var index = ribbonCommands.Count - 1; index >= 0; index--) { var (reference, enabled) = ribbonCommands[index]; if (reference.TryGetTarget(out var control)) control.IsEnabled = enabled(); else ribbonCommands.RemoveAt(index); }
        foreach (var (button, selected) in ribbonChecks) { if (selected()) { if (!button.Classes.Contains("ribbon-checked")) button.Classes.Add("ribbon-checked"); } else button.Classes.Remove("ribbon-checked"); }
        if (ribbonFont is null || ribbonSize is null) return;
        refreshingRibbon = true;
        try
        {
            var runs = TextRuns; var fonts = runs.Select(run => run.Text("fontFamily", "Arial")).Distinct().ToArray(); var sizes = runs.Select(run => run.Number("fontSize", 24).ToString("0.##", CultureInfo.InvariantCulture)).Distinct().ToArray();
            if (slideTextEditor is { } rich) { var caret = rich.GetCaretFormat(); fonts = [caret.FontFamily ?? rich.DefaultFontFamily.ToString()]; sizes = [caret.FontSize.ToString("0.##", CultureInfo.InvariantCulture)]; }
            ribbonFont.ItemsSource = fonts.Concat(["Arial", "Calibri", "Aptos", "Cambria", "Times New Roman", "Noto Sans", "Noto Sans CJK JP", "Noto Naskh Arabic", "Yu Gothic"]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); ribbonFont.SelectedItem = fonts.Length == 1 ? fonts[0] : null;
            ribbonSize.ItemsSource = sizes.Concat(["8", "10", "12", "14", "16", "18", "20", "24", "28", "32", "36", "44", "48", "54", "60", "72", "96"]).Distinct().OrderBy(size => double.TryParse(size, CultureInfo.InvariantCulture, out var number) ? number : 24).ToArray(); ribbonSize.SelectedItem = sizes.Length == 1 ? sizes[0] : null;
        }
        finally { refreshingRibbon = false; }
    }
    private void RequireShape() { if (Shape is not { } shape || !shape.Bool("editable")) throw new InvalidOperationException(L("Select an editable object first.", "編集可能なオブジェクトを選択してください。", "حدد عنصرًا قابلًا للتحرير أولًا.")); }
    private Task SelectedShapeCommand(string operation, JsonObject? args = null)
    {
        RequireShape(); args ??= new();
        if (operation == "format_shape" && SelectedObjects().Length > 1) return Run("format_shapes", new() { ["shapeIds"] = SelectedIds(), ["style"] = args.Copy() });
        args["shapeId"] = selectedShape; return Run(operation, args);
    }
    private Task ToggleShapeTextStyle(string property)
    {
        if (slideTextEditor is not null) return FormatText(property, !IsTextStyle(property));
        RequireShape(); var runs = TextRuns;
        if (runs.Length == 0) throw new InvalidOperationException(L("Select an object containing text.", "文字を含むオブジェクトを選択してください。", "حدد عنصرًا يحتوي على نص."));
        return FormatText(property, !IsTextStyle(property));
    }
    private Task ResizeShapeFont(bool increase)
    {
        var size = slideTextEditor?.GetCaretFormat().FontSize ?? TextRuns.FirstOrDefault()?.Number("fontSize", 24) ?? 24; double[] ladder = [8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 44, 48, 54, 60, 72, 96, 120, 144, 200, 300, 400];
        var next = increase ? ladder.FirstOrDefault(value => value > size, 400) : ladder.LastOrDefault(value => value < size, 1);
        return FormatText("fontSize", next);
    }
    private Control ArrangeMenu() => NativeRibbon.Column(
        NativeRibbon.Small(SelectionAction(L("Bring to front", "最前面へ", "إحضار إلى المقدمة"), () => SelectionOperation("order_shapes", "front")), "bring-front"),
        NativeRibbon.Small(SelectionAction(L("Send to back", "最背面へ", "إرسال إلى الخلف"), () => SelectionOperation("order_shapes", "back")), "send-back"),
        NativeRibbon.Small(SelectionAction(L("Bring forward", "前面へ", "إحضار للأمام"), () => SelectionOperation("order_shapes", "forward")), "bring-front"),
        NativeRibbon.Small(SelectionAction(L("Send backward", "背面へ", "إرسال للخلف"), () => SelectionOperation("order_shapes", "backward")), "send-back"),
        NativeRibbon.Small(SelectionAction(L("Duplicate object", "オブジェクトを複製", "تكرار العنصر"), () => SelectionOperation("duplicate_shapes")), "duplicate"),
        NativeRibbon.Small(TrackRibbon(Action(L("Group", "グループ化", "تجميع"), GroupAsync), () => vm.CanSave && SelectedObjects().Length > 1), "group"),
        NativeRibbon.Small(TrackRibbon(Action(L("Ungroup", "グループ解除", "فك التجميع"), UngroupAsync), () => vm.CanSave && Shape?.Text("kind") == "group"), "ungroup"),
        NativeRibbon.Small(SelectionMenu(L("Align", "整列", "محاذاة"), AlignmentMenu), "align-left"),
        NativeRibbon.Small(SelectionMenu(L("Rotate", "回転", "تدوير"), RotationMenu), "rotate"),
        NativeRibbon.Small(SelectionAction(L("Delete object", "オブジェクトを削除", "حذف العنصر"), () => SelectionOperation("delete_shapes")), "delete"));
    private async Task InsertTextBox(string text)
    {
        var existing = EditableObjects().Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
        await Run("insert_text_box", new() { ["text"] = text, ["x"] = 1, ["y"] = 1, ["width"] = 5, ["height"] = 1, ["fontSize"] = 24 });
        await Reload(); if (EditableObjects().LastOrDefault(s => !existing.Contains(s.Text("id"))) is { } inserted) SelectObject(inserted, false);
    }
    private async Task CopySlideText(bool cut)
    {
        if (cut && !vm.CanSave) return;
        var element = vm.Elements.FirstOrDefault(item => item.ParentId == selectedSlide && item.Id == selectedShape); if (!HasTextShape || element is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = element.Text; var start = Math.Clamp(Math.Min(textEditor?.SelectionStart ?? 0, textEditor?.SelectionEnd ?? 0), 0, text.Length); var end = Math.Clamp(Math.Max(textEditor?.SelectionStart ?? 0, textEditor?.SelectionEnd ?? 0), 0, text.Length); if (start == end) { start = 0; end = text.Length; }
        var slide = selectedSlide; var shape = selectedShape; var revision = vm.Revision; var generation = vm.DraftGeneration;
        await clipboard.SetTextAsync(text[start..end]);
        if (!cut) return;
        EnsureClipboardTarget(slide, shape, revision, generation);
        await Run("set_slide_text", new() { ["slideId"] = slide, ["shapeId"] = shape, ["text"] = text[..start] + text[end..] });
    }
    private async Task PasteSlideText()
    {
        if (!vm.CanSave || Current is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (slideTextEditor is { } rich) { await rich.PasteAsync(false); return; }
        var slide = selectedSlide; var shape = selectedShape; var revision = vm.Revision; var generation = vm.DraftGeneration; var text = await clipboard.TryGetTextAsync(); if (string.IsNullOrEmpty(text)) return;
        EnsureClipboardTarget(slide, shape, revision, generation);
        if (text.Length > 100000) throw new InvalidOperationException(L("Paste up to 100,000 characters in one text box.", "1 つのテキスト ボックスに貼り付けられるのは 100,000 文字までです。", "الصق حتى 100000 حرف في مربع نص واحد."));
        await InsertTextBox(text);
    }
    private void EnsureClipboardTarget(string slide, string shape, long revision, long generation)
    { if (!attached || slide != selectedSlide || shape != selectedShape || revision != vm.Revision || generation != vm.DraftGeneration) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]); }
    private Control SlideFindMenu()
    {
        var find = new TextBox { MinWidth = 280, PlaceholderText = L("Find", "検索", "بحث") }; var replace = new TextBox { MinWidth = 280, PlaceholderText = L("Replace with", "置換後", "استبدال بـ") };
        var matchCase = new CheckBox { Content = L("Match case", "大文字と小文字を区別", "مطابقة حالة الأحرف") };
        return NativeUi.Stack(find, replace, matchCase, Action(L("Replace throughout presentation", "プレゼンテーション全体で置換", "استبدال في العرض كله"), () => Run("replace_text", new() { ["find"] = find.Text ?? "", ["replace"] = replace.Text ?? "", ["matchCase"] = matchCase.IsChecked == true })));
    }
    private async Task ExportSlidesPdf()
    {
        await vm.PrepareChatSnapshotAsync(); var revision = vm.Revision; var generation = vm.DraftGeneration;
        await vm.ExportAsync("pdf", await GetPdfAsync(), expectedRevision: revision, expectedDraftGeneration: generation);
    }
    private async Task ExportSlidePng()
    {
        await vm.PrepareChatSnapshotAsync(); await Reload(); var revision = vm.Revision; var generation = vm.DraftGeneration;
        if (Current is { } slide) await vm.ExportAsync("png", renderer.Png(ForRendering(slide), slideWidth, slideHeight, 1.5f), expectedRevision: revision, expectedDraftGeneration: generation);
    }
}
