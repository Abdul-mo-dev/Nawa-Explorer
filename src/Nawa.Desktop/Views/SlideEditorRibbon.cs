using System.Text.Json.Nodes;
using Avalonia.Controls;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private Control BuildRibbon() => NativeRibbon.Create("NawaSlidesRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"),
        NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"), NativeRibbon.Group(L("Slides", "スライド", "الشرائح"),
            Action(L("New slide", "新しいスライド", "شريحة جديدة"), async () => { await Run("add_slide", new() { ["title"] = L("New slide", "新しいスライド", "شريحة جديدة"), ["text"] = "" }); selectedSlide = vm.Structure["slides"].Objects().LastOrDefault().Text("id"); await Reload(); }),
            Action(L("Duplicate slide", "スライドを複製", "تكرار الشريحة"), () => Run("duplicate_slide", new())), Action(L("Delete slide", "スライドを削除", "حذف الشريحة"), () => Run("delete_slide", new())), Menu(L("Layout", "レイアウト", "التخطيط"), LayoutMenu)),
            NativeRibbon.Group(L("Objects", "オブジェクト", "العناصر"), Action(L("Duplicate object", "オブジェクトを複製", "تكرار العنصر"), () => SelectedShapeCommand("duplicate_shape")), Action(L("Delete object", "オブジェクトを削除", "حذف العنصر"), () => SelectedShapeCommand("delete_shape")),
                Action(L("Bring to front", "最前面へ", "إحضار إلى المقدمة"), () => SelectedShapeCommand("order_shape", new() { ["direction"] = "front" })), Action(L("Send to back", "最背面へ", "إرسال إلى الخلف"), () => SelectedShapeCommand("order_shape", new() { ["direction"] = "back" }))),
            NativeRibbon.Group(L("Text", "文字", "النص"), Action(L("Bold", "太字", "عريض"), () => ToggleShapeTextStyle("bold")), Action(L("Italic", "斜体", "مائل"), () => ToggleShapeTextStyle("italic")),
                Action(L("Left", "左揃え", "يسار"), () => SelectedShapeCommand("format_shape", new() { ["alignment"] = "l" })), Action(L("Center", "中央揃え", "وسط"), () => SelectedShapeCommand("format_shape", new() { ["alignment"] = "ctr" })), Action(L("Right", "右揃え", "يمين"), () => SelectedShapeCommand("format_shape", new() { ["alignment"] = "r" })))),
        NativeRibbon.Tab(L("Insert", "挿入", "إدراج"), NativeRibbon.Group(L("Text and tables", "文字と表", "النص والجداول"), Action(L("Text box", "テキストボックス", "مربع نص"), () => Run("insert_text_box", new() { ["text"] = L("Type here", "ここに入力", "اكتب هنا"), ["x"] = 1, ["y"] = 1, ["width"] = 5, ["height"] = 1, ["fontSize"] = 24 })), Menu(L("Table", "表", "جدول"), TableMenu)),
            NativeRibbon.Group(L("Illustrations", "図", "الرسومات"), Menu(L("Shapes", "図形", "أشكال"), ShapeGallery), Action(L("Picture", "画像", "صورة"), InsertPicture), Menu(L("Chart", "グラフ", "مخطط"), () => ChartMenu(false)), Action(L("3D model", "3D モデル", "نموذج ثلاثي الأبعاد"), InsertModel)),
            NativeRibbon.Group(L("Media", "メディア", "وسائط"), Action(L("Video", "動画", "فيديو"), () => InsertMedia("video")), Action(L("Audio", "音声", "صوت"), () => InsertMedia("audio")))),
        InkRibbon(),
        NativeRibbon.Tab(L("Design", "デザイン", "تصميم"), NativeRibbon.Group(L("Themes", "テーマ", "الأنساق"), Menu(L("Themes", "テーマ", "الأنساق"), SlideThemeMenu)), NativeRibbon.Group(L("Slide setup", "スライドの設定", "إعداد الشريحة"), Menu(L("Background / size / order", "背景／サイズ／順序", "الخلفية والحجم والترتيب"), SlideMenu), Menu(L("Master layout", "マスターレイアウト", "التخطيط الرئيسي"), LayoutMenu)), NativeRibbon.Group(L("Master", "マスター", "الشريحة الرئيسية"), Menu(L("Edit slide master", "スライドマスターを編集", "تحرير الشريحة الرئيسية"), SlideMasterMenu))),
        NativeRibbon.Tab(L("Transitions", "画面切り替え", "الانتقالات"), NativeRibbon.Group(L("Transition and timing", "切り替えとタイミング", "الانتقال والتوقيت"), Menu(L("Transition settings", "切り替えの設定", "إعدادات الانتقال"), TransitionMenu))),
        NativeRibbon.Tab(L("Animations", "アニメーション", "الحركات"), NativeRibbon.Group(L("Selected object", "選択したオブジェクト", "العنصر المحدد"), Menu(L("Animation and trigger", "動きと開始条件", "الحركة والمشغّل"), () => { RequireShape(); return AnimationMenu(); }), Action(L("Remove animations", "アニメーションを削除", "إزالة الحركات"), () => SelectedShapeCommand("clear_shape_animations")))),
        NativeRibbon.Tab(L("Slide Show", "スライドショー", "عرض الشرائح"), NativeRibbon.Group(L("Start show", "スライドショーの開始", "بدء العرض"), Action(L("From current slide", "現在のスライドから", "من الشريحة الحالية"), Present, false), Action(L("From beginning", "最初から", "من البداية"), async () => { var previous = selectedSlide; try { selectedSlide = slides.FirstOrDefault().Text("id"); await Present(); } finally { selectedSlide = previous; } }, false)),
            NativeRibbon.Group(L("Record", "記録", "التسجيل"), Menu(L("Narration and timing", "ナレーションとタイミング", "التعليق الصوتي والتوقيت"), NarrationMenu))),
        NativeRibbon.Tab(L("Review", "校閲", "مراجعة"), NativeRibbon.Group(L("Editing", "編集", "تحرير"), Menu(L("Find and replace", "検索と置換", "البحث والاستبدال"), SlideFindMenu), Action(L("Speaker notes", "発表者ノート", "ملاحظات المتحدث"), () => { if (notesBox.Parent is Expander expander) expander.IsExpanded = true; notesBox.Focus(); return Task.CompletedTask; }, false))),
        NativeRibbon.Tab(L("View", "表示", "عرض"), NativeRibbon.Group(L("Export", "出力", "تصدير"), Action(L("PDF", "PDF", "PDF"), ExportSlidesPdf, false), Action(L("Current slide PNG", "現在のスライドを PNG に", "الشريحة الحالية كصورة PNG"), ExportSlidePng, false)),
            NativeRibbon.Group(L("Picture", "画像", "صورة"), Menu(L("Crop picture", "画像をトリミング", "اقتصاص الصورة"), () => { RequireShape(); if (Shape?.Text("kind") != "image") throw new InvalidOperationException(L("Select a picture.", "画像を選択してください。", "حدد صورة.")); return CropMenu(); }))));

    private void RequireShape() { if (Shape is not { } shape || !shape.Bool("editable")) throw new InvalidOperationException(L("Select an editable object first.", "編集可能なオブジェクトを選択してください。", "حدد عنصرًا قابلًا للتحرير أولًا.")); }
    private Task SelectedShapeCommand(string operation, JsonObject? args = null) { RequireShape(); args ??= new(); args["shapeId"] = selectedShape; return Run(operation, args); }
    private Task ToggleShapeTextStyle(string property)
    {
        RequireShape(); var runs = Shape!["paragraphs"].Objects().SelectMany(paragraph => paragraph["runs"].Objects()).Where(run => run.Text("text").Length > 0).ToArray();
        if (runs.Length == 0) throw new InvalidOperationException(L("Select an object containing text.", "文字を含むオブジェクトを選択してください。", "حدد عنصرًا يحتوي على نص."));
        return SelectedShapeCommand("format_shape", new() { [property] = !runs.All(run => run.Bool(property)) });
    }
    private Control ShapeGallery()
    {
        var choice = new ComboBox { ItemsSource = DrawingMlGeometry.PresetNames, SelectedItem = "rect", MinWidth = 270, MaxDropDownHeight = 420 };
        return NativeUi.Stack(new TextBlock { Text = L("DrawingML shape", "DrawingML 図形", "شكل DrawingML") }, choice,
            Action(L("Insert shape", "図形を挿入", "إدراج شكل"), () => Run("insert_shape", new() { ["geometry"] = choice.SelectedItem?.ToString() ?? "rect", ["x"] = 2, ["y"] = 2, ["width"] = 3, ["height"] = 2, ["fill"] = "#2563EB", ["stroke"] = "#1D4ED8" })));
    }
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
