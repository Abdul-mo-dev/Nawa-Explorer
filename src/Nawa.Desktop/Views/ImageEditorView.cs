using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nawa.Documents;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>A read-only image surface with explicit OCR; no automatic uploads or recognition.</summary>
public sealed class ImageEditorView : UserControl, IDisposable
{
    private readonly DocumentTabViewModel vm;
    private readonly Image image = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer scroll;
    private readonly Slider zoom = new() { Minimum = 10, Maximum = 400, Value = 100, Width = 160 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox recognized = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140 };
    private Bitmap? bitmap;
    private CancellationTokenSource? work;
    private bool fit = true, disposed;
    private Point? pan;
    public ImageEditorView(DocumentTabViewModel model)
    {
        vm = model; scroll = new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var language = new OcrLanguagePicker(vm.Text.Language);
        var recognize = Button(L("Recognize text", "文字を認識", "التعرّف على النص"), async () =>
        {
            work?.Cancel(); work?.Dispose(); work = new(); var token = work.Token;
            status.Text = L("Recognizing text…", "文字を認識しています…", "جارٍ التعرّف على النص…");
            var result = await NativeOcr.RecognizeImageAsync(await vm.ReadBytesAsync(token), language.SelectedLanguage, token);
            token.ThrowIfCancellationRequested(); recognized.Text = result.Text;
            status.Text = L("Windows OCR completed. Check important words and numbers against the image.", "Windows OCR が完了しました。重要な文字や数字は画像で確認してください。", "اكتمل Windows OCR. راجع الكلمات والأرقام المهمة مقابل الصورة.") + " (" + result.Language + ")" + (result.Warnings is { Count: > 0 } ? "\n" + string.Join("\n", result.Warnings) : "");
        });
        recognize.IsEnabled = false; language.Changed += () => recognize.IsEnabled = language.CanRecognize;
        var copy = Button(L("Copy text", "テキストをコピー", "نسخ النص"), async () => { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(recognized.Text ?? ""); });
        var root = new Grid { RowDefinitions = new("Auto,*,Auto") };
        root.Children.Add(NativeUi.Wrap(Button(L("Fit", "全体表示", "ملاءمة"), () => { fit = true; Resize(); return Task.CompletedTask; }), Button("100%", () => { fit = false; zoom.Value = 100; Resize(); return Task.CompletedTask; }), zoom, status));
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        var ocr = new Expander { Header = L("Text recognition", "文字認識", "التعرّف على النص"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(language, NativeUi.Wrap(recognize, Button(L("Cancel", "キャンセル", "إلغاء"), () => { work?.Cancel(); return Task.CompletedTask; }), copy), recognized) };
        Grid.SetRow(ocr, 2); root.Children.Add(ocr); Content = root;
        zoom.ValueChanged += (_, _) => { fit = false; Resize(); }; scroll.SizeChanged += (_, _) => { if (fit) Resize(); };
        scroll.PointerWheelChanged += (_, e) => { if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) { zoom.Value = Math.Clamp(zoom.Value * Math.Pow(1.15, e.Delta.Y), zoom.Minimum, zoom.Maximum); e.Handled = true; } };
        scroll.PointerPressed += (_, e) => { if (e.GetCurrentPoint(scroll).Properties.IsMiddleButtonPressed) { pan = e.GetPosition(scroll); e.Pointer.Capture(scroll); e.Handled = true; } };
        scroll.PointerMoved += (_, e) => { if (pan is { } previous) { var current = e.GetPosition(scroll); scroll.Offset += previous - current; pan = current; e.Handled = true; } };
        scroll.PointerReleased += (_, e) => { if (pan is not null) { pan = null; e.Pointer.Capture(null); e.Handled = true; } };
        AttachedToVisualTree += async (_, _) => { if (bitmap is null && !disposed) await Load(); };
        DetachedFromVisualTree += (_, _) => work?.Cancel();
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text }; button.Click += async (_, _) => { try { await action(); } catch (OperationCanceledException) { status.Text = L("Cancelled", "キャンセルしました", "أُلغي"); } catch (Exception error) { vm.ReportError(error); status.Text = error.Message; } }; return button;
    }
    private async Task Load()
    {
        try { var bytes = await vm.ReadBytesAsync(); if (disposed) return; using var stream = new MemoryStream(bytes); bitmap = new Bitmap(stream); image.Source = bitmap; status.Text = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}"; Resize(); }
        catch (Exception error) { vm.ReportError(error); }
    }
    private void Resize()
    {
        if (bitmap is null) return; var factor = fit ? Math.Min(Math.Max(1, scroll.Viewport.Width - 16) / bitmap.PixelSize.Width, Math.Max(1, scroll.Viewport.Height - 16) / bitmap.PixelSize.Height) : zoom.Value / 100;
        image.Width = Math.Max(1, bitmap.PixelSize.Width * factor); image.Height = Math.Max(1, bitmap.PixelSize.Height * factor);
    }
    public void Dispose() { disposed = true; work?.Cancel(); work?.Dispose(); bitmap?.Dispose(); image.Source = null; }
}
