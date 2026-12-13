using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private Control TraceMenu() => NativeUi.Stack(
        ViewAction(L("Trace precedents", "参照元をトレース", "تتبع الخلايا السابقة"), () => Trace("precedents")),
        ViewAction(L("Trace dependents", "参照先をトレース", "تتبع الخلايا التابعة"), () => Trace("dependents")),
        Label(L("Lists direct source ranges or formulas that reference this cell. Dynamic references are identified as incomplete.", "このセルが直接参照する範囲、またはこのセルを参照する数式を一覧表示します。動的な参照は不完全な結果として示されます。", "يعرض نطاقات المصدر المباشرة أو الصيغ التي تشير إلى هذه الخلية، ويبيّن عندما تكون المراجع الديناميكية غير مكتملة.")));
    private async Task Trace(string direction)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return; await Commit(); var selectedId = selected.Id; var cell = grid.Address; var bytes = await vm.ReadBytesAsync();
        var result = await Task.Run(() => SpreadsheetFormulaTrace.Trace(bytes, selectedId, cell, direction));
        var panel = NativeUi.Stack(Label(selected.Name + "!" + cell)); var window = new Window { Title = direction == "precedents" ? L("Formula precedents", "数式の参照元", "الخلايا السابقة للصيغة") : L("Formula dependents", "数式の参照先", "الخلايا التابعة للصيغة"), Width = 650, Height = 480, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new ScrollViewer { Content = panel } };
        var references = (result["references"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        if (references.Length == 0) panel.Children.Add(Label(L("No direct static reference was found.", "直接の静的参照は見つかりませんでした。", "لم يُعثر على مرجع ثابت مباشر.")));
        foreach (var reference in references)
        {
            var link = new Button { Content = S(reference, "sheet") + "!" + S(reference, "range"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            link.Click += (_, _) =>
            {
                var target = vm.Worksheets.FirstOrDefault(w => w.Id == S(reference, "sheetId")); if (target is null || !SpreadsheetGrid.TryRange(S(reference, "range"), out var range)) return;
                var state = StateFor(vm, target.Id); state.Row = state.AnchorRow = range.R1; state.Column = state.AnchorColumn = range.C1; state.FirstRow = range.R1; state.FirstColumn = range.C1;
                if (target.Id == selected.Id) { grid.Select(range.R1, range.C1); grid.Select(range.R2, range.C2, true); } else { state.Row = range.R2; state.Column = range.C2; vm.SelectedWorksheet = target; }
                window.Close();
            };
            panel.Children.Add(link); if (S(reference, "formula") is { Length: > 0 } formulaText) panel.Children.Add(new TextBlock { Text = "=" + formulaText, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Inter") });
        }
        if (!Flag(result, "complete")) panel.Children.Add(Label(L("Some references require runtime evaluation and are not included below.", "一部の参照は実行時の評価が必要なため、一覧に含まれません。", "تتطلب بعض المراجع تقييمًا أثناء التنفيذ ولا تظهر في هذه القائمة.")));
        foreach (var warning in (result["warnings"] as JsonArray) ?? []) panel.Children.Add(Label(warning?.ToString() ?? ""));
        var close = new Button { Content = vm.Text["close"] }; close.Click += (_, _) => window.Close(); panel.Children.Add(close); await window.ShowDialog(owner);
    }
}
