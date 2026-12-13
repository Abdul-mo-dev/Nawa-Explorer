using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native document tools, paginated Word, virtual sheets, slide canvas, PDF and source views.</summary>
public sealed partial class DocumentView : UserControl, IDisposable
{
    private readonly DocumentTabViewModel vm;
    private readonly ContentControl body = new();
    private bool subscribed, rebuildQueued;
    private Control? persistentEditor;
    private string? persistentKind;

    public DocumentView(DocumentTabViewModel model)
    {
        vm = model; DataContext = vm;
        Bind(IsEnabledProperty, new Binding("IsClosing") { Source = vm, Converter = NativeUi.Invert });
        AttachedToVisualTree += (_, _) => { Subscribe(); Rebuild(); };
        DetachedFromVisualTree += (_, _) => { Unsubscribe(); };
        Rebuild();
        KeyDown += async (_, args) => { if (args.Key == Key.P && (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) { args.Handled = true; await PrintAsync(); } };
    }

    private void Subscribe()
    {
        if (subscribed) return;
        subscribed = true; vm.PropertyChanged += Changed; vm.Text.Changed += LanguageChanged;
    }
    private void Unsubscribe()
    {
        if (!subscribed) return;
        subscribed = false; vm.PropertyChanged -= Changed; vm.Text.Changed -= LanguageChanged;
    }
    private void LanguageChanged()
    {
        body.Content = null;
        if (persistentEditor is IDisposable disposable) disposable.Dispose();
        persistentEditor = null; QueueRebuild();
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTabViewModel.Structure) or nameof(DocumentTabViewModel.SelectedWorksheet)) QueueRebuild();
    }
    private void QueueRebuild()
    {
        if (rebuildQueued) return;
        rebuildQueued = true;
        Dispatcher.UIThread.Post(() => { rebuildQueued = false; if (subscribed) Rebuild(); }, DispatcherPriority.Background);
    }
    private void Rebuild()
    {
        if (body.Parent is Panel previous) previous.Children.Remove(body);
        var grid = new Grid { RowDefinitions = new("Auto,*") };
        var toolbar = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(12, 5) };
        var actions = NativeUi.Row(
            NativeUi.Action(vm.Text, "saveAs", vm.SaveAs, css: "quiet"),
            NativeUi.IconButton(vm.Text, "undo", "undo", vm.Undo),
            NativeUi.IconButton(vm.Text, "redo", "redo", vm.Redo));
        actions.Spacing = 3;
        var print = new Button { Content = NativeUi.Icon("print", 16), Width = 32, Height = 32, Padding = new(6) };
        print.Classes.Add("quiet"); AutomationProperties.SetName(print, vm.Text["print"]); ToolTip.SetTip(print, vm.Text["print"] + " · Ctrl+P");
        print.Click += async (_, _) => await PrintAsync(); actions.Children.Add(print);
        if (vm.Kind is "docs" or "sheets" or "slides" or "pdf" or "markdown" or "html") actions.Children.Add(ConversionMenu());
        toolbar.Children.Add(actions);
        var supportTitle = L("Format support", "対応する機能", "دعم التنسيق");
        var support = new Button { Content = NativeUi.Icon("info", 17), Width = 32, Height = 32, MinHeight = 32, Padding = new(6) };
        support.Classes.Add("quiet"); AutomationProperties.SetName(support, supportTitle); ToolTip.SetTip(support, supportTitle);
        var details = NativeUi.Stack(Label(supportTitle), Label(CapabilitySummary()));
        details.MaxWidth = 420;
        foreach (var warning in vm.Warnings.Concat(vm.Limitations).Distinct()) details.Children.Add(Label(warning));
        support.Flyout = new Flyout { Content = NativeUi.Scroll(details), Placement = PlacementMode.Bottom };
        var context = NativeUi.Row(support, NativeUi.Action(vm.Text, "fileChat", vm.OpenFileChat, css: "quiet", icon: "chat"));
        if (vm.Kind is "docs" or "pdf")
        {
            var askSelection = new Button { Content = L("Ask about selection", "選択範囲について質問", "اسأل عن التحديد"), Command = vm.OpenSelectionChat, Padding = new(8, 4) };
            askSelection.Classes.Add("quiet"); context.Children.Add(askSelection);
        }
        if (!vm.CanSave) { var readOnly = Label(L("Read only", "読み取り専用", "للقراءة فقط")); readOnly.Classes.Add("muted"); context.Children.Insert(0, readOnly); }
        Grid.SetColumn(context, 1); toolbar.Children.Add(context);
        var chrome = new Border { Child = toolbar }; chrome.Classes.Add("toolbar"); grid.Children.Add(chrome);
        body.Margin = new(14, 12); Grid.SetRow(body, 1); grid.Children.Add(body); Content = grid;
        if (persistentKind != vm.Kind) { if (persistentEditor is IDisposable previousEditor) previousEditor.Dispose(); persistentEditor = null; persistentKind = vm.Kind; }
        body.Content = vm.Kind switch
        {
            "markdown" or "html" => persistentEditor ??= new SourceDocumentView(vm),
            "text" => SourceEditor(),
            "docs" => persistentEditor ??= new WordEditorView(vm),
            "sheets" => persistentEditor ??= new SpreadsheetEditorView(vm),
            "slides" => persistentEditor ??= new SlideEditorView(vm),
            "pdf" => new PdfEditorView(vm),
            "image" => persistentEditor ??= new ImageEditorView(vm),
            "email" => persistentEditor ??= new EmailView(vm),
            _ => Label(L("This format has no native view.", "この形式のネイティブビューはありません。", "لا توجد معاينة أصلية لهذا التنسيق."))
        };
        vm.CaptureSelectionAsync = body.Content switch
        {
            WordEditorView word => _ => Task.FromResult(word.CaptureSelection()),
            PdfEditorView pdf => pdf.CaptureSelectionAsync,
            _ => null
        };
        vm.ReplaceCapturedSelection = body.Content is WordEditorView nativeWord ? nativeWord.ReplaceCapturedSelection : null;
    }
    private async Task PrintAsync()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            if (vm.HasLocalDraft) await vm.ApplyDraftsAsync();
            var revision = vm.Revision; var generation = vm.DraftGeneration; byte[] pdf;
            if (body.Content is IPdfDocumentEditor editor) pdf = await editor.GetPdfAsync();
            else if (Nawa.Documents.NativeDocumentRenderer.CanRenderPdf(vm.Kind)) pdf = await Nawa.Documents.NativeDocumentRenderer.RenderPdfAsync(vm.Kind, await vm.ReadBytesAsync());
            else
            {
                var source = new AvaloniaRichEditor.Controls.RichEditor { AllowLocalFileImages = false, AllowRemoteImagesOnPaste = false, DefaultFontFamily = "Inter", DefaultFontSize = 12 };
                source.LoadHtml("<pre>" + System.Net.WebUtility.HtmlEncode(vm.Content) + "</pre>"); using var output = new MemoryStream(); source.SavePdf(output); pdf = output.ToArray();
            }
            if (revision != vm.Revision || generation != vm.DraftGeneration) throw new InvalidOperationException(L("The document changed while preparing the print snapshot. Print again to use the current version.", "印刷データ作成中に文書が変更されました。現在の版で再度印刷してください。", "تغير المستند أثناء إعداد نسخة الطباعة. اطبع مرة أخرى لاستخدام النسخة الحالية."));
            await Printing.NativePrintService.PrintPdfAsync(owner, pdf, vm.Title, vm.Text.Language);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { vm.ReportError(error); }
    }
    private string CapabilitySummary() => vm.Kind switch
    {
        "docs" => L("Paginated document editing, formatting, tables, pictures, headers, tracked changes and PDF export. Check complex imported layouts before sharing.", "ページ表示で書式、表、画像、ヘッダー、変更履歴を編集し、PDF に出力できます。複雑な文書は共有前に表示を確認してください。", "حرّر المستند بصفحات فعلية مع التنسيق والجداول والصور والرؤوس وتعقّب التغييرات وتصدير PDF. راجع تخطيط المستندات المعقدة قبل مشاركتها."),
        "sheets" => L("Edit cells, calculate supported formulas, format ranges, sort/filter, build charts and pivots, and import/export tabular data. Unsupported formulas show an explicit calculation status.", "セル編集、対応する数式の計算、書式設定、並べ替え・フィルター、グラフ、ピボット、データ入出力に対応します。未対応の数式は計算状態を表示します。", "حرّر الخلايا واحسب الصيغ المدعومة ونسّق النطاقات وفرز البيانات وتصفيتها وأنشئ المخططات والجداول المحورية واستورد البيانات وصدّرها. تظهر حالة واضحة للصيغ غير المدعومة."),
        "slides" => L("Edit slides on a canvas, place text, shapes, pictures and tables, change notes/order, present slides, and export PDF or PNG. Complex imported effects may render differently.", "キャンバスでテキスト、図形、画像、表を配置し、ノートや順序を編集できます。スライドショーと PDF・PNG 出力に対応します。複雑な効果は元の表示と異なる場合があります。", "حرّر الشرائح على لوحة وأضف النصوص والأشكال والصور والجداول والملاحظات، ثم اعرضها وصدّر PDF أو PNG. قد تختلف معاينة التأثيرات المعقدة المستوردة."),
        "pdf" => L("View, arrange and merge pages; edit text, annotations and forms; redact content; recognize scanned text; and export a digitally signed copy.", "ページの表示・並べ替え・結合、テキスト・注釈・フォーム編集、墨消し、OCR、署名付きコピーの出力に対応します。", "اعرض الصفحات ورتّبها وادمجها وحرّر النصوص والتعليقات والنماذج ونقّح المحتوى وتعرّف على النص الممسوح وصدّر نسخة موقعة رقميًا."),
        "html" => L("Edit source or formatted content and preview with the operating system web component. Scripts and remote content are separate, opt-in preview options.", "ソースまたは書式付き内容を編集し、OS の Web コンポーネントでプレビューします。スクリプトと外部コンテンツは個別に有効化できます。", "حرّر المصدر أو المحتوى المنسق وعاينه بمكوّن الويب الخاص بالنظام. تشغيل البرامج النصية والمحتوى البعيد خياران منفصلان يفعّلهما المستخدم."),
        "markdown" => L("Edit Markdown with a native preview of tables, code, Mermaid diagrams, equations and images.", "Markdown を編集し、表、コード、Mermaid 図、数式、画像をネイティブでプレビューできます。", "حرّر Markdown مع معاينة أصلية للجداول والشيفرات ومخططات Mermaid والمعادلات والصور."),
        "image" => L("Image preview · read only", "画像プレビュー · 読み取り専用", "معاينة الصورة · للقراءة فقط"),
        _ => L("Changes stay in this tab until you save.", "変更は保存するまでこのタブ内に保持されます。", "تبقى التغييرات في علامة التبويب حتى تحفظها.")
    };

    private Control SourceEditor()
    {
        var editor = Editor("Content", vm); editor.IsReadOnly = !vm.CanSave; editor.FontFamily = FontFamily.Parse("Cascadia Code, Consolas, DejaVu Sans Mono, monospace");
        return editor;
    }
    public void Dispose() { Unsubscribe(); vm.CaptureSelectionAsync = null; vm.ReplaceCapturedSelection = null; if (persistentEditor is IDisposable disposable) disposable.Dispose(); }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private static Control Field(string label, Control value) { AutomationProperties.SetName(value, label); return NativeUi.Stack(Label(label), value); }
    private static TextBox Editor(string property, object source)
    {
        var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new(16), MinHeight = 120, VerticalContentAlignment = VerticalAlignment.Top };
        editor.Bind(TextBox.TextProperty, new Binding(property) { Source = source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }); return editor;
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private static string S(JsonObject value, string key, string fallback = "") => value[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : fallback;
    private static int N(JsonObject value, string key) => value[key] is JsonValue v && v.TryGetValue<int>(out var number) ? number : 0;
    private static double D(JsonObject value, string key) => value[key] is JsonValue v && v.TryGetValue<double>(out var number) ? number : 0;
}
