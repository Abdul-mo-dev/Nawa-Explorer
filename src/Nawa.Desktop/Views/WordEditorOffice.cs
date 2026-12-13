using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private sealed record WordRibbonCommand(string Id, object? Payload);
    private readonly List<Action<RibbonContextSnapshot?>> wordRibbonRefreshers = [];
    private readonly Dictionary<string, Button> wordStyleButtons = new(StringComparer.OrdinalIgnoreCase);
    private AutoCompleteBox? wordFontFamily;
    private NumericUpDown? wordFontSize;
    private CheckBox? wordFormattingMarks;
    private bool refreshingWordRibbon, wordFontListReady, wordFontCancelled, wordSizeDraftActive, wordFontDraftActive;
    private IEditorSession? wordFontDraftSession;
    private ProEdit.Documents.TextRange? wordFontDraftSelection;
    private long wordFontDraftVersion;
    private string wordFindText = "", wordReplaceText = "";

    private Button WordButton(Button button, string icon, int size = 0, bool editing = true, Func<RibbonContextSnapshot, bool>? selected = null, Func<bool>? available = null)
    {
        if (size == 2) NativeRibbon.Large(button, icon);
        else if (size == 1) NativeRibbon.Small(button, icon);
        else NativeRibbon.Icon(button, icon);
        // Keep commands in keyboard navigation. Native editing retains its selection
        // while a ribbon control has focus and restores editor focus after a command.
        wordRibbonRefreshers.Add(context =>
        {
            button.IsEnabled = loaded && !loading && !mergeBusy && (!editing || vm.CanSave) && (available?.Invoke() ?? true)
                && (button.Tag is not WordRibbonCommand command || editor.DocumentHost.CommandRouter.CanExecute(command.Id, command.Payload, context));
            button.Classes.Set("ribbon-checked", context is { } snapshot && selected?.Invoke(snapshot) == true);
        });
        return button;
    }
    private Button WordLarge(Button button, string icon, bool editing = true, Func<bool>? available = null) => WordButton(button, icon, 2, editing, available: available);
    private Button WordSmall(Button button, string icon, bool editing = true, Func<bool>? available = null) => WordButton(button, icon, 1, editing, available: available);
    private Button WordIcon(Button button, string icon, Func<RibbonContextSnapshot, bool>? selected = null, bool editing = true) => WordButton(button, icon, 0, editing, selected);
    private static bool On(EditorValue<bool> value) => value.HasValue && value.Value;

    private void RefreshWordRibbon()
    {
        if (refreshingWordRibbon) return;
        refreshingWordRibbon = true;
        try
        {
            RibbonContextSnapshot? context = loaded && editor.DocumentHost.TryGetService<IRibbonContextSnapshotProvider>(out var provider) ? provider.GetSnapshot() : null;
            foreach (var refresh in wordRibbonRefreshers.ToArray()) refresh(context);
            RibbonContextSnapshot? history = loaded ? documentEditor.DocumentHost.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot() : null;
            vm.RefreshNativeHistory(history?.CanUndo == true, history?.CanRedo == true);
            RefreshWordContextualTabs(context);
            RefreshFormatPainter();
            if (wordFormattingMarks is not null) wordFormattingMarks.IsChecked = editor.ShowInvisibles;
            if (wordFontFamily is not null)
            {
                var changedFontContext = wordFontDraftActive && !WordFontDraftMatchesSelection();
                if (changedFontContext) { wordFontDraftActive = false; wordFontCancelled = true; wordFontFamily.IsDropDownOpen = false; }
                wordFontFamily.IsEnabled = loaded && !loading && !mergeBusy && vm.CanSave;
                if (!wordFontListReady && context is { } fontContext)
                {
                    wordFontFamily.ItemsSource = fontContext.FontFamilies.Select(font => font.Name)
                        .Concat(FontManager.Current.SystemFonts.Select(font => font.Name))
                        .Concat(wordFontFamily.ItemsSource?.OfType<string>() ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                    wordFontListReady = true;
                }
                if (changedFontContext || !wordFontDraftActive && !wordFontFamily.IsKeyboardFocusWithin && !wordFontFamily.IsDropDownOpen)
                {
                    var family = context is { Formatting.FontFamily.HasValue: true } snapshot ? snapshot.Formatting.FontFamily.Value : null;
                    if (family is not null && wordFontFamily.ItemsSource is IEnumerable<string> families && !families.Contains(family, StringComparer.OrdinalIgnoreCase))
                        wordFontFamily.ItemsSource = families.Append(family).ToArray();
                    SetWordFontInputText(family);
                }
            }
            if (wordFontSize is not null)
            {
                wordFontSize.IsEnabled = loaded && !loading && !mergeBusy && vm.CanSave;
                if (!wordFontSize.IsKeyboardFocusWithin) wordFontSize.Value = context is { Formatting.FontSize.HasValue: true } snapshot ? (decimal)NativeWordExperience.DipsToPoints(snapshot.Formatting.FontSize.Value) : null;
            }
            foreach (var pair in wordStyleButtons)
                pair.Value.Classes.Set("ribbon-checked", context is { CurrentParagraphStyleId.HasValue: true } snapshot && string.Equals(snapshot.CurrentParagraphStyleId.Value, pair.Key, StringComparison.OrdinalIgnoreCase));
        }
        finally { refreshingWordRibbon = false; }
    }

    private Control[] Home()
    {
        wordFontFamily = NativeRibbon.Field(new AutoCompleteBox { Name = "NawaWordFontFamily", MaxDropDownHeight = 320, MinimumPrefixLength = 0, IsTextCompletionEnabled = true, FilterMode = AutoCompleteFilterMode.ContainsOrdinal, ItemsSource = new[] { "Aptos", "Arial", "Calibri", "Times New Roman", "Yu Gothic", "Meiryo", "Noto Sans", "Noto Naskh Arabic" } }, 140);
        wordFontFamily.TemplateApplied += (_, e) =>
        {
            // Dismissing suggestions should also deliver the user's click to
            // the chosen ribbon field or document, including overlay popups.
            if (e.NameScope.Find("PART_Popup") is Popup popup) popup.OverlayDismissEventPassThrough = true;
        };
        wordFontSize = NativeRibbon.Field(new NumericUpDown { Name = "NawaWordFontSize", Minimum = 1, Maximum = 400, Value = 11, Increment = 1, ShowButtonSpinner = false, FormatString = "0.##" }, 58);
        wordFontSize.Height = wordFontSize.MinHeight = 24; wordFontSize.Padding = new(4, 0);
        var sizeFrame = new Border { Child = wordFontSize, Width = 60, Height = 26, BorderThickness = new(1), CornerRadius = new(2), VerticalAlignment = VerticalAlignment.Center };
        sizeFrame.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("NawaBorder"));
        sizeFrame.Bind(Border.BackgroundProperty, new DynamicResourceExtension("NawaSurface"));
        AutomationProperties.SetName(wordFontFamily, L("Font family", "フォント名", "نوع الخط"));
        AutomationProperties.SetName(wordFontSize, L("Font size", "文字サイズ", "حجم الخط"));
        ToolTip.SetTip(wordFontFamily, L("Font family", "フォント名", "نوع الخط")); ToolTip.SetTip(wordFontSize, L("Font size", "文字サイズ", "حجم الخط"));
        wordFontFamily.GotFocus += (_, _) => BeginWordFontDraft();
        wordFontFamily.PropertyChanged += (_, change) =>
        {
            if (change.Property == AutoCompleteBox.TextProperty && !refreshingWordRibbon && wordFontFamily.IsKeyboardFocusWithin) BeginWordFontDraft();
        };
        wordFontFamily.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (refreshingWordRibbon || !loaded) return;
            if (e.Key == Key.Escape) { e.Handled = true; wordFontCancelled = true; wordFontDraftActive = false; wordFontFamily.IsDropDownOpen = false; ResetWordFontInputs(); editor.Focus(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                // The native suggestion popup can defer synchronizing the
                // AutoCompleteBox value with its visible template TextBox.
                var family = wordFontFamily.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Text ?? wordFontFamily.Text;
                wordFontDraftActive = false; await ApplyFontFamily(family); wordFontFamily.IsDropDownOpen = false;
            }
        }, RoutingStrategies.Tunnel);
        wordFontFamily.DropDownOpening += (_, e) =>
        {
            // TextBox synchronization can queue suggestion population after a
            // programmatic reset. Only a current user draft may open the popup.
            if (refreshingWordRibbon || wordFontCancelled || !wordFontDraftActive || !WordFontDraftMatchesSelection()) e.Cancel = true;
        };
        wordFontFamily.DropDownClosed += async (_, _) =>
        {
            if (!wordFontCancelled && wordFontFamily.IsKeyboardFocusWithin && wordFontFamily.SelectedItem is string family) { wordFontDraftActive = false; await ApplyFontFamily(family); }
            Dispatcher.UIThread.Post(CompleteWordFontFocusTransition);
        };
        wordFontFamily.SelectionChanged += async (_, _) =>
        {
            if (refreshingWordRibbon || !loaded || wordFontFamily.IsKeyboardFocusWithin || wordFontFamily.SelectedItem is not string family) return;
            wordFontDraftActive = false; await ApplyFontFamily(family);
        };
        wordFontFamily.LostFocus += (_, _) => Dispatcher.UIThread.Post(CompleteWordFontFocusTransition);
        wordFontSize.GotFocus += (_, _) => wordSizeDraftActive = true;
        wordFontSize.LostFocus += (_, _) => Dispatcher.UIThread.Post(() => { if (!wordFontSize.IsKeyboardFocusWithin) { ResetWordFontInputs(); wordSizeDraftActive = false; } });
        wordFontSize.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (refreshingWordRibbon || !loaded) return;
            if (e.Key == Key.Escape) { e.Handled = true; ResetWordFontInputs(); editor.Focus(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (float.TryParse(wordFontSize.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var points) && points is >= 1 and <= 400)
                    await Execute(EditorHomeCommandIds.Font.SizeSet, NativeWordExperience.PointsToDips(points));
                else ResetWordFontInputs();
            }
        }, RoutingStrategies.Tunnel);
        wordFontSize.ValueChanged += async (_, _) =>
        {
            if (!loaded || loading || refreshingWordRibbon || wordSizeDraftActive || wordFontSize.Value is not { } size) return;
            var current = editor.DocumentHost.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot().Formatting.FontSize;
            if (current.HasValue && Math.Abs(current.Value - NativeWordExperience.PointsToDips((float)size)) < .001f) return;
            await Execute(EditorHomeCommandIds.Font.SizeSet, NativeWordExperience.PointsToDips((float)size));
        };
        var caseButton = new Button { Content = L("Change case", "文字種の変換", "تغيير حالة الأحرف"), Flyout = new Flyout { Content = NativeUi.Stack(
            Cmd(L("Sentence case", "文頭を大文字に", "حالة الجملة"), EditorHomeCommandIds.Font.ChangeCaseSentence),
            Cmd(L("lowercase", "小文字", "أحرف صغيرة"), EditorHomeCommandIds.Font.ChangeCaseLower),
            Cmd(L("UPPERCASE", "大文字", "أحرف كبيرة"), EditorHomeCommandIds.Font.ChangeCaseUpper),
            Cmd(L("Capitalize Each Word", "各単語の先頭を大文字に", "بدء كل كلمة بحرف كبير"), EditorHomeCommandIds.Font.ChangeCaseCapitalize),
            Cmd(L("Toggle case", "大文字と小文字を切り替え", "تبديل حالة الأحرف"), EditorHomeCommandIds.Font.ChangeCaseToggle)) } };
        caseButton.Tag = new WordRibbonCommand(EditorHomeCommandIds.Font.ChangeCaseSentence, null);
        var paste = CreateWordPasteButton();
        var marks = WordIcon(Action(L("Formatting marks", "編集記号", "علامات التنسيق"), () => { editor.ShowInvisibles = !editor.ShowInvisibles; RefreshWordRibbon(); return Task.CompletedTask; }), "paragraph", _ => editor.ShowInvisibles, editing: false);
        return [
            NativeRibbon.AiGroup(vm),
            NativeRibbon.Section(L("Clipboard", "クリップボード", "الحافظة"), "paste", paste,
                NativeRibbon.Column(WordSmall(Action(L("Cut", "切り取り", "قص"), () => ClipboardAsync(false, true)), "cut", available: () => editor.DocumentHost.TryGetService<IClipboardService>(out var clipboard) && clipboard.CanCut),
                    WordSmall(Action(L("Copy", "コピー", "نسخ"), () => ClipboardAsync(false, false)), "copy", editing: false, available: () => editor.DocumentHost.TryGetService<IClipboardService>(out var clipboard) && clipboard.CanCopy), CreateFormatPainterButton())),
            NativeRibbon.Section(L("Font", "フォント", "الخط"), "font-color", NativeRibbon.Rows(
                [wordFontFamily, sizeFrame, WordIcon(Cmd(L("Grow font", "文字を拡大", "تكبير الخط"), EditorHomeCommandIds.Font.SizeIncrease), "font-grow"), WordIcon(Cmd(L("Shrink font", "文字を縮小", "تصغير الخط"), EditorHomeCommandIds.Font.SizeDecrease), "font-shrink"), WordIcon(caseButton, "case")],
                [WordIcon(Cmd(L("Bold", "太字", "عريض"), EditorHomeCommandIds.Font.BoldToggle), "bold", s => On(s.Formatting.Bold)),
                    WordIcon(Cmd(L("Italic", "斜体", "مائل"), EditorHomeCommandIds.Font.ItalicToggle), "italic", s => On(s.Formatting.Italic)),
                    WordIcon(Cmd(L("Underline", "下線", "تسطير"), EditorHomeCommandIds.Font.UnderlineToggle), "underline", s => On(s.Formatting.Underline)),
                    WordIcon(Cmd(L("Strikethrough", "取り消し線", "يتوسطه خط"), EditorHomeCommandIds.Font.StrikethroughToggle), "strike", s => On(s.Formatting.Strikethrough)),
                    WordIcon(Cmd(L("Subscript", "下付き", "خط سفلي"), EditorHomeCommandIds.Font.SubscriptToggle), "subscript", s => s.Formatting.VerticalPosition.HasValue && s.Formatting.VerticalPosition.Value == DocVerticalPosition.Subscript),
                    WordIcon(Cmd(L("Superscript", "上付き", "خط علوي"), EditorHomeCommandIds.Font.SuperscriptToggle), "superscript", s => s.Formatting.VerticalPosition.HasValue && s.Formatting.VerticalPosition.Value == DocVerticalPosition.Superscript),
                    WordIcon(FontColorPalette(true), "highlight"), WordIcon(FontColorPalette(false), "font-color"),
                    WordIcon(Cmd(L("Clear formatting", "書式をクリア", "مسح التنسيق"), EditorHomeCommandIds.Font.ClearFormatting), "clear-format")])),
            NativeRibbon.Section(L("Paragraph", "段落", "الفقرة"), "paragraph", NativeRibbon.Rows(
                [WordIcon(ListGallery(true), "bullets", s => s.Paragraph.ListKind.HasValue && s.Paragraph.ListKind.Value == ListKind.Bullet),
                    WordIcon(ListGallery(false), "numbering", s => s.Paragraph.ListKind.HasValue && s.Paragraph.ListKind.Value == ListKind.Numbered), WordIcon(ListGallery(false, true), "multilevel"),
                    WordIcon(Cmd(L("Outdent", "インデントを減らす", "تقليل المسافة البادئة"), EditorHomeCommandIds.Paragraph.IndentDecrease), "outdent"),
                    WordIcon(Cmd(L("Indent", "インデントを増やす", "زيادة المسافة البادئة"), EditorHomeCommandIds.Paragraph.IndentIncrease), "indent"),
                    WordIcon(Cmd(L("Left to right", "左から右", "من اليسار إلى اليمين"), EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { Bidi = false }), "ltr", s => s.Paragraph.Bidi.HasValue && !s.Paragraph.Bidi.Value),
                    WordIcon(Cmd(L("Right to left", "右から左", "من اليمين إلى اليسار"), EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { Bidi = true }), "rtl", s => On(s.Paragraph.Bidi)), marks],
                [WordIcon(Cmd(L("Left", "左揃え", "يسار"), EditorHomeCommandIds.Paragraph.AlignLeft), "align-left", s => s.Paragraph.Alignment.HasValue && s.Paragraph.Alignment.Value == ParagraphAlignment.Left),
                    WordIcon(Cmd(L("Center", "中央揃え", "وسط"), EditorHomeCommandIds.Paragraph.AlignCenter), "align-center", s => s.Paragraph.Alignment.HasValue && s.Paragraph.Alignment.Value == ParagraphAlignment.Center),
                    WordIcon(Cmd(L("Right", "右揃え", "يمين"), EditorHomeCommandIds.Paragraph.AlignRight), "align-right", s => s.Paragraph.Alignment.HasValue && s.Paragraph.Alignment.Value == ParagraphAlignment.Right),
                    WordIcon(Cmd(L("Justify", "両端揃え", "ضبط"), EditorHomeCommandIds.Paragraph.AlignJustify), "align-justify", s => s.Paragraph.Alignment.HasValue && s.Paragraph.Alignment.Value == ParagraphAlignment.Justify),
                    WordIcon((Button)ParagraphSpacing(), "line-spacing")])),
            NativeRibbon.Section(L("Styles", "スタイル", "الأنماط"), "styles", StyleGallery()),
            NativeRibbon.Section(L("Editing", "編集", "تحرير"), "search", NativeRibbon.Column(
                WordSmall(FindReplaceMenu(false), "search", editing: false), WordSmall(FindReplaceMenu(true), "replace"),
                WordSmall(Cmd(L("Select all", "すべて選択", "تحديد الكل"), EditorHomeCommandIds.Editing.SelectAll), "select", editing: false)))];
    }

    private void BeginWordFontDraft()
    {
        if (wordFontDraftActive || refreshingWordRibbon || !loaded || loading) return;
        wordFontDraftSession = editor.DocumentHost.EditorSession;
        wordFontDraftSelection = wordFontDraftSession.Selection; wordFontDraftVersion = wordFontDraftSession.DirtyVersion;
        wordFontDraftActive = true; wordFontCancelled = false;
    }
    private bool WordFontDraftMatchesSelection() => loaded && wordFontDraftSession is { } session && ReferenceEquals(session, editor.DocumentHost.EditorSession)
        && session.DirtyVersion == wordFontDraftVersion && session.Selection.Equals(wordFontDraftSelection);
    private void CompleteWordFontFocusTransition()
    {
        if (wordFontFamily is null || !loaded || loading || refreshingWordRibbon || wordFontFamily.IsKeyboardFocusWithin || wordFontFamily.IsDropDownOpen) return;
        if (!wordFontDraftActive || wordFontCancelled || !WordFontDraftMatchesSelection()) { ResetWordFontInputs(); return; }
        var top = TopLevel.GetTopLevel(wordFontFamily);
        if (top is null) return;
        if (top.FocusManager?.GetFocusedElement() is not null) { ResetWordFontInputs(); return; }
        // Closing a native suggestion popup can briefly clear its owner's
        // focused element. Keep the current draft/caret in that case; an
        // explicit focus move or a changed document selection cancels it above.
        if (top is WindowBase { IsActive: false }) return;
        wordFontFamily.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
    }
    private void ResetWordFontInputs()
    {
        if (!loaded || refreshingWordRibbon) return;
        wordFontDraftActive = false; wordFontCancelled = true;
        refreshingWordRibbon = true;
        try
        {
            var formatting = editor.DocumentHost.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot().Formatting;
            if (wordFontFamily is not null) SetWordFontInputText(formatting.FontFamily.HasValue ? formatting.FontFamily.Value : null);
            if (wordFontSize is not null)
            {
                wordFontSize.Value = formatting.FontSize.HasValue ? (decimal)NativeWordExperience.DipsToPoints(formatting.FontSize.Value) : null;
                wordFontSize.Text = wordFontSize.Value?.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) ?? "";
            }
        }
        finally { refreshingWordRibbon = false; }
    }
    private void SetWordFontInputText(string? family)
    {
        if (wordFontFamily is null) return;
        wordFontFamily.SetCurrentValue(AutoCompleteBox.TextProperty, family);
        // A cancelled native popup can leave the template input holding the
        // old draft even after Text changes. Keep the rendered entry in sync
        // for cancellation, context changes, and programmatic formatting.
        if (wordFontFamily.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } input)
            input.SetCurrentValue(TextBox.TextProperty, family);
        wordFontFamily.IsDropDownOpen = false;
    }

    private Control StyleGallery()
    {
        Button Card(string id, string label, double fontSize, bool bold)
        {
            var sample = new TextBlock { Text = "AaBb", FontSize = fontSize, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = id.StartsWith("Heading", StringComparison.Ordinal) ? new SolidColorBrush(Color.Parse("#245A96")) : Brushes.Black };
            var grid = new Grid { RowDefinitions = new("*,Auto") };
            grid.Children.Add(new Border { Background = Brushes.White, Child = sample, Padding = new(2), ClipToBounds = true });
            var title = new TextBlock { Text = label, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center }; Grid.SetRow(title, 1); grid.Children.Add(title);
            var button = Action(label, () => NativeAction(() => NativeWordEditingActions.ApplyParagraphStyle(editor.DocumentHost, id)));
            button.Name = "NawaWordStyle_" + id; button.Content = grid; button.Width = 74; button.Height = 64; button.Padding = new(4); button.Classes.Add("ribbon-gallery-item");
            AutomationProperties.SetName(button, label); ToolTip.SetTip(button, label); wordStyleButtons[id] = button;
            wordRibbonRefreshers.Add(_ =>
            {
                button.IsEnabled = loaded && !loading && !mergeBusy && vm.CanSave;
                if (loaded && editor.DocumentHost.TryGetService<IStyleService>(out var styles) && styles.GetParagraphStylePreview(id) is { } preview)
                {
                    sample.FontFamily = new FontFamily(preview.FontFamily); sample.FontSize = Math.Clamp(preview.FontSize, 11, 21);
                    sample.FontWeight = preview.FontWeight == DocFontWeight.Bold ? FontWeight.Bold : FontWeight.Normal;
                    sample.FontStyle = preview.FontStyle == DocFontStyle.Italic ? FontStyle.Italic : FontStyle.Normal;
                    // Unspecified/automatic native text color has zero alpha;
                    // use the normal page foreground for that preview default.
                    sample.Foreground = preview.Color.A == 0 ? Brushes.Black : new SolidColorBrush(Color.FromArgb(preview.Color.A, preview.Color.R, preview.Color.G, preview.Color.B));
                }
            });
            return button;
        }
        var more = WordMenu(L("More styles", "その他のスタイル", "أنماط أخرى"), () =>
        {
            var items = new UniformGrid { Columns = 4, MaxWidth = 480 };
            var builtIns = new[] { "Normal", "Title", "Heading1", "Heading2", "Heading3", "Heading4", "Heading5", "Heading6", "Quote" };
            var documentStyles = editor.DocumentHost.TryGetService<IStyleService>(out var service) ? service.GetParagraphStyles().Select(style => style.Id) : [];
            foreach (var id in builtIns.Concat(documentStyles).Distinct(StringComparer.OrdinalIgnoreCase))
                items.Children.Add(ExpandedStyleCard(id));
            return items;
        });
        more.Name = "NawaWordMoreStyles";
        return NativeRibbon.Gallery(Card("Normal", L("Normal", "標準", "عادي"), 15, false), Card("Heading1", L("Heading 1", "見出し 1", "عنوان 1"), 19, true), Card("Heading2", L("Heading 2", "見出し 2", "عنوان 2"), 17, true), WordIcon(more, "chevron-down"));
    }

    private Button FindReplaceMenu(bool replace)
    {
        var find = new TextBox { Name = replace ? "NawaWordReplaceFind" : "NawaWordFindText", MinWidth = 260, Text = wordFindText, PlaceholderText = L("Find", "検索", "بحث") };
        var replacement = new TextBox { Name = "NawaWordReplacementText", MinWidth = 260, Text = wordReplaceText, PlaceholderText = L("Replace with", "置換後", "استبدال بـ") };
        find.TextChanged += (_, _) => wordFindText = find.Text ?? ""; replacement.TextChanged += (_, _) => wordReplaceText = replacement.Text ?? "";
        var content = NativeUi.Stack(find, Action(L("Find next", "次を検索", "بحث عن التالي"), () => Execute(EditorHomeCommandIds.Editing.Find, new EditorFindQuery(find.Text ?? ""))));
        if (replace)
        {
            content.Children.Add(replacement); content.Children.Add(NativeUi.Row(
                Action(L("Replace", "置換", "استبدال"), () => Execute(EditorHomeCommandIds.Editing.Replace, new EditorReplaceQuery(find.Text ?? "", replacement.Text ?? ""))),
                Action(L("Replace all", "すべて置換", "استبدال الكل"), () => Execute(EditorHomeCommandIds.Editing.ReplaceAll, new EditorReplaceQuery(find.Text ?? "", replacement.Text ?? "")))));
        }
        var button = new Button { Content = replace ? L("Replace", "置換", "استبدال") : L("Find", "検索", "بحث"), Flyout = new Flyout { Content = content } };
        button.Flyout.Opened += (_, _) => { find.Text = wordFindText; replacement.Text = wordReplaceText; find.Focus(); };
        return button;
    }
}
