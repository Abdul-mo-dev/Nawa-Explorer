using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Nawa.Desktop.Controls;

namespace Nawa.Desktop.Views;

internal sealed partial class SpreadsheetEditorSurface
{
    private Control ExtraDataTools()
    {
        var range = new TextBox { Text = grid.Selection.Contains(':') ? grid.Selection : UsedRangeText(), Width = 260 };
        var find = new TextBox { Width = 250 }; var replace = new TextBox { Width = 250 };
        var sensitive = new CheckBox { Content = L("Match case", "大文字・小文字を区別", "مطابقة حالة الأحرف") };
        var first = new NumericUpDown { Value = 1, Minimum = -1000000000000m, Maximum = 1000000000000m, Width = 160 }; var step = new NumericUpDown { Value = 1, Minimum = -1000000000000m, Maximum = 1000000000000m, Width = 160 };
        var destination = new TextBox { Text = grid.Address, Width = 130 };
        var mode = new ComboBox { ItemsSource = new[] { L("All cells", "すべて", "كامل الخلايا"), L("Values only", "値のみ", "القيم فقط"), L("Format only", "書式のみ", "التنسيق فقط") }, SelectedIndex = 0, Width = 140 };
        return NativeUi.Stack(Field(L("Range", "範囲", "النطاق"), range),
            Field(L("Find", "検索", "بحث"), find), Field(L("Replace with", "置換後", "استبدال بـ"), replace), sensitive,
            NativeUi.Row(Action(L("Find next", "次を検索", "البحث عن التالي"), () => { var hits = selected.Cells.Where(c => c.Text.Contains(find.Text ?? "", sensitive.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)).Where(c => SpreadsheetGrid.TryCell(c.Id, out _, out _)).OrderBy(c => { SpreadsheetGrid.TryCell(c.Id, out var r, out var col); return (long)r * 16384 + col; }).ToArray(); var hit = hits.FirstOrDefault(c => { SpreadsheetGrid.TryCell(c.Id, out var r, out var col); return (long)r * 16384 + col > (long)grid.State.Row * 16384 + grid.State.Column; }) ?? hits.FirstOrDefault(); if (hit is not null && SpreadsheetGrid.TryCell(hit.Id, out var row, out var column)) grid.Select(row, column); return Task.CompletedTask; }),
                Action(L("Replace in range", "範囲内を置換", "استبدال في النطاق"), () => Run("replace_cells", new() { ["range"] = range.Text, ["find"] = find.Text, ["replace"] = replace.Text, ["matchCase"] = sensitive.IsChecked == true }))),
            NativeUi.Row(Field(L("Series start", "連続データの開始値", "بداية المتسلسلة"), first), Field(L("Step", "増分", "الخطوة"), step)),
            NativeUi.Row(Action(L("Fill down", "下に連続入力", "تعبئة لأسفل"), () => Run("fill_series", new() { ["range"] = range.Text, ["start"] = (double)(first.Value ?? 1), ["step"] = (double)(step.Value ?? 1), ["direction"] = "down" })), Action(L("Fill across", "右に連続入力", "تعبئة أفقيًا"), () => Run("fill_series", new() { ["range"] = range.Text, ["start"] = (double)(first.Value ?? 1), ["step"] = (double)(step.Value ?? 1), ["direction"] = "across" }))),
            Action(L("Remove duplicate rows · keep header", "重複行を削除 · 見出しを保持", "إزالة الصفوف المكررة · إبقاء العنوان"), () => Run("remove_duplicates", new() { ["range"] = range.Text, ["headers"] = true })),
            NativeUi.Row(Field(L("Copy to cell", "コピー先のセル", "نسخ إلى خلية"), destination), mode), Action(L("Copy range", "範囲をコピー", "نسخ النطاق"), () => Run("copy_range", new() { ["range"] = range.Text, ["address"] = destination.Text, ["mode"] = new[] { "all", "values", "format" }[Math.Max(0, mode.SelectedIndex)] })));
    }
    private Control NamedRangeMenu()
    {
        var name = new TextBox { Width = 250 }; var range = new TextBox { Text = grid.Selection, Width = 250 };
        var scope = new CheckBox { Content = L("Scope to this worksheet", "このシート内で使用", "النطاق داخل ورقة العمل هذه") };
        var list = NativeUi.Stack(); foreach (var item in (vm.Structure["namedRanges"] as JsonArray)?.OfType<JsonObject>() ?? []) list.Children.Add(Label(S(item, "name") + " = " + S(item, "formula")));
        return NativeUi.Stack(list, Field(L("Name", "名前", "الاسم"), name), Field(L("Range", "範囲", "النطاق"), range), scope,
            NativeUi.Row(Action(L("Save named range", "名前付き範囲を保存", "حفظ النطاق المسمى"), () => Run("set_named_range", new() { ["name"] = name.Text, ["range"] = range.Text, ["scopeSheetId"] = scope.IsChecked == true ? selected.Id : "" })),
                Action(L("Delete named range", "名前を削除", "حذف النطاق المسمى"), () => Run("delete_named_range", new() { ["name"] = name.Text, ["scopeSheetId"] = scope.IsChecked == true ? selected.Id : "" }))));
    }
    private Control GoalSeekMenu()
    {
        var target = new TextBox { Text = grid.Address, Width = 130 }; var changing = new TextBox { Width = 130 };
        var desired = new NumericUpDown { Value = 0, Minimum = -1000000000000m, Maximum = 1000000000000m, Width = 180, FormatString = "0.########" };
        var minimum = new NumericUpDown { Value = -1000000, Minimum = -1000000000000m, Maximum = 1000000000000m, Width = 180 }; var maximum = new NumericUpDown { Value = 1000000, Minimum = -1000000000000m, Maximum = 1000000000000m, Width = 180 };
        return NativeUi.Stack(Field(L("Formula cell", "数式セル", "خلية الصيغة"), target), Field(L("Desired result", "目標値", "النتيجة المطلوبة"), desired), Field(L("Numeric input cell to change", "変更する数値入力セル", "خلية إدخال رقمية للتغيير"), changing), NativeUi.Row(Field(L("Minimum input", "入力の最小値", "أدنى إدخال"), minimum), Field(L("Maximum input", "入力の最大値", "أقصى إدخال"), maximum)),
            Label(L("The input changes only when a solution converges. Undo restores the original value.", "解が収束した場合のみ入力値が変更されます。元に戻すと元の値に戻ります。", "تتغير قيمة الإدخال فقط عند تقارب الحل. يعيد التراجع القيمة الأصلية.")),
            Action(L("Solve", "実行", "حل"), () => Run("goal_seek", new() { ["targetCell"] = target.Text, ["changingCell"] = changing.Text, ["targetValue"] = (double)(desired.Value ?? 0), ["minimum"] = (double)(minimum.Value ?? -1000000), ["maximum"] = (double)(maximum.Value ?? 1000000) })));
    }
    private Control ConditionalMenu()
    {
        var range = new TextBox { Text = grid.Selection, Width = 250 }; var condition = new ComboBox { ItemsSource = new[] { L("Greater than", "より大きい", "أكبر من"), L("Less than", "より小さい", "أقل من"), L("Equals", "等しい", "يساوي"), L("Contains text", "文字列を含む", "يحتوي على نص") }, SelectedIndex = 0, Width = 200 };
        var value = new TextBox { Text = "0", Width = 180 }; var color = new TextBox { Text = "#FFF2CC", Width = 160 };
        return NativeUi.Stack(Field(L("Range", "範囲", "النطاق"), range), Field(L("Condition", "条件", "الشرط"), condition), Field(L("Value or text", "値または文字列", "القيمة أو النص"), value), Field(L("Fill color", "塗りつぶし", "لون التعبئة"), color),
            NativeUi.Row(Action(L("Add rule", "ルールを追加", "إضافة قاعدة"), () => Run("set_conditional_format", new() { ["range"] = range.Text, ["operator"] = new[] { "greaterThan", "lessThan", "equal", "containsText" }[Math.Max(0, condition.SelectedIndex)], ["values"] = new JsonArray(value.Text), ["format"] = new JsonObject { ["background"] = color.Text } })), Action(L("Clear rules for range", "範囲のルールを削除", "مسح قواعد النطاق"), () => Run("clear_conditional_format", new() { ["range"] = range.Text }))));
    }
    private Control ValidationMenu()
    {
        var range = new TextBox { Text = grid.Selection, Width = 250 }; var type = new ComboBox { ItemsSource = new[] { L("List", "リスト", "قائمة"), L("Whole number", "整数", "عدد صحيح"), L("Decimal", "小数点数", "عدد عشري"), L("Text length", "文字数", "طول النص") }, SelectedIndex = 0, Width = 200 };
        var values = new TextBox { Text = "Open,Closed", Width = 320 }; var minimum = new NumericUpDown { Minimum = -1000000000, Maximum = 1000000000, Value = 0, Width = 150 }; var maximum = new NumericUpDown { Minimum = -1000000000, Maximum = 1000000000, Value = 100, Width = 150 };
        var blank = new CheckBox { Content = L("Allow blank cells", "空白を許可", "السماح بخلايا فارغة"), IsChecked = true };
        return NativeUi.Stack(Field(L("Range", "範囲", "النطاق"), range), Field(L("Allowed value type", "入力値の種類", "نوع القيمة المسموح"), type), Field(L("List items · comma-separated", "リスト項目 · カンマ区切り", "عناصر القائمة · مفصولة بفواصل"), values),
            NativeUi.Row(Field(L("Minimum", "最小値", "الحد الأدنى"), minimum), Field(L("Maximum", "最大値", "الحد الأقصى"), maximum)), blank,
            NativeUi.Row(Action(L("Set validation", "入力規則を設定", "تعيين التحقق"), () => Run("set_data_validation", new() { ["range"] = range.Text, ["type"] = new[] { "list", "whole", "decimal", "textLength" }[Math.Max(0, type.SelectedIndex)], ["values"] = Strings((values.Text ?? "").Split(',', StringSplitOptions.TrimEntries)), ["first"] = (double)(minimum.Value ?? 0), ["second"] = (double)(maximum.Value ?? 100), ["allowBlank"] = blank.IsChecked == true })), Action(L("Clear validation", "入力規則を削除", "مسح التحقق"), () => Run("clear_data_validation", new() { ["range"] = range.Text }))));
    }
}
