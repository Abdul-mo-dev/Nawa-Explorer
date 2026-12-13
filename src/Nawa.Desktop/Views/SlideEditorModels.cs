using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private async Task InsertModel()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new() { Title = L("Insert 3D model", "3D モデルを挿入", "إدراج نموذج ثلاثي الأبعاد"), AllowMultiple = false, FileTypeFilter = [new("glTF binary model") { Patterns = ["*.glb"] }] });
        if (files.Count == 0) return; await using var input = await files[0].OpenReadAsync(); var bytes = await ReadBounded(input, 32 * 1024 * 1024);
        await Run("insert_model3d", new() { ["base64"] = Convert.ToBase64String(bytes), ["name"] = files[0].Name, ["x"] = 1, ["y"] = 1, ["width"] = 5, ["height"] = 4 });
    }
    private async Task ModelView()
    {
        if (Shape is not { } shape || TopLevel.GetTopLevel(this) is not Window owner) return;
        var modelPart = shape.Text("modelPart"); if (modelPart.Length == 0) throw new InvalidOperationException(L("This object has no embedded GLB model.", "このオブジェクトに GLB モデルが埋め込まれていません。", "هذا العنصر لا يحتوي على نموذج GLB مضمن."));
        using var model = PresentationModel3d.Open(await vm.ReadBytesAsync(), modelPart); var view = shape["modelView"] as JsonObject ?? new(); var modelId = selectedShape; var slideId = selectedSlide;
        NumericUpDown Angle(string name) => new() { Minimum = -3600, Maximum = 3600, Increment = 5, Value = (decimal)view.Number(name), Width = 115 };
        var x = Angle("rotationX"); var y = Angle("rotationY"); var z = Angle("rotationZ"); var zoom = new NumericUpDown { Minimum = .1m, Maximum = 5, Increment = .1m, Value = (decimal)view.Number("zoom", 1), Width = 100 };
        var image = new Image { Stretch = Stretch.Uniform, MinHeight = 340, HorizontalAlignment = HorizontalAlignment.Stretch }; Bitmap? previewBitmap = null;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap }; var preview = new Button { Content = L("Preview view", "表示をプレビュー", "معاينة العرض") }; var apply = new Button { Content = L("Apply view", "表示を適用", "تطبيق العرض"), IsEnabled = vm.CanSave }; var cancel = new Button { Content = vm.Text["close"] };
        using var lifetime = new CancellationTokenSource(); Task current = Task.CompletedTask; var closed = false;
        var window = new Window { Title = L("3D model view", "3D モデルの表示", "عرض النموذج ثلاثي الأبعاد"), Width = 780, Height = 660, MinWidth = 600, MinHeight = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = NativeUi.Stack(image, NativeUi.Row(Field(L("X rotation", "X 回転", "دوران X"), x), Field(L("Y rotation", "Y 回転", "دوران Y"), y), Field(L("Z rotation", "Z 回転", "دوران Z"), z), Field(L("Zoom", "ズーム", "تكبير"), zoom)), NativeUi.Row(preview, apply, cancel), status, new TextBlock { Text = string.Join('\n', model.Warnings), TextWrapping = TextWrapping.Wrap }) } };
        async Task Render()
        {
            preview.IsEnabled = apply.IsEnabled = false;
            try
            {
                var rx = (double)(x.Value ?? 0); var ry = (double)(y.Value ?? 0); var rz = (double)(z.Value ?? 0); var magnification = (double)(zoom.Value ?? 1);
                var data = await Task.Run(() => model.RenderPng(640, 400, rx, ry, rz, magnification, lifetime.Token), lifetime.Token);
                if (closed) return; using var stream = new MemoryStream(data); var next = new Bitmap(stream); var previous = previewBitmap; previewBitmap = next; image.Source = next; previous?.Dispose(); status.Text = L("Original model bytes are retained. Apply updates its rotation and saved picture for other Office viewers.", "元のモデルは保持されます。適用すると回転と Office 閲覧用の保存画像が更新されます。", "يتم الاحتفاظ ببيانات النموذج الأصلية. يحدّث التطبيق دورانه وصورته المحفوظة لبرامج Office الأخرى.");
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { status.Text = error.Message; }
            finally { if (!closed) { preview.IsEnabled = true; apply.IsEnabled = vm.CanSave; } }
        }
        preview.Click += async (_, _) => { current = Render(); await current; };
        apply.Click += async (_, _) => { apply.IsEnabled = false; try { await Run("set_model_view", new() { ["slideId"] = slideId, ["shapeId"] = modelId, ["rotationX"] = (double)(x.Value ?? 0), ["rotationY"] = (double)(y.Value ?? 0), ["rotationZ"] = (double)(z.Value ?? 0), ["zoom"] = (double)(zoom.Value ?? 1) }); window.Close(); } catch (Exception error) { status.Text = error.Message; apply.IsEnabled = vm.CanSave; } };
        cancel.Click += (_, _) => window.Close(); window.Opened += async (_, _) => { current = Render(); await current; }; window.Closed += (_, _) => { closed = true; lifetime.Cancel(); };
        try { await window.ShowDialog(owner); await current; } finally { image.Source = null; previewBitmap?.Dispose(); }
    }
}
