using System.Text.Json.Nodes;
using Avalonia.Controls;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private TabControl? slideRibbonTabs;
    private TabItem? shapeFormatTab, pictureFormatTab, tableDesignTab, chartDesignTab;

    private TabItem[] ContextTabs()
    {
        Control ArrangeGroup() => NativeRibbon.Section(L("Arrange", "配置", "ترتيب"), "arrange",
            NativeRibbon.Large(SelectionMenu(L("Arrange", "配置", "ترتيب"), ArrangeMenu), "arrange"),
            NativeRibbon.Column(
                NativeRibbon.Small(TrackRibbon(Action(L("Group", "グループ化", "تجميع"), GroupAsync), () => vm.CanSave && SelectedObjects().Length > 1), "group"),
                NativeRibbon.Small(TrackRibbon(Action(L("Ungroup", "グループ解除", "فك التجميع"), UngroupAsync), () => vm.CanSave && Shape?.Text("kind") == "group"), "ungroup")),
            NativeRibbon.Large(SelectionMenu(L("Align", "整列", "محاذاة"), AlignmentMenu), "align-left"),
            NativeRibbon.Large(SelectionMenu(L("Rotate", "回転", "تدوير"), RotationMenu), "rotate"));
        shapeFormatTab = NativeRibbon.Tab(L("Shape Format", "図形の書式", "تنسيق الشكل"),
            NativeRibbon.Section(L("Shape styles", "図形のスタイル", "أنماط الشكل"), "shapes",
                NativeRibbon.Large(SelectionMenu(L("Styles", "スタイル", "الأنماط"), ShapeStylesMenu), "theme"),
                NativeRibbon.Column(NativeRibbon.Small(SelectionMenu(L("Shape fill", "塗りつぶし", "تعبئة الشكل"), () => ShapeColorMenu("fill")), "fill-color"),
                    NativeRibbon.Small(SelectionMenu(L("Shape outline", "枠線", "حدود الشكل"), () => ShapeColorMenu("stroke")), "borders"))),
            NativeRibbon.Section(L("Text", "文字", "النص"), "font", NativeRibbon.Large(SelectionAction(L("Edit text", "文字を編集", "تحرير النص"), BeginShapeTextAsync, true), "text-box"),
                NativeRibbon.Large(SelectionMenu(L("Text color", "文字の色", "لون النص"), () => ShapeColorMenu("color"), true), "font-color")), ArrangeGroup());
        pictureFormatTab = NativeRibbon.Tab(L("Picture Format", "図の形式", "تنسيق الصورة"),
            NativeRibbon.Section(L("Picture", "画像", "صورة"), "picture", NativeRibbon.Large(SelectionMenu(L("Crop", "トリミング", "اقتصاص"), CropMenu), "crop"),
                NativeRibbon.Large(SelectionAction(L("Reset crop", "トリミングをリセット", "إعادة ضبط الاقتصاص"), () => SelectedShapeCommand("set_picture_crop", new() { ["left"] = 0, ["top"] = 0, ["right"] = 0, ["bottom"] = 0 })), "clear")), ArrangeGroup());
        tableDesignTab = NativeRibbon.Tab(L("Table Design", "テーブル デザイン", "تصميم الجدول"),
            NativeRibbon.Section(L("Table", "表", "جدول"), "table", NativeRibbon.Large(SelectionAction(L("Edit cell", "セルを編集", "تحرير الخلية"), BeginShapeTextAsync), "text-box"), NativeRibbon.Large(SelectionMenu(L("Rows / columns", "行／列", "الصفوف والأعمدة"), TableLayoutMenu), "table")),
            NativeRibbon.Section(L("Cells", "セル", "الخلايا"), "table", NativeRibbon.Large(SelectionMenu(L("Cell styles", "セルのスタイル", "أنماط الخلايا"), TableStyleMenu), "fill-color"), NativeRibbon.Column(
                NativeRibbon.Small(SelectionMenu(L("Merge cells", "セルを結合", "دمج الخلايا"), TableMergeMenu), "merge"), NativeRibbon.Small(SelectionAction(L("Split cells", "セルを分割", "تقسيم الخلايا"), () => TableCommand("split")), "split"))), ArrangeGroup());
        chartDesignTab = NativeRibbon.Tab(L("Chart Design", "グラフ デザイン", "تصميم المخطط"),
            NativeRibbon.Section(L("Chart", "グラフ", "مخطط"), "chart", NativeRibbon.Large(SelectionMenu(L("Edit data / chart type", "データ／種類を変更", "تحرير البيانات أو نوع المخطط"), () => ChartMenu(true)), "chart")), ArrangeGroup());
        var result = new[] { shapeFormatTab, pictureFormatTab, tableDesignTab, chartDesignTab };
        foreach (var tab in result) { tab.IsVisible = false; tab.Classes.Add("ribbon-context-tab"); }
        shapeFormatTab.Name = "NawaSlideShapeFormatTab"; pictureFormatTab.Name = "NawaSlidePictureFormatTab"; tableDesignTab.Name = "NawaSlideTableDesignTab"; chartDesignTab.Name = "NawaSlideChartDesignTab";
        return result;
    }
    private void RefreshContextTabs(bool activate = false)
    {
        if (shapeFormatTab is null || pictureFormatTab is null || tableDesignTab is null || chartDesignTab is null) return;
        var selection = SelectedObjects(); var single = selection.Length == 1 ? selection[0].Text("kind") : "";
        shapeFormatTab.IsVisible = selection.Length > 0 && single is not ("image" or "table" or "chart");
        pictureFormatTab.IsVisible = single == "image"; tableDesignTab.IsVisible = single == "table"; chartDesignTab.IsVisible = single == "chart";
        var visible = new[] { shapeFormatTab, pictureFormatTab, tableDesignTab, chartDesignTab }.FirstOrDefault(tab => tab.IsVisible);
        if (slideRibbonTabs is null) return;
        if (activate && visible is not null) slideRibbonTabs.SelectedItem = visible;
        else if (slideRibbonTabs.SelectedItem is TabItem { IsVisible: false }) slideRibbonTabs.SelectedIndex = 0;
    }
    private Control AlignmentMenu() => NativeRibbon.Column(
        NativeRibbon.Small(SelectionAction(L("Align left", "左揃え", "محاذاة لليسار"), () => AlignSelection("left")), "align-left"),
        NativeRibbon.Small(SelectionAction(L("Align center", "左右中央揃え", "توسيط أفقي"), () => AlignSelection("center")), "align-center"),
        NativeRibbon.Small(SelectionAction(L("Align right", "右揃え", "محاذاة لليمين"), () => AlignSelection("right")), "align-right"),
        NativeRibbon.Small(SelectionAction(L("Align top", "上揃え", "محاذاة للأعلى"), () => AlignSelection("top")), "align-top"),
        NativeRibbon.Small(SelectionAction(L("Align middle", "上下中央揃え", "توسيط رأسي"), () => AlignSelection("middle")), "align-middle"),
        NativeRibbon.Small(SelectionAction(L("Align bottom", "下揃え", "محاذاة للأسفل"), () => AlignSelection("bottom")), "align-bottom"),
        NativeRibbon.Small(TrackRibbon(Action(L("Distribute horizontally", "左右に整列", "توزيع أفقي"), () => AlignSelection("distribute-h")), () => vm.CanSave && SelectedObjects().Length >= 3), "distribute-horizontal"),
        NativeRibbon.Small(TrackRibbon(Action(L("Distribute vertically", "上下に整列", "توزيع رأسي"), () => AlignSelection("distribute-v")), () => vm.CanSave && SelectedObjects().Length >= 3), "distribute-vertical"));
    private Control RotationMenu() => NativeRibbon.Column(
        NativeRibbon.Small(SelectionAction(L("Rotate right 90°", "右へ90度回転", "تدوير 90 درجة لليمين"), () => RotateSelection(90)), "rotate"),
        NativeRibbon.Small(SelectionAction(L("Rotate left 90°", "左へ90度回転", "تدوير 90 درجة لليسار"), () => RotateSelection(-90)), "rotate"),
        NativeRibbon.Small(SelectionAction(L("Flip horizontally", "左右反転", "عكس أفقي"), () => FlipSelection("flipH")), "flip-horizontal"),
        NativeRibbon.Small(SelectionAction(L("Flip vertically", "上下反転", "عكس رأسي"), () => FlipSelection("flipV")), "flip-vertical"));
    private Task RotateSelection(double degrees) => Run("transform_shapes", new() { ["shapes"] = new JsonArray(SelectedObjects().Select(shape => (JsonNode)new JsonObject { ["shapeId"] = shape.Text("id"), ["rotation"] = shape.Number("rotation") + degrees }).ToArray()) });
    private Task FlipSelection(string property) => Run("transform_shapes", new() { ["shapes"] = new JsonArray(SelectedObjects().Select(shape => (JsonNode)new JsonObject { ["shapeId"] = shape.Text("id"), [property] = !shape.Bool(property) }).ToArray()) });
}
