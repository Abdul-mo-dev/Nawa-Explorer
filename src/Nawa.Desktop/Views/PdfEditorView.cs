using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>Native PDF page viewer, field editor, content editing, OCR and local signing.</summary>
public sealed partial class PdfEditorView : UserControl, IPdfDocumentEditor
{
    public async Task<byte[]> GetPdfAsync(CancellationToken cancellationToken = default) { await CommitTextObjectEditAsync(); if (vm.HasLocalDraft) await vm.ApplyDraftsAsync(); return await vm.ReadBytesAsync(cancellationToken); }
    private sealed class ViewState
    {
        public readonly NativeRibbon.State Ribbon = new();
        public bool ToolsOpen;
        public bool ShowThumbnails = true;
        public double Zoom = 1;
        public int Page = 1, Tab; public double X = 36, Y = 600, Width = 180, Height = 50; public byte[]? Font; public string FontName = "Helvetica"; public OcrResult? Ocr; public long OcrRevision = -1; public int OcrPage; public string Language = "auto";
        public PdfOcrBounds? RegionBounds; public JsonObject? RegionSnapshot; public int RegionPage; public long RegionRevision = -1, RegionGeneration = -1; public bool EditObjects;
        public int[] SelectedObjectIndices = []; public long SelectedObjectRevision = -1; public int SelectedObjectPage = 1; public string FindText = "";
        public WeakReference<PdfEditorView>? ActiveView;
        public bool CommittingText;
        public int? ResumeTextObjectIndex, OpenTextObjectIndex;
        public int TextObjectPage = 1, TextDraftIndex, TextDraftPage;
        public long TextDraftRevision = -1;
        public string? TextDraftValue;
    }
    private static readonly ConditionalWeakTable<DocumentTabViewModel, ViewState> States = new();
    private readonly DocumentTabViewModel vm; private readonly ViewState state; private readonly CancellationTokenSource lifetime = new();
    private readonly ContentControl preview = new(); private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap }; private readonly Grid toolContent = new() { Name = "NawaPdfTaskPane" };
    private readonly Grid main = new() { Name = "NawaPdfWorkspace", ColumnDefinitions = new("*,0"), RowDefinitions = new("*"), MinWidth = 0, MinHeight = 0 };
    private Bitmap? bitmap; private CancellationTokenSource? operationCancellation, regionCancellation; private bool busy;
    private ToggleButton? regionMode;
    private NumericUpDown? pageNumber;
    public event Action<JsonObject>? RegionCaptured;
    private readonly List<(NumericUpDown X, NumericUpDown Y, NumericUpDown Width, NumericUpDown Height)> areaInputs = [];
    private bool synchronizingAreas;
    private CheckBox? redactionReview;
    private JsonObject[] Pages => vm.Structure["pages"].Objects().ToArray();
    private JsonObject Page => Pages[Math.Clamp(state.Page - 1, 0, Math.Max(0, Pages.Length - 1))];
    public PdfEditorView(DocumentTabViewModel model)
    {
        vm = model; state = States.GetOrCreateValue(vm); state.ActiveView = new(this); DataContext = vm;
        state.EditObjects &= vm.CanSave;
        var pages = Pages; if (pages.Length == 0) { Content = Label(L("No readable PDF pages.", "読み取れる PDF ページがありません。", "لا توجد صفحات PDF قابلة للقراءة.")); return; }
        state.Page = Math.Clamp(state.Page, 1, pages.Length);
        var pager = pageNumber = new NumericUpDown { Minimum = 1, Maximum = pages.Length, Value = state.Page, Width = 48, ShowButtonSpinner = false, FormatString = "0" };
        pager.ValueChanged += async (_, _) => { try { await ChangePdfPageAsync((int)(pager.Value ?? 1)); } catch (Exception error) { pager.Value = state.Page; vm.ReportError(error); } };
        objectMode = new ToggleButton { Name = "pdf-object-edit", Content = L("Edit objects", "オブジェクトを編集", "تحرير العناصر"), IsChecked = state.EditObjects, IsEnabled = vm.CanSave };
        objectMode.IsCheckedChanged += async (_, _) =>
        {
            try
            {
                state.EditObjects = objectMode.IsChecked == true; objectMode.Classes.Set("ribbon-checked", state.EditObjects);
                if (state.EditObjects) { state.RegionBounds = null; state.RegionSnapshot = null; if (regionMode is not null) regionMode.IsChecked = false; state.Tab = 2; state.ToolsOpen = true; }
                else { await CommitTextObjectEditAsync([]); ClearObjectSelection(); }
                BuildTools(); await RefreshObjectsAsync();
            }
            catch (Exception error) { vm.ReportError(error); }
        };
        regionMode = new ToggleButton { Content = L("Select region for AI", "AI に渡す範囲を選択", "تحديد منطقة للذكاء الاصطناعي") };
        regionMode.IsCheckedChanged += (_, _) => { if (regionMode.IsChecked == true) { objectMode.IsChecked = false; status.Text = L("Drag a region on the page. Only its text or cropped picture will be prepared for chat.", "ページ上で範囲をドラッグしてください。その範囲の文字または切り抜いた画像だけを会話用に準備します。", "اسحب لتحديد منطقة في الصفحة. سيُجهّز نصها أو صورتها المقصوصة فقط للمحادثة."); } };
        objectMode.Classes.Set("ribbon-checked", state.EditObjects);
        pager.Name = "NawaPdfPageNumber"; NativeRibbon.Field(pager, 48); pager.Height = pager.MinHeight = 24;
        AutomationProperties.SetName(pager, L("Page number", "ページ番号", "رقم الصفحة"));
        var pageField = new Border { Child = pager, BorderThickness = new(1), CornerRadius = new(2), Height = 26 };
        pageField.Bind(Border.BorderBrushProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NawaBorder"));
        var previous = NativeRibbon.Icon(ReadAction(L("Previous page", "前のページ", "الصفحة السابقة"), () => { pager.Value = Math.Max(1, state.Page - 1); return Task.CompletedTask; }), "back");
        var next = NativeRibbon.Icon(ReadAction(L("Next page", "次のページ", "الصفحة التالية"), () => { pager.Value = Math.Min(pages.Length, state.Page + 1); return Task.CompletedTask; }), "forward");
        void PageButtons() { previous.IsEnabled = state.Page > 1; next.IsEnabled = state.Page < pages.Length; }
        pager.ValueChanged += (_, _) => PageButtons(); PageButtons();
        var actions = NativeRibbon.Create("NawaPdfRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"), state.Ribbon,
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"),
                NativeRibbon.AiGroup(vm),
                NativeRibbon.Section(L("Navigation", "移動", "التنقل"), "page", NativeRibbon.Column(NativeRibbon.Row(pageField, new TextBlock { Text = "/ " + pages.Length, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }), NativeRibbon.Row(previous, next))),
                NativeRibbon.Section(L("Selection", "選択", "التحديد"), "select", NativeRibbon.Large(regionMode, "select", L("Select region", "範囲を選択", "تحديد منطقة"))),
                NativeRibbon.Section(L("Find", "検索", "بحث"), "search", NativeRibbon.Large(ReadAction(L("Find / replace / add text", "検索／置換／文字を追加", "بحث واستبدال وإضافة نص"), () => SelectToolPanel(2)), "search", L("Find text", "文字を検索", "البحث عن نص"))),
                NativeRibbon.Section(L("Operation", "操作", "العملية"), "stop", NativeRibbon.Small(ReadAction(L("Stop", "停止", "إيقاف"), () => { operationCancellation?.Cancel(); return Task.CompletedTask; }), "stop"))),
            NativeRibbon.Tab(L("Edit", "編集", "تحرير"),
                NativeRibbon.Section(L("Objects", "オブジェクト", "العناصر"), "select", NativeRibbon.Large(objectMode, "select")),
                NativeRibbon.Section(L("Text", "文字", "النص"), "text", NativeRibbon.Large(ReadAction(L("Find / replace / add text", "検索／置換／文字を追加", "بحث واستبدال وإضافة نص"), () => SelectToolPanel(2)), "text", L("Edit text", "文字を編集", "تحرير النص")))),
            NativeRibbon.Tab(L("Pages", "ページ", "الصفحات"),
                NativeRibbon.Section(L("Organize pages", "ページを整理", "تنظيم الصفحات"), "page", NativeRibbon.Large(Edit(L("Add blank page", "空白ページを追加", "إضافة صفحة فارغة"), () => vm.ExecuteAsync("add_blank_page", new())), "page", L("Add page", "ページを追加", "إضافة صفحة")),
                    NativeRibbon.Column(NativeRibbon.Small(Edit(L("Rotate 90°", "90° 回転", "تدوير 90°"), () => vm.ExecuteAsync("rotate_page", new() { ["page"] = state.Page, ["degrees"] = (Page.Int("rotation") + 90) % 360 })), "rotate"),
                        NativeRibbon.Small(ReadAction(L("Reorder / extract / remove", "順序／抽出／削除", "ترتيب واستخراج وإزالة"), () => SelectToolPanel(0)), "page", L("Page tools", "ページ操作", "أدوات الصفحة")))),
                NativeRibbon.Section(L("Combine", "結合", "دمج"), "merge", NativeRibbon.Large(Edit(L("Merge PDFs", "PDF を結合", "دمج ملفات PDF"), MergeAsync), "merge"))),
            NativeRibbon.Tab(L("Comment", "注釈", "تعليق"), NativeRibbon.Section(L("Annotations", "注釈", "التعليقات"), "comment", NativeRibbon.Large(ReadAction(L("Page notes", "ページの注釈", "ملاحظات الصفحة"), () => SelectToolPanel(0)), "comment"), NativeRibbon.Large(ReadAction(L("Highlight text", "文字列を強調", "تمييز النص"), () => SelectToolPanel(2)), "highlight"))),
            NativeRibbon.Tab(L("Forms", "フォーム", "النماذج"), NativeRibbon.Section(L("Form fields", "フォームのフィールド", "حقول النماذج"), "form", NativeRibbon.Large(ReadAction(L("Fill / create / flatten fields", "入力／作成／フラット化", "ملء وإنشاء وتسطيح الحقول"), () => SelectToolPanel(1)), "form", L("Form fields", "フォーム", "حقول النموذج")))),
            NativeRibbon.Tab(L("Protect", "保護", "حماية"), NativeRibbon.Section(L("Redaction", "墨消し", "تنقيح"), "protect", NativeRibbon.Large(ReadAction(L("Review and redact", "確認して墨消し", "مراجعة وتنقيح"), () => SelectToolPanel(3)), "protect", L("Redact", "墨消し", "تنقيح"))), NativeRibbon.Section(L("Digital signature", "電子署名", "التوقيع الرقمي"), "sign", NativeRibbon.Large(ReadAction(L("Sign / inspect signatures", "署名／署名の確認", "توقيع وفحص التوقيعات"), () => SelectToolPanel(5)), "sign", L("Signatures", "署名", "التوقيعات")))),
            NativeRibbon.Tab("OCR", NativeRibbon.Section(L("Text recognition", "文字認識", "التعرف على النص"), "ocr", NativeRibbon.Large(ReadAction(L("Recognize / searchable layer", "認識／検索用テキスト層", "التعرف وطبقة النص القابلة للبحث"), () => SelectToolPanel(4)), "ocr", L("Recognize text", "文字を認識", "التعرف على النص")))), PdfViewTab());
        var scroll = new ScrollViewer { Content = preview, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; main.Children.Add(scroll); Grid.SetColumn(toolContent, 1); main.Children.Add(toolContent);
        main.SizeChanged += (_, _) => AdaptTools();
        var workspace = new Grid { ColumnDefinitions = new("Auto,*"), MinWidth = 0, MinHeight = 0 }; workspace.Children.Add(ThumbnailPane(pager)); Grid.SetColumn(main, 1); workspace.Children.Add(main);
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto"), MinWidth = 0, MinHeight = 0 }; layout.Children.Add(actions); Grid.SetRow(workspace, 1); layout.Children.Add(workspace); Grid.SetRow(status, 2); layout.Children.Add(status); status.FontSize = 12; status.Margin = new(6, 2); Content = layout;
        BuildTools(); AttachedToVisualTree += async (_, _) => await PreviewAsync();
        DetachedFromVisualTree += (_, _) => { lifetime.Cancel(); operationCancellation?.Cancel(); regionCancellation?.Cancel(); bitmap?.Dispose(); bitmap = null; CloseTextObjectEditor(false, preserveState: true); foreach (var item in thumbnailImages) item.Dispose(); thumbnailImages.Clear(); thumbnailCache.Clear(); };
    }
    /// <summary>The explicit region snapshot, invalidated by edits, page changes, or a newer drag.</summary>
    public JsonObject? CaptureSelection()
    {
        if (state.RegionSnapshot is { } snapshot && snapshot.Long("revision") == vm.Revision && snapshot.Long("draftGeneration") == vm.DraftGeneration && snapshot.Int("page") == state.Page) return snapshot.Copy();
        if (objectRevision != vm.Revision || SelectedObjects.Count == 0) return null;
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "pdf", ["revision"] = vm.Revision, ["draftGeneration"] = vm.DraftGeneration,
            ["page"] = state.Page, ["scope"] = "objects", ["objectIds"] = new JsonArray(SelectedObjects.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray()),
            ["text"] = textObjectEditor is not null ? textObjectEditor.Text : string.Join('\n', SelectedObjects.Select(item => item.Text)) };
    }
    public async Task<JsonObject?> CaptureSelectionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); if (CaptureSelection() is { } current) return current;
        if (state.RegionBounds is not { } bounds || state.RegionPage != state.Page || state.RegionRevision != vm.Revision || state.RegionGeneration != vm.DraftGeneration) return null;
        var page = state.Page; var revision = vm.Revision; var generation = vm.DraftGeneration;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        var captured = await PdfRegionCapture.CaptureAsync(await vm.ReadBytesAsync(linked.Token), page, bounds, linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        if (revision != vm.Revision || generation != vm.DraftGeneration || page != state.Page || state.RegionBounds != bounds) throw new InvalidOperationException(L("The document or selected region changed. Select the intended region again.", "文書または選択範囲が変更されました。目的の範囲をもう一度選択してください。", "تغيّر المستند أو المنطقة المحددة. حدّد المنطقة المطلوبة من جديد."));
        var snapshot = new JsonObject
        {
            ["documentId"] = vm.Id, ["kind"] = "pdf", ["revision"] = revision, ["draftGeneration"] = generation, ["page"] = page, ["text"] = captured.Text,
            ["rect"] = new JsonObject { ["x"] = bounds.X, ["y"] = bounds.Y, ["width"] = bounds.Width, ["height"] = bounds.Height },
            ["image"] = captured.Image is null ? null : new JsonObject { ["mimeType"] = "image/png", ["base64"] = Convert.ToBase64String(captured.Image), ["width"] = captured.ImageWidth, ["height"] = captured.ImageHeight }
        };
        state.RegionSnapshot = snapshot; return snapshot.Copy();
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static Control Field(string label, Control value) { AutomationProperties.SetName(value, label); return NativeUi.Stack(Label(label), value); }
    private Button Edit(string label, Func<Task> action) => new() { Content = label, Command = vm.CreateEditCommand(async () => { await CommitTextObjectEditAsync(); if (vm.HasLocalDraft) await vm.ApplyDraftsAsync(); await Run(action); }), HorizontalAlignment = HorizontalAlignment.Left };
    private Button ReadAction(string label, Func<Task> action) => new() { Content = label, Command = new AsyncCommand(action, onError: vm.ReportError), HorizontalAlignment = HorizontalAlignment.Left };
    private async Task Run(Func<Task> action)
    {
        if (busy) return; busy = true; toolContent.IsEnabled = false;
        try { await action(); }
        catch (OperationCanceledException) when (operationCancellation?.IsCancellationRequested == true || lifetime.IsCancellationRequested) { status.Text = vm.Text["stopped"]; }
        finally { busy = false; toolContent.IsEnabled = true; }
    }
    private Task SelectToolPanel(int index) { state.Tab = Math.Clamp(index, 0, 5); state.ToolsOpen = true; BuildTools(); return Task.CompletedTask; }
    private void AdaptTools()
    {
        toolContent.IsVisible = state.ToolsOpen;
        var below = main.Bounds.Width < 820;
        if (below)
        {
            if (main.RowDefinitions.Count != 2) main.RowDefinitions = new("*,0");
            main.ColumnDefinitions[1].Width = new GridLength(0);
            main.RowDefinitions[1].Height = new GridLength(state.ToolsOpen ? Math.Clamp(main.Bounds.Height * .42, 120, 220) : 0);
            Grid.SetColumn(toolContent, 0); Grid.SetRow(toolContent, 1);
        }
        else
        {
            if (main.RowDefinitions.Count != 1) main.RowDefinitions = new("*");
            main.ColumnDefinitions[1].Width = new GridLength(state.ToolsOpen ? 300 : 0);
            Grid.SetColumn(toolContent, 1); Grid.SetRow(toolContent, 0);
        }
    }
    private void BuildTools()
    {
        areaInputs.Clear();
        var title = state.Tab switch { 1 => L("Forms", "フォーム", "النماذج"), 2 => L("Text and objects", "文字とオブジェクト", "النص والعناصر"), 3 => L("Redact", "墨消し", "تنقيح"), 4 => "OCR", 5 => L("Digital signatures", "電子署名", "التوقيعات الرقمية"), _ => L("Pages and notes", "ページと注釈", "الصفحات والملاحظات") };
        var content = state.Tab switch { 1 => FormTools(), 2 => TextTools(), 3 => RedactTools(), 4 => OcrTools(), 5 => SignTools(), _ => PageTools() };
        var heading = new Grid { ColumnDefinitions = new("*,Auto"), Height = 28, Margin = new(8, 2) };
        heading.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Name = "NawaPdfCloseTools", Content = NativeUi.Icon("close", 12), Width = 24, Height = 24, MinHeight = 24, Padding = new(4) }; close.Classes.Add("quiet");
        AutomationProperties.SetName(close, L("Close task pane", "作業ウィンドウを閉じる", "إغلاق جزء المهام")); close.Click += (_, _) => { state.ToolsOpen = false; AdaptTools(); };
        Grid.SetColumn(close, 1); heading.Children.Add(close);
        var pane = new Grid { RowDefinitions = new("Auto,*"), MinWidth = 0, MinHeight = 0 }; pane.Children.Add(heading);
        var scroll = NativeUi.Scroll(content); scroll.Margin = new(8, 0); Grid.SetRow(scroll, 1); pane.Children.Add(scroll);
        toolContent.Children.Clear(); toolContent.Children.Add(pane); AdaptTools();
    }
    private Control PageTools()
    {
        var order = new TextBox { Text = string.Join(", ", Enumerable.Range(1, Pages.Length)), TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 65 };
        var subset = new TextBox { Text = state.Page.ToString() };
        var notes = NativeUi.Stack();
        foreach (var note in Page["annotations"].Objects())
        {
            var id = note.Text("id"); notes.Children.Add(NativeUi.Card(NativeUi.Stack(Label(note.Text("text")), Edit(L("Remove annotation", "注釈を削除", "إزالة التعليق"), () => vm.ExecuteAsync("delete_annotation", new() { ["page"] = state.Page, ["annotationId"] = id })))));
        }
        var noteInput = Draft("pdf.note." + state.Page, true);
        return NativeUi.Stack(Field(L("Page order (1, 3, 2…)", "ページの順序（1, 3, 2…）", "ترتيب الصفحات (1, 3, 2…)"), order), Edit(L("Apply order", "順序を適用", "تطبيق الترتيب"), () => vm.ExecuteAsync("reorder_pages", new() { ["pages"] = Numbers(order.Text) })),
            Edit(L("Merge another PDF…", "別の PDF を結合…", "دمج PDF آخر…"), MergeAsync),
            Field(L("Pages to export or remove", "書き出す・削除するページ", "الصفحات المراد تصديرها أو إزالتها"), subset),
            Edit(L("Export selected pages…", "選択したページを書き出す…", "تصدير الصفحات المحددة…"), async () => { var pages = Numbers(subset.Text).Select(item => item!.GetValue<int>()).ToArray(); await vm.PrepareChatSnapshotAsync(); var revision = vm.Revision; var generation = vm.DraftGeneration; var data = PdfWorkflows.ExtractPages(await vm.ReadBytesAsync(), pages); await vm.ExportAsync("pdf", data, expectedRevision: revision, expectedDraftGeneration: generation); }),
            Edit(L("Remove selected pages", "選択したページを削除", "إزالة الصفحات المحددة"), () => vm.ExecuteAsync("delete_pages", new() { ["pages"] = Numbers(subset.Text) })),
            Field(L("New page note", "ページへの新しい注釈", "ملاحظة جديدة للصفحة"), noteInput), Edit(L("Add note", "注釈を追加", "إضافة ملاحظة"), async () => { var key = "pdf.note." + state.Page; var text = noteInput.Text ?? ""; await vm.ExecuteAsync("add_annotation", new() { ["page"] = state.Page, ["text"] = text }); vm.ClearEditorDraft(key, text); }), notes);
    }
    private Control FormTools()
    {
        var panel = NativeUi.Stack(Label(L("Field values are included when you save. Flattening makes values permanent page content.", "入力値は保存時に反映されます。フラット化すると値がページの本文になります。", "تُضمّن قيم الحقول عند الحفظ. يحوّل التسطيح القيم إلى محتوى دائم في الصفحة.")));
        foreach (var field in vm.Structure["fields"].Objects())
        {
            var name = field.Text("name"); var key = "pdf.form." + name; var current = vm.PendingOperation(key)?["fields"]?[name]?.ToString() ?? field.Text("value");
            var input = new TextBox { Text = current, IsReadOnly = field.Bool("readOnly") || !vm.CanSave, PasswordChar = field.Bool("password") ? '•' : '\0' };
            input.TextChanged += (_, _) => vm.StageOperation(key, "fill_form", new() { ["fields"] = new JsonObject { [name] = input.Text ?? "" } });
            panel.Children.Add(Field(name + (field.Bool("required") ? " *" : ""), input));
            if (field["options"].Strings().Length > 0) panel.Children.Add(Label(string.Join(" / ", field["options"].Strings())));
        }
        panel.Children.Add(NativeUi.Action(vm.Text, "apply", vm.Apply)); panel.Children.Add(Edit(L("Flatten all form fields", "すべてのフォームをフラット化", "تسطيح جميع حقول النموذج"), async () => { if (vm.HasLocalDraft) await vm.ApplyDraftsAsync(); await vm.ExecuteAsync("flatten_form", new()); }));
        var nameInput = new TextBox(); var type = new ComboBox { ItemsSource = new[] { "text", "checkbox" }, SelectedIndex = 0 };
        panel.Children.Add(new Expander { Header = L("Add field to selected area", "選択範囲にフィールドを追加", "إضافة حقل في المنطقة المحددة"), Content = NativeUi.Stack(Field(L("Field name", "フィールド名", "اسم الحقل"), nameInput), type, AreaControls(), Edit(L("Add field", "フィールドを追加", "إضافة حقل"), () => { var args = Area(); args["name"] = nameInput.Text; args["type"] = type.SelectedItem?.ToString(); return vm.ExecuteAsync("add_form_field", args); })) }); return panel;
    }
    private Control TextTools()
    {
        var find = new TextBox { Text = state.FindText, MinHeight = 34 }; find.TextChanged += (_, _) => state.FindText = find.Text ?? "";
        var replace = Draft("pdf.replace"); var added = Draft("pdf.addText", true);
        return NativeUi.Stack(ObjectTools(), Label(L("Replacement removes the old glyphs and fits new text within the match. Inspect the page before saving.", "置換では元の文字を削除し、同じ範囲に新しい文字を収めます。保存前にページを確認してください。", "يزيل الاستبدال الأحرف القديمة ويضع النص الجديد ضمن المساحة المطابقة. راجع الصفحة قبل الحفظ.")),
            Field(L("Find text on this page", "このページ内で検索", "البحث في هذه الصفحة"), find), Field(L("Replace with", "置換後の文字列", "الاستبدال بـ"), replace),
            Edit(L("Replace text", "文字列を置換", "استبدال النص"), async () => { var a = find.Text ?? ""; var b = replace.Text ?? ""; var args = FontArgs(new() { ["page"] = state.Page, ["find"] = a, ["replace"] = b }); await vm.ExecuteAsync("replace_text", args); vm.ClearEditorDraft("pdf.find", a); vm.ClearEditorDraft("pdf.replace", b); }),
            Edit(L("Highlight matches", "一致する文字列を強調", "تمييز المطابقات"), async () => { var text = find.Text ?? ""; await vm.ExecuteAsync("highlight_text", new() { ["page"] = state.Page, ["text"] = text }); vm.ClearEditorDraft("pdf.find", text); }),
            Field(L("Add text in an area", "範囲に文字を追加", "إضافة نص داخل منطقة"), added), AreaControls(),
            Edit(L("Add text", "文字を追加", "إضافة النص"), async () => { var text = added.Text ?? ""; var args = FontArgs(Area()); args["text"] = text; await vm.ExecuteAsync("add_text", args); vm.ClearEditorDraft("pdf.addText", text); }), FontTools());
    }
    private Control RedactTools()
    {
        var find = Draft("pdf.redact"); var reviewed = new CheckBox { Content = L("I reviewed the text or area to remove.", "削除する文字列または範囲を確認しました。", "راجعت النص أو المنطقة المطلوب حذفها.") }; redactionReview = reviewed;
        find.TextChanged += (_, _) => reviewed.IsChecked = false;
        async Task Remove(bool area)
        {
            if (reviewed.IsChecked != true) throw new InvalidOperationException(L("Review and confirm the redaction first.", "墨消しの内容を確認してください。", "راجع التنقيح وأكّده أولًا."));
            var text = find.Text ?? ""; await vm.ExecuteAsync(area ? "redact_area" : "redact_text", area ? Area() : new() { ["text"] = text }); vm.ClearEditorDraft("pdf.redact", text);
        }
        return NativeUi.Stack(Label(L("Redaction deletes underlying text and image content. Hidden metadata, attachments and active content are also removed. Text redaction covers all pages. Save a reviewed copy before sharing.", "墨消しは本文や画像そのものを削除します。非表示の情報、添付ファイル、動作も除去します。文字列の墨消しは全ページが対象です。確認したコピーを保存してから共有してください。", "يحذف التنقيح النص والصور الفعلية، ويزيل البيانات الوصفية المخفية والمرفقات والمحتوى النشط. يشمل تنقيح النص جميع الصفحات. احفظ نسخة مراجعة قبل المشاركة.")), Field(L("Exact text to remove", "削除する正確な文字列", "النص المحدد المراد حذفه"), find), AreaControls(), reviewed,
            Edit(L("Remove text everywhere", "全ページから文字列を削除", "حذف النص من جميع الصفحات"), () => Remove(false)), Edit(L("Remove selected area", "選択範囲を削除", "حذف المنطقة المحددة"), () => Remove(true)));
    }
    private Control OcrTools()
    {
        var language = new OcrLanguagePicker(vm.Text.Language, state.Language);
        var text = new TextBox { Text = state.OcrPage == state.Page && state.OcrRevision == vm.Revision ? state.Ocr?.Text : "", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 160, MaxHeight = 360 };
        var review = new CheckBox { Content = L("I reviewed the recognized words.", "認識された文字列を確認しました。", "راجعت الكلمات التي تم التعرف عليها.") };
        var recognize = ReadAction(L("Recognize this page", "このページを文字認識", "التعرف على هذه الصفحة"), () => Run(async () =>
            {
                var revision = vm.Revision; var page = state.Page; operationCancellation?.Dispose(); operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); var bytes = await vm.ReadBytesAsync(operationCancellation.Token);
                var supplement = await PdfOcrExtraction.RecognizeAdditionalAsync(bytes, page, state.Language, operationCancellation.Token); var result = supplement.Result;
                if (revision != vm.Revision || page != state.Page) return; state.Ocr = result; state.OcrRevision = revision; state.OcrPage = page; text.Text = result.Text; review.IsChecked = false; status.Text = L("Windows OCR completed. Review the recognized text.", "Windows OCR が完了しました。認識された文字を確認してください。", "اكتمل Windows OCR. راجع النص الذي تم التعرف عليه.") + " (" + result.Language + ")" + (result.Warnings is { Count: > 0 } ? "\n" + string.Join("\n", result.Warnings) : "");
            }));
        recognize.IsEnabled = false; language.Changed += () => { state.Language = language.SelectedLanguage; recognize.IsEnabled = language.CanRecognize; };
        return NativeUi.Stack(Label(L("Recognize scanned text locally with Windows. Review words and numbers before adding a searchable layer. English, Japanese and Arabic text use bundled fonts when available; other scripts can use an explicitly chosen font.", "Windows でスキャン文字を端末上で認識します。検索用テキスト層を追加する前に文字や数値を確認してください。英語・日本語・アラビア語には同梱フォントを使用し、他の文字にはフォントを選択できます。", "تعرّف على النص الممسوح محليًا بواسطة Windows. راجع الكلمات والأرقام قبل إضافة طبقة قابلة للبحث. تستخدم النصوص الإنجليزية واليابانية والعربية الخطوط المرفقة عند توفرها؛ ويمكن اختيار خط صراحةً للنصوص الأخرى.")), language, recognize, text, review,
            Edit(L("Add searchable text layer", "検索用テキスト層を追加", "إضافة طبقة نص قابلة للبحث"), async () =>
            {
                if (state.Ocr is not { } ocr || state.OcrRevision != vm.Revision || state.OcrPage != state.Page || review.IsChecked != true) throw new InvalidOperationException(L("Recognize and review the current page first.", "現在のページを文字認識して確認してください。", "تعرّف على الصفحة الحالية وراجعها أولًا."));
                var crop = Crop(); var words = new JsonArray(ocr.Words.Select(word => OcrGeometry.ToPdf(word, ocr.Width, ocr.Height, crop.X, crop.Y, crop.Width, crop.Height, Page.Int("rotation"))).Select(word => (JsonNode)new JsonObject { ["text"] = word.Text, ["x"] = word.X, ["y"] = word.Y, ["width"] = word.Width, ["height"] = word.Height, ["rotation"] = word.Rotation }).ToArray());
                await vm.ExecuteAsync("add_ocr_text", FontArgs(new() { ["page"] = state.Page, ["words"] = words }));
            }), FontTools());
    }
    private Control SignTools()
    {
        var summary = NativeUi.Stack(Label(L("Create a cryptographic signature with your PKCS#12 (.pfx/.p12) certificate. The private key and password stay in this dialog; only the signed PDF is exported. Trust and revocation must be checked by the recipient.", "PKCS#12（.pfx/.p12）証明書で電子署名します。秘密鍵とパスワードはこの画面内だけで使用し、署名済み PDF のみを書き出します。証明書の信頼性と失効状況は受信者側で確認してください。", "أنشئ توقيعًا مشفّرًا بشهادة PKCS#12 (.pfx/.p12). يبقى المفتاح الخاص وكلمة المرور في هذه النافذة، ويُصدّر PDF الموقّع فقط. يجب على المستلم التحقق من الثقة والإلغاء.")), Edit(L("Sign and export…", "署名して書き出す…", "توقيع وتصدير…"), SignAsync));
        foreach (var signature in vm.Structure["signatures"].Objects()) summary.Children.Add(Label(signature.Text("signer") + "\n" + L("Integrity: ", "完全性: ", "سلامة التوقيع: ") + signature.Bool("integrityValid") + "\n" + L("Certificate trust not checked.", "証明書の信頼性は未検証です。", "لم يتم التحقق من الثقة بالشهادة.")));
        return summary;
    }
    private Control FontTools() => NativeUi.Stack(Label(L("Unicode text needs an embedded font containing its characters.", "日本語やアラビア語には対応する文字を含む埋め込みフォントが必要です。", "يحتاج النص العربي أو الياباني إلى خط مضمّن يحتوي على أحرفه.")), ReadAction(L("Choose font (.ttf/.otf)…", "フォントを選択（.ttf/.otf）…", "اختيار خط (.ttf/.otf)…"), async () => { var file = await PickAsync(L("Choose a font", "フォントを選択", "اختيار خط"), ["*.ttf", "*.otf"]); if (file is null) return; state.Font = await ReadFile(file, 20 * 1024 * 1024); state.FontName = file.Name; status.Text = state.FontName; }));
    private JsonObject FontArgs(JsonObject args) { if (state.Font is not null) args["fontBase64"] = Convert.ToBase64String(state.Font); return args; }
    private TextBox Draft(string key, bool multiline = false) { var box = new TextBox { Text = vm.GetEditorDraft(key), IsReadOnly = !vm.CanSave, AcceptsReturn = multiline, MinHeight = multiline ? 70 : 34, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap }; box.TextChanged += (_, _) => { if (vm.CanSave) vm.SetEditorDraft(key, box.Text ?? ""); }; return box; }
    private Control AreaControls()
    {
        NumericUpDown Number(double value, Action<double> changed) { var input = new NumericUpDown { Value = (decimal)value, Minimum = -10000, Maximum = 100000, FormatString = "0.#", Width = 120 }; input.ValueChanged += (_, _) => { if (synchronizingAreas) return; changed((double)(input.Value ?? 0)); SynchronizeAreas(); }; return input; }
        var xInput = Number(state.X, value => state.X = value); var yInput = Number(state.Y, value => state.Y = value); var widthInput = Number(state.Width, value => state.Width = value); var heightInput = Number(state.Height, value => state.Height = value);
        areaInputs.Add((xInput, yInput, widthInput, heightInput));
        return NativeUi.Stack(Label(L("Drag on the page to select an area, or enter unrotated PDF points from the bottom-left. Page rotation is handled automatically.", "ページをドラッグして範囲を選択するか、回転前の左下を原点とする PDF ポイントを入力してください。ページの回転は自動で補正します。", "اسحب في الصفحة لتحديد منطقة، أو أدخل نقاط PDF غير المدوّرة بدءًا من الزاوية السفلية اليسرى. يُراعى تدوير الصفحة تلقائيًا.")), NativeUi.Wrap(Field("X", xInput), Field("Y", yInput), Field(L("Width", "幅", "العرض"), widthInput), Field(L("Height", "高さ", "الارتفاع"), heightInput)));
    }
    private void SynchronizeAreas()
    {
        if (redactionReview is not null) redactionReview.IsChecked = false;
        synchronizingAreas = true;
        try { foreach (var (x, y, width, height) in areaInputs) { x.Value = (decimal)state.X; y.Value = (decimal)state.Y; width.Value = (decimal)state.Width; height.Value = (decimal)state.Height; } }
        finally { synchronizingAreas = false; }
    }
    private JsonObject Area() => new() { ["page"] = state.Page, ["x"] = state.X, ["y"] = state.Y, ["width"] = state.Width, ["height"] = state.Height };
    private (double X, double Y, double Width, double Height) Crop() { var crop = Page["cropBox"]; return (crop.Number("x"), crop.Number("y"), crop.Number("width", Page.Number("width")), crop.Number("height", Page.Number("height"))); }
    private async Task PreviewAsync()
    {
        try
        {
            var page = state.Page; var revision = vm.Revision; var bytes = await vm.ReadBytesAsync(lifetime.Token); var png = await PdfRendering.RenderPageAsync(bytes, page, 1400, lifetime.Token); if (lifetime.IsCancellationRequested || page != state.Page || revision != vm.Revision) return;
            using var memory = new MemoryStream(png); var next = new Bitmap(memory); bitmap?.Dispose(); bitmap = next;
            CloseTextObjectEditor(false, preserveState: true);
            var width = Math.Min(850, bitmap.PixelSize.Width) * state.Zoom; var height = width * (double)bitmap.PixelSize.Height / bitmap.PixelSize.Width;
            var image = new Image { Name = "pdf-page-image", Source = bitmap, Width = width, Height = height, Stretch = Stretch.Fill, Focusable = true }; var canvas = new Canvas { Name = "pdf-page-canvas", Width = width, Height = height }; var box = new Avalonia.Controls.Shapes.Rectangle { Stroke = Brushes.DodgerBlue, Fill = new SolidColorBrush(Color.FromArgb(35, 50, 130, 220)), StrokeThickness = 2, IsHitTestVisible = false }; canvas.Children.Add(image); canvas.Children.Add(box);
            Point? start = null;
            void Select(Point a, Point b)
            {
                var left = Math.Clamp(Math.Min(a.X, b.X), 0, width); var top = Math.Clamp(Math.Min(a.Y, b.Y), 0, height); var w = Math.Clamp(Math.Abs(b.X - a.X), 0, width - left); var h = Math.Clamp(Math.Abs(b.Y - a.Y), 0, height - top); Canvas.SetLeft(box, left); Canvas.SetTop(box, top); box.Width = w; box.Height = h;
                var crop = Crop(); var bounds = new PdfOcrBounds(crop.X, crop.Y, crop.Width, crop.Height); var first = OcrGeometry.ImageToPdfPoint(new(left, top), width, height, bounds, Page.Int("rotation")); var last = OcrGeometry.ImageToPdfPoint(new(left + w, top + h), width, height, bounds, Page.Int("rotation"));
                state.X = Math.Min(first.X, last.X); state.Y = Math.Min(first.Y, last.Y); state.Width = Math.Abs(first.X - last.X); state.Height = Math.Abs(first.Y - last.Y);
                SynchronizeAreas();
            }
            image.PointerPressed += (_, e) => { if (objectMode?.IsChecked == true || !e.GetCurrentPoint(image).Properties.IsLeftButtonPressed) return; start = e.GetPosition(image); e.Pointer.Capture(image); e.Handled = true; };
            image.PointerMoved += (_, e) => { if (start is { } origin) Select(origin, e.GetPosition(image)); };
            image.PointerReleased += async (_, e) =>
            {
                if (start is null) return;
                var dragged = start is not null; if (start is { } origin) Select(origin, e.GetPosition(image)); start = null; e.Pointer.Capture(null);
                if (!dragged || regionMode?.IsChecked != true || state.Width < 6 || state.Height < 6) return;
                regionMode.IsChecked = false; state.RegionBounds = new(state.X, state.Y, state.Width, state.Height); state.RegionPage = state.Page; state.RegionRevision = vm.Revision; state.RegionGeneration = vm.DraftGeneration; state.RegionSnapshot = null;
                regionCancellation?.Cancel(); regionCancellation?.Dispose(); regionCancellation = new();
                try
                {
                    var snapshot = await CaptureSelectionAsync(regionCancellation.Token); if (snapshot is null) return;
                    status.Text = L("Region prepared for AI. Review it in the document chat before sending.", "AI 用の範囲を準備しました。送信前に文書の会話で確認してください。", "جُهّزت المنطقة للذكاء الاصطناعي. راجعها في محادثة المستند قبل الإرسال."); RegionCaptured?.Invoke(snapshot);
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { vm.ReportError(error); status.Text = error.Message; }
            };
            image.PointerCaptureLost += (_, _) => start = null;
            preview.Content = canvas; InstallObjectInteractions(image, canvas, width, height); await RefreshObjectsAsync(bytes, page, revision);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!lifetime.IsCancellationRequested) preview.Content = Label(error.Message); }
    }
    private static JsonArray Numbers(string? value)
    {
        var numbers = (value ?? "").Split([',', ' ', ';', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(part => int.TryParse(part, out var number) ? number : throw new ArgumentException("Enter page numbers separated by commas.")).ToArray(); return new(numbers.Select(number => (JsonNode?)JsonValue.Create(number)).ToArray());
    }
    private async Task<IStorageFile?> PickAsync(string title, string[] patterns)
    {
        var top = TopLevel.GetTopLevel(this); if (top is null) return null; return (await top.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [new(title) { Patterns = patterns }], AllowMultiple = false })).FirstOrDefault();
    }
    private static async Task<byte[]> ReadFile(IStorageFile file, int limit)
    {
        await using var input = await file.OpenReadAsync(); using var memory = new MemoryStream(); var buffer = new byte[81920]; int count;
        while ((count = await input.ReadAsync(buffer)) > 0) { if (memory.Length + count > limit) throw new InvalidDataException("The selected file exceeds its size limit."); await memory.WriteAsync(buffer.AsMemory(0, count)); } return memory.ToArray();
    }
    private async Task MergeAsync()
    {
        var file = await PickAsync(L("Merge PDF", "PDF を結合", "دمج PDF"), ["*.pdf"]); if (file is null) return; var bytes = await ReadFile(file, 64 * 1024 * 1024); await vm.ExecuteAsync("merge_pages", new() { ["documents"] = new JsonArray(new JsonObject { ["base64"] = Convert.ToBase64String(bytes) }) });
    }
    private async Task SignAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return; await vm.PrepareChatSnapshotAsync();
        var file = (await owner.StorageProvider.OpenFilePickerAsync(new() { Title = L("Signing certificate", "署名用の証明書", "شهادة التوقيع"), FileTypeFilter = [new("PKCS#12") { Patterns = ["*.pfx", "*.p12"] }], AllowMultiple = false })).FirstOrDefault(); if (file is null) return;
        var password = new TextBox { PasswordChar = '•' }; var reason = new TextBox(); var dialog = new Window { Title = L("Sign PDF", "PDF に署名", "توقيع PDF"), Width = 420, Height = 310, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner }; NativeUi.Theme(dialog);
        var confirm = new Button { Content = L("Sign and export", "署名して書き出す", "توقيع وتصدير") }; confirm.Click += (_, _) => dialog.Close(true);
        dialog.Content = new Border { Padding = new(20), Child = NativeUi.Stack(Label(file.Name), Field(L("Certificate password", "証明書のパスワード", "كلمة مرور الشهادة"), password), Field(L("Reason (optional)", "理由（任意）", "السبب (اختياري)"), reason), confirm) };
        if (!await dialog.ShowDialog<bool>(owner)) { password.Text = ""; return; }
        var certificate = await ReadFile(file, 4 * 1024 * 1024); var secret = password.Text ?? ""; password.Text = "";
        try { var revision = vm.Revision; var generation = vm.DraftGeneration; var original = await vm.ReadBytesAsync(); var signed = await Task.Run(() => PdfWorkflows.Sign(original, certificate, secret, reason.Text ?? "")); await vm.ExportAsync("pdf", signed, expectedRevision: revision, expectedDraftGeneration: generation); }
        finally { CryptographicOperations.ZeroMemory(certificate); secret = ""; }
    }
}
