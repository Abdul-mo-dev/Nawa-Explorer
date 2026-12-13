using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private sealed record SharedSlideObject(JsonObject Value)
    { public override string ToString() => Value.Text("name", Value.Text("kind")) + " · " + Value.Text("sourceId"); }
    private Control SlideThemeMenu()
    {
        var theme = new ComboBox { ItemsSource = OfficeThemePresets.All.Select(preset => preset.Name).ToArray(), SelectedIndex = 0, MinWidth = 260 };
        return NativeUi.Stack(new TextBlock { Text = L("Presentation theme", "プレゼンテーションのテーマ", "نسق العرض") }, theme,
            new TextBlock { Text = L("Applies theme colors and fonts to the presentation. Direct object formatting can override theme defaults.", "プレゼンテーションの配色とフォントを更新します。オブジェクトに直接設定した書式はテーマより優先されます。", "يطبّق ألوان النسق وخطوطه على العرض. قد يتجاوز تنسيق العناصر المباشر الإعدادات الافتراضية."), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            Action(L("Apply theme to presentation", "プレゼンテーションにテーマを適用", "تطبيق النسق على العرض"), () => Run("set_theme", new() { ["preset"] = OfficeThemePresets.All[Math.Clamp(theme.SelectedIndex, 0, OfficeThemePresets.All.Count - 1)].Id })));
    }
    private Control SlideMasterMenu()
    {
        var background = new TextBox { Text = Current?.Text("background", "#FFFFFF") ?? "#FFFFFF", Width = 140 };
        var font = new TextBox { Text = "Arial", Width = 220 }; var size = new NumericUpDown { Minimum = 1, Maximum = 400, Value = 24, Width = 100 }; var color = new TextBox { Text = "#162236", Width = 140 };
        var style = new ComboBox { ItemsSource = new[] { L("Title", "タイトル", "العنوان"), L("Body", "本文", "النص"), L("Other text", "その他の文字", "نص آخر") }, SelectedIndex = 1, Width = 220 };
        var defaults = NativeUi.Stack(NativeUi.Row(background, Action(L("Set master background", "マスターの背景を設定", "تعيين خلفية الشريحة الرئيسية"), () => Run("set_master_background", new() { ["color"] = background.Text }))),
            Action(L("Use master background on this slide", "このスライドにマスターの背景を使用", "استخدام خلفية الشريحة الرئيسية هنا"), () => Run("clear_slide_background", new())),
            Action(L("Clear master background override", "マスターの背景指定を解除", "مسح تخصيص الخلفية الرئيسية"), () => Run("set_master_background", new() { ["clear"] = true })),
            Field(L("Text defaults", "文字の既定値", "إعدادات النص الافتراضية"), style), NativeUi.Row(font, size, color),
            Action(L("Apply master text style", "マスターの文字スタイルを適用", "تطبيق نمط النص الرئيسي"), () => Run("set_master_text_style", new() { ["kind"] = new[] { "title", "body", "other" }[Math.Clamp(style.SelectedIndex, 0, 2)], ["fontFamily"] = font.Text, ["fontSize"] = (double)(size.Value ?? 24), ["color"] = color.Text })));
        var choice = new ComboBox { MinWidth = 400 }; var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxLength = 100000 };
        NumericUpDown Number(decimal value, decimal min, decimal max) => new() { Value = value, Minimum = min, Maximum = max, Increment = .1m, Width = 92 };
        var x = Number(.5m, -100, 100); var y = Number(6.8m, -100, 100); var width = Number(10, .01m, 100); var height = Number(.5m, .01m, 100); var rotation = Number(0, -36000, 36000);
        void LoadObjects() { choice.ItemsSource = Current?["shapes"].Objects().Where(shape => shape.Bool("inherited") && (shape["ancestorIds"] as JsonArray)?.Count == 0 && shape.Text("kind") is "text" or "shape" or "image").Select(shape => new SharedSlideObject(shape.Copy())).ToArray() ?? []; choice.SelectedIndex = 0; }
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedItem is not SharedSlideObject selected) return; var shape = selected.Value; text.Text = shape.Text("text"); text.IsEnabled = shape.Text("kind") == "text";
            x.Value = (decimal)shape.Number("x"); y.Value = (decimal)shape.Number("y"); width.Value = (decimal)shape.Number("width", 1); height.Value = (decimal)shape.Number("height", 1); rotation.Value = (decimal)shape.Number("rotation");
        };
        LoadObjects();
        JsonObject ObjectArgs()
        {
            if (choice.SelectedItem is not SharedSlideObject selected) throw new InvalidOperationException(L("Choose a shared master or layout object.", "マスターまたはレイアウトの共有オブジェクトを選択してください。", "اختر عنصرًا مشتركًا من الشريحة الرئيسية أو التخطيط."));
            return new() { ["sourcePart"] = selected.Value.Text("sourcePart"), ["shapeId"] = selected.Value.Text("sourceId") };
        }
        var objects = NativeUi.Stack(choice, text, NativeUi.Row(Field("X", x), Field("Y", y), Field(L("Width", "幅", "العرض"), width), Field(L("Height", "高さ", "الارتفاع"), height)), Field(L("Rotation", "回転", "التدوير"), rotation),
            Action(L("Apply shared object edit", "共有オブジェクトの編集を適用", "تطبيق تعديل العنصر المشترك"), async () =>
            {
                var args = ObjectArgs(); args["x"] = (double)(x.Value ?? 0); args["y"] = (double)(y.Value ?? 0); args["width"] = (double)(width.Value ?? 1); args["height"] = (double)(height.Value ?? 1); args["rotation"] = (double)(rotation.Value ?? 0);
                if (text.IsEnabled) args["text"] = text.Text ?? ""; await Run("edit_master_shape", args); await Reload(); LoadObjects();
            }), Action(L("Delete shared object", "共有オブジェクトを削除", "حذف العنصر المشترك"), async () => { var args = ObjectArgs(); args["delete"] = true; await Run("edit_master_shape", args); await Reload(); LoadObjects(); }));
        var newText = new TextBox { Text = L("Company name", "会社名", "اسم الشركة"), MinWidth = 350 }; var newName = new TextBox { Text = "Master footer", MinWidth = 350 };
        var insert = NativeUi.Stack(Field(L("Object name", "オブジェクト名", "اسم العنصر"), newName), Field(L("Shared text", "共有の文字列", "النص المشترك"), newText),
            Action(L("Insert master text", "マスターに文字を挿入", "إدراج نص رئيسي"), async () => { await Run("insert_master_text", new() { ["name"] = newName.Text, ["text"] = newText.Text, ["x"] = .5, ["y"] = Math.Max(0, slideHeight / 96 - .7), ["width"] = Math.Max(1, slideWidth / 96 - 1), ["height"] = .5, ["fontSize"] = 14 }); await Reload(); LoadObjects(); }));
        return NativeUi.Stack(new TextBlock { Text = L("Shared edits affect every slide using this master or layout. Slide-specific formatting can override these defaults. Coordinates below are inches; grouped objects and live fields stay protected.", "共有の編集は、このマスターまたはレイアウトを使用するすべてのスライドに反映されます。各スライドの書式が優先される場合があります。座標の単位はインチです。グループ内の要素とフィールドは保護されます。", "تؤثر التعديلات المشتركة في كل الشرائح التي تستخدم هذه الشريحة الرئيسية أو التخطيط. قد يتجاوز تنسيق الشريحة الإعدادات الافتراضية. الإحداثيات بالبوصة؛ تظل العناصر المجمعة والحقول محمية."), TextWrapping = TextWrapping.Wrap, MaxWidth = 470 },
            new Expander { Header = L("Master background and text defaults", "マスターの背景と文字の既定値", "خلفية الشريحة الرئيسية ونصها"), IsExpanded = true, Content = defaults },
            new Expander { Header = L("Edit shared objects", "共有オブジェクトを編集", "تحرير العناصر المشتركة"), Content = objects },
            new Expander { Header = L("New master text", "マスターに文字を追加", "نص رئيسي جديد"), Content = insert });
    }
}
