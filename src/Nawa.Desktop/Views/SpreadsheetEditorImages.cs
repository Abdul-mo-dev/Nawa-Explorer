using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private async Task LoadImageAssets()
    {
        var revision = vm.Revision;
        try
        {
            var images = (sheet["images"] as JsonArray)?.OfType<JsonObject>().Where(i => Flag(i, "previewSupported")).Select(i => S(i, "imagePart")).Where(s => s.Length > 0).Distinct().ToArray() ?? [];
            if (images.Length == 0) return;
            var bytes = await vm.ReadBytesAsync();
            if (VisualRoot is null || revision != vm.Revision) return;
            var assets = await Task.Run(() => SpreadsheetImages.ReadAssets(bytes, images));
            if (VisualRoot is not null && revision == vm.Revision) grid.LoadImages(assets);
        }
        catch (Exception error) { if (VisualRoot is not null && revision == vm.Revision) vm.ReportError(error); }
    }
    private async Task InsertImage(bool inCell)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new() { Title = L("Insert worksheet picture", "シートに画像を挿入", "إدراج صورة في ورقة العمل"), AllowMultiple = false, FileTypeFilter = [new("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif"] }] });
        if (files.Count == 0) return; await using var input = await files[0].OpenReadAsync(); using var output = new MemoryStream(); var buffer = new byte[65536]; int read;
        while ((read = await input.ReadAsync(buffer)) > 0) { if (output.Length + read > SpreadsheetImages.MaximumImageBytes) throw new InvalidDataException(L("Choose a picture smaller than 16 MiB.", "16 MiB 未満の画像を選択してください。", "اختر صورة أصغر من 16 ميبيبايت.")); output.Write(buffer, 0, read); }
        await Run("insert_image", new() { ["base64"] = Convert.ToBase64String(output.ToArray()), ["address"] = grid.Address, ["kind"] = inCell ? "cell" : "drawing", ["name"] = files[0].Name, ["altText"] = files[0].Name });
    }
    private Control PicturesMenu()
    {
        var panel = NativeUi.Stack(Action(L("Picture over cells", "セルの上に画像", "صورة فوق الخلايا"), () => InsertImage(false)), Action(L("Picture in cell", "セル内に画像", "صورة داخل خلية"), () => InsertImage(true)));
        foreach (var image in (sheet["images"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var id = S(image, "id"); var label = S(image, "name", S(image, "address"));
            panel.Children.Add(Label(label + (S(image, "kind") == "cell" ? " · " + S(image, "address") : "")));
            if (!Flag(image, "previewSupported")) panel.Children.Add(Label(S(image, "previewWarning", L("Linked or unsupported image is retained.", "リンク画像または未対応画像は保持されます。", "يتم الاحتفاظ بالصورة المرتبطة أو غير المدعومة."))));
            if (S(image, "kind") == "drawing") panel.Children.Add(Menu(L("Position and crop", "位置とトリミング", "الموضع والاقتصاص"), () => PictureOptions(image)));
            panel.Children.Add(Action(L("Remove picture", "画像を削除", "إزالة الصورة"), () => Run("delete_image", new() { ["imageId"] = id })));
        }
        return panel;
    }
    private Control PictureOptions(JsonObject image)
    {
        var layout = new SpreadsheetImageLayout(sheet); var bounds = layout.Bounds(image); var from = image["from"] as JsonObject; var at = layout.CellAt(bounds.X, bounds.Y);
        var address = new TextBox { Text = from is null ? SpreadsheetGrid.ColumnName(at.Column) + at.Row : SpreadsheetGrid.ColumnName((int)from.Number("column", 1)) + (int)from.Number("row", 1), Width = 110 };
        NumericUpDown Pixels(double value, bool dimension = false) => new() { Minimum = dimension ? 1 : 0, Maximum = 8192, Value = (decimal)Math.Clamp(value, dimension ? 1 : 0, 8192), Width = 105 };
        var width = Pixels(bounds.Width, true); var height = Pixels(bounds.Height, true); var x = Pixels(from?.Number("x") ?? bounds.X - layout.ColumnLeft(at.Column)); var y = Pixels(from?.Number("y") ?? bounds.Y - layout.RowTop(at.Row));
        var rotation = new NumericUpDown { Minimum = -3600, Maximum = 3600, Value = (decimal)image.Number("rotation"), Width = 100 }; var crop = image["crop"] as JsonObject;
        NumericUpDown Fraction(string key) => new() { Minimum = 0, Maximum = 98, Value = (decimal)((crop?.Number(key) ?? 0) * 100), Width = 90 };
        var left = Fraction("left"); var top = Fraction("top"); var right = Fraction("right"); var bottom = Fraction("bottom");
        return NativeUi.Stack(Field(L("Top-left cell", "左上のセル", "الخلية العلوية اليسرى"), address), NativeUi.Row(Field(L("Width (px)", "幅 (px)", "العرض (px)"), width), Field(L("Height (px)", "高さ (px)", "الارتفاع (px)"), height)), NativeUi.Row(Field("X (px)", x), Field("Y (px)", y), Field(L("Rotation", "回転", "الدوران"), rotation)),
            Action(L("Apply position", "位置を適用", "تطبيق الموضع"), () => Run("set_image_bounds", new() { ["imageId"] = S(image, "id"), ["address"] = address.Text, ["width"] = (double)(width.Value ?? 300), ["height"] = (double)(height.Value ?? 200), ["offsetX"] = (double)(x.Value ?? 0), ["offsetY"] = (double)(y.Value ?? 0), ["rotation"] = (double)(rotation.Value ?? 0) })),
            Label(L("Crop percentages · original picture is retained", "トリミング率 · 元画像は保持", "نسب الاقتصاص · تُحفظ الصورة الأصلية")), NativeUi.Row(Field(L("Left", "左", "يسار"), left), Field(L("Top", "上", "أعلى"), top), Field(L("Right", "右", "يمين"), right), Field(L("Bottom", "下", "أسفل"), bottom)),
            Action(L("Apply crop", "トリミングを適用", "تطبيق الاقتصاص"), () => Run("set_image_crop", new() { ["imageId"] = S(image, "id"), ["left"] = (double)(left.Value ?? 0) / 100, ["top"] = (double)(top.Value ?? 0) / 100, ["right"] = (double)(right.Value ?? 0) / 100, ["bottom"] = (double)(bottom.Value ?? 0) / 100 })));
    }
}
