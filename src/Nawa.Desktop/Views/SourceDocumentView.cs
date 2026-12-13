using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using Markdig;
using Nawa.Desktop.Controls;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class SourceDocumentView : UserControl, IPdfDocumentEditor, IDisposable
{
    private const string FormattedDraftKey = "source.formatted";
    private static readonly MarkdownPipeline SimplePipeline = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();
    private readonly DocumentTabViewModel vm;
    private readonly TabControl tabs = new() { Name = "NawaSourceModes" };
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly List<WebPreview> webViews = [];
    private readonly List<MarkdownPresenter> markdownPreviews = [];
    private readonly List<CheckBox> remoteControls = [], scriptControls = [];
    private readonly SemaphoreSlim rendering = new(1, 1);
    private CancellationTokenSource lifetime = new();
    private bool scripts, remote, loadingRich, richEditing, subscribed, disposed, exporting, synchronizingOptions;
    private RichEditor? rich;
    private TextBox? sourceFallback, generatedSource;
    private TextBlock? formattedNotice;
    private WrapPanel? richToolbar;
    private Button? beginFormatted, applyFormatted, discardFormatted;
    private Expander? reviewFormatted;
    private string? loadedRichSource, editingBaseSource;
    private long editingBaseRevision;
    private FormattedDraft? formattedDraft;
    private MarkdownLinksView? linksView;

    public SourceDocumentView(DocumentTabViewModel model)
    {
        vm = model;
        tabs.Items.Add(new TabItem { Header = L("Source", "ソース", "المصدر"), Content = Source() });
        tabs.Items.Add(new TabItem { Header = L("Preview", "プレビュー", "معاينة"), Content = new ContentControl() });
        tabs.Items.Add(new TabItem { Header = L("Split", "分割", "تقسيم"), Content = new ContentControl() });
        tabs.Items.Add(new TabItem { Header = L("Formatted", "書式付き", "منسّق"), Content = new ContentControl() });
        if (vm.Kind == "markdown") tabs.Items.Add(new TabItem { Header = L("Links", "リンク", "الروابط"), Name = "NawaSourceLinksTab", Content = new ContentControl() });
        tabs.SelectionChanged += (_, args) => { if (args.Source == tabs) ActivateTab(); };
        var root = new Grid { RowDefinitions = new("Auto,*") }; root.Children.Add(SourceRibbon()); Grid.SetRow(tabs, 1); root.Children.Add(tabs); Content = root;
        AttachedToVisualTree += (_, _) =>
        {
            if (disposed) return;
            if (lifetime.IsCancellationRequested) { lifetime.Dispose(); lifetime = new(); }
            if (!subscribed) { vm.PropertyChanged += Changed; subscribed = true; }
            ActivateTab();
        };
        DetachedFromVisualTree += (_, _) => { Unsubscribe(); lifetime.Cancel(); previewTimer.Stop(); };
        previewTimer.Tick += (_, _) => { previewTimer.Stop(); RefreshWeb(); };
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private TextBox Source(bool readOnly = false)
    {
        var box = new TextBox { Name = readOnly ? "NawaSourceReadOnly" : "NawaSourceEditor", AcceptsReturn = true, AcceptsTab = true, IsReadOnly = readOnly || !vm.CanSave, TextWrapping = TextWrapping.NoWrap, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,DejaVu Sans Mono,monospace"), FontSize = 14 };
        box.Bind(TextBox.TextProperty, new Binding(nameof(vm.Content)) { Source = vm, Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay });
        if (!readOnly) sourceEditors.Add(box);
        return box;
    }
    private void ActivateTab()
    {
        if (tabs.SelectedItem is not TabItem { Content: ContentControl host }) return;
        if (host.Content is null)
        {
            if (tabs.SelectedIndex == 1) host.Content = Preview();
            else if (tabs.SelectedIndex == 2)
            {
                var split = new Grid { ColumnDefinitions = new("*,6,*") };
                split.Children.Add(Source()); var divider = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, HorizontalAlignment = HorizontalAlignment.Stretch }; Grid.SetColumn(divider, 1); split.Children.Add(divider);
                var preview = Preview(); Grid.SetColumn(preview, 2); split.Children.Add(preview); host.Content = split;
            }
            else if (tabs.SelectedIndex == 3) host.Content = Formatted();
            else if (tabs.SelectedIndex == 4 && vm.Kind == "markdown") host.Content = linksView = new MarkdownLinksView(vm);
        }
        if (tabs.SelectedIndex == 3) UpdateFormatted();
    }
    private Control Preview()
    {
        var root = new Grid { RowDefinitions = new("Auto,Auto,*") };
        var remoteCheck = new CheckBox { Content = L("Load remote content", "外部コンテンツを読み込む", "تحميل المحتوى البعيد"), IsChecked = remote };
        remoteControls.Add(remoteCheck); remoteCheck.IsCheckedChanged += (_, _) => ChangeOptions(remoteCheck.IsChecked == true, scripts);
        var actions = NativeUi.Wrap(remoteCheck);
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(6, 4, 6, 8), FontSize = 12 };
        description.Classes.Add("muted"); Grid.SetRow(description, 1); root.Children.Add(description);
        if (vm.Kind == "markdown")
        {
            var preview = new MarkdownPresenter { FollowLinkCommand = vm.OpenLink, DocumentBaseUri = DocumentUri(), AllowRemoteImages = remote };
            markdownPreviews.Add(preview); preview.Bind(MarkdownPresenter.TextProperty, new Binding(nameof(vm.Content)) { Source = vm });
            var scroll = new ScrollViewer { Content = preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; Grid.SetRow(scroll, 2); root.Children.Add(scroll);
            description.Text = L("PDF preserves the native preview with selectable text and vector drawing. Diagrams, math and embedded images retain their displayed appearance.", "PDF はネイティブの表示を選択可能な文字とベクター描画で保持します。図、数式、埋め込み画像も表示どおりに出力します。", "يحفظ PDF المعاينة الأصلية بنص قابل للتحديد ورسومات متجهة، وتحتفظ المخططات والمعادلات والصور المضمنة بمظهرها المعروض.");
        }
        else
        {
            description.Text = L("Scripts and remote requests are off by default. Local assets must stay inside this file’s folder; preview size is limited to 2 MB with assets.", "スクリプトと外部通信は初期状態では無効です。ローカル素材はこのファイルのフォルダー内に限定され、素材込みのプレビュー上限は 2 MB です。", "تكون النصوص البرمجية والطلبات البعيدة معطّلة افتراضيًا. يجب أن تبقى الأصول المحلية داخل مجلد الملف؛ وحدّ المعاينة مع الأصول هو 2 ميجابايت.");
            var scriptCheck = new CheckBox { Content = L("Run document scripts", "文書のスクリプトを実行", "تشغيل نصوص المستند البرمجية"), IsChecked = scripts };
            scriptControls.Add(scriptCheck); actions.Children.Add(scriptCheck); scriptCheck.IsCheckedChanged += (_, _) => ChangeOptions(remote, scriptCheck.IsChecked == true);
            var frame = new Grid(); var web = new NativeWebView(); var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(20), IsVisible = false };
            var state = new WebPreview(web, error); webViews.Add(state);
            string? pendingLink = null;
            var openLink = Button(L("Open selected link", "選択したリンクを開く", "فتح الرابط المحدد"), () => { if (pendingLink is not null && vm.OpenLink.CanExecute(pendingLink)) vm.OpenLink.Execute(pendingLink); return Task.CompletedTask; });
            openLink.IsEnabled = false; actions.Children.Add(openLink);
            void SelectLink(Uri? url) { if (url?.Scheme is not ("http" or "https" or "mailto")) return; pendingLink = url.ToString(); openLink.IsEnabled = true; ToolTip.SetTip(openLink, pendingLink); }
            web.NavigationStarted += (_, args) =>
            {
                var url = args.Request;
                // Only one native NavigateToString load is authorized. A document cannot navigate
                // to another data/about/file page to shed its CSP, even with scripts enabled.
                if (state.HostNavigationPending && (url is null || url.Scheme == "about" && url.AbsolutePath == "blank" || url.Scheme == "data" && url.OriginalString.Contains(state.Id, StringComparison.Ordinal)))
                { state.HostNavigationPending = false; return; }
                args.Cancel = true; SelectLink(url);
            };
            web.NewWindowRequested += (_, args) => { args.Handled = true; SelectLink(args.Request); };
            web.EnvironmentRequested += (_, args) => args.EnableDevTools = false;
            web.PropertyChanged += (_, args) =>
            {
                if (args.Property == NativeWebView.AdapterInfoProperty && web.AdapterInfo is Avalonia.Platform.DetailedWebViewAdapterInfo info && (!info.IsInstalled || !info.IsSupported || !string.IsNullOrEmpty(info.UnavailableReason)))
                { error.Text = L("HTML preview needs the operating system web component (WebView2 on Windows, WebKitGTK on Linux). ", "HTML プレビューには OS の Web コンポーネント（Windows は WebView2、Linux は WebKitGTK）が必要です。", "تحتاج معاينة HTML إلى مكوّن الويب للنظام (WebView2 على Windows وWebKitGTK على Linux). ") + info.UnavailableReason; web.IsVisible = false; error.IsVisible = true; }
            };
            web.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { if (!disposed && !exporting && TopLevel.GetTopLevel(web) is not null) NavigateCurrent(state); }, DispatcherPriority.Background);
            frame.Children.Add(web); frame.Children.Add(error); Grid.SetRow(frame, 2); root.Children.Add(frame);
        }
        actions.Children.Add(Button(L("Export PDF", "PDF に出力", "تصدير PDF"), ExportPdfAsync));
        root.Children.Add(actions); return root;
    }

    private async Task ExportPdfAsync()
    {
        await vm.PrepareChatSnapshotAsync();
        var revision = vm.Revision; var generation = vm.DraftGeneration;
        var pdf = await GetPdfAsync(lifetime.Token);
        await vm.ExportAsync("pdf", pdf, expectedRevision: revision, expectedDraftGeneration: generation);
    }
    public async Task<byte[]> GetPdfAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (vm.HasStagedDrafts) throw new InvalidOperationException(vm.Text["applyStagedEdits"]);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        var token = linked.Token;
        await rendering.WaitAsync(token);
        var source = vm.Content; var revision = vm.Revision; var generation = vm.DraftGeneration; var path = vm.Path; var useRemote = remote; var useScripts = scripts;
        void EnsureCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (vm.IsClosing || revision != vm.Revision || generation != vm.DraftGeneration || source != vm.Content || path != vm.Path || useRemote != remote || useScripts != scripts)
                throw new InvalidOperationException(L("The source or preview options changed during export. Export the current preview again.", "出力中にソースまたはプレビュー設定が変更されました。現在のプレビューを再度出力してください。", "تغيّر المصدر أو خيارات المعاينة أثناء التصدير. أعد تصدير المعاينة الحالية."));
        }
        exporting = true; previewTimer.Stop();
        try
        {
            EnsureCurrent();
            byte[] bytes;
            if (vm.Kind == "markdown") bytes = await NativeMarkdownPdfExporter.ExportAsync(source, DocumentUri(), useRemote, TopLevel.GetTopLevel(this) as Window, token);
            else
            {
                tabs.SelectedIndex = 1; ActivateTab();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
                var state = webViews.LastOrDefault(item => TopLevel.GetTopLevel(item.Web) is not null) ?? throw new InvalidOperationException(L("Open the HTML preview before exporting.", "出力前に HTML プレビューを開いてください。", "افتح معاينة HTML قبل التصدير."));
                if (state.Web.AdapterInfo is Avalonia.Platform.DetailedWebViewAdapterInfo info && (!info.IsInstalled || !info.IsSupported)) throw new InvalidOperationException(info.UnavailableReason ?? "The operating system HTML preview component is unavailable.");
                state.Id = Guid.NewGuid().ToString("N");
                Navigate(state, HtmlPreviewPolicy.Prepare(source, Path.GetDirectoryName(path), useScripts, useRemote, state.Id));
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    await WaitForHtmlAsync(state, EnsureCurrent, deadline.Token);
                    EnsureCurrent();
                    await using var input = await AwaitPrintAsync(state.Web.PrintToPdfStreamAsync(), deadline.Token);
                    bytes = await ReadPdfAsync(input, deadline.Token);
                    // The DOM token ties the printed browser page to this captured source, not an older load event.
                    var currentId = await state.Web.InvokeScript("document.documentElement.getAttribute('data-nawa-preview-id')").WaitAsync(deadline.Token);
                    if (ScriptValue(currentId) != state.Id) throw new InvalidOperationException("The HTML preview navigated during PDF export. Export the current preview again.");
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("The HTML preview did not become ready for PDF export within 30 seconds."); }
            }
            EnsureCurrent(); return bytes;
        }
        finally { exporting = false; rendering.Release(); if (!disposed && !lifetime.IsCancellationRequested) RefreshWeb(); }
    }
    private static async Task WaitForHtmlAsync(WebPreview state, Action ensureCurrent, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew(); string? previous = null; var stable = 0;
        const string script = "(function(){var d=document;return d.documentElement.getAttribute('data-nawa-preview-id')+'|'+d.readyState+'|'+Array.from(d.images).every(function(i){return i.complete;})+'|'+(!d.fonts||d.fonts.status==='loaded')+'|'+d.documentElement.scrollWidth+'|'+d.documentElement.scrollHeight;})()";
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested(); ensureCurrent();
            string? status;
            try { status = ScriptValue(await state.Web.InvokeScript(script).WaitAsync(cancellationToken)); }
            catch (InvalidOperationException) when (elapsed.Elapsed < TimeSpan.FromSeconds(2)) { await Task.Delay(100, cancellationToken); continue; }
            var ready = status?.StartsWith(state.Id + "|complete|true|true|", StringComparison.Ordinal) == true;
            if (ready && status == previous) stable++; else stable = 0;
            if (stable >= 2) return; previous = status;
            await Task.Delay(100, cancellationToken);
        }
    }
    private static string? ScriptValue(string? value)
    {
        if (value is null) return null;
        try { return JsonSerializer.Deserialize<string>(value); } catch (JsonException) { return value; }
    }
    private static async Task<byte[]> ReadPdfAsync(Stream input, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream(); var buffer = new byte[64 * 1024]; int count;
        while ((count = await input.ReadAsync(buffer, cancellationToken)) > 0)
        { if (output.Length + count > 64 * 1024 * 1024) throw new InvalidDataException("The rendered PDF exceeds 64 MB."); await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken); }
        var bytes = output.ToArray(); if (bytes.Length < 5 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) throw new InvalidDataException("The HTML preview did not return a PDF."); return bytes;
    }
    private static async Task<Stream> AwaitPrintAsync(Task<Stream> pending, CancellationToken cancellationToken)
    {
        try { return await pending.WaitAsync(cancellationToken); }
        catch
        {
            // Some OS print adapters cannot cancel their native operation. Dispose its eventual
            // stream even when the caller has already canceled or the readiness deadline elapsed.
            _ = pending.ContinueWith(task => { if (task.Status == TaskStatus.RanToCompletion) task.Result.Dispose(); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private Control Formatted()
    {
        rich = new RichEditor { Name = "NawaFormattedEditor", IsReadOnly = true, AllowLocalFileImages = false, AllowRemoteImagesOnPaste = false, DefaultFontFamily = "Inter", FontFamilyChoices = ["Inter"], DefaultFontSize = 12 };
        rich.Bind(RichEditor.DefaultForegroundProperty, new Binding(nameof(Foreground)) { Source = this });
        sourceFallback = Source(true); sourceFallback.IsVisible = false;
        formattedNotice = new TextBlock { Name = "NawaFormattedNotice", TextWrapping = TextWrapping.Wrap, Margin = new(6), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left };
        beginFormatted = Button(L("Enable simple formatting", "簡易書式編集を有効にする", "تفعيل التنسيق البسيط"), () => { editingBaseSource = vm.Content; editingBaseRevision = vm.Revision; richEditing = true; UpdateFormatted(); rich.Focus(); return Task.CompletedTask; });
        beginFormatted.Name = "NawaEnableFormatting";
        applyFormatted = Button(L("Apply formatted edits", "書式編集を適用", "تطبيق التعديلات المنسقة"), ApplyFormattedAsync); applyFormatted.Name = "NawaApplyFormatting";
        discardFormatted = Button(L("Discard formatted edits", "書式編集を破棄", "تجاهل التعديلات المنسقة"), () => { formattedDraft = null; richEditing = false; vm.ClearEditorDraft(FormattedDraftKey); loadedRichSource = null; UpdateFormatted(); return Task.CompletedTask; }); discardFormatted.Name = "NawaDiscardFormatting";
        generatedSource = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 200, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,DejaVu Sans Mono,monospace") };
        reviewFormatted = new Expander { Header = L("Review generated source", "生成されるソースを確認", "مراجعة المصدر الناتج"), Content = generatedSource, IsVisible = false };
        var actions = NativeUi.Wrap(beginFormatted, applyFormatted, discardFormatted, Button(L("Edit source", "ソースを編集", "تحرير المصدر"), () => { tabs.SelectedIndex = 0; return Task.CompletedTask; }));
        Task Edit(Action action) { action(); rich.Focus(); return Task.CompletedTask; }
        richToolbar = NativeUi.Wrap(Button(L("Bold", "太字", "عريض"), () => Edit(rich.ToggleBold)), Button(L("Italic", "斜体", "مائل"), () => Edit(rich.ToggleItalic)),
            Button(L("Bullets", "箇条書き", "تعداد نقطي"), () => Edit(rich.ToggleBullet)), Button(L("Numbering", "番号", "ترقيم"), () => Edit(rich.ToggleNumbering)),
            Button(L("Table", "表", "جدول"), () => Edit(() => rich.InsertTable(3, 3))), Button(L("Quote", "引用", "اقتباس"), () => Edit(rich.ToggleQuote)),
            Button(L("Undo typing", "入力を元に戻す", "تراجع عن الكتابة"), () => Edit(rich.Undo)), Button(L("Redo typing", "入力をやり直す", "إعادة الكتابة"), () => Edit(rich.Redo)));
        var toolbar = NativeUi.Stack(formattedNotice, actions, richToolbar, reviewFormatted);
        var editor = new Grid(); editor.Children.Add(new ScrollViewer { Content = rich, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); editor.Children.Add(sourceFallback);
        var root = new Grid { RowDefinitions = new("Auto,*") }; root.Children.Add(toolbar); Grid.SetRow(editor, 1); root.Children.Add(editor);
        var preserved = vm.GetEditorDraft(FormattedDraftKey);
        if (preserved.Length > 0)
        {
            try { formattedDraft = JsonSerializer.Deserialize<FormattedDraft>(preserved); }
            catch (JsonException) { vm.ReportError(new InvalidDataException("The preserved formatted draft could not be restored. Its source has not been replaced.")); }
            if (formattedDraft is { } draft) { editingBaseSource = draft.Source; editingBaseRevision = draft.Revision; richEditing = true; }
        }
        UpdateFormatted();
        rich.TextChanged += (_, _) =>
        {
            if (loadingRich || !richEditing || !vm.CanSave) return;
            try
            {
                if (editingBaseSource is not { } baseSource || baseSource != vm.Content || editingBaseRevision != vm.Revision) { UpdateFormatted(); return; }
                var markdown = new ReverseMarkdown.Converter(new ReverseMarkdown.Config { GithubFlavored = true }).Convert(rich.ToHtml());
                var candidate = vm.Kind == "markdown" ? markdown : SourceFormattingPolicy.ReplaceSimpleBody(baseSource, Markdown.ToHtml(markdown, SimplePipeline));
                if (candidate.Length > 2_000_000) throw new InvalidDataException("The formatted source exceeds the editor's two-million-character limit.");
                formattedDraft = candidate == baseSource ? null : new(baseSource, editingBaseRevision, candidate);
                vm.SetEditorDraft(FormattedDraftKey, formattedDraft is null ? "" : JsonSerializer.Serialize(formattedDraft));
                loadedRichSource = candidate; UpdateFormatted(false);
            }
            catch (Exception error) { rich.IsReadOnly = true; vm.ReportError(error); }
        };
        return root;
    }
    private Task ApplyFormattedAsync()
    {
        if (formattedDraft is not { } draft) return Task.CompletedTask;
        if (draft.Source != vm.Content || draft.Revision != vm.Revision) throw new InvalidOperationException(L("The source changed after formatted editing began. Discard the formatted draft and edit the current source.", "書式編集の開始後にソースが変更されました。書式の下書きを破棄して現在のソースを編集してください。", "تغيّر المصدر بعد بدء التنسيق. تجاهل المسودة المنسقة وعدّل المصدر الحالي."));
        var consumed = vm.GetEditorDraft(FormattedDraftKey);
        loadingRich = true;
        try { vm.Content = draft.Candidate; vm.ClearEditorDraft(FormattedDraftKey, consumed); formattedDraft = null; richEditing = false; loadedRichSource = null; }
        finally { loadingRich = false; }
        UpdateFormatted(); return Task.CompletedTask;
    }
    private void UpdateFormatted(bool reload = true)
    {
        if (rich is null || formattedNotice is null || beginFormatted is null || applyFormatted is null || discardFormatted is null || sourceFallback is null || richToolbar is null || reviewFormatted is null || generatedSource is null) return;
        var source = formattedDraft?.Source ?? vm.Content;
        var restriction = SourceFormattingPolicy.Restriction(vm.Kind, source);
        var conflict = richEditing && (editingBaseSource != vm.Content || editingBaseRevision != vm.Revision);
        var blocked = restriction is not null;
        rich.IsReadOnly = !richEditing || conflict || blocked || !vm.CanSave; rich.IsVisible = !blocked; sourceFallback.IsVisible = blocked;
        richToolbar.IsEnabled = !rich.IsReadOnly; richToolbar.IsVisible = !blocked;
        beginFormatted.IsVisible = !blocked && !richEditing && vm.CanSave;
        applyFormatted.IsVisible = discardFormatted.IsVisible = richEditing || vm.GetEditorDraft(FormattedDraftKey).Length > 0;
        applyFormatted.IsEnabled = formattedDraft is not null && !conflict && !blocked;
        reviewFormatted.IsVisible = formattedDraft is not null; generatedSource.Text = formattedDraft?.Candidate ?? "";
        formattedNotice.Text = conflict ? L("The source changed while a formatted draft was open. The draft is retained for review; discard it before editing the current source.", "書式の下書きを開いている間にソースが変更されました。下書きは確認用に保持されています。破棄してから現在のソースを編集してください。", "تغيّر المصدر أثناء وجود مسودة منسقة. تبقى المسودة للمراجعة؛ تجاهلها قبل تعديل المصدر الحالي.")
            : blocked ? L("This document contains source features that the simple formatter cannot preserve (for example diagrams, math, code, metadata, images, scripts or layout). Use Source or Split to edit it. Switching views does not alter the file.", "この文書には簡易書式編集では保持できない要素（図、数式、コード、メタデータ、画像、スクリプト、レイアウトなど）があります。ソースまたは分割で編集してください。表示の切り替えでファイルは変更されません。", "يحتوي المستند على عناصر لا يحفظها المنسّق البسيط، مثل المخططات أو المعادلات أو الشيفرة أو البيانات الوصفية أو الصور أو النصوص البرمجية أو التخطيط. حرّرها في المصدر أو العرض المقسّم. تبديل العرض لا يغيّر الملف.")
            : richEditing ? L("Formatted edits are a separate draft. Review the generated source, then Apply before Save or Export. Discard keeps the original source.", "書式編集は独立した下書きです。生成されるソースを確認し、保存・出力の前に適用してください。破棄すると元のソースが残ります。", "التعديلات المنسقة مسودة منفصلة. راجع المصدر الناتج ثم طبّق قبل الحفظ أو التصدير. التجاهل يبقي المصدر الأصلي.")
            : L("Simple formatting supports text, headings, bold, italic, lists, quotes, links and tables. Enabling it rewrites simple markup only when you Apply. Source preserves exact markup.", "簡易書式はテキスト、見出し、太字、斜体、リスト、引用、リンク、表に対応します。適用したときだけ簡易マークアップを書き直します。ソースでは元の記法を保持できます。", "يدعم التنسيق البسيط النص والعناوين والعريض والمائل والقوائم والاقتباسات والروابط والجداول. يعيد كتابة الترميز البسيط عند التطبيق فقط. يحفظ المصدر الترميز الدقيق.");
        var renderSource = formattedDraft?.Candidate ?? vm.Content;
        if (!reload || blocked || loadedRichSource == renderSource) return;
        loadingRich = true;
        try { rich.LoadHtml(vm.Kind == "markdown" ? Markdown.ToHtml(renderSource, SimplePipeline) : renderSource); loadedRichSource = renderSource; }
        finally { loadingRich = false; }
    }

    private void ChangeOptions(bool allowRemote, bool allowScripts)
    {
        if (synchronizingOptions || remote == allowRemote && scripts == allowScripts) return;
        remote = allowRemote; scripts = allowScripts; synchronizingOptions = true;
        try { foreach (var control in remoteControls) control.IsChecked = remote; foreach (var control in scriptControls) control.IsChecked = scripts; foreach (var preview in markdownPreviews) preview.AllowRemoteImages = remote; }
        finally { synchronizingOptions = false; }
        RefreshWeb();
    }
    private Uri? DocumentUri() => Uri.TryCreate(vm.Path, UriKind.Absolute, out var uri) ? uri : null;
    private void NavigateCurrent(WebPreview state)
    {
        try { state.Id = Guid.NewGuid().ToString("N"); Navigate(state, HtmlPreviewPolicy.Prepare(vm.Content, Path.GetDirectoryName(vm.Path), scripts, remote, state.Id)); }
        catch (Exception error)
        {
            // Revoking scripts/network must not leave a previous active page running when preparing
            // the replacement fails (for example because an image exceeded the preview bound).
            try { Navigate(state, HtmlPreviewPolicy.Prepare("<p></p>", Path.GetDirectoryName(vm.Path), false, false, state.Id)); }
            catch (Exception unavailable) when (unavailable is InvalidOperationException or NotSupportedException or IOException) { }
            state.Web.IsVisible = false; state.Error.Text = error.Message; state.Error.IsVisible = true;
        }
    }
    private static void Navigate(WebPreview state, string html)
    {
        state.Error.IsVisible = false; state.Web.IsVisible = true; state.HostNavigationPending = true; state.Web.NavigateToString(html);
    }
    private void RefreshWeb()
    {
        if (disposed || exporting) return;
        foreach (var state in webViews.Where(item => TopLevel.GetTopLevel(item.Web) is not null)) NavigateCurrent(state);
    }
    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(vm.Content) or nameof(vm.Path)) linksView?.MarkStale();
        if (args.PropertyName is not (nameof(vm.Content) or nameof(vm.Revision))) return;
        if (!loadingRich)
        {
            if (formattedDraft is null) richEditing = false;
            UpdateFormatted();
        }
        if (args.PropertyName == nameof(vm.Content) && webViews.Count > 0 && !exporting) { previewTimer.Stop(); previewTimer.Start(); }
    }
    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Padding = new(10, 5) };
        button.Click += async (_, _) => { var enabled = button.IsEnabled; button.IsEnabled = false; try { await action(); } catch (OperationCanceledException) { } catch (Exception error) { vm.ReportError(error); } finally { if (!disposed) { button.IsEnabled = enabled; UpdateFormatted(false); } } }; return button;
    }
    private void Unsubscribe() { if (!subscribed) return; vm.PropertyChanged -= Changed; subscribed = false; }
    public void Dispose()
    {
        if (disposed) return; disposed = true; previewTimer.Stop(); Unsubscribe(); lifetime.Cancel();
        foreach (var state in webViews) { try { state.Web.Stop(); } catch (InvalidOperationException) { } }
        Content = null; webViews.Clear(); markdownPreviews.Clear(); lifetime.Dispose();
    }
    private sealed class WebPreview(NativeWebView web, TextBlock error) { public NativeWebView Web { get; } = web; public TextBlock Error { get; } = error; public string Id { get; set; } = ""; public bool HostNavigationPending { get; set; } }
    private sealed record FormattedDraft(string Source, long Revision, string Candidate);
}
