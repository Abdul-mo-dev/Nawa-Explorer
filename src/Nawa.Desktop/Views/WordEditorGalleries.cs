using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Nawa.Documents;
using ProEdit.Documents;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private async Task ApplyFontFamily(string? chosen = null)
    {
        if (!loaded || loading || refreshingWordRibbon || !vm.CanSave) return;
        var family = (chosen ?? wordFontFamily?.Text)?.Trim();
        if (string.IsNullOrEmpty(family) || family.Length > 200) return;
        var current = editor.DocumentHost.Services.GetRequired<IRibbonContextSnapshotProvider>().GetSnapshot().Formatting.FontFamily;
        if (current.HasValue && string.Equals(current.Value, family, StringComparison.OrdinalIgnoreCase)) return;
        await Execute(EditorHomeCommandIds.Font.FamilySet, family);
    }
    private Control BuildWordColorPalette(string label, string initial, Func<string, Task> apply, Button? reset)
    {
        var root = new StackPanel { Spacing = 7, MaxWidth = 278 };
        if (reset is not null) { if (reset.Parent is Panel previous) previous.Children.Remove(reset); root.Children.Add(reset); }
        root.Children.Add(new TextBlock { Text = L("Theme Colors", "テーマの色", "ألوان النسق"), FontSize = 12, FontWeight = FontWeight.SemiBold });
        var theme = new[] { DocThemeColor.Light1, DocThemeColor.Dark1, DocThemeColor.Light2, DocThemeColor.Dark2, DocThemeColor.Accent1, DocThemeColor.Accent2, DocThemeColor.Accent3, DocThemeColor.Accent4, DocThemeColor.Accent5, DocThemeColor.Accent6 };
        var colors = new UniformGrid { Columns = 10 };
        var swatches = new List<Button>();
        Button Swatch(string color, string tip)
        {
            var button = Action(tip, async () => { await apply(color); CloseWordFlyouts(); });
            button.Name = "NawaWordColor" + color.TrimStart('#'); button.Content = new Border { Background = Brush.Parse(color), Width = 18, Height = 18, BorderThickness = new(.5), BorderBrush = Brushes.Gray };
            button.Width = button.Height = button.MinHeight = button.MinWidth = 24; button.Padding = new(2); button.Margin = new(0);
            ToolTip.SetTip(button, tip); swatches.Add(button); return button;
        }
        for (var row = 0; row < 6; row++) foreach (var id in theme)
        {
            var value = editor.DocumentHost.Document.ThemeColors.GetOrDefault(id); var amount = new[] { 0d, .8, .6, .4, -.25, -.5 }[row];
            byte Channel(byte channel) => (byte)Math.Clamp(Math.Round(amount >= 0 ? channel + (255 - channel) * amount : channel * (1 + amount)), 0, 255);
            var color = $"#{Channel(value.R):X2}{Channel(value.G):X2}{Channel(value.B):X2}";
            colors.Children.Add(Swatch(color, id + (row == 0 ? "" : " · " + (amount * 100).ToString("+0;-0") + "%") + " · " + color));
        }
        root.Children.Add(colors); root.Children.Add(new TextBlock { Text = L("Standard Colors", "標準の色", "ألوان قياسية"), FontSize = 12, FontWeight = FontWeight.SemiBold });
        var standard = new UniformGrid { Columns = 10 };
        foreach (var color in new[] { "#C00000", "#FF0000", "#FFC000", "#FFFF00", "#92D050", "#00B050", "#00B0F0", "#0070C0", "#002060", "#7030A0" }) standard.Children.Add(Swatch(color, color));
        root.Children.Add(standard);
        foreach (var button in swatches) button.KeyDown += (_, e) =>
        {
            var delta = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -10, Key.Down => 10, _ => 0 };
            if (delta == 0) return; swatches[(swatches.IndexOf(button) + delta + swatches.Count) % swatches.Count].Focus(); e.Handled = true;
        };
        var valueBox = new TextBox { Text = initial, Width = 140, MaxLength = 9 };
        AutomationProperties.SetName(valueBox, L("Custom color", "ユーザー設定の色", "لون مخصص"));
        var custom = new Expander { Header = L("More Colors…", "その他の色…", "ألوان إضافية…"), Content = NativeUi.Row(valueBox,
            Action(L("Apply", "適用", "تطبيق"), async () => { await apply(valueBox.Text ?? initial); CloseWordFlyouts(); })) };
        root.Children.Add(custom); return root;
    }
    private void CloseWordFlyouts()
    {
        // The invoking flyout owns the popup controls, while its Button remains in the ribbon.
        foreach (var button in this.GetLogicalDescendants().OfType<Button>()) button.Flyout?.Hide();
    }
    private Button ListGallery(bool bullets, bool multilevel = false) => WordMenu(multilevel ? L("Multilevel List", "アウトライン", "قائمة متعددة المستويات") : bullets ? L("Bullets", "箇条書き", "تعداد نقطي") : L("Numbering", "番号", "ترقيم"), () =>
    {
        var gallery = new UniformGrid { Columns = 3, MaxWidth = 360 };
        var options = bullets ? new[] { ("•", ListNumberFormat.Bullet), ("○", ListNumberFormat.Bullet), ("■", ListNumberFormat.Bullet), ("◆", ListNumberFormat.Bullet), ("✓", ListNumberFormat.Bullet), ("–", ListNumberFormat.Bullet) }
            : new[] { ("%1.", ListNumberFormat.Decimal), ("%1)", ListNumberFormat.Decimal), ("%1.", ListNumberFormat.UpperLetter), ("%1)", ListNumberFormat.LowerLetter), ("%1.", ListNumberFormat.UpperRoman), ("%1.", ListNumberFormat.LowerRoman) };
        foreach (var (marker, format) in options)
        {
            var display = bullets ? marker + "   ─────\n" + marker + "   ────\n" + marker + "   ─────" : multilevel ? "1.  ─────\n  1.1.  ────\n    1.1.1.  ───" : string.Join("\n", Enumerable.Range(1, 3).Select(n => (format switch { ListNumberFormat.UpperLetter => ((char)('A' + n - 1)).ToString(), ListNumberFormat.LowerLetter => ((char)('a' + n - 1)).ToString(), ListNumberFormat.UpperRoman => new[] { "I", "II", "III" }[n - 1], ListNumberFormat.LowerRoman => new[] { "i", "ii", "iii" }[n - 1], _ => n.ToString() }) + (marker.EndsWith(')') ? ")" : ".") + "  ─────"));
            var button = Action(display, () => NativeAction(() => NativeWordExperience.ApplyList(editor.DocumentHost, bullets ? ListKind.Bullet : ListKind.Numbered, marker, format, multilevel: multilevel)));
            button.Content = new TextBlock { Text = display, FontSize = 12, LineHeight = 20 }; button.Classes.Add("ribbon-gallery-item"); button.Width = 112; button.Height = 72; gallery.Children.Add(button);
        }
        var start = new NumericUpDown { Value = 1, Minimum = 1, Maximum = 32767, Width = 100 };
        var custom = new TextBox { Text = bullets ? "•" : "%1.", Width = 150, MaxLength = 50 };
        return NativeUi.Stack(gallery,
            Action(L("None", "なし", "بلا"), () => NativeAction(() => NativeWordExperience.ApplyList(editor.DocumentHost, ListKind.None, ""))),
            new Expander { Header = bullets ? L("Define New Bullet…", "新しい行頭文字の定義…", "تعريف رمز نقطي جديد…") : L("Define New Number Format…", "新しい番号書式の定義…", "تعريف تنسيق ترقيم جديد…"), Content = NativeUi.Stack(custom,
                bullets ? new Border() : NativeUi.Row(new TextBlock { Text = L("Start at", "開始番号", "البدء عند") }, start),
                Action(L("Apply", "適用", "تطبيق"), () => NativeAction(() => NativeWordExperience.ApplyList(editor.DocumentHost, bullets ? ListKind.Bullet : ListKind.Numbered, custom.Text ?? (bullets ? "•" : "%1."), start: (int)(start.Value ?? 1), multilevel: multilevel)))) });
    });
    private Button ExpandedStyleCard(string id)
    {
        var styles = editor.DocumentHost.Services.GetRequired<IStyleService>(); var preview = styles.GetParagraphStylePreview(id); var label = styles.GetParagraphStyles().FirstOrDefault(s => s.Id == id).Name ?? id;
        var sample = new TextBlock { Text = "AaBbCc", FontSize = Math.Clamp(preview?.FontSize ?? 16, 12, 24), FontFamily = new FontFamily(preview?.FontFamily ?? "Arial"),
            FontWeight = preview?.FontWeight == DocFontWeight.Bold ? FontWeight.Bold : FontWeight.Normal, FontStyle = preview?.FontStyle == DocFontStyle.Italic ? FontStyle.Italic : FontStyle.Normal,
            Foreground = preview?.Color is { A: > 0 } color ? new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B)) : Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center };
        var button = Action(label, () => NativeAction(() => NativeWordEditingActions.ApplyParagraphStyle(editor.DocumentHost, id)));
        button.Content = NativeUi.Stack(new Border { Background = Brushes.White, Padding = new(6), Height = 42, Child = sample }, new TextBlock { Text = label, FontSize = 11, MaxWidth = 100, TextTrimming = TextTrimming.CharacterEllipsis });
        button.Width = 110; button.Height = 72; button.Padding = new(3); button.Classes.Add("ribbon-gallery-item"); return button;
    }
    private Control ShapeInsertGallery()
    {
        var gallery = new UniformGrid { Columns = 3, MaxWidth = 390 };
        foreach (var (preset, title) in new[] { ("rect", L("Rectangle", "四角形", "مستطيل")), ("roundRect", L("Rounded Rectangle", "角丸四角形", "مستطيل مستدير")), ("ellipse", L("Oval", "楕円", "بيضاوي")), ("triangle", L("Triangle", "三角形", "مثلث")), ("diamond", L("Diamond", "ひし形", "معين")), ("rightArrow", L("Right Arrow", "右矢印", "سهم يمين")), ("line", L("Line", "直線", "خط")), ("star5", L("Star", "星", "نجمة")), ("hexagon", L("Hexagon", "六角形", "سداسي")) })
        {
            var button = Cmd(title, EditorInsertCommandIds.Illustrations.Shapes, preset); button.Width = 120; button.Height = 46; gallery.Children.Add(button);
        }
        return gallery;
    }
}
