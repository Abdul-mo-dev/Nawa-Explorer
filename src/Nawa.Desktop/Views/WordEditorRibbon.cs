using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private Control FontColors()
    {
        var foreground = new TextBox { Text = "#232425", Width = 120 }; var highlight = new TextBox { Text = "#FFF59D", Width = 120 };
        return new Button { Content = L("Text color / highlight", "文字色／強調", "لون النص والتظليل"), Flyout = new Flyout { Content = NativeUi.Stack(foreground,
            Action(L("Text color", "文字色", "لون النص"), () => Execute(EditorHomeCommandIds.Font.ColorSet, DocColorOf(foreground.Text))), highlight,
            Action(L("Highlight", "蛍光ペン", "تمييز"), () => Execute(EditorHomeCommandIds.Font.HighlightSet, DocColorOf(highlight.Text)))) } };
    }
    private Control ParagraphSpacing()
    {
        var multiple = new NumericUpDown { Minimum = .5m, Maximum = 5, Increment = .25m, Value = 1.15m, Width = 100 };
        var before = new NumericUpDown { Minimum = 0, Maximum = 240, Value = 0, Width = 100 }; var after = new NumericUpDown { Minimum = 0, Maximum = 240, Value = 8, Width = 100 };
        return new Button { Content = L("Paragraph spacing", "段落の間隔", "تباعد الفقرات"), Flyout = new Flyout { Content = NativeUi.Stack(
            new TextBlock { Text = L("Line spacing (multiple)", "行間（倍数）", "تباعد الأسطر (مضاعف)" ) }, multiple,
            new TextBlock { Text = L("Space before / after (pt)", "段落前／後（pt）", "المسافة قبل وبعد (نقطة)" ) }, NativeUi.Row(before, after),
            Action(L("Apply", "適用", "تطبيق"), async () =>
            {
                await Execute(EditorHomeCommandIds.Paragraph.LineSpacingSet, EditorLineSpacingRequest.FromMultiple((float)(multiple.Value ?? 1.15m)));
                await Execute(EditorHomeCommandIds.Paragraph.DialogApply, default(EditorParagraphDialogOptions) with { SpacingBefore = (float)(before.Value ?? 0), SpacingAfter = (float)(after.Value ?? 8) });
            })) } };
    }
    private Control DesignTools()
    {
        var pageColor = new TextBox { Text = "#FFFFFF", Width = 120 };
        return NativeUi.Row(NativeRibbon.Group(L("Themes", "テーマ", "الأنساق"), WordMenu(L("Themes / fonts / colors", "テーマ／フォント／配色", "الأنساق والخطوط والألوان"), ThemeMenu)), NativeRibbon.Group(L("Page background", "ページの背景", "خلفية الصفحة"), pageColor,
            Action(L("Apply page color", "ページの色を適用", "تطبيق لون الصفحة"), () => NativeAction(() => NativeWordEditingActions.Run(editor.DocumentHost, session =>
            { var color = DocColorOf(pageColor.Text); session.Document.SectionProperties.PageBackgroundColor = color; foreach (var section in session.Document.Sections) section.Properties.PageBackgroundColor = color; }))),
            Action(L("White background", "白い背景", "خلفية بيضاء"), () => NativeAction(() => NativeWordEditingActions.Run(editor.DocumentHost, session =>
            { session.Document.SectionProperties.PageBackgroundColor = null; foreach (var section in session.Document.Sections) section.Properties.PageBackgroundColor = null; }))), WordMenu(L("Watermark", "透かし", "علامة مائية"), WatermarkMenu), WordMenu(L("Page borders", "ページ罫線", "حدود الصفحة"), PageBorderMenu)),
            NativeRibbon.Group(L("Document formatting", "文書の書式", "تنسيق المستند"), ParagraphSpacing(), Cmd(L("Clear selected formatting", "選択部分の書式をクリア", "مسح تنسيق التحديد"), EditorHomeCommandIds.Font.ClearFormatting)));
    }
    private Control ReferencesTools()
    {
        var levels = new NumericUpDown { Minimum = 1, Maximum = 6, Value = 3, Width = 80 };
        var caption = new TextBox { Text = L("Figure", "図", "شكل"), Width = 120 }; var title = new TextBox { Width = 180, PlaceholderText = L("Caption text", "図表番号の説明", "نص التسمية التوضيحية") };
        return NativeUi.Row(NativeRibbon.Group(L("Table of contents", "目次", "جدول المحتويات"), levels,
                Action(L("Insert contents", "目次を挿入", "إدراج المحتويات"), () => Execute(EditorReferencesCommandIds.TableOfContents.Insert, new EditorTocInsertRequest((int)(levels.Value ?? 3), true, true))),
                Cmd(L("Update contents", "目次を更新", "تحديث المحتويات"), EditorReferencesCommandIds.TableOfContents.Update)),
            NativeRibbon.Group(L("Notes", "脚注", "الحواشي"), Cmd(L("Insert footnote", "脚注を挿入", "إدراج حاشية سفلية"), EditorReferencesCommandIds.Notes.InsertFootnote), Cmd(L("Insert endnote", "文末脚注を挿入", "إدراج حاشية ختامية"), EditorReferencesCommandIds.Notes.InsertEndnote)),
            NativeRibbon.Group(L("Captions", "図表番号", "التسميات التوضيحية"), caption, title,
                Action(L("Insert caption", "図表番号を挿入", "إدراج تسمية توضيحية"), () => Execute(EditorReferencesCommandIds.Captions.InsertCaption, new EditorCaptionInsertRequest(caption.Text, title.Text)))),
            NativeRibbon.Group(L("Citations and index", "引用と索引", "الاقتباسات والفهرس"), WordMenu(L("Sources / citation", "出典／引用", "المصادر والاقتباس"), CitationMenu), Action(L("Bibliography", "参考文献", "قائمة المراجع"), () => NativeAction(() => NativeWordAuthoring.InsertBibliography(editor.DocumentHost))), WordMenu(L("Index", "索引", "فهرس"), IndexMenu), WordMenu(L("Cross-reference", "相互参照", "مرجع تبادلي"), CrossReferenceMenu)),
            NativeRibbon.Group("Zotero", WordMenu("Zotero", ZoteroMenu)),
            NativeRibbon.Group(L("Fields", "フィールド", "الحقول"), Cmd(L("Update all fields", "すべてのフィールドを更新", "تحديث جميع الحقول"), EditorReferencesCommandIds.Fields.UpdateAll), Cmd(L("Update page numbers", "ページ番号を更新", "تحديث أرقام الصفحات"), EditorReferencesCommandIds.Fields.UpdatePageNumbers)));
    }
    private Control ViewTools()
    {
        var zoom = new Slider { Minimum = 25, Maximum = 250, Value = 100, Width = 150 };
        zoom.ValueChanged += (_, _) => { editor.DocumentHost.ZoomToPercent((float)zoom.Value); };
        var marks = new CheckBox { Name = "NawaWordFormattingMarks", Content = L("Formatting marks", "編集記号", "علامات التنسيق") };
        marks.IsCheckedChanged += (_, _) => editor.ShowInvisibles = marks.IsChecked == true;
        return NativeUi.Row(NativeRibbon.Group(L("Show", "表示", "إظهار"), marks), NativeRibbon.Group(L("Zoom", "ズーム", "التكبير"), zoom,
            Action("100%", () => { editor.DocumentHost.ZoomToPercent(100); zoom.Value = 100; return Task.CompletedTask; }),
            Action(L("Page width", "ページ幅", "عرض الصفحة"), () => { editor.ZoomMode = ProEditDocumentZoomMode.PageWidth; return Task.CompletedTask; }),
            Action(L("Whole page", "ページ全体", "الصفحة كاملة"), () => { editor.ZoomMode = ProEditDocumentZoomMode.WholePage; return Task.CompletedTask; })),
            NativeRibbon.Group(L("Export", "出力", "تصدير"), Action(L("PDF", "PDF", "PDF"), ExportPdf), Action("Markdown", () => vm.ExportAsync("md")), Action("HTML", () => vm.ExportAsync("html"))));
    }
}
