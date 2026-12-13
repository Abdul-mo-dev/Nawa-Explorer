using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private static readonly DataFormat<byte[]> WordClipboardFormat = DataFormat.CreateBytesApplicationFormat("nawa.word.fragment");
    private enum WordPasteChoice { Source, Merge, Text, Picture }
    private Control CreateWordPasteButton()
    {
        var paste = WordLarge(Action(L("Paste", "貼り付け", "لصق"), () => PasteWordAsync(WordPasteChoice.Source)), "paste");
        paste.Name = "NawaWordPaste";
        var menu = WordMenu(L("Paste options", "貼り付けのオプション", "خيارات اللصق"), () => NativeUi.Stack(
            Action(L("Keep source formatting", "元の書式を保持", "الاحتفاظ بتنسيق المصدر"), () => PasteWordAsync(WordPasteChoice.Source)),
            Action(L("Merge formatting", "書式を結合", "دمج التنسيق"), () => PasteWordAsync(WordPasteChoice.Merge)),
            Action(L("Keep text only", "テキストのみ保持", "الاحتفاظ بالنص فقط"), () => PasteWordAsync(WordPasteChoice.Text)),
            Action(L("Picture", "図", "صورة"), () => PasteWordAsync(WordPasteChoice.Picture)),
            Action(L("Paste Special…", "形式を選択して貼り付け…", "لصق خاص…"), PasteSpecial)));
        menu.Name = "NawaWordPasteOptions"; NativeRibbon.Icon(menu, "chevron-down");
        var split = new Grid { ColumnDefinitions = new("Auto,20"), VerticalAlignment = VerticalAlignment.Center };
        split.Classes.Add("ribbon-split"); split.Children.Add(paste); Grid.SetColumn(menu, 1); split.Children.Add(menu); return split;
    }

    private async Task PasteSpecial()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var kinds = new ComboBox { Name = "NawaWordPasteSpecialChoice", ItemsSource = new[] {
            new Item<WordPasteChoice>(L("Formatted text (HTML)", "書式付きテキスト（HTML）", "نص منسق (HTML)"), WordPasteChoice.Source),
            new Item<WordPasteChoice>(L("Merge formatting", "書式を結合", "دمج التنسيق"), WordPasteChoice.Merge),
            new Item<WordPasteChoice>(L("Unformatted text", "書式なしテキスト", "نص غير منسق"), WordPasteChoice.Text),
            new Item<WordPasteChoice>(L("Picture", "図", "صورة"), WordPasteChoice.Picture) }, SelectedIndex = 0, MinWidth = 300 };
        var window = new Window { Title = L("Paste Special", "形式を選択して貼り付け", "لصق خاص"), Width = 380, Height = 190,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        TrackWordWindow(window);
        window.Content = new Border { Padding = new(16), Child = NativeUi.Stack(kinds,
            NativeUi.Row(Action(L("Paste", "貼り付け", "لصق"), async () => { if (kinds.SelectedItem is Item<WordPasteChoice> item) await PasteWordAsync(item.Value); window.Close(); }),
                Action(L("Cancel", "キャンセル", "إلغاء"), () => { window.Close(); return Task.CompletedTask; }))) };
        await window.ShowDialog(owner);
    }

    private async Task ClipboardAsync(bool paste, bool cut)
    {
        if (paste) { await PasteWordAsync(WordPasteChoice.Source); return; }
        if (!loaded || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || cut && !vm.CanSave) return;
        var current = editor; var host = current.DocumentHost; var revision = vm.Revision; var generation = vm.DraftGeneration;
        var selection = host.EditorSession.Selection;
        if (!await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Copy)) return;
        var local = host.Services.GetRequired<IClipboardService>();
        host.Services.GetRequired<ISelectionTextService>().TryGetSelectionText(out var text);
        var transfer = new DataTransfer();
        if (local.TryGetContent(out var content))
        {
            var item = EditorClipboard.CreateHtmlTextItem(NativeWordExperience.ExportClipboardHtml(content), text ?? "");
            item.Set(WordClipboardFormat, NativeWordDocumentCodec.Save(ClipboardDocumentConverter.ToDocument(content))); transfer.Add(item);
        }
        else transfer.Add(DataTransferItem.CreateText(text ?? ""));
        await clipboard.SetDataAsync(transfer);
        if (cut)
        {
            if (current != editor || revision != vm.Revision || generation != vm.DraftGeneration || !selection.Equals(host.EditorSession.Selection))
                throw new InvalidOperationException(L("The document selection changed during Copy. Select the intended text again before cutting.", "コピー中に選択範囲が変わりました。切り取り対象を選択し直してください。", "تغير التحديد أثناء النسخ. حدد النص المطلوب مرة أخرى قبل القص."));
            await Execute(EditorHomeCommandIds.Clipboard.Cut);
        }
        current.Focus(); RefreshWordRibbon();
    }

    private async Task PasteWordAsync(WordPasteChoice choice)
    {
        if (!loaded || !vm.CanSave || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var current = editor; var host = current.DocumentHost; var revision = vm.Revision; var generation = vm.DraftGeneration;
        var selection = host.EditorSession.Selection;
        var text = await clipboard.TryGetTextAsync();
        var bytes = choice is WordPasteChoice.Source or WordPasteChoice.Merge ? await clipboard.TryGetValueAsync(WordClipboardFormat) : null;
        var html = (choice is WordPasteChoice.Source or WordPasteChoice.Merge) && bytes is null ? await EditorClipboard.ReadHtmlAsync(clipboard) : null;
        using var bitmap = choice == WordPasteChoice.Picture || bytes is null && html is null && string.IsNullOrEmpty(text) ? await clipboard.TryGetBitmapAsync() : null;
        if (current != editor || revision != vm.Revision || generation != vm.DraftGeneration || !selection.Equals(host.EditorSession.Selection))
            throw new InvalidOperationException(L("The document selection changed while reading the clipboard. Paste again into the intended selection.", "クリップボードの読み取り中に選択範囲が変わりました。対象の位置で貼り付け直してください。", "تغير التحديد أثناء قراءة الحافظة. الصق مرة أخرى في التحديد المطلوب."));
        var local = host.Services.GetRequired<IClipboardService>();
        if (bitmap is not null)
        {
            if ((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height > 40_000_000) throw new InvalidOperationException("Clipboard images are limited to 40 million pixels.");
            using var stream = new MemoryStream(); bitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            var width = Math.Min(600, bitmap.PixelSize.Width); var height = width * (float)bitmap.PixelSize.Height / bitmap.PixelSize.Width;
            await Execute(EditorInsertCommandIds.Illustrations.Pictures, new EditorImageInsertRequest(stream.ToArray(), width, height, "image/png")); return;
        }
        if (choice == WordPasteChoice.Picture) throw new InvalidOperationException(L("The clipboard contains no picture.", "クリップボードに画像がありません。", "لا تحتوي الحافظة على صورة."));
        if (bytes is not null)
        {
            if (bytes.Length > 16_000_000) throw new InvalidOperationException("Clipboard document exceeds 16 MB.");
            local.SetContent(ClipboardDocumentConverter.FromDocument(NativeWordDocumentCodec.Load(bytes)));
        }
        else if (html is not null) local.SetContent(NativeWordExperience.ImportClipboardHtml(html));
        else
        {
            if (string.IsNullOrEmpty(text)) return;
            if (text.Length > 8_000_000) throw new InvalidOperationException("Clipboard text exceeds 8 MB.");
            local.SetText(text);
        }
        await Execute(choice switch {
            WordPasteChoice.Merge => EditorHomeCommandIds.Clipboard.PasteMatchDestination,
            WordPasteChoice.Text => EditorHomeCommandIds.Clipboard.PasteTextOnly,
            _ => EditorHomeCommandIds.Clipboard.PasteKeepSource });
    }

    private Button? formatPainterButton;
    private EditorFormattingSnapshot? painterFormat;
    private EditorParagraphSnapshot? painterParagraph;
    private bool painterPersistent, painterApplying, painterPointerSelecting;
    private ProEdit.Controls.Skia.Avalonia.ProEditDocumentEditor? painterEditor;
    private ProEdit.Documents.TextRange? painterSelection;
    private Button CreateFormatPainterButton()
    {
        formatPainterButton = WordSmall(Action(L("Format Painter", "書式のコピー／貼り付け", "نسخ التنسيق"), () =>
        {
            if (painterFormat is null) StartFormatPainter(false); else if (!painterPersistent) StopFormatPainter();
            return Task.CompletedTask;
        }), "format-painter");
        formatPainterButton.Name = "NawaWordFormatPainter";
        ToolTip.SetTip(formatPainterButton, L("Copy formatting. Double-click to apply it repeatedly; Escape stops.", "書式をコピーします。ダブルクリックで連続適用、Esc キーで終了します。", "انسخ التنسيق. انقر مرتين لتطبيقه بشكل متكرر؛ Escape للإيقاف."));
        formatPainterButton.DoubleTapped += (_, e) => { StartFormatPainter(true); e.Handled = true; };
        return formatPainterButton;
    }
    private void StartFormatPainter(bool persistent)
    {
        if (!loaded || !vm.CanSave) return;
        if (painterFormat is null)
        {
            var snapshot = editor.DocumentHost.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot();
            painterFormat = snapshot.Formatting; painterParagraph = snapshot.Paragraph;
        }
        painterPersistent = persistent; painterEditor = editor; painterSelection = editor.DocumentHost.EditorSession.Selection;
        formatPainterButton?.Classes.Set("ribbon-checked", true); editor.Cursor = new Cursor(StandardCursorType.Cross); editor.Focus();
    }
    private void StopFormatPainter()
    {
        painterFormat = null; painterParagraph = null; painterPersistent = false;
        if (painterEditor is not null) painterEditor.Cursor = null;
        painterEditor = null; painterSelection = null; formatPainterButton?.Classes.Set("ribbon-checked", false);
    }
    private void RefreshFormatPainter()
    {
        if (painterApplying || painterPointerSelecting || painterFormat is not { } format || painterEditor != editor || editor.DocumentHost.EditorSession.Selection is not { IsEmpty: false } selection || painterSelection?.Equals(selection) == true) return;
        painterApplying = true; painterSelection = selection;
        try
        {
            static T? V<T>(EditorValue<T> value) where T : struct => value.HasValue ? value.Value : null;
            var options = default(EditorFontDialogOptions) with {
                FontFamily = format.FontFamily.HasValue ? format.FontFamily.Value : null,
                FontSize = V(format.FontSize), FontWeight = format.Bold.HasValue ? format.Bold.Value ? DocFontWeight.Bold : DocFontWeight.Normal : null,
                FontStyle = format.Italic.HasValue ? format.Italic.Value ? DocFontStyle.Italic : DocFontStyle.Normal : null,
                UnderlineStyle = V(format.UnderlineStyle), UnderlineColor = V(format.UnderlineColor), FontColor = V(format.FontColor),
                Strikethrough = V(format.Strikethrough), SmallCaps = V(format.SmallCaps), Caps = V(format.Caps), VerticalPosition = V(format.VerticalPosition),
                LetterSpacing = V(format.LetterSpacing), HorizontalScale = V(format.HorizontalScale), BaselineOffset = V(format.BaselineOffset) };
            NativeWordEditingActions.Run(editor.DocumentHost, _ =>
            {
                editor.DocumentHost.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.DialogApply, options, recordHistory: false).GetAwaiter().GetResult();
                if (format.HighlightColor.HasValue) editor.DocumentHost.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.HighlightSet, format.HighlightColor.Value, recordHistory: false).GetAwaiter().GetResult();
                if (painterParagraph is { } p)
                    editor.DocumentHost.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with {
                        Alignment = V(p.Alignment), IndentLeft = V(p.IndentLeft), IndentRight = V(p.IndentRight), FirstLineIndent = V(p.FirstLineIndent),
                        SpacingBefore = V(p.SpacingBefore), SpacingAfter = V(p.SpacingAfter), LineSpacing = V(p.LineSpacing), LineSpacingRule = V(p.LineSpacingRule) }, recordHistory: false).GetAwaiter().GetResult();
            });
            if (!painterPersistent) StopFormatPainter();
        }
        finally { painterApplying = false; }
    }
    private void BeginWordPointerSelection(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(editor).Properties.IsLeftButtonPressed) painterPointerSelecting = true;
    }
    private void EndWordPointerSelection(object? sender, PointerReleasedEventArgs args)
    {
        painterPointerSelecting = false; RefreshFormatPainter();
    }
}
