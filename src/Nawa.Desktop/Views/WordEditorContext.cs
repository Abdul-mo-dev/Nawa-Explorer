using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private Control? wordRibbonHost;
    private TabControl? wordTabs;
    private TabItem? tableDesignTab, tableLayoutTab, pictureFormatTab, shapeFormatTab, headerFooterTab;
    private TabItem? lastRegularWordTab;
    private Guid? lastPictureContext, lastShapeContext;
    private bool changingWordContext;

    private TabItem[] CreateWordContextualTabs()
    {
        tableDesignTab = NativeRibbon.Tab(L("Table Design", "テーブル デザイン", "تصميم الجدول"), TableDesignTools()); tableDesignTab.Name = "NawaWordTableDesignTab";
        tableLayoutTab = NativeRibbon.Tab(L("Table Layout", "テーブル レイアウト", "تخطيط الجدول"), TableLayoutTools()); tableLayoutTab.Name = "NawaWordTableLayoutTab";
        pictureFormatTab = NativeRibbon.Tab(L("Picture Format", "図の形式", "تنسيق الصورة"), PictureFormatTools()); pictureFormatTab.Name = "NawaWordPictureFormatTab";
        shapeFormatTab = NativeRibbon.Tab(L("Shape Format", "図形の書式", "تنسيق الشكل"), ShapeFormatTools()); shapeFormatTab.Name = "NawaWordShapeFormatTab";
        headerFooterTab = NativeRibbon.Tab(L("Header & Footer", "ヘッダーとフッター", "الرأس والتذييل"), HeaderFooterTools()); headerFooterTab.Name = "NawaWordHeaderFooterTab";
        var tabs = new[] { tableDesignTab, tableLayoutTab, pictureFormatTab, shapeFormatTab, headerFooterTab };
        foreach (var tab in tabs) { tab.IsVisible = false; tab.Classes.Add("word-contextual-tab"); }
        return tabs;
    }
    private void AttachWordContextualState()
    {
        var tabs = wordRibbonHost?.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
        if (tabs is null || ReferenceEquals(tabs, wordTabs)) return;
        wordTabs = tabs; lastRegularWordTab = tabs.Items.OfType<TabItem>().FirstOrDefault();
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source != tabs || changingWordContext || tabs.SelectedItem is not TabItem selected) return;
            if (!selected.Classes.Contains("word-contextual-tab")) lastRegularWordTab = selected;
            if (selected.Name == "NawaWordDrawTab" && storyEditor is not null) CloseStoryEditor();
        };
        RefreshWordRibbon();
    }
    private void RefreshWordContextualTabs(RibbonContextSnapshot? snapshot)
    {
        if (tableDesignTab is null) return;
        var inline = loaded ? SelectedWordObject() : null;
        var pictureId = (inline as ImageInline)?.Id; var shapeId = (inline as ShapeInline)?.Id;
        changingWordContext = true;
        try
        {
            tableDesignTab.IsVisible = tableLayoutTab!.IsVisible = loaded && snapshot?.Selection.IsInTable == true;
            pictureFormatTab!.IsVisible = pictureId is not null;
            shapeFormatTab!.IsVisible = shapeId is not null;
            headerFooterTab!.IsVisible = storyEditor is not null && storyShapeId is null;
            if (wordTabs is not null)
            {
                if (pictureId is not null && pictureId != lastPictureContext) wordTabs.SelectedItem = pictureFormatTab;
                else if (shapeId is not null && shapeId != lastShapeContext) wordTabs.SelectedItem = shapeFormatTab;
                else if (wordTabs.SelectedItem is TabItem { IsVisible: false }) wordTabs.SelectedItem = lastRegularWordTab ?? wordTabs.Items.OfType<TabItem>().FirstOrDefault(t => t.IsVisible);
            }
            lastPictureContext = pictureId; lastShapeContext = shapeId;
        }
        finally { changingWordContext = false; }
    }
    private Inline? SelectedWordObject() => NativeWordExperience.SelectedInline(editor.DocumentHost) ?? (storyShapeId is { } id
        ? NativeWordEditingActions.Paragraphs(documentEditor.DocumentHost.Document).SelectMany(p => p.FloatingObjects.Select(f => f.Content).Concat(p.Inlines)).OfType<ShapeInline>().FirstOrDefault(s => s.Id == id) : null);
    private ProEdit.Controls.Skia.ProEditDocumentHost ObjectHost => storyShapeId is not null && NativeWordExperience.SelectedInline(editor.DocumentHost) is null ? documentEditor.DocumentHost : editor.DocumentHost;
    private FloatingObject? SelectedWordFloating() => ReferenceEquals(ObjectHost, documentEditor.DocumentHost) && storyShapeId is { } id
        ? NativeWordEditingActions.Paragraphs(documentEditor.DocumentHost.Document).SelectMany(p => p.FloatingObjects).FirstOrDefault(f => f.Content is ShapeInline s && s.Id == id)
        : NativeWordExperience.SelectedFloating(editor.DocumentHost);

    private Control[] TableDesignTools()
    {
        var flags = new (string Label, string Ja, string Ar, string Id)[] {
            ("Header Row", "見出し行", "صف الرأس", EditorTableCommandIds.Design.ToggleHeaderRow),
            ("Total Row", "集計行", "صف الإجمالي", EditorTableCommandIds.Design.ToggleTotalRow),
            ("Banded Rows", "縞模様（行）", "صفوف متباينة", EditorTableCommandIds.Design.ToggleBandedRows),
            ("First Column", "最初の列", "العمود الأول", EditorTableCommandIds.Design.ToggleFirstColumn),
            ("Last Column", "最後の列", "العمود الأخير", EditorTableCommandIds.Design.ToggleLastColumn),
            ("Banded Columns", "縞模様（列）", "أعمدة متباينة", EditorTableCommandIds.Design.ToggleBandedColumns) };
        var options = flags.Select(item => WordButton(Cmd(L(item.Label, item.Ja, item.Ar), item.Id), "table", 1, selected: _ => SelectedTableFlag(item.Id))).ToArray();
        return [NativeRibbon.Section(L("Table Style Options", "表スタイルのオプション", "خيارات نمط الجدول"), "table",
                NativeRibbon.Column(options[..3]), NativeRibbon.Column(options[3..])),
            NativeRibbon.Section(L("Table Styles", "表のスタイル", "أنماط الجدول"), "styles", WordLarge(WordMenu(L("Table Styles", "表のスタイル", "أنماط الجدول"), TableStyleGallery), "styles")),
            NativeRibbon.Section(L("Borders", "罫線", "الحدود"), "borders", WordLarge((Button)TableAppearance(), "borders"))];
    }
    private bool SelectedTableFlag(string id)
    {
        var session = editor.DocumentHost.EditorSession;
        if (!loaded || session.Caret.ParagraphIndex >= session.Document.ParagraphCount || session.Document.GetParagraphLocation(session.Caret.ParagraphIndex).Table is not { } table) return false;
        var look = table.Properties.Look ?? new TableLook();
        return id switch {
            EditorTableCommandIds.Design.ToggleHeaderRow => look.FirstRow, EditorTableCommandIds.Design.ToggleTotalRow => look.LastRow,
            EditorTableCommandIds.Design.ToggleFirstColumn => look.FirstColumn, EditorTableCommandIds.Design.ToggleLastColumn => look.LastColumn,
            EditorTableCommandIds.Design.ToggleBandedRows => look.BandedRows, EditorTableCommandIds.Design.ToggleBandedColumns => look.BandedColumns, _ => false };
    }
    private Control TableStyleGallery()
    {
        var gallery = new UniformGrid { Columns = 3, MaxWidth = 520 };
        Control Preview(DocColor? header, DocColor? first, DocColor? second, DocColor? border)
        {
            var grid = new UniformGrid { Rows = 3, Columns = 3, Width = 110, Height = 52 };
            static IBrush BrushOf(DocColor? value, IBrush fallback) => value is { } color ? new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B)) : fallback;
            for (var i = 0; i < 9; i++) grid.Children.Add(new Border { BorderBrush = BrushOf(border, Brushes.Gray), BorderThickness = new(.5), Background = BrushOf(i < 3 ? header : i < 6 ? first : second, Brushes.White) });
            return grid;
        }
        var remove = Action(L("No Style", "スタイルなし", "بلا نمط"), () => NativeAction(() => NativeWordEditingActions.Run(editor.DocumentHost, session =>
        { if (session.Document.GetParagraphLocation(session.Caret.ParagraphIndex).Table is { } table) table.StyleId = null; })));
        remove.Content = NativeUi.Stack(Preview(null, null, null, null), new TextBlock { Text = L("No Style", "スタイルなし", "بلا نمط"), FontSize = 11 }); gallery.Children.Add(remove);
        foreach (var preset in NativeWordExperience.TablePresets)
        {
            static DocColor? ColorOf(string? hex) => hex is null ? null : OfficeThemePresets.Color(hex);
            var button = Action(preset.Name, () => NativeAction(() => { NativeWordExperience.ApplyTablePreset(editor.DocumentHost, preset); CloseWordFlyouts(); }));
            button.Name = "NawaWordTablePreset" + preset.Name.Replace(" ", "", StringComparison.Ordinal);
            button.Content = NativeUi.Stack(Preview(ColorOf(preset.HeaderFill), ColorOf(preset.Band1Fill), ColorOf(preset.Band2Fill), ColorOf(preset.BorderColor)), new TextBlock { Text = preset.Name, FontSize = 11 });
            button.Classes.Add("ribbon-gallery-item"); gallery.Children.Add(button);
        }
        foreach (var style in editor.DocumentHost.Services.GetRequired<ITableStyleService>().GetTableStyles())
        {
            var button = Action(style.Name, () => Execute(EditorTableCommandIds.Design.ApplyStyle, style.Id));
            editor.DocumentHost.Document.Styles.TableStyles.TryGetValue(style.Id, out var definition);
            var firstRow = definition?.Conditions.GetValueOrDefault(TableStyleCondition.FirstRow)?.CellProperties.ShadingColor;
            var band1 = definition?.Conditions.GetValueOrDefault(TableStyleCondition.Band1Horizontal)?.CellProperties.ShadingColor;
            var band2 = definition?.Conditions.GetValueOrDefault(TableStyleCondition.Band2Horizontal)?.CellProperties.ShadingColor;
            var fill = definition?.CellProperties.ShadingColor ?? definition?.TableProperties.ShadingColor;
            var sample = Preview(firstRow ?? fill, band1 ?? fill, band2 ?? fill, definition?.TableProperties.Borders.Top?.Color);
            button.Content = NativeUi.Stack(sample, new TextBlock { Text = style.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 110 });
            button.Classes.Add("ribbon-gallery-item"); gallery.Children.Add(button);
        }
        return gallery;
    }
    private Control[] TableLayoutTools() => [..TableTools(),
        NativeRibbon.Section(L("Cell Size", "セルのサイズ", "حجم الخلية"), "table", NativeRibbon.Column(
            WordSmall(Cmd(L("Distribute Rows", "高さを揃える", "توزيع الصفوف"), EditorTableCommandIds.Layout.DistributeRows), "table-row"),
            WordSmall(Cmd(L("Distribute Columns", "幅を揃える", "توزيع الأعمدة"), EditorTableCommandIds.Layout.DistributeColumns), "table-column")),
            WordLarge(WordPopup(L("AutoFit", "自動調整", "احتواء تلقائي"),
                Cmd(L("AutoFit Contents", "文字列に合わせる", "احتواء المحتويات"), EditorTableCommandIds.Layout.AutoFitContents),
                Cmd(L("AutoFit Window", "ウィンドウに合わせる", "احتواء النافذة"), EditorTableCommandIds.Layout.AutoFitWindow),
                Cmd(L("Fixed Column Width", "列幅を固定する", "عرض عمود ثابت"), EditorTableCommandIds.Layout.FixedColumnWidth)), "table")),
        NativeRibbon.Section(L("Alignment", "配置", "محاذاة"), "align-center", NativeRibbon.Column(
            WordSmall(Cmd(L("Align Top", "上揃え", "محاذاة للأعلى"), EditorTableCommandIds.Alignment.AlignTop), "align-left"),
            WordSmall(Cmd(L("Align Middle", "上下中央揃え", "محاذاة للوسط"), EditorTableCommandIds.Alignment.AlignMiddle), "align-center"),
            WordSmall(Cmd(L("Align Bottom", "下揃え", "محاذاة للأسفل"), EditorTableCommandIds.Alignment.AlignBottom), "align-right")))];

    private Control[] PictureFormatTools() => [
        NativeRibbon.Section(L("Adjust", "調整", "ضبط"), "image", WordLarge(Action(L("Picture Properties", "図のプロパティ", "خصائص الصورة"), PictureProperties), "image")),
        NativeRibbon.Section(L("Arrange", "配置", "ترتيب"), "align-left", WordLarge(WordMenu(L("Wrap Text", "文字列の折り返し", "التفاف النص"), WrapMenu), "paragraph"),
            NativeRibbon.Column(WordSmall(Action(L("Bring Forward", "前面へ移動", "إحضار للأمام"), () => ChangeObjectOrder(true)), "chevron-up"),
                WordSmall(Action(L("Send Backward", "背面へ移動", "إرسال للخلف"), () => ChangeObjectOrder(false)), "chevron-down"))),
        NativeRibbon.Section(L("Size", "サイズ", "الحجم"), "resize", WordLarge(WordMenu(L("Size and Rotation", "サイズと回転", "الحجم والدوران"), ObjectSizeMenu), "resize"),
            WordLarge(WordMenu(L("Crop", "トリミング", "اقتصاص"), PictureCropMenu), "crop"))];

    private Control[] ShapeFormatTools() => [
        NativeRibbon.Section(L("Shape", "図形", "الشكل"), "shape", WordLarge(Action(L("Edit Text", "テキストの編集", "تحرير النص"), () => { OpenShapeStory(); return Task.CompletedTask; }), "text-box"),
            WordLarge(ColorPalette(L("Shape Fill", "図形の塗りつぶし", "تعبئة الشكل"), "#4472C4", color => MutateSelectedShape(shape => shape.Properties.FillColor = DocColorOf(color))), "fill"),
            WordLarge(ColorPalette(L("Shape Outline", "図形の枠線", "مخطط الشكل"), "#44546A", color => MutateSelectedShape(shape => { shape.Properties.Outline = new BorderLine { Color = DocColorOf(color), Style = DocBorderStyle.Single, Thickness = 1 }; })), "borders")),
        NativeRibbon.Section(L("Arrange", "配置", "ترتيب"), "align-left", WordLarge(WordMenu(L("Wrap Text", "文字列の折り返し", "التفاف النص"), WrapMenu), "paragraph"),
            NativeRibbon.Column(WordSmall(Action(L("Bring Forward", "前面へ移動", "إحضار للأمام"), () => ChangeObjectOrder(true)), "chevron-up"),
                WordSmall(Action(L("Send Backward", "背面へ移動", "إرسال للخلف"), () => ChangeObjectOrder(false)), "chevron-down"))),
        NativeRibbon.Section(L("Size", "サイズ", "الحجم"), "resize", WordLarge(WordMenu(L("Size and Rotation", "サイズと回転", "الحجم والدوران"), ObjectSizeMenu), "resize"))];

    private Task MutateSelectedShape(Action<ShapeInline> change)
    {
        if (SelectedWordObject() is not ShapeInline shape) return Task.CompletedTask;
        return NativeAction(() => NativeWordEditingActions.Run(ObjectHost, _ => change(shape)));
    }
    private Control WrapMenu()
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(Action(L("In Line with Text", "行内", "سطري مع النص"), MakeSelectedObjectInline));
        foreach (var (name, ja, ar, kind) in new[] {
            ("Square", "四角形", "مربع", EditorFloatingWrapKind.Square), ("Tight", "狭く", "ضيق", EditorFloatingWrapKind.Tight),
            ("Through", "内部", "عبر", EditorFloatingWrapKind.Through), ("Top and Bottom", "上下", "أعلى وأسفل", EditorFloatingWrapKind.TopBottom),
            ("Behind Text", "背面", "خلف النص", EditorFloatingWrapKind.BehindText), ("In Front of Text", "前面", "أمام النص", EditorFloatingWrapKind.InFrontOfText) })
        {
            var button = Action(L(name, ja, ar), () => ExecuteObject(EditorLayoutCommandIds.Arrange.WrapText, new EditorFloatingWrapRequest(kind))); panel.Children.Add(button);
        }
        return panel;
    }
    private Task MakeSelectedObjectInline() => NativeAction(() => NativeWordEditingActions.Run(ObjectHost, session =>
    {
        if (SelectedWordFloating() is not { } floating) return;
        for (var i = 0; i < session.Document.ParagraphCount; i++)
        {
            var paragraph = session.Document.GetParagraph(i); if (!paragraph.FloatingObjects.Remove(floating)) continue;
            var caret = new TextPosition(i, Math.Clamp(floating.Anchor.AnchorOffset ?? 0, 0, paragraph.Inlines.Sum(item => item is RunInline run ? run.Length : 1)));
            session.SetSelection(new TextRange(caret, caret)); session.InsertInline(floating.Content);
            session.SetSelection(new TextRange(caret, new TextPosition(i, caret.Offset + 1))); break;
        }
    }));
    private async Task ExecuteObject(string id, object payload)
    {
        if (!loaded || !vm.CanSave) return;
        if (await ObjectHost.CommandRouter.ExecuteAsync(id, payload)) { editor.Focus(); RefreshWordRibbon(); PositionStoryEditor(); }
    }
    private Task ChangeObjectOrder(bool forward) => ExecuteObject(EditorLayoutCommandIds.Arrange.Order,
        new EditorFloatingOrderRequest(forward ? EditorFloatingOrderKind.BringForward : EditorFloatingOrderKind.SendBackward));
    private Control ObjectSizeMenu()
    {
        var selected = SelectedWordObject();
        var w = selected is ImageInline image ? image.Width : selected is ShapeInline shape ? shape.Width : 100;
        var h = selected is ImageInline image2 ? image2.Height : selected is ShapeInline shape2 ? shape2.Height : 100;
        var width = new NumericUpDown { Value = (decimal)(w / 96), Minimum = .01m, Maximum = 22, Increment = .1m, Width = 110 };
        var height = new NumericUpDown { Value = (decimal)(h / 96), Minimum = .01m, Maximum = 22, Increment = .1m, Width = 110 };
        var rotation = new NumericUpDown { Value = (decimal)(selected is ImageInline i ? i.Rotation : selected is ShapeInline s ? s.Properties.Rotation : 0), Minimum = -360, Maximum = 360, Width = 110 };
        var locked = new CheckBox { Content = L("Lock aspect ratio", "縦横比を固定する", "قفل نسبة الأبعاد"), IsChecked = true };
        var adjusting = false;
        width.ValueChanged += (_, _) => { if (adjusting || locked.IsChecked != true) return; adjusting = true; height.Value = width.Value * (decimal)(h / Math.Max(w, .01f)); adjusting = false; };
        height.ValueChanged += (_, _) => { if (adjusting || locked.IsChecked != true) return; adjusting = true; width.Value = height.Value * (decimal)(w / Math.Max(h, .01f)); adjusting = false; };
        return NativeUi.Stack(new TextBlock { Text = L("Width / Height (inches)", "幅／高さ（インチ）", "العرض / الارتفاع (بوصة)") }, NativeUi.Row(width, height), locked,
            new TextBlock { Text = L("Rotation (degrees)", "回転（度）", "الدوران (درجات)") }, rotation,
            Action(L("Apply", "適用", "تطبيق"), () => NativeAction(() => NativeWordEditingActions.Run(ObjectHost, _ =>
            {
                if (SelectedWordObject() is ImageInline picture) { picture.Width = (float)(width.Value ?? 1) * 96; picture.Height = (float)(height.Value ?? 1) * 96; picture.Rotation = (float)(rotation.Value ?? 0); }
                else if (SelectedWordObject() is ShapeInline target) { target.Width = (float)(width.Value ?? 1) * 96; target.Height = (float)(height.Value ?? 1) * 96; target.Properties.Rotation = (float)(rotation.Value ?? 0); }
                PositionStoryEditor();
            }))));
    }
    private Control PictureCropMenu()
    {
        var picture = SelectedWordObject() as ImageInline;
        NumericUpDown Number(float value) => new() { Value = (decimal)value * 100, Minimum = 0, Maximum = 95, Width = 90, Increment = 1 };
        var left = Number(picture?.Crop?.Left ?? 0); var top = Number(picture?.Crop?.Top ?? 0); var right = Number(picture?.Crop?.Right ?? 0); var bottom = Number(picture?.Crop?.Bottom ?? 0);
        return NativeUi.Stack(new TextBlock { Text = L("Crop left / top / right / bottom (%)", "トリミング 左／上／右／下（%）", "اقتصاص يسار / أعلى / يمين / أسفل (%)") }, NativeUi.Row(left, top, right, bottom),
            Action(L("Apply Crop", "トリミングを適用", "تطبيق الاقتصاص"), () => NativeAction(() =>
            {
                if ((left.Value ?? 0) + (right.Value ?? 0) >= 100 || (top.Value ?? 0) + (bottom.Value ?? 0) >= 100) throw new ArgumentException("The crop must leave a visible picture area.");
                NativeWordEditingActions.Run(ObjectHost, _ => { if (SelectedWordObject() is ImageInline selected) selected.Crop = new ImageCrop((float)(left.Value ?? 0) / 100, (float)(top.Value ?? 0) / 100, (float)(right.Value ?? 0) / 100, (float)(bottom.Value ?? 0) / 100); });
            })), Action(L("Reset Crop", "トリミングをリセット", "إعادة تعيين الاقتصاص"), () => NativeAction(() => NativeWordEditingActions.Run(ObjectHost, _ => { if (SelectedWordObject() is ImageInline selected) selected.Crop = new ImageCrop(); }))));
    }
    private async Task<bool> UndoNative(bool redo)
    {
        if (!loaded) return false;
        if (!vm.CanSave || loading || mergeBusy) return true;
        CommitStoryEditor();
        var host = documentEditor.DocumentHost;
        var snapshot = host.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot();
        if (redo ? !snapshot.CanRedo : !snapshot.CanUndo) return true;
        await host.CommandRouter.ExecuteAsync(redo ? EditorHomeCommandIds.Editing.Redo : EditorHomeCommandIds.Editing.Undo);
        RefreshStoryAfterHistory(); editor.Focus(); UpdateStatus(); return true;
    }
}
