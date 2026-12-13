using System.Text.Json.Nodes;
using Avalonia.Controls;
using Nawa.Desktop.Controls;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private JsonObject? CurrentPivot() => (sheet["pivots"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => SpreadsheetGrid.TryRange(S(p, "range"), out var range) && grid.State.Row >= range.R1 && grid.State.Row <= range.R2 && grid.State.Column >= range.C1 && grid.State.Column <= range.C2);
    private void RefreshRibbonContext()
    {
        if (grid is null) return;
        var context = grid.SelectedImage is { } image ? "picture:" + S(image, "id") : CurrentFloatingObject() is { } drawing ? grid.State.SelectedDrawingKind + ":" + S(drawing, "id") : CurrentPivot() is { } pivot ? "pivot:" + S(pivot, "id") : "";
        if (context == ribbonContext) return;
        ribbonContext = context; var state = RibbonStates.GetOrCreateValue(vm);
        if (context.Length > 0) state.Tab = 6; else if (state.Tab >= 6) state.Tab = 0;
        ribbonChecks.Clear(); ribbonHost.Content = Toolbar(); RefreshRibbonSelection();
    }
    private TabItem? ContextualTab()
    {
        if (grid.SelectedImage is { } image)
        {
            var tab = NativeRibbon.Tab(L("Picture Format", "図の形式", "تنسيق الصورة"),
                NativeRibbon.Section(L("Picture", "図", "صورة"), "picture", BigMenu(L("Position & crop", "位置とトリミング", "الموضع والاقتصاص"), "crop", () => PictureOptions(image))),
                NativeRibbon.Section(L("Rotate", "回転", "تدوير"), "rotate", SmallEdit(L("Rotate left 90°", "左へ 90° 回転", "تدوير لليسار 90°"), "rotate", () => RotateImage(image, -90)), SmallEdit(L("Rotate right 90°", "右へ 90° 回転", "تدوير لليمين 90°"), "rotate", () => RotateImage(image, 90))),
                NativeRibbon.Section(L("Reset", "リセット", "إعادة تعيين"), "clear", BigEdit(L("Reset crop", "トリミングを解除", "إعادة تعيين الاقتصاص"), "crop", () => Run("set_image_crop", new() { ["imageId"] = S(image, "id"), ["left"] = 0, ["right"] = 0, ["top"] = 0, ["bottom"] = 0 })), BigEdit(L("Delete picture", "画像を削除", "حذف الصورة"), "delete", () => Run("delete_image", new() { ["imageId"] = S(image, "id") }))));
            tab.Name = "NawaSheetPictureFormat"; tab.Classes.Add("ribbon-contextual"); return tab;
        }
        if (CurrentFloatingObject() is { } drawing) return DrawingContextTab(grid.State.SelectedDrawingKind!, drawing);
        if (CurrentPivot() is { } pivot)
        {
            var refresh = BigEdit(L("Refresh", "更新", "تحديث"), "refresh", () => Run("refresh_pivot", new() { ["pivotId"] = S(pivot, "id") })); refresh.IsEnabled = !formula.IsReadOnly && Flag(pivot, "refreshSupported");
            var tab = NativeRibbon.Tab(L("PivotTable Analyze", "ピボットテーブル分析", "تحليل الجدول المحوري"),
                NativeRibbon.Section(L("PivotTable", "ピボットテーブル", "جدول محوري"), "pivot-table", refresh, BigMenu(L("Insert slicer", "スライサーを挿入", "إدراج مقسم بيانات"), "slicer", SlicerMenu)),
                NativeRibbon.Section(L("Select", "選択", "تحديد"), "table", NativeRibbon.Large(ViewAction(L("Entire PivotTable", "ピボットテーブル全体", "الجدول المحوري بأكمله"), () => { if (SpreadsheetGrid.TryRange(S(pivot, "range"), out var range)) { grid.Select(range.R1, range.C1); grid.Select(range.R2, range.C2, true); } return Task.CompletedTask; }), "table")),
                NativeRibbon.Section(L("Actions", "操作", "إجراءات"), "delete", BigEdit(L("Remove PivotTable", "ピボットテーブルを削除", "إزالة الجدول المحوري"), "delete", () => Run("delete_pivot", new() { ["pivotId"] = S(pivot, "id") }))));
            tab.Name = "NawaSheetPivotAnalyze"; tab.Classes.Add("ribbon-contextual"); return tab;
        }
        return null;
    }
    private Task RotateImage(JsonObject image, double degrees)
    {
        var layout = new SpreadsheetImageLayout(sheet); var bounds = layout.Bounds(image); var at = layout.CellAt(bounds.X, bounds.Y);
        var rotation = double.TryParse(S(image, "rotation"), out var original) ? original : 0;
        return Run("set_image_bounds", new() { ["imageId"] = S(image, "id"), ["address"] = SpreadsheetGrid.ColumnName(at.Column) + at.Row, ["offsetX"] = bounds.X - layout.ColumnLeft(at.Column), ["offsetY"] = bounds.Y - layout.RowTop(at.Row), ["width"] = bounds.Width, ["height"] = bounds.Height, ["rotation"] = (rotation + degrees) % 360 });
    }
}
