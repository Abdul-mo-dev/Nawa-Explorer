using Avalonia;
using System.ComponentModel;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Nawa.Presentation.ViewModels;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using SkiaSharp;

namespace Nawa.Desktop.Views;

/// <summary>The paginated editor operates on an in-memory document. All persistence belongs to Nawa's document session.</summary>
public sealed partial class WordEditorView : UserControl, IDisposable, IPdfDocumentEditor
{
    private readonly DocumentTabViewModel vm;
    private readonly ProEditDocumentEditor editor = new() { ZoomMode = ProEditDocumentZoomMode.PageWidth, IsEnabled = false };
    private readonly TextBlock status = new() { Margin = new(12, 4), TextWrapping = TextWrapping.Wrap };
    private readonly Func<byte[]> capture;
    private readonly Func<CancellationToken, Task<JsonObject?>> selectionCapture;
    private readonly Action<JsonObject, string> selectionReplacement;
    private bool loaded, loading, reloadPending;
    private string? copiedText;
    private byte[]? capturedBytes;
    private readonly CancellationTokenSource editorLifetime = new();
    private readonly HashSet<Window> wordWindows = new();
    private void TrackWordWindow(Window window) { wordWindows.Add(window); window.Closed += (_, _) => wordWindows.Remove(window); }
    public WordEditorView(DocumentTabViewModel model)
    {
        vm = model; capture = Capture;
        selectionCapture = cancellationToken => { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(CaptureSelection()); };
        selectionReplacement = ReplaceCapturedSelection;
        vm.CaptureSelectionAsync = selectionCapture; vm.ReplaceCapturedSelection = selectionReplacement;
        var root = new Grid { RowDefinitions = new("Auto,*,Auto") };
        var tabs = new TabControl { Items = { Tab(L("Home", "ホーム", "الصفحة الرئيسية"), Home()), Tab(L("Insert", "挿入", "إدراج"), Insert()), Tab(L("Layout", "レイアウト", "التخطيط"), LayoutTools()), Tab(L("Table", "表", "جدول"), TableTools()), Tab(L("Mailings", "差し込み", "المراسلات"), Mailings()), Tab(L("Review", "校閲", "مراجعة"), Review()) } };
        root.Children.Add(tabs);
        var scroller = new ScrollViewer { Content = editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroller, 1); root.Children.Add(scroller); Grid.SetRow(status, 2); root.Children.Add(status); Content = root;
        editor.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AttachedToVisualTree += async (_, _) => { vm.PropertyChanged += Changed; if (!loading) await LoadAsync(); if (loaded) vm.RegisterNativeEditor(capture); };
        DetachedFromVisualTree += (_, _) => { vm.PropertyChanged -= Changed; if (loaded) { try { vm.PreserveNativeDraft(capture); } catch (Exception error) { vm.ReportError(error); } } };
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private static TabItem Tab(string title, Control content) => new() { Header = title, Content = content, Padding = new(12, 4) };
    private Button Action(string text, Func<Task> action) { var button = new Button { Content = text, Padding = new(9, 5), MinHeight = 30 }; button.Click += async (_, _) => { try { await action(); } catch (Exception error) { vm.ReportError(error); } }; return button; }
    private Button Cmd(string text, string id, object? payload = null) => Action(text, () => Execute(id, payload));
    private async Task Execute(string id, object? payload = null)
    {
        if (!loaded || !vm.CanSave || mergeBusy) return;
        if (!await editor.DocumentHost.CommandRouter.ExecuteAsync(id, payload)) { status.Text = L("Select text, a table cell, or an object for this command.", "この操作の対象となるテキスト、セル、またはオブジェクトを選択してください。", "حدد نصًا أو خلية أو عنصرًا لهذا الأمر."); return; }
        editor.Focus(); UpdateStatus();
    }
    private Control Home()
    {
        var font = new ComboBox { ItemsSource = new[] { "Aptos", "Arial", "Calibri", "Times New Roman", "Yu Gothic", "Meiryo", "Noto Sans", "Noto Naskh Arabic" }, SelectedIndex = 0, MinWidth = 140 };
        var size = new NumericUpDown { Minimum = 5, Maximum = 200, Value = 11, Increment = 1, Width = 76, ShowButtonSpinner = false };
        ToolTip.SetTip(size, L("Font size", "文字サイズ", "حجم الخط"));
        font.SelectionChanged += async (_, _) => { if (loaded) await Execute(EditorHomeCommandIds.Font.FamilySet, font.SelectedItem?.ToString()); };
        size.ValueChanged += async (_, _) => { if (loaded && size.Value is { } value) await Execute(EditorHomeCommandIds.Font.SizeSet, (float)value); };
        var styles = new ComboBox { ItemsSource = new[] { "Normal", "Title", "Heading1", "Heading2", "Heading3", "Quote" }, SelectedIndex = 0, MinWidth = 120 };
        styles.SelectionChanged += async (_, _) => { if (loaded) await Execute(EditorHomeCommandIds.Styles.Apply, styles.SelectedItem?.ToString()); };
        return NativeUi.Wrap(font, size, styles,
            Cmd(L("Bold", "太字", "عريض"), EditorHomeCommandIds.Font.BoldToggle), Cmd(L("Italic", "斜体", "مائل"), EditorHomeCommandIds.Font.ItalicToggle), Cmd(L("Underline", "下線", "تسطير"), EditorHomeCommandIds.Font.UnderlineToggle),
            Cmd(L("Bullets", "箇条書き", "تعداد نقطي"), EditorHomeCommandIds.Paragraph.ListBullets), Cmd(L("Numbering", "番号", "ترقيم"), EditorHomeCommandIds.Paragraph.ListNumbering),
            Cmd(L("Left to right", "左から右", "من اليسار إلى اليمين"), EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { Bidi = false }),
            Cmd(L("Right to left", "右から左", "من اليمين إلى اليسار"), EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { Bidi = true }),
            Cmd(L("Left", "左揃え", "يسار"), EditorHomeCommandIds.Paragraph.AlignLeft), Cmd(L("Center", "中央揃え", "وسط"), EditorHomeCommandIds.Paragraph.AlignCenter), Cmd(L("Right", "右揃え", "يمين"), EditorHomeCommandIds.Paragraph.AlignRight),
            Action(L("Copy", "コピー", "نسخ"), () => ClipboardAsync(false, false)), Action(L("Paste", "貼り付け", "لصق"), () => ClipboardAsync(true, false)),
            Cmd(L("Undo typing", "入力を元に戻す", "تراجع عن الكتابة"), EditorHomeCommandIds.Editing.Undo), Cmd(L("Redo typing", "入力をやり直す", "إعادة الكتابة"), EditorHomeCommandIds.Editing.Redo));
    }
    private Control Insert()
    {
        var rows = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 3, Width = 90, ShowButtonSpinner = false };
        var columns = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 3, Width = 90, ShowButtonSpinner = false };
        var table = new Button { Content = L("Table", "表", "جدول") };
        table.Flyout = new Flyout { Content = NativeUi.Stack(new TextBlock { Text = L("Rows × columns", "行 × 列", "صفوف × أعمدة") }, NativeUi.Row(rows, columns), Action(L("Insert", "挿入", "إدراج"), () => Execute(EditorInsertCommandIds.Tables.InsertTable, new EditorTableInsertRequest((int)(rows.Value ?? 3), (int)(columns.Value ?? 3))))) };
        var link = new TextBox { PlaceholderText = "https://", Width = 240 };
        var linkButton = new Button { Content = L("Link", "リンク", "رابط"), Flyout = new Flyout { Content = NativeUi.Stack(link, Action(L("Insert link", "リンクを挿入", "إدراج رابط"), async () => { if (!Uri.TryCreate(link.Text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto")) throw new ArgumentException(L("Enter a web or email address.", "Web またはメールのアドレスを入力してください。", "أدخل عنوان ويب أو بريد إلكتروني.")); await Execute(EditorInsertCommandIds.Links.Hyperlink, new EditorHyperlinkInsertRequest(uri.ToString(), null, null, null)); })) } };
        return NativeUi.Wrap(table, Action(L("Picture", "画像", "صورة"), InsertImage), Action(L("Picture properties", "画像のプロパティ", "خصائص الصورة"), PictureProperties), linkButton, EquationTools(), ContentControlTools(),
            Cmd(L("Page break", "改ページ", "فاصل صفحة"), EditorInsertCommandIds.Pages.PageBreak),
            Cmd(L("Page number", "ページ番号", "رقم الصفحة"), EditorInsertCommandIds.HeaderFooter.PageNumber, new EditorPageNumberInsertRequest(true, true)),
            HeaderFooterButton(false), HeaderFooterButton(true));
    }
    private Control HeaderFooterButton(bool footer)
    {
        var title = footer ? L("Footer", "フッター", "تذييل الصفحة") : L("Header", "ヘッダー", "رأس الصفحة");
        var input = new TextBox { MinWidth = 300, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = title };
        var button = new Button { Content = title };
        button.Flyout = new Flyout { Content = NativeUi.Stack(input, Action(L("Apply", "適用", "تطبيق"), async () =>
        {
            await Execute(footer ? EditorInsertCommandIds.HeaderFooter.Footer : EditorInsertCommandIds.HeaderFooter.Header,
                new EditorHeaderFooterUpdateRequest(new Block[] { new ParagraphBlock(input.Text ?? "") }));
            button.Flyout?.Hide();
        })) };
        return button;
    }
    private Control LayoutTools()
    {
        var zoom = new Slider { Minimum = 25, Maximum = 250, Value = 100, Width = 160 };
        var marks = new CheckBox { Name = "NawaWordFormattingMarks", Content = L("Formatting marks", "編集記号", "علامات التنسيق") };
        marks.IsCheckedChanged += (_, _) => editor.ShowInvisibles = marks.IsChecked == true;
        zoom.ValueChanged += (_, _) => editor.Zoom = (float)(zoom.Value / 100);
        return NativeUi.Wrap(Cmd(L("Portrait", "縦", "عمودي"), EditorLayoutCommandIds.PageSetup.Orientation, new EditorPageOrientationRequest(PageOrientation.Portrait)),
            Cmd(L("Landscape", "横", "أفقي"), EditorLayoutCommandIds.PageSetup.Orientation, new EditorPageOrientationRequest(PageOrientation.Landscape)),
            Cmd("A4", EditorLayoutCommandIds.PageSetup.Size, new EditorPageSizeRequest(793.7f, 1122.52f)), Cmd("Letter", EditorLayoutCommandIds.PageSetup.Size, new EditorPageSizeRequest(816, 1056)),
            Cmd(L("Normal margins", "標準の余白", "هوامش عادية"), EditorLayoutCommandIds.PageSetup.Margins, new EditorPageMarginsRequest(96, 96, 96, 96)),
            Cmd(L("Narrow margins", "狭い余白", "هوامش ضيقة"), EditorLayoutCommandIds.PageSetup.Margins, new EditorPageMarginsRequest(48, 48, 48, 48)),
            Cmd(L("Two columns", "2 段組み", "عمودان"), EditorLayoutCommandIds.PageSetup.Columns, new EditorColumnLayoutRequest(2)), marks, zoom,
            Action(L("Fit page", "ページに合わせる", "ملاءمة الصفحة"), () => { editor.ZoomMode = ProEditDocumentZoomMode.WholePage; return Task.CompletedTask; }),
            Action(L("Export PDF", "PDF に出力", "تصدير PDF"), ExportPdf));
    }
    private Control TableTools() => NativeUi.Wrap(
        Cmd(L("Row above", "上に行", "صف أعلاه"), EditorTableCommandIds.Rows.InsertAbove), Cmd(L("Row below", "下に行", "صف أدناه"), EditorTableCommandIds.Rows.InsertBelow),
        Cmd(L("Column left", "左に列", "عمود يسار"), EditorTableCommandIds.Columns.InsertLeft), Cmd(L("Column right", "右に列", "عمود يمين"), EditorTableCommandIds.Columns.InsertRight),
        Cmd(L("Delete row", "行を削除", "حذف صف"), EditorTableCommandIds.Rows.Delete), Cmd(L("Delete column", "列を削除", "حذف عمود"), EditorTableCommandIds.Columns.Delete),
        Cmd(L("Merge cells", "セルを結合", "دمج خلايا"), EditorTableCommandIds.Merge.Cells), Cmd(L("Split cells", "セルを分割", "تقسيم خلايا"), EditorTableCommandIds.Merge.Split),
        Cmd(L("Fit contents", "内容に合わせる", "ملاءمة المحتوى"), EditorTableCommandIds.Layout.AutoFitContents), Cmd(L("Repeat header", "見出し行を繰り返す", "تكرار رأس الجدول"), EditorTableCommandIds.Layout.RepeatHeaderRows), TableAppearance());
    private Control Review()
    {
        var find = new TextBox { Width = 170, PlaceholderText = L("Find", "検索", "بحث") };
        var replacement = new TextBox { Width = 170, PlaceholderText = L("Replace with", "置換後", "استبدال بـ") };
        return NativeUi.Wrap(CommentTools(), find, replacement,
            Action(L("Find next", "次を検索", "بحث عن التالي"), () => Execute(EditorHomeCommandIds.Editing.Find, new EditorFindQuery(find.Text ?? ""))),
            Action(L("Replace", "置換", "استبدال"), () => Execute(EditorHomeCommandIds.Editing.Replace, new EditorReplaceQuery(find.Text ?? "", replacement.Text ?? ""))),
            Action(L("Replace all", "すべて置換", "استبدال الكل"), () => Execute(EditorHomeCommandIds.Editing.ReplaceAll, new EditorReplaceQuery(find.Text ?? "", replacement.Text ?? ""))),
            Cmd(L("Track changes", "変更履歴", "تعقّب التغييرات"), EditorReviewCommandIds.Tracking.TrackChangesToggle),
            Cmd(L("Accept change", "変更を承諾", "قبول التغيير"), EditorReviewCommandIds.Changes.Accept), Cmd(L("Reject change", "変更を拒否", "رفض التغيير"), EditorReviewCommandIds.Changes.Reject),
            Cmd(L("Accept all", "すべて承諾", "قبول الكل"), EditorReviewCommandIds.Changes.AcceptAll), Cmd(L("Reject all", "すべて拒否", "رفض الكل"), EditorReviewCommandIds.Changes.RejectAll));
    }
    private async Task LoadAsync()
    {
        if (loading) { reloadPending = true; return; }
        loading = true; editor.IsEnabled = false;
        try
        {
            var bytes = await vm.ReadEditingBytesAsync();
            if (loaded && capturedBytes is not null && bytes.AsSpan().SequenceEqual(capturedBytes)) return;
            var document = Nawa.Documents.NativeWordDocumentCodec.Load(bytes);
            document.Macros.IsTrusted = false;
            foreach (var macro in document.Macros.Items) macro.IsTrusted = false;
            editor.DocumentHost.EditorSession.Changed -= EditorChanged;
            editor.Document = document;
            Nawa.Documents.NativeDocumentFonts.Apply(editor.DocumentHost);
            editor.DocumentHost.EditorSession.Changed += EditorChanged;
            capturedBytes = bytes;
            editor.IsReadOnly = !vm.CanSave;
            vm.RegisterNativeEditor(capture); loaded = true; UpdateStatus();
        }
        catch (Exception error) { status.Text = error.Message; vm.ReportError(error); }
        finally { loading = false; editor.IsEnabled = loaded; if (reloadPending) { reloadPending = false; await LoadAsync(); } }
    }
    private void UpdateStatus() => status.Text = $"{editor.DocumentHost.Layout.Pages.Count} {L("pages", "ページ", "صفحات")} · {L("Changes are saved with the document tab.", "変更は文書タブの保存操作で保存されます。", "تُحفظ التغييرات عند حفظ علامة تبويب المستند.")}";
    private void EditorChanged(object? sender, EventArgs args)
    {
        if (!loading && loaded && editor.DocumentHost.EditorSession is IEditorChangeInfo { LastChangeKind: EditorChangeKind.Content })
        { vm.NativeEditorChanged(); UpdateStatus(); }
    }
    private byte[] Capture() { capturedBytes = Nawa.Documents.NativeWordDocumentCodec.Save(editor.DocumentHost.Document); return capturedBytes; }
    private async void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DocumentTabViewModel.Structure) && !vm.HasLocalDraft) await LoadAsync();
    }
    private async Task InsertImage()
    {
        var top = TopLevel.GetTopLevel(this); if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, Title = L("Insert picture", "画像を挿入", "إدراج صورة"), FileTypeFilter = [FilePickerFileTypes.ImageAll] });
        if (files.Count == 0) return;
        await using var input = await files[0].OpenReadAsync(); using var memory = new MemoryStream();
        var buffer = new byte[65536]; int count;
        while ((count = await input.ReadAsync(buffer)) > 0)
        {
            if (memory.Length + count > 16 * 1024 * 1024) throw new InvalidDataException(L("Choose an image smaller than 16 MB.", "16 MB 未満の画像を選択してください。", "اختر صورة أصغر من 16 ميجابايت."));
            memory.Write(buffer, 0, count);
        }
        var data = memory.ToArray(); using var codec = SKCodec.Create(new MemoryStream(data, false)) ?? throw new InvalidDataException("Invalid image.");
        if (codec.Info.Width < 1 || codec.Info.Height < 1 || (long)codec.Info.Width * codec.Info.Height > 40_000_000) throw new InvalidDataException("Images are limited to 40 million pixels.");
        using var bitmap = SKBitmap.Decode(data) ?? throw new InvalidDataException("Invalid image.");
        var width = Math.Min(600, bitmap.Width); var height = width * (float)bitmap.Height / bitmap.Width;
        var contentType = codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? "image/jpeg" : "image/png";
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png))
        { using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100); data = encoded.ToArray(); }
        await Execute(EditorInsertCommandIds.Illustrations.Pictures, new EditorImageInsertRequest(data, width, height, contentType));
    }
    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || e.Key is not (Key.C or Key.V or Key.X)) return;
        e.Handled = true; try { await ClipboardAsync(e.Key == Key.V, e.Key == Key.X); } catch (Exception error) { vm.ReportError(error); }
    }
    private async Task ClipboardAsync(bool paste, bool cut)
    {
        if (!loaded || TopLevel.GetTopLevel(this)?.Clipboard is not { } systemClipboard) return;
        var local = editor.DocumentHost.Services.GetRequired<IClipboardService>();
        if (paste)
        {
            var text = await systemClipboard.TryGetTextAsync();
            if (text != copiedText) local.SetText(text ?? "");
            await Execute(EditorHomeCommandIds.Clipboard.Paste);
        }
        else
        {
            if (editor.DocumentHost.Services.GetRequired<ISelectionTextService>().TryGetSelectionText(out var text)) { copiedText = text; await systemClipboard.SetTextAsync(text); }
            await editor.DocumentHost.CommandRouter.ExecuteAsync(cut ? EditorHomeCommandIds.Clipboard.Cut : EditorHomeCommandIds.Clipboard.Copy);
        }
    }
    /// <summary>A snapshot of only the user's actual native selection, pinned to the current draft.</summary>
    public JsonObject? CaptureSelection()
    {
        if (!loaded || !editor.DocumentHost.Services.GetRequired<ISelectionTextService>().TryGetSelectionText(out var text) || string.IsNullOrEmpty(text)) return null;
        if (text.Length > 64_000) throw new InvalidOperationException("Select at most 64,000 characters for a focused request.");
        var ranges = new JsonArray();
        foreach (var value in editor.DocumentHost.EditorSession.SelectionRanges)
        {
            var range = value.Normalize(); if (range.IsEmpty) continue;
            ranges.Add(new JsonObject { ["startParagraph"] = range.Start.ParagraphIndex, ["startOffset"] = range.Start.Offset,
                ["endParagraph"] = range.End.ParagraphIndex, ["endOffset"] = range.End.Offset });
        }
        return new JsonObject { ["documentId"] = vm.Id, ["kind"] = "docs", ["revision"] = vm.Revision,
            ["draftGeneration"] = vm.DraftGeneration, ["text"] = text, ["ranges"] = ranges };
    }
    public void ReplaceCapturedSelection(JsonObject snapshot, string replacement)
    {
        ArgumentNullException.ThrowIfNull(snapshot); ArgumentNullException.ThrowIfNull(replacement);
        if (!loaded || !vm.CanSave || mergeBusy || replacement.Length > 2_000_000) throw new InvalidOperationException("The selection cannot be replaced in this document.");
        var current = CaptureSelection();
        if (current is null || !JsonNode.DeepEquals(current, snapshot)) throw new InvalidOperationException("The document or selection changed after capture. Select the intended text again.");
        editor.DocumentHost.InsertText(replacement); editor.Focus(); UpdateStatus();
    }

    private async Task ExportPdf()
    {
        var revision = vm.Revision; var generation = vm.DraftGeneration;
        await vm.ExportAsync("pdf", await GetPdfAsync(), expectedRevision: revision, expectedDraftGeneration: generation);
    }
    public async Task<byte[]> GetPdfAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); if (!loaded) await LoadAsync();
        if (!loaded) throw new InvalidOperationException("The document has not finished loading.");
        using var stream = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(stream))
        {
            var host = editor.DocumentHost;
            foreach (var page in host.Layout.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var canvas = pdf.BeginPage(page.Bounds.Width * .75f, page.Bounds.Height * .75f);
                canvas.Scale(.75f); canvas.Translate(-page.Bounds.X, -page.Bounds.Y); canvas.ClipRect(new SKRect(page.Bounds.X, page.Bounds.Y, page.Bounds.Right, page.Bounds.Bottom));
                host.Renderer.Render(canvas, host.Document, host.Layout, new ProEdit.Rendering.RenderOptions { ShowCaret = false, UsePictureCache = false, VisibleBounds = page.Bounds });
                pdf.EndPage();
            }
            pdf.Close();
        }
        return stream.ToArray();
    }
    public void Dispose()
    {
        loaded = false; editorLifetime.Cancel();
        foreach (var window in wordWindows.ToArray()) window.Close(); wordWindows.Clear();
        if (ReferenceEquals(vm.CaptureSelectionAsync, selectionCapture)) vm.CaptureSelectionAsync = null;
        if (ReferenceEquals(vm.ReplaceCapturedSelection, selectionReplacement)) vm.ReplaceCapturedSelection = null;
        vm.PropertyChanged -= Changed; editor.DocumentHost.EditorSession.Changed -= EditorChanged; editor.DocumentHost.Dispose();
    }
}
