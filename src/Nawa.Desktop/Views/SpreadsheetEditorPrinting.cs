using System.Text.Json.Nodes;
using Avalonia.Controls;
using Nawa.Documents;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private Button ViewAction(string label, Func<Task> action)
    { var button = new Button { Content = label, MinHeight = 30 }; button.Click += async (_, _) => await Guard(action); return button; }
    private async Task ExportPdf()
    {
        await Commit(); var revision = vm.Revision; var generation = vm.DraftGeneration; var state = grid.State;
        var structure = (JsonObject)vm.Structure.DeepClone(); var id = state.PrintAllSheets ? null : selected.Id; var options = state.PrintOptions; var title = vm.Title; var language = vm.Text.Language;
        var workbook = await vm.ReadBytesAsync();
        var bytes = await Task.Run(() => SpreadsheetPdfRenderer.Render(structure, id, title, options, language, workbook: workbook));
        await vm.ExportAsync("pdf", bytes, expectedRevision: revision, expectedDraftGeneration: generation);
    }
    private Control PageLayoutMenu()
    {
        var options = grid.State.PrintOptions;
        var original = new CheckBox { Content = L("Use workbook print areas, titles, margins and page setup", "ブックの印刷範囲・タイトル・余白・ページ設定を使う", "استخدام مناطق الطباعة والعناوين والهوامش وإعداد الصفحة المحفوظة"), IsChecked = options.UseWorkbookSetup };
        var header = new TextBox { Text = sheet["printSettings"]?["headers"]?["odd"]?.ToString() ?? "", Width = 350 };
        var footer = new TextBox { Text = sheet["printSettings"]?["footers"]?["odd"]?.ToString() ?? "", Width = 350 };
        var paper = new ComboBox { ItemsSource = new[] { "A4", "Letter", "Legal", "Tabloid", "A3", "A5", "B5" }, SelectedItem = options.Paper, Width = 130 };
        var landscape = new CheckBox { Content = L("Landscape", "横向き", "أفقي"), IsChecked = options.Landscape };
        var scale = new NumericUpDown { Minimum = 10, Maximum = 400, Value = (decimal)(options.Scale * 100), Increment = 5, Width = 120 };
        var fit = new CheckBox { Content = L("Fit selected columns to page width", "選択した列をページ幅に合わせる", "ملاءمة الأعمدة المحددة لعرض الصفحة"), IsChecked = options.FitColumns };
        var range = new TextBox { Text = options.Range ?? "", PlaceholderText = L("Blank uses the worksheet's used range", "空欄はシートの使用範囲", "اتركه فارغًا لاستخدام نطاق الورقة"), Width = 350 };
        var repeat = new NumericUpDown { Minimum = 0, Maximum = 100, Value = options.RepeatHeaderRows, Width = 100 };
        var gridlines = new CheckBox { Content = L("Gridlines", "グリッド線", "خطوط الشبكة"), IsChecked = options.Gridlines };
        var headings = new CheckBox { Content = L("Row and column headings", "行番号と列見出し", "عناوين الصفوف والأعمدة"), IsChecked = options.Headings };
        var charts = new CheckBox { Content = L("Include charts on separate pages", "グラフを別ページに出力", "تضمين المخططات في صفحات منفصلة"), IsChecked = options.Charts };
        var all = new CheckBox { Content = L("All visible worksheets", "表示中のすべてのシート", "جميع أوراق العمل الظاهرة"), IsChecked = grid.State.PrintAllSheets };
        return NativeUi.Stack(original, NativeUi.Row(Field(L("Paper", "用紙", "الورق"), paper), landscape), Field(L("Print range", "印刷範囲", "نطاق الطباعة"), range),
            NativeUi.Row(Field(L("Scale (%)", "倍率（%）", "المقياس (%)"), scale), Field(L("Repeat first rows", "先頭行を繰り返す", "تكرار الصفوف الأولى"), repeat)), fit, gridlines, headings, charts, all,
            Label(L("Workbook setup is used by default. Turn it off to preview custom options, then save the layout to the workbook if required. Hidden and filtered rows/columns are excluded. Header fields: &L / &C / &R, &P page, &N pages, &A sheet.", "既定ではブックのページ設定を使用します。オフにして独自設定を確認し、必要に応じてブックに保存してください。非表示の行列は出力しません。ヘッダー項目: &L / &C / &R、&P ページ、&N 総ページ、&A シート。", "تُستخدم إعدادات المصنف افتراضيًا. أوقفها لمعاينة خيارات مخصصة، ثم احفظ التخطيط في المصنف عند الحاجة. تُستبعد الصفوف والأعمدة المخفية. حقول الترويسة: &L / &C / &R و&P للصفحة و&N لعدد الصفحات و&A للورقة.")),
            ViewAction(L("Apply page layout", "ページ設定を適用", "تطبيق تخطيط الصفحة"), () =>
            {
                var next = new SpreadsheetPrintOptions(paper.SelectedItem?.ToString() ?? "A4", landscape.IsChecked == true, (double)(scale.Value ?? 100) / 100, fit.IsChecked == true, (int)(repeat.Value ?? 0), gridlines.IsChecked == true, headings.IsChecked == true, string.IsNullOrWhiteSpace(range.Text) ? null : range.Text.Trim(), charts.IsChecked == true, original.IsChecked == true);
                var plan = SpreadsheetPrintLayout.Create(sheet, next); grid.State.PrintOptions = next; grid.State.PrintAllSheets = all.IsChecked == true;
                status.Text = L("Page layout applied", "ページ設定を適用しました", "تم تطبيق تخطيط الصفحة") + " · " + plan.Pages.Count; return Task.CompletedTask;
            }), Field(L("Header", "ヘッダー", "الترويسة"), header), Field(L("Footer", "フッター", "التذييل"), footer),
            Action(L("Save page setup in workbook", "ページ設定をブックに保存", "حفظ إعداد الصفحة في المصنف"), async () =>
            {
                await Run("set_print_setup", new() { ["settings"] = new JsonObject { ["paper"] = paper.SelectedItem?.ToString() ?? "A4", ["landscape"] = landscape.IsChecked == true, ["scale"] = (double)(scale.Value ?? 100) / 100, ["fitColumns"] = fit.IsChecked == true, ["range"] = range.Text, ["repeatRows"] = (repeat.Value ?? 0) > 0 ? "1:" + ((int)repeat.Value!.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) : "", ["gridlines"] = gridlines.IsChecked == true, ["headings"] = headings.IsChecked == true, ["header"] = header.Text, ["footer"] = footer.Text } });
                grid.State.PrintOptions = grid.State.PrintOptions with { UseWorkbookSetup = true, Range = null }; original.IsChecked = true;
            }), ViewAction(L("Export PDF", "PDF を書き出す", "تصدير PDF"), ExportPdf));
    }
}
