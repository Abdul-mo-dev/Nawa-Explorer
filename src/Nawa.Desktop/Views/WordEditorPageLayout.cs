using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private int WordPageSection => storyEditor is not null && storyShapeId is null ? storySection : NativeWordPageLayout.ActiveSection(documentEditor.DocumentHost);
    private Control WordMarginsGallery()
    {
        var panel = new StackPanel { Spacing = 3, MinWidth = 290 };
        foreach (var preset in NativeWordPageLayout.MarginPresets)
        {
            var name = preset.Key switch { "normal" => L("Normal", "標準", "عادي"), "narrow" => L("Narrow", "狭い", "ضيق"), "moderate" => L("Moderate", "やや狭い", "متوسط"), "wide" => L("Wide", "広い", "واسع"), "mirrored" => L("Mirrored", "見開きページ", "متقابل"), _ => "Office 2003 Default" };
            var button = Action(name, () => NativeAction(() => { NativeWordPageLayout.SetMargins(documentEditor.DocumentHost, WordPageSection,
                NativeWordPageLayout.TwipsToDips(preset.TopTwips), NativeWordPageLayout.TwipsToDips(preset.RightTwips), NativeWordPageLayout.TwipsToDips(preset.BottomTwips), NativeWordPageLayout.TwipsToDips(preset.LeftTwips), preset.Mirrored); CloseWordFlyouts(); }));
            button.Name = "NawaWordMargins_" + preset.Key;
            button.Content = NativeUi.Stack(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold }, new TextBlock { FontSize = 11,
                Text = $"{L("Top / Bottom", "上 / 下", "أعلى / أسفل")}: {preset.TopTwips / 1440d:0.##}\" / {preset.BottomTwips / 1440d:0.##}\" · {L("Left / Right", "左 / 右", "يسار / يمين")}: {preset.LeftTwips / 1440d:0.##}\" / {preset.RightTwips / 1440d:0.##}\"" });
            button.HorizontalContentAlignment = HorizontalAlignment.Left; panel.Children.Add(button);
        }
        var p = documentEditor.DocumentHost.Document.GetSection(WordPageSection).Properties;
        NumericUpDown Value(float? value) => new() { Value = (decimal)(value ?? 96) / 96, Minimum = 0, Maximum = 21, Increment = .05m, Width = 90 };
        var top = Value(p.MarginTop); var right = Value(p.MarginRight); var bottom = Value(p.MarginBottom); var left = Value(p.MarginLeft);
        var mirror = new CheckBox { Content = L("Mirror margins", "余白を左右対称にする", "هوامش متقابلة"), IsChecked = documentEditor.DocumentHost.Document.MirrorMargins };
        panel.Children.Add(new Expander { Header = L("Custom margins…", "ユーザー設定の余白…", "هوامش مخصصة…"), Content = NativeUi.Stack(
            new TextBlock { Text = L("Top / right / bottom / left (inches)", "上 / 右 / 下 / 左（インチ）", "أعلى / يمين / أسفل / يسار (بوصة)") }, NativeUi.Row(top, right, bottom, left), mirror,
            Action(L("Apply", "適用", "تطبيق"), () => NativeAction(() => { NativeWordPageLayout.SetMargins(documentEditor.DocumentHost, WordPageSection, (float)(top.Value ?? 1) * 96, (float)(right.Value ?? 1) * 96, (float)(bottom.Value ?? 1) * 96, (float)(left.Value ?? 1) * 96, mirror.IsChecked == true); CloseWordFlyouts(); }))) });
        return panel;
    }
    private Control WordPaperGallery()
    {
        var panel = new StackPanel { Spacing = 2, MinWidth = 240 };
        foreach (var preset in NativeWordPageLayout.Papers)
        {
            var button = Action(preset.Name, () => NativeAction(() => { NativeWordPageLayout.SetPaper(documentEditor.DocumentHost, WordPageSection, NativeWordPageLayout.TwipsToDips(preset.WidthTwips), NativeWordPageLayout.TwipsToDips(preset.HeightTwips)); CloseWordFlyouts(); }));
            button.Name = "NawaWordPaper_" + preset.Key;
            button.Content = NativeUi.Stack(new TextBlock { Text = preset.Name, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = $"{preset.WidthTwips / 1440d:0.##}\" × {preset.HeightTwips / 1440d:0.##}\"", FontSize = 11 });
            button.HorizontalContentAlignment = HorizontalAlignment.Left; panel.Children.Add(button);
        }
        var p = documentEditor.DocumentHost.Document.GetSection(WordPageSection).Properties;
        var width = new NumericUpDown { Value = (decimal)(p.PageWidth ?? 816) / 96, Minimum = 1, Maximum = 22, Increment = .1m, Width = 110 };
        var height = new NumericUpDown { Value = (decimal)(p.PageHeight ?? 1056) / 96, Minimum = 1, Maximum = 22, Increment = .1m, Width = 110 };
        var all = new CheckBox { Content = L("Apply to all sections", "すべてのセクションに適用", "تطبيق على جميع المقاطع") };
        panel.Children.Add(new Expander { Header = L("More paper sizes…", "その他の用紙サイズ…", "مزيد من أحجام الورق…"), Content = NativeUi.Stack(
            new TextBlock { Text = L("Width / height (inches)", "幅 / 高さ（インチ）", "العرض / الارتفاع (بوصة)") }, NativeUi.Row(width, height), all,
            Action(L("Apply", "適用", "تطبيق"), () => NativeAction(() => { NativeWordPageLayout.SetPaper(documentEditor.DocumentHost, WordPageSection, (float)(width.Value ?? 8.5m) * 96, (float)(height.Value ?? 11) * 96, all.IsChecked == true); CloseWordFlyouts(); }))) });
        return panel;
    }
    private Control WordBreaksMenu()
    {
        var panel = new StackPanel { Spacing = 2 };
        foreach (var (label, ja, ar, kind) in new[] {
            ("Page", "改ページ", "صفحة", EditorBreakKind.Page), ("Column", "段区切り", "عمود", EditorBreakKind.Column),
            ("Next Page Section", "次のページから開始", "مقطع في الصفحة التالية", EditorBreakKind.SectionNextPage), ("Continuous Section", "現在の位置から開始", "مقطع مستمر", EditorBreakKind.SectionContinuous),
            ("Even Page Section", "偶数ページから開始", "مقطع في صفحة زوجية", EditorBreakKind.SectionEvenPage), ("Odd Page Section", "奇数ページから開始", "مقطع في صفحة فردية", EditorBreakKind.SectionOddPage) })
            panel.Children.Add(Action(L(label, ja, ar), async () => { if (storyEditor is not null) CloseStoryEditor(); await Execute(EditorLayoutCommandIds.PageSetup.Breaks, new EditorBreakRequest(kind)); CloseWordFlyouts(); }));
        return panel;
    }
    private Control WordColumnsMenu()
    {
        var panel = new StackPanel { Spacing = 2 };
        foreach (var count in new[] { 1, 2, 3 })
            panel.Children.Add(Action(count.ToString(), () => NativeAction(() => { NativeWordPageLayout.SetColumns(documentEditor.DocumentHost, WordPageSection, count, 48, false); CloseWordFlyouts(); })));
        var p = documentEditor.DocumentHost.Document.GetSection(WordPageSection).Properties;
        var number = new NumericUpDown { Value = p.ColumnCount ?? 1, Minimum = 1, Maximum = 12, Width = 100 };
        var gap = new NumericUpDown { Value = (decimal)(p.ColumnGap ?? 48) / 96, Minimum = 0, Maximum = 5, Increment = .05m, Width = 100 };
        var separator = new CheckBox { Content = L("Line between", "境界線を引く", "خط بين الأعمدة"), IsChecked = p.ColumnSeparator == true };
        panel.Children.Add(new Expander { Header = L("More columns…", "段組みの詳細設定…", "مزيد من الأعمدة…"), Content = NativeUi.Stack(new TextBlock { Text = L("Columns / spacing (inches)", "段数 / 間隔（インチ）", "الأعمدة / التباعد (بوصة)") }, NativeUi.Row(number, gap), separator,
            Action(L("Apply", "適用", "تطبيق"), () => NativeAction(() => { NativeWordPageLayout.SetColumns(documentEditor.DocumentHost, WordPageSection, (int)(number.Value ?? 1), (float)(gap.Value ?? .5m) * 96, separator.IsChecked == true); CloseWordFlyouts(); }))) });
        return panel;
    }
}
