using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Nawa.Desktop.Views;

public sealed partial class DocumentView
{
    private sealed record ConversionChoice(string Extension, string Label) { public override string ToString() => Label; }
    private Control PdfConversionMenu()
    {
        var button = new Button { Content = L("Convert", "変換", "تحويل"), Padding = new(8, 4) }; button.Classes.Add("quiet");
        var format = new ComboBox { ItemsSource = new[]
        {
            new ConversionChoice("docx", L("Word document (.docx)", "Word 文書 (.docx)", "مستند Word (.docx)")),
            new ConversionChoice("xlsx", L("Excel workbook (.xlsx)", "Excel ブック (.xlsx)", "مصنف Excel (.xlsx)")),
            new ConversionChoice("pptx", L("PowerPoint slides (.pptx)", "PowerPoint スライド (.pptx)", "شرائح PowerPoint (.pptx)"))
        }, SelectedIndex = 0, MinWidth = 280 };
        AutomationProperties.SetName(format, L("Output format", "出力形式", "تنسيق الناتج"));
        var ocr = new CheckBox { Content = L("Recognize scanned text with Windows OCR", "スキャンした文字を Windows OCR で認識", "التعرف على النص الممسوح باستخدام Windows OCR") };
        var language = new OcrLanguagePicker(vm.Text.Language) { IsVisible = false };
        var explanation = new TextBlock { Text = L("Text, tables and pictures are reconstructed as editable content. Review the converted layout before sharing.", "文字、表、画像を編集可能な内容として再構成します。共有前に変換後のレイアウトを確認してください。", "يُعاد إنشاء النصوص والجداول والصور كمحتوى قابل للتحرير. راجع التخطيط بعد التحويل وقبل المشاركة."), TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        var export = new Button { Content = L("Choose output file…", "出力先を選択…", "اختر ملف الناتج…") };
        var flyout = new Flyout { Placement = PlacementMode.Bottom, Content = NativeUi.Stack(format, ocr, language, explanation, export) }; button.Flyout = flyout;
        var busy = false;
        void Refresh() => export.IsEnabled = !busy && (ocr.IsChecked != true || language.CanRecognize);
        ocr.IsCheckedChanged += (_, _) => { language.IsVisible = ocr.IsChecked == true; Refresh(); }; language.Changed += Refresh;
        export.Click += async (_, _) =>
        {
            if (busy || format.SelectedItem is not ConversionChoice selected) return;
            try
            {
                busy = true; Refresh();
                var options = new JsonObject { ["ocr"] = ocr.IsChecked == true, ["language"] = language.SelectedLanguage };
                await vm.ExportAsync(selected.Extension, options: options); flyout.Hide();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { vm.ReportError(error); }
            finally { busy = false; Refresh(); }
        };
        return button;
    }
}
