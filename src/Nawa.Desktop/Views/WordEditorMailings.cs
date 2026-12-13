using System.Runtime.CompilerServices;
using Nawa.Presentation.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Controls.Skia.Avalonia;
using ProEdit.Editing;

namespace Nawa.Desktop.Views;

public sealed partial class WordEditorView
{
    private sealed class MergeWorkspace
    { public WordRecipientTable? Recipients; public string Name = ""; public int First = 1, Last = 1; public string? Field; }
    private static readonly ConditionalWeakTable<DocumentTabViewModel, MergeWorkspace> MergeWorkspaces = new();
    private WordRecipientTable? mergeRecipients;
    private readonly ComboBox mergeFields = new() { MinWidth = 170 };
    private readonly TextBlock mergeStatus = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 450 };
    private readonly NumericUpDown mergeFirst = new() { Minimum = 1, Maximum = 10_000, Value = 1, Width = 90, ShowButtonSpinner = false };
    private readonly NumericUpDown mergeLast = new() { Minimum = 1, Maximum = 10_000, Value = 1, Width = 90, ShowButtonSpinner = false };
    private bool mergeBusy;

    private Control[] Mailings()
    {
        var workspace = MergeWorkspaces.GetOrCreateValue(vm); mergeRecipients = workspace.Recipients;
        if (mergeRecipients is { } existing)
        {
            mergeFields.ItemsSource = existing.Columns; mergeFields.SelectedItem = workspace.Field ?? existing.Columns[0];
            mergeFirst.Maximum = mergeLast.Maximum = existing.Records.Count; mergeFirst.Value = workspace.First; mergeLast.Value = workspace.Last;
            mergeStatus.Text = workspace.Name + " · " + existing.Records.Count + " " + L("records", "レコード", "سجلًا");
        }
        mergeFields.SelectionChanged += (_, _) => workspace.Field = mergeFields.SelectedItem as string;
        mergeFirst.ValueChanged += (_, _) => workspace.First = (int)(mergeFirst.Value ?? 1);
        mergeLast.ValueChanged += (_, _) => workspace.Last = (int)(mergeLast.Value ?? 1);
        mergeFields.MinWidth = 0; NativeRibbon.Field(mergeFields, 150); NativeRibbon.Field(mergeFirst, 58); NativeRibbon.Field(mergeLast, 58);
        mergeStatus.FontSize = 10.5; mergeStatus.MaxWidth = 170; mergeStatus.TextWrapping = TextWrapping.NoWrap; mergeStatus.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(mergeStatus, mergeStatus.Text);
        wordRibbonRefreshers.Add(_ => { mergeFields.IsEnabled = mergeFirst.IsEnabled = mergeLast.IsEnabled = loaded && !loading && !mergeBusy && vm.CanSave && mergeRecipients is not null; });
        return [
            NativeRibbon.Section(L("Recipients", "宛先", "المستلمون"), "recipients", WordLarge(Action(L("Choose recipients", "宛先を選択", "اختيار المستلمين"), LoadRecipients), "recipients"),
                NativeRibbon.Column(WordSmall(Action(L("Review recipients", "宛先を確認", "مراجعة المستلمين"), ReviewRecipients), "settings", available: () => mergeRecipients is not null), mergeStatus)),
            NativeRibbon.Section(L("Write & insert", "文書とフィールド", "الكتابة والإدراج"), "mail-merge", NativeRibbon.Column(mergeFields,
                WordSmall(Action(L("Insert merge field", "差し込みフィールド", "إدراج حقل دمج"), async () =>
                {
                    if (mergeFields.SelectedItem is not string name) throw new InvalidOperationException(L("Choose a recipient field first.", "宛先のフィールドを選択してください。", "اختر حقل المستلم أولًا."));
                    await Execute(EditorMailingsCommandIds.WriteInsert.InsertMergeField, name);
                }), "mail-merge", available: () => mergeRecipients is not null))),
            NativeRibbon.Section(L("Preview results", "結果のプレビュー", "معاينة النتائج"), "preview", WordLarge(Action(L("Preview records", "差し込み結果を表示", "معاينة السجلات"), PreviewMerge), "preview", available: () => mergeRecipients is not null),
                NativeRibbon.Column(new TextBlock { Text = L("Records", "対象レコード", "السجلات"), FontSize = 11 }, NativeRibbon.Row(mergeFirst, new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center }, mergeLast))),
            NativeRibbon.Section(L("Finish & merge", "完了と差し込み", "الإنهاء والدمج"), "mail-merge", WordLarge(Action(L("Merge to one DOCX", "1 つの DOCX に差し込み", "دمج في مستند DOCX واحد"), () => ExportMerge(false)), "mail-merge", available: () => mergeRecipients is not null),
                WordLarge(Action(L("One DOCX per record", "レコードごとに DOCX", "مستند DOCX لكل سجل"), () => ExportMerge(true)), "export", available: () => mergeRecipients is not null))];
    }

    private async Task LoadRecipients()
    {
        if (mergeBusy || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, Title = L("Choose recipient list", "宛先一覧を選択", "اختر قائمة المستلمين"), FileTypeFilter = [new("CSV / TSV / XLSX") { Patterns = ["*.csv", "*.tsv", "*.xlsx"] }] });
        if (files.Count == 0) return;
        await using var source = await files[0].OpenReadAsync(); using var memory = new MemoryStream(); var buffer = new byte[65536]; int length;
        while ((length = await source.ReadAsync(buffer)) > 0) { if (memory.Length + length > 16 * 1024 * 1024) throw new InvalidDataException("Recipient lists are limited to 16 MB."); memory.Write(buffer, 0, length); }
        var bytes = memory.ToArray(); string? sheet = null; var delimiter = ',';
        if (top is Window owner && System.IO.Path.GetExtension(files[0].Name).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            var sheets = await Task.Run(() => NativeWordMailMerge.Worksheets(bytes).ToArray());
            if (sheets.Length > 1)
            {
                var choice = new ComboBox { ItemsSource = sheets, SelectedIndex = 0, MinWidth = 360 };
                var prompt = new Window { Title = L("Choose recipient worksheet", "宛先のワークシートを選択", "اختيار ورقة المستلمين"), Width = 460, SizeToContent = SizeToContent.Height };
                prompt.Content = new Border { Padding = new(18), Child = NativeUi.Stack(choice, Action(L("Use worksheet", "このシートを使用", "استخدام الورقة"), () => { prompt.Close(choice.SelectedItem as string); return Task.CompletedTask; })) };
                sheet = await prompt.ShowDialog<string?>(owner); if (sheet is null) return;
            }
        }
        if (top is Window csvOwner && System.IO.Path.GetExtension(files[0].Name).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var choice = new ComboBox { ItemsSource = new[] { new Item<char>(L("Comma (,)", "コンマ (,)", "فاصلة (,)"), ','), new Item<char>(L("Semicolon (;)", "セミコロン (;)", "فاصلة منقوطة (;)"), ';'), new Item<char>(L("Tab", "タブ", "علامة جدولة"), '\t') }, SelectedIndex = 0, MinWidth = 320 };
            var prompt = new Window { Title = L("CSV delimiter", "CSV 区切り文字", "فاصل CSV"), Width = 420, SizeToContent = SizeToContent.Height };
            prompt.Content = new Border { Padding = new(18), Child = NativeUi.Stack(choice, Action(L("Import recipients", "宛先を読み込む", "استيراد المستلمين"), () => { prompt.Close((choice.SelectedItem as Item<char>)?.Value); return Task.CompletedTask; })) };
            var selected = await prompt.ShowDialog<char?>(csvOwner); if (selected is null) return; delimiter = selected.Value;
        }
        var table = await Task.Run(() => NativeWordMailMerge.Import(bytes, files[0].Name, sheet, delimiter));
        mergeRecipients = table; var workspace = MergeWorkspaces.GetOrCreateValue(vm); workspace.Recipients = table; workspace.Name = files[0].Name; mergeFields.ItemsSource = table.Columns; mergeFields.SelectedIndex = 0;
        mergeFirst.Maximum = mergeLast.Maximum = table.Records.Count; mergeFirst.Value = 1; mergeLast.Value = table.Records.Count;
        mergeStatus.Text = files[0].Name + " · " + table.Records.Count + " " + L("records", "レコード", "سجلًا") + " · " + table.Columns.Length + " " + L("fields", "フィールド", "حقلًا") + (table.Warnings.Length == 0 ? "" : "\n" + string.Join("\n", table.Warnings));
        ToolTip.SetTip(mergeStatus, mergeStatus.Text); RefreshWordRibbon();
    }
    private WordRecipientTable SelectedRecipients()
    {
        var table = mergeRecipients ?? throw new InvalidOperationException(L("Choose a recipient list first.", "先に宛先一覧を選択してください。", "اختر قائمة المستلمين أولًا."));
        var first = (int)(mergeFirst.Value ?? 1); var last = (int)(mergeLast.Value ?? table.Records.Count);
        if (first < 1 || last < first || last > table.Records.Count || last - first + 1 > 1000) throw new ArgumentException(L("Select 1–1,000 records in a valid inclusive range.", "有効な範囲から 1～1,000 件のレコードを選択してください。", "حدد نطاقًا صحيحًا يشمل من سجل واحد إلى 1,000 سجل."));
        return table with { Records = table.Records.Skip(first - 1).Take(last - first + 1).ToArray() };
    }
    private async Task ReviewRecipients()
    {
        var table = mergeRecipients ?? throw new InvalidOperationException(L("Choose a recipient list first.", "先に宛先一覧を選択してください。", "اختر قائمة المستلمين أولًا."));
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var position = new NumericUpDown { Minimum = 1, Maximum = table.Records.Count, Value = 1, Width = 110 };
        var rows = new StackPanel { Spacing = 6 }; var values = new Dictionary<string, TextBox>();
        var note = new TextBlock { Text = L("Edits are kept in this merge list when you change records or close this window. The recipient file stays unchanged.", "レコードの移動や画面を閉じると編集内容が差し込み用の一覧に保存されます。宛先ファイルは変更されません。", "تُحفظ التعديلات في قائمة الدمج عند تغيير السجل أو إغلاق هذه النافذة. ويبقى ملف المستلمين دون تغيير."), TextWrapping = TextWrapping.Wrap };
        var window = new Window { Title = L("Review recipients", "宛先を確認", "مراجعة المستلمين"), Width = 700, Height = 600 };
        var current = -1;
        void KeepRecord()
        {
            if (current < 0) return;
            if (!ReferenceEquals(mergeRecipients, table)) throw new InvalidOperationException(L("The recipient list changed. Reopen its review window.", "宛先一覧が変更されました。確認画面を開き直してください。", "تغيرت قائمة المستلمين. افتح نافذة المراجعة مجددًا."));
            var changed = table.Records.ToArray(); changed[current] = values.ToDictionary(pair => pair.Key, pair => pair.Value.Text ?? "", StringComparer.OrdinalIgnoreCase);
            table = table with { Records = changed }; mergeRecipients = table; MergeWorkspaces.GetOrCreateValue(vm).Recipients = table;
        }
        void Show()
        {
            current = Math.Clamp((int)(position.Value ?? 1) - 1, 0, table.Records.Count - 1); rows.Children.Clear(); values.Clear();
            foreach (var field in table.Columns) { var input = new TextBox { Text = table.Records[current].GetValueOrDefault(field, ""), AcceptsReturn = true, MinHeight = 34, MaxLength = 32767 }; values[field] = input; rows.Children.Add(NativeUi.Stack(new TextBlock { Text = field, FontWeight = FontWeight.SemiBold }, input)); }
        }
        position.ValueChanged += (_, _) => { KeepRecord(); Show(); };
        var grid = new Grid { RowDefinitions = new("Auto,*,Auto"), Margin = new(16), RowSpacing = 10 }; grid.Children.Add(NativeUi.Wrap(new TextBlock { Text = L("Record", "レコード", "السجل") }, position));
        var scroll = new ScrollViewer { Content = rows }; Grid.SetRow(scroll, 1); grid.Children.Add(scroll); Grid.SetRow(note, 2); grid.Children.Add(note); window.Content = grid;
        window.Closing += (_, args) => { try { KeepRecord(); } catch (Exception error) { args.Cancel = true; vm.ReportError(error); } };
        TrackWordWindow(window); Show(); await window.ShowDialog(owner);
    }
    private async Task PreviewMerge()
    {
        if (!loaded || mergeBusy) return; var recipients = SelectedRecipients(); var template = Capture(); var revision = vm.Revision; var generation = vm.DraftGeneration;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var preview = new ProEditDocumentEditor { IsReadOnly = true, ZoomMode = ProEditDocumentZoomMode.PageWidth };
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center }; var window = new Window { Title = L("Mail merge preview", "差し込みプレビュー", "معاينة دمج المراسلات"), Width = 1000, Height = 760 };
        using var cancellation = new CancellationTokenSource(); var index = 0; var request = 0; var closed = false;
        var previous = new Button { Content = L("Previous", "前へ", "السابق") }; var next = new Button { Content = L("Next", "次へ", "التالي") };
        async Task Show()
        {
            var token = ++request; previous.IsEnabled = next.IsEnabled = false;
            if (vm.Revision != revision || vm.DraftGeneration != generation) { label.Text = L("The template changed. Open a new preview.", "テンプレートが変更されました。プレビューを開き直してください。", "تغير القالب. افتح معاينة جديدة."); return; }
            var bytes = await Task.Run(() => NativeWordMailMerge.MergeOne(template, recipients.Records[index], cancellation.Token), cancellation.Token);
            if (closed || token != request) return;
            preview.Document = NativeWordDocumentCodec.Load(bytes); NativeDocumentFonts.Apply(preview.DocumentHost);
            label.Text = (index + 1) + " / " + recipients.Records.Count + " · " + L("Read-only preview; template is unchanged", "読み取り専用プレビュー・テンプレートは変更されません", "معاينة للقراءة فقط؛ القالب لم يتغير");
            previous.IsEnabled = index > 0; next.IsEnabled = index < recipients.Records.Count - 1;
        }
        previous.Click += async (_, _) => { try { index--; await Show(); } catch (OperationCanceledException) { } catch (Exception error) { vm.ReportError(error); } };
        next.Click += async (_, _) => { try { index++; await Show(); } catch (OperationCanceledException) { } catch (Exception error) { vm.ReportError(error); } };
        var grid = new Grid { RowDefinitions = new("Auto,*") }; grid.Children.Add(new Border { Child = NativeUi.Wrap(previous, next, label), Padding = new(10) }); var scroll = new ScrollViewer { Content = preview }; Grid.SetRow(scroll, 1); grid.Children.Add(scroll); window.Content = grid;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => { closed = true; cancellation.Cancel(); preview.DocumentHost.Dispose(); completion.TrySetResult(); };
        TrackWordWindow(window);
        try { window.Show(owner); await Show(); await completion.Task; }
        catch (OperationCanceledException) when (closed) { }
        finally { if (!closed) window.Close(); }
    }
    private async Task ExportMerge(bool separate)
    {
        if (!loaded || mergeBusy) return; var recipients = SelectedRecipients(); var revision = vm.Revision; var generation = vm.DraftGeneration; var template = Capture();
        mergeBusy = true; editor.IsEnabled = false; RefreshWordRibbon();
        try { await vm.ExportMailMergeAsync(template, recipients.ToJson()["records"]!.AsArray(), separate, revision, generation, editorLifetime.Token); }
        finally { mergeBusy = false; editor.IsEnabled = loaded; RefreshWordRibbon(); }
    }
}
