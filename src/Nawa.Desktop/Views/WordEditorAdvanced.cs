using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Documents;
using ProEdit.Primitives;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private sealed record Item<T>(string Label, T Value) { public override string ToString() => Label; }
    private Task NativeAction(Action action)
    {
        if (!loaded || !vm.CanSave || mergeBusy) throw new InvalidOperationException(L("The document is not ready for editing.", "この文書はまだ編集できません。", "المستند غير جاهز للتحرير."));
        action(); editor.Focus(); UpdateStatus(); return Task.CompletedTask;
    }
    private Control CommentTools()
    {
        var choice = new ComboBox { MinWidth = 320, MaxWidth = 600 }; var body = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 360, Height = 120, MaxLength = 64_000 };
        var title = L("Comments", "コメント", "التعليقات"); var button = new Button { Content = title };
        void Refresh(int? prefer = null)
        {
            var selected = prefer ?? (choice.SelectedItem as Item<int>)?.Value;
            choice.ItemsSource = editor.DocumentHost.Document.Comments.Values.OrderBy(comment => comment.ThreadId ?? comment.Id).ThenBy(comment => comment.Id)
                .Select(comment => { var text = NativeWordEditingActions.CommentText(comment).Replace('\n', ' '); if (text.Length > 120) text = text[..120] + "…"; return new Item<int>($"{(comment.ParentId is null ? "" : "↳ ")}{comment.Author}: {text}{(comment.IsResolved ? " ✓" : "")}", comment.Id); }).ToArray();
            choice.SelectedItem = choice.ItemsSource!.OfType<Item<int>>().FirstOrDefault(item => item.Value == selected);
        }
        int Selected() => (choice.SelectedItem as Item<int>)?.Value ?? throw new InvalidOperationException(L("Choose a comment.", "コメントを選択してください。", "اختر تعليقًا."));
        choice.SelectionChanged += (_, _) => { if (choice.SelectedItem is Item<int> item && editor.DocumentHost.Document.Comments.TryGetValue(item.Value, out var comment)) body.Text = NativeWordEditingActions.CommentText(comment); };
        Task Apply(Action action) => NativeAction(() => { action(); Refresh(); });
        button.Flyout = new Flyout { Content = NativeUi.Stack(new TextBlock { Text = title, FontSize = 18 }, choice, body,
            NativeUi.Wrap(Action(L("Add to selection", "選択範囲に追加", "إضافة إلى التحديد"), () => Apply(() => NativeWordEditingActions.AddComment(editor.DocumentHost, body.Text ?? ""))),
                Action(L("Reply", "返信", "رد"), () => Apply(() => NativeWordEditingActions.AddComment(editor.DocumentHost, body.Text ?? "", Selected()))),
                Action(L("Update text", "本文を更新", "تحديث النص"), () => Apply(() => NativeWordEditingActions.EditComment(editor.DocumentHost, Selected(), body.Text ?? "")))),
            NativeUi.Wrap(Action(L("Resolve / reopen", "解決／再開", "حل أو إعادة فتح"), () => Apply(() => NativeWordEditingActions.ResolveComment(editor.DocumentHost, Selected()))),
                Action(L("Delete comment", "コメントを削除", "حذف التعليق"), () => Apply(() => NativeWordEditingActions.DeleteComment(editor.DocumentHost, Selected()))))) };
        button.Flyout.Opened += (_, _) => Refresh(); return button;
    }
    private Control TableAppearance()
    {
        var fill = new TextBox { Text = "#E8F0FE", Width = 120 }; var borderColor = new TextBox { Text = "#64748B", Width = 120 };
        var width = new NumericUpDown { Minimum = 0, Maximum = 12, Increment = .25m, Value = 1, Width = 85 };
        var noBorder = new CheckBox { Content = L("Remove borders", "罫線を削除", "إزالة الحدود") }; var noFill = new CheckBox { Content = L("Clear shading", "塗りつぶしを解除", "إزالة التظليل") };
        var button = new Button { Content = L("Shading and borders", "網かけと罫線", "التظليل والحدود") };
        button.Flyout = new Flyout { Content = NativeUi.Stack(new TextBlock { Text = L("Selected table cells", "選択した表のセル", "خلايا الجدول المحددة"), FontWeight = FontWeight.SemiBold },
            NativeUi.Row(new TextBlock { Text = L("Fill", "塗りつぶし", "التعبئة") }, fill, noFill),
            NativeUi.Row(new TextBlock { Text = L("Border", "罫線", "الحدود") }, borderColor, width, noBorder),
            Action(L("Apply", "適用", "تطبيق"), () => NativeAction(() =>
            {
                var border = noBorder.IsChecked == true ? new BorderLine { Style = DocBorderStyle.None, Thickness = 0 } : new BorderLine { Color = DocColorOf(borderColor.Text), Thickness = (float)(width.Value ?? 1), Style = DocBorderStyle.Single };
                NativeWordEditingActions.SetTableCells(editor.DocumentHost, noFill.IsChecked == true ? null : DocColorOf(fill.Text), true, border, true); button.Flyout?.Hide();
            }))) }; return button;
    }
    private static DocColor DocColorOf(string? text)
    { if (!Color.TryParse(text, out var color)) throw new ArgumentException("Enter a valid color, for example #2563EB."); return new DocColor(color.R, color.G, color.B, color.A); }

    private async Task PictureProperties()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || !loaded) return;
        var images = NativeWordEditingActions.Images(editor.DocumentHost.Document); if (images.Count == 0) throw new InvalidOperationException(L("Insert a picture first.", "先に画像を挿入してください。", "أدرج صورة أولًا."));
        var generation = vm.DraftGeneration; var revision = vm.Revision;
        var selectedPicture = (SelectedWordObject() as ImageInline)?.Id;
        var choice = new ComboBox { ItemsSource = images.Select((image, index) => new Item<Guid>($"{index + 1} · {image.Width:0} × {image.Height:0}", image.Id)).ToArray(), SelectedIndex = Math.Max(0, images.ToList().FindIndex(image => image.Id == selectedPicture)) };
        NumericUpDown Number(decimal value, decimal min, decimal max) => new() { Value = value, Minimum = min, Maximum = max, Width = 100, Increment = 1 };
        var width = Number(100, 1, 10_000); var height = Number(100, 1, 10_000); var rotation = Number(0, -360, 360);
        var left = Number(0, 0, 99); var top = Number(0, 0, 99); var right = Number(0, 0, 99); var bottom = Number(0, 0, 99);
        var picture = new Image { MaxHeight = 280, MaxWidth = 450, Stretch = Stretch.Uniform }; Avalonia.Media.Imaging.Bitmap? bitmap = null;
        void Load()
        {
            var id = ((Item<Guid>)choice.SelectedItem!).Value; var image = images.Single(value => value.Id == id);
            width.Value = (decimal)image.Width; height.Value = (decimal)image.Height; rotation.Value = (decimal)image.Rotation;
            left.Value = (decimal)(image.Crop?.Left ?? 0) * 100; top.Value = (decimal)(image.Crop?.Top ?? 0) * 100;
            right.Value = (decimal)(image.Crop?.Right ?? 0) * 100; bottom.Value = (decimal)(image.Crop?.Bottom ?? 0) * 100;
            picture.Source = null; bitmap?.Dispose(); using var imageStream = new MemoryStream(image.Data, false); bitmap = new Avalonia.Media.Imaging.Bitmap(imageStream); picture.Source = bitmap;
        }
        var window = new Window { Title = L("Picture properties", "画像のプロパティ", "خصائص الصورة"), Width = 650, Height = 620 };
        window.Content = new Border { Padding = new(16), Child = NativeUi.Stack(choice, picture,
            NativeUi.Wrap(new TextBlock { Text = L("Width / height / rotation", "幅／高さ／回転", "العرض والارتفاع والدوران") }, width, height, rotation),
            new TextBlock { Text = L("Crop percentages: left, top, right, bottom", "トリミング率：左・上・右・下", "نسب القص: يسار، أعلى، يمين، أسفل") }, NativeUi.Wrap(left, top, right, bottom),
            Action(L("Apply picture changes", "画像の変更を適用", "تطبيق تغييرات الصورة"), () => NativeAction(() =>
            {
                if (vm.Revision != revision || vm.DraftGeneration != generation) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]);
                var id = ((Item<Guid>)choice.SelectedItem!).Value;
                NativeWordEditingActions.SetImage(editor.DocumentHost, id, (float)width.Value!.Value, (float)height.Value!.Value, (float)rotation.Value!.Value,
                    new ImageCrop((float)left.Value!.Value / 100, (float)top.Value!.Value / 100, (float)right.Value!.Value / 100, (float)bottom.Value!.Value / 100)); window.Close();
            }))) };
        choice.SelectionChanged += (_, _) => Load(); Load();
        TrackWordWindow(window); try { await window.ShowDialog(owner); } finally { picture.Source = null; bitmap?.Dispose(); }
    }

    private Control EquationTools()
    {
        var title = L("Equation", "数式", "معادلة"); var choice = new ComboBox { MinWidth = 280 };
        var button = new Button { Content = title };
        button.Flyout = new Flyout { Content = NativeUi.Stack(choice,
            Action(L("Insert equation", "数式を挿入", "إدراج معادلة"), async () => { button.Flyout?.Hide(); await EditEquation(null); }),
            Action(L("Edit chosen equation", "選択した数式を編集", "تحرير المعادلة المختارة"), async () => { var selected = (choice.SelectedItem as Item<EquationInline>)?.Value ?? throw new InvalidOperationException(L("Choose an equation.", "数式を選択してください。", "اختر معادلة.")); button.Flyout?.Hide(); await EditEquation(selected); })) };
        button.Flyout.Opened += (_, _) => { choice.ItemsSource = NativeWordEditingActions.Equations(editor.DocumentHost.Document).Select((equation, index) => new Item<EquationInline>(title + " " + (index + 1), equation)).ToArray(); choice.SelectedIndex = choice.ItemCount > 0 ? 0 : -1; };
        return button;
    }
    private async Task EditEquation(EquationInline? existing)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || !loaded) return;
        var generation = vm.DraftGeneration; var revision = vm.Revision;
        var draft = existing is null ? new EquationInline(new MathRun { Text = "x = 1" }) : (EquationInline)DocumentClone.CloneInline(existing);
        var builder = new NativeEquationEditor { Language = vm.Text.Language }; builder.SetEquation(draft);
        var preview = new ProEditDocumentEditor { IsReadOnly = true, ZoomMode = ProEditDocumentZoomMode.PageWidth };
        void RefreshPreview()
        {
            var document = new Document(); document.Blocks.Clear(); var paragraph = new ParagraphBlock(); paragraph.Inlines.Add(DocumentClone.CloneInline(draft)); document.Blocks.Add(paragraph);
            preview.Document = document; NativeDocumentFonts.Apply(preview.DocumentHost);
        }
        builder.EquationEdited += (_, _) => RefreshPreview();
        var window = new Window { Title = L("Equation editor", "数式エディター", "محرر المعادلات"), Width = 1050, Height = 720 };
        var grid = new Grid { RowDefinitions = new("*,Auto"), ColumnDefinitions = new("3*,2*"), Margin = new(12), ColumnSpacing = 12 };
        grid.Children.Add(builder); Grid.SetColumn(preview, 1); grid.Children.Add(preview);
        var apply = Action(L("Apply equation", "数式を適用", "تطبيق المعادلة"), () => NativeAction(() =>
        {
            if (vm.Revision != revision || vm.DraftGeneration != generation) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]);
            NativeWordEditingActions.SetEquation(editor.DocumentHost, draft.Root, existing); window.Close();
        })); Grid.SetRow(apply, 1); Grid.SetColumnSpan(apply, 2); grid.Children.Add(apply); window.Content = grid;
        TrackWordWindow(window); RefreshPreview(); try { await window.ShowDialog(owner); } finally { preview.DocumentHost.Dispose(); }
    }

    private Control ContentControlTools()
    {
        var title = L("Content controls", "コンテンツ コントロール", "عناصر تحكم المحتوى"); var button = new Button { Content = title };
        var choice = new ComboBox { MinWidth = 310 }; var kind = new ComboBox { ItemsSource = new[] { new Item<ContentControlDataType>(L("Text", "テキスト", "نص"), ContentControlDataType.None), new Item<ContentControlDataType>(L("Checkbox", "チェック ボックス", "مربع اختيار"), ContentControlDataType.CheckBox), new Item<ContentControlDataType>(L("Date", "日付", "تاريخ"), ContentControlDataType.Date), new Item<ContentControlDataType>(L("Drop-down list", "ドロップダウン", "قائمة منسدلة"), ContentControlDataType.DropDownList), new Item<ContentControlDataType>(L("Editable list", "編集可能なリスト", "قائمة قابلة للتحرير"), ContentControlDataType.ComboBox) }, SelectedIndex = 0 };
        var alias = new TextBox { PlaceholderText = L("Title", "タイトル", "العنوان"), MaxLength = 256, MinWidth = 180 }; var tag = new TextBox { PlaceholderText = L("Tag", "タグ", "وسم"), MaxLength = 256, MinWidth = 180 };
        var value = new TextBox { PlaceholderText = L("Initial text / selected value", "初期テキスト／選択値", "النص الأولي أو القيمة المحددة"), MaxLength = 32767 };
        var choices = new TextBox { AcceptsReturn = true, Height = 85, MaxLength = 25_600, PlaceholderText = L("List choices, one per line", "リスト項目（1 行に 1 項目）", "خيارات القائمة، خيار لكل سطر") };
        var date = new DatePicker { SelectedDate = DateTimeOffset.Now }; var check = new CheckBox { Content = L("Checked", "チェック済み", "محدد") }; var locked = new CheckBox { Content = L("Lock contents", "内容をロック", "قفل المحتوى") };
        void Refresh()
        {
            choice.ItemsSource = new[] { new Item<int?>(L("New control", "新しいコントロール", "عنصر جديد"), null) }.Concat(NativeWordEditingActions.ContentControls(editor.DocumentHost.Document).Where(control => control.Id is not null).Select(control => new Item<int?>((control.Alias ?? control.Tag ?? title) + " · " + control.Id, control.Id))).ToArray(); choice.SelectedIndex = 0;
        }
        choice.SelectionChanged += (_, _) =>
        {
            var id = (choice.SelectedItem as Item<int?>)?.Value;
            var source = id is null ? null : NativeWordEditingActions.ContentControls(editor.DocumentHost.Document).FirstOrDefault(control => control.Id == id);
            if (source is null) { alias.Text = tag.Text = value.Text = choices.Text = ""; kind.SelectedIndex = 0; check.IsChecked = locked.IsChecked = false; return; } alias.Text = source.Alias; tag.Text = source.Tag; value.Text = source.SelectedValue;
            kind.SelectedItem = kind.ItemsSource!.OfType<Item<ContentControlDataType>>().First(item => item.Value == source.DataType);
            choices.Text = string.Join("\n", source.Items.Select(item => item.DisplayText ?? item.Value)); check.IsChecked = source.IsChecked; locked.IsChecked = source.Lock is "contentLocked" or "sdtContentLocked";
            if (DateTimeOffset.TryParse(source.FullDate, out var selectedDate)) date.SelectedDate = selectedDate;
        };
        void ShowFields()
        {
            var selected = (kind.SelectedItem as Item<ContentControlDataType>)?.Value ?? ContentControlDataType.None;
            choices.IsVisible = selected is ContentControlDataType.DropDownList or ContentControlDataType.ComboBox;
            date.IsVisible = selected == ContentControlDataType.Date; check.IsVisible = selected == ContentControlDataType.CheckBox;
        }
        kind.SelectionChanged += (_, _) => ShowFields(); ShowFields();
        button.Flyout = new Flyout { Content = NativeUi.Stack(new TextBlock { Text = title, FontSize = 18 }, choice, kind, NativeUi.Row(alias, tag), value, choices, NativeUi.Wrap(date, check, locked),
            Action(L("Apply control", "コントロールを適用", "تطبيق عنصر التحكم"), () => NativeAction(() =>
            {
                var properties = new ContentControlProperties { Alias = alias.Text, Tag = tag.Text, DataType = ((Item<ContentControlDataType>)kind.SelectedItem!).Value, IsChecked = check.IsChecked, Lock = locked.IsChecked == true ? "contentLocked" : null, FullDate = date.SelectedDate?.ToString("O"), DateFormat = "yyyy-MM-dd", SelectedValue = value.Text };
                properties.Items.AddRange((choices.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(text => new ContentControlListItem { Value = text, DisplayText = text }));
                var id = (choice.SelectedItem as Item<int?>)?.Value;
                if (id is null) NativeWordEditingActions.InsertContentControl(editor.DocumentHost, properties, value.Text ?? ""); else NativeWordEditingActions.UpdateContentControl(editor.DocumentHost, id.Value, properties);
                button.Flyout?.Hide();
            }))) }; button.Flyout.Opened += (_, _) => Refresh(); return button;
    }
}
