using Avalonia;
using Avalonia.Automation;
using System.Runtime.CompilerServices;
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
using Nawa.Documents;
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
    private static readonly ConditionalWeakTable<DocumentTabViewModel, NativeRibbon.State> WordRibbonStates = new();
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
        wordTableTab = NativeRibbon.Tab(L("Table", "表", "جدول"), TableTools());
        var tabs = NativeRibbon.Create("NawaWordRibbon", L("Collapse / expand ribbon", "リボンを折りたたむ／展開", "طي الشريط أو توسيعه"), WordRibbonStates.GetOrCreateValue(vm),
            NativeRibbon.Tab(L("Home", "ホーム", "الصفحة الرئيسية"), Home()), NativeRibbon.Tab(L("Insert", "挿入", "إدراج"), Insert()),
            WordInkRibbon(), NativeRibbon.Tab(L("Design", "デザイン", "تصميم"), DesignTools()), NativeRibbon.Tab(L("Layout", "レイアウト", "التخطيط"), LayoutTools()),
            NativeRibbon.Tab(L("References", "参考資料", "مراجع"), ReferencesTools()), NativeRibbon.Tab(L("Mailings", "差し込み", "المراسلات"), Mailings()),
            NativeRibbon.Tab(L("Review", "校閲", "مراجعة"), Review()), NativeRibbon.Tab(L("View", "表示", "عرض"), ViewTools()), wordTableTab);
        root.Children.Add(tabs);
        var scroller = new ScrollViewer { Content = editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var inkViewport = WordInkViewport(scroller); Grid.SetRow(inkViewport, 1); root.Children.Add(inkViewport); Grid.SetRow(status, 2); root.Children.Add(status); Content = root;
        editor.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        RefreshWordRibbon();
        AttachedToVisualTree += async (_, _) => { vm.PropertyChanged += Changed; if (!loading) await LoadAsync(); if (loaded) vm.RegisterNativeEditor(capture); };
        DetachedFromVisualTree += (_, _) => { CancelWordInk(); CancelZotero(); vm.PropertyChanged -= Changed; if (loaded) { try { vm.PreserveNativeDraft(capture); } catch (Exception error) { vm.ReportError(error); } } };
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private Button Action(string text, Func<Task> action) { var button = new Button { Content = text, Padding = new(9, 5), MinHeight = 30 }; AutomationProperties.SetName(button, text); button.Click += async (_, _) => { try { await action(); } catch (Exception error) { vm.ReportError(error); } }; return button; }
    private Button Cmd(string text, string id, object? payload = null) { var button = Action(text, () => Execute(id, payload)); button.Tag = new WordRibbonCommand(id, payload); return button; }
    private async Task Execute(string id, object? payload = null)
    {
        if (!loaded || loading || mergeBusy || (!vm.CanSave && id is not (EditorHomeCommandIds.Editing.Find or EditorHomeCommandIds.Editing.SelectAll))) return;
        if (!await editor.DocumentHost.CommandRouter.ExecuteAsync(id, payload)) { status.Text = L("Select text, a table cell, or an object for this command.", "この操作の対象となるテキスト、セル、またはオブジェクトを選択してください。", "حدد نصًا أو خلية أو عنصرًا لهذا الأمر."); return; }
        editor.Focus(); UpdateStatus();
    }
    private async Task LoadAsync()
    {
        CancelWordInk(); CancelZotero();
        if (loading) { reloadPending = true; return; }
        loading = true; editor.IsEnabled = false; RefreshWordRibbon();
        try
        {
            var bytes = await vm.ReadEditingBytesAsync();
            if (loaded && capturedBytes is not null && bytes.AsSpan().SequenceEqual(capturedBytes)) return;
            var document = Nawa.Documents.NativeWordDocumentCodec.Load(bytes);
            document.Macros.IsTrusted = false;
            foreach (var macro in document.Macros.Items) macro.IsTrusted = false;
            editor.DocumentHost.EditorSession.Changed -= EditorChanged;
            editor.Document = document;
            wordFontListReady = false;
            Nawa.Documents.NativeDocumentFonts.Apply(editor.DocumentHost);
            editor.DocumentHost.EditorSession.Changed += EditorChanged;
            capturedBytes = bytes;
            editor.IsReadOnly = !vm.CanSave;
            vm.RegisterNativeEditor(capture); loaded = true; UpdateStatus();
        }
        catch (Exception error) { status.Text = error.Message; vm.ReportError(error); }
        finally { loading = false; editor.IsEnabled = loaded; RefreshWordRibbon(); if (reloadPending) { reloadPending = false; await LoadAsync(); } }
    }
    private void UpdateStatus() { status.Text = $"{editor.DocumentHost.Layout.Pages.Count} {L("pages", "ページ", "صفحات")} · {L("Changes are saved with the document tab.", "変更は文書タブの保存操作で保存されます。", "تُحفظ التغييرات عند حفظ علامة تبويب المستند.")}"; RefreshWordRibbon(); }
    private void EditorChanged(object? sender, EventArgs args)
    {
        if (!loading && loaded && editor.DocumentHost.EditorSession is IEditorChangeInfo { LastChangeKind: EditorChangeKind.Content })
        { CancelWordInk(); vm.NativeEditorChanged(); UpdateStatus(); }
        else if (!loading && loaded) RefreshWordRibbon();
    }
    private byte[] Capture() { CancelWordInk(); capturedBytes = Nawa.Documents.NativeWordDocumentCodec.Save(editor.DocumentHost.Document); return capturedBytes; }
    private async void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DocumentTabViewModel.Structure) && !vm.HasLocalDraft) await LoadAsync();
        else if (args.PropertyName == nameof(DocumentTabViewModel.CanSave)) RefreshWordRibbon();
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
        loaded = false; CancelWordInk(); editorLifetime.Cancel();
        foreach (var window in wordWindows.ToArray()) window.Close(); wordWindows.Clear();
        if (ReferenceEquals(vm.CaptureSelectionAsync, selectionCapture)) vm.CaptureSelectionAsync = null;
        if (ReferenceEquals(vm.ReplaceCapturedSelection, selectionReplacement)) vm.ReplaceCapturedSelection = null;
        vm.PropertyChanged -= Changed; editor.DocumentHost.EditorSession.Changed -= EditorChanged; editor.DocumentHost.Dispose();
    }
}
