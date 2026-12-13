using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private sealed class SlicerMember(JsonObject value, string label) : ObservableObject
    {
        private bool selected = value.Bool("selected");
        public string Label { get; } = label;
        public JsonNode? Value { get; } = value["value"]?.DeepClone();
        public bool Selected { get => selected; set => Set(ref selected, value); }
    }
    private Control SlicerMenu()
    {
        var pivots = (vm.Structure["sheets"] as JsonArray)?.OfType<JsonObject>().SelectMany(s => (s["pivots"] as JsonArray)?.OfType<JsonObject>().Where(p => Flag(p, "refreshSupported")).Select(p => new { Pivot = p, Label = S(s, "name") + " · " + S(p, "name") }) ?? []).ToArray() ?? [];
        if (pivots.Length == 0) return Label(L("Create a pivot table with a row or column field first.", "最初に行または列フィールドを含むピボットテーブルを作成してください。", "أنشئ أولًا جدولًا محوريًا يحتوي على حقل صف أو عمود."));
        var pivot = new ComboBox { ItemsSource = pivots.Select(p => p.Label).ToArray(), SelectedIndex = 0, MinWidth = 260 }; var field = new ComboBox { MinWidth = 240 }; var caption = new TextBox { Width = 260 }; var at = new TextBox { Text = grid.Address, Width = 130 };
        void Fields()
        {
            var configuration = pivots[Math.Max(0, pivot.SelectedIndex)].Pivot["configuration"] as JsonObject;
            field.ItemsSource = ((configuration?["rowFields"] as JsonArray ?? []).Concat(configuration?["columnFields"] as JsonArray ?? [])).Select(n => n?.ToString() ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); field.SelectedIndex = 0;
        }
        pivot.SelectionChanged += (_, _) => Fields(); field.SelectionChanged += (_, _) => caption.Text = field.SelectedItem?.ToString() ?? ""; Fields();
        return NativeUi.Stack(Field(L("Pivot table", "ピボットテーブル", "الجدول المحوري"), pivot), Field(L("Filter field", "フィルターフィールド", "حقل التصفية"), field), Field(L("Caption", "見出し", "العنوان"), caption), Field(L("Office control position", "Office コントロールの位置", "موضع عنصر التحكم في Office"), at),
            Action(L("Create slicer", "スライサーを作成", "إنشاء مقسم بيانات"), async () => { StateFor(vm, selected.Id).ObjectsExpanded = true; await Run("create_slicer", new() { ["pivotId"] = S(pivots[Math.Max(0, pivot.SelectedIndex)].Pivot, "id"), ["field"] = field.SelectedItem?.ToString(), ["caption"] = caption.Text, ["address"] = at.Text }); }));
    }
    private Control SlicerCard(JsonObject slicer)
    {
        var members = (slicer["items"] as JsonArray)?.OfType<JsonObject>().Select(i => new SlicerMember(i, i["value"] is null ? L("(blank)", "(空白)", "(فارغ)") : S(i, "label"))).ToArray() ?? [];
        var enabled = Flag(slicer, "editable") && vm.CanSave; var search = new TextBox { PlaceholderText = L("Find members", "項目を検索", "البحث عن العناصر"), MinWidth = 230 };
        var list = new ListBox { ItemsSource = members, Height = Math.Clamp(members.Length * 44 + 8, 56, 170), MinWidth = 280, IsEnabled = enabled, ItemTemplate = new FuncDataTemplate<SlicerMember>((item, _) =>
        {
            var check = new CheckBox { Content = item?.Label, DataContext = item, HorizontalAlignment = HorizontalAlignment.Stretch }; check.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(SlicerMember.Selected)) { Mode = BindingMode.TwoWay }); return check;
        }) };
        search.TextChanged += (_, _) => list.ItemsSource = members.Where(m => m.Label.Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
        var all = ViewAction(L("Select all / clear filter", "すべて選択 / フィルター解除", "تحديد الكل / مسح التصفية"), () => { foreach (var member in members) member.Selected = true; return Task.CompletedTask; }); all.IsEnabled = enabled;
        var apply = Action(L("Apply selection", "選択を適用", "تطبيق التحديد"), () => Run("set_slicer_selection", new() { ["slicerId"] = S(slicer, "id"), ["selectedValues"] = new JsonArray(members.Where(m => m.Selected).Select(m => m.Value?.DeepClone()).ToArray()) })); apply.IsEnabled = enabled;
        var panel = NativeUi.Stack(Label(S(slicer, "caption") + " · " + S(slicer, "field")), search, list, NativeUi.Row(all, apply), Action(L("Delete slicer", "スライサーを削除", "حذف مقسم البيانات"), () => Run("delete_slicer", new() { ["slicerId"] = S(slicer, "id") })));
        if (S(slicer, "warning") is { Length: > 0 } warning) panel.Children.Add(Label(warning)); return NativeUi.Card(panel);
    }
}
