using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Nawa.Desktop.Views;

public sealed partial class DocumentView
{
    private sealed record ConversionChoice(string Extension, string Label) { public override string ToString() => Label; }
    private Control ConversionMenu()
    {
        var button = new Button { Content = L("Convert", "変換", "تحويل"), Padding = new(8, 4) }; button.Classes.Add("quiet");
        var formats = vm.Kind switch
        {
            "pdf" => new[] { "docx", "xlsx", "pptx", "txt" },
            "markdown" => new[] { "docx", "html", "pdf", "txt" },
            "html" => new[] { "docx", "pdf", "txt" },
            "docs" => new[] { "pdf", "md", "html", "txt" },
            "sheets" => new[] { "pdf", "csv", "tsv", "txt" },
            _ => new[] { "pdf", "txt" }
        };
        string Name(string extension) => extension switch
        {
            "docx" => L("Word document (.docx)", "Word 文書 (.docx)", "مستند Word (.docx)"),
            "xlsx" => L("Excel workbook (.xlsx)", "Excel ブック (.xlsx)", "مصنف Excel (.xlsx)"),
            "pptx" => L("PowerPoint slides (.pptx)", "PowerPoint スライド (.pptx)", "شرائح PowerPoint (.pptx)"),
            "pdf" => "PDF (.pdf)", "html" => "HTML (.html)", "md" => "Markdown (.md)", "csv" => "CSV (.csv)", "tsv" => "TSV (.tsv)",
            _ => L("Plain text (.txt)", "テキスト (.txt)", "نص عادي (.txt)")
        };
        var format = new ComboBox { Name = "NawaConversionFormat", ItemsSource = formats.Select(value => new ConversionChoice(value, Name(value))).ToArray(), SelectedIndex = 0, MinWidth = 280 };
        AutomationProperties.SetName(format, L("Output format", "出力形式", "تنسيق الناتج"));
        var ocr = new CheckBox { Content = L("Recognize scanned text with Windows OCR", "スキャンした文字を Windows OCR で認識", "التعرف على النص الممسوح باستخدام Windows OCR"), IsVisible = vm.Kind == "pdf" };
        var language = new OcrLanguagePicker(vm.Text.Language) { IsVisible = false };
        var images = new CheckBox { Content = L("Include relative images inside this source folder", "ソースのフォルダー内にある相対パスの画像を含める", "تضمين الصور ذات المسارات النسبية داخل مجلد المصدر"), IsVisible = vm.Kind is "markdown" or "html" };
        var explanation = new TextBlock { Text = L("Export uses the current document, including applied edits, and writes a separate file. Review the converted result. Word conversion preserves supported text, tables and images; scripts and remote resources are never loaded.", "適用済みの編集を含む現在の文書から別のファイルを出力します。変換後の結果を確認してください。Word 変換では対応する文字・表・画像を保持し、スクリプトや外部リソースは読み込みません。", "يصدّر المستند الحالي مع التعديلات المطبقة إلى ملف منفصل. راجع الناتج. يحفظ تحويل Word النصوص والجداول والصور المدعومة؛ ولا يحمّل البرامج النصية أو الموارد البعيدة."), TextWrapping = TextWrapping.Wrap, MaxWidth = 390 };
        var export = new Button { Content = L("Choose output file…", "出力先を選択…", "اختر ملف الناتج…") };
        var flyout = new Flyout { Placement = PlacementMode.Bottom, Content = NativeUi.Stack(format, ocr, language, images, explanation, export) }; button.Flyout = flyout;
        var busy = false;
        void Refresh()
        {
            var selected = (format.SelectedItem as ConversionChoice)?.Extension;
            ocr.IsVisible = vm.Kind == "pdf" && selected is "docx" or "xlsx" or "pptx";
            language.IsVisible = ocr.IsVisible && ocr.IsChecked == true;
            images.IsVisible = (vm.Kind is "markdown" or "html") && selected == "docx";
            export.IsEnabled = !busy && (!ocr.IsVisible || ocr.IsChecked != true || language.CanRecognize);
        }
        format.SelectionChanged += (_, _) => Refresh();
        ocr.IsCheckedChanged += (_, _) => { language.IsVisible = ocr.IsChecked == true; Refresh(); }; language.Changed += Refresh;
        export.Click += async (_, _) =>
        {
            if (busy || format.SelectedItem is not ConversionChoice selected) return;
            try
            {
                busy = true; Refresh();
                var options = new JsonObject { ["ocr"] = ocr.IsVisible && ocr.IsChecked == true, ["language"] = language.SelectedLanguage, ["allowLocalImages"] = images.IsVisible && images.IsChecked == true };
                if (selected.Extension == "pdf" && body.Content is IPdfDocumentEditor editor)
                {
                    await vm.PrepareChatSnapshotAsync(); var revision = vm.Revision; var generation = vm.DraftGeneration;
                    var rendered = await editor.GetPdfAsync();
                    await vm.ExportAsync("pdf", rendered, expectedRevision: revision, expectedDraftGeneration: generation, options: options);
                }
                else await vm.ExportAsync(selected.Extension, sheetId: vm.SelectedWorksheet?.Id, options: options);
                flyout.Hide();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { vm.ReportError(error); }
            finally { busy = false; Refresh(); }
        };
        Refresh(); return button;
    }
}
