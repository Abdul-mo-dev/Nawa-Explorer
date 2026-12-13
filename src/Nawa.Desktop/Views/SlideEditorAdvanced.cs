using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Nawa.Desktop.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private Control AnimationMenu()
    {
        var kinds = new[] { "appear", "fade", "wipe", "motion", "rotate", "scale", "color" };
        var type = new ComboBox { ItemsSource = new[] { L("Appear", "出現", "ظهور"), L("Fade", "フェード", "تلاشي"), L("Wipe", "ワイプ", "مسح"), L("Motion path", "軌跡", "مسار حركة"), L("Rotate", "回転", "تدوير"), L("Scale", "拡大縮小", "تحجيم"), L("Fill color", "塗りつぶし色", "لون التعبئة") }, SelectedIndex = 1 };
        var trigger = new ComboBox { ItemsSource = new[] { L("On click", "クリック時", "عند النقر"), L("With previous", "直前と同時", "مع السابق"), L("After previous", "直前の後", "بعد السابق") }, SelectedIndex = 0 };
        var category = new ComboBox { ItemsSource = new[] { L("Entrance", "開始", "دخول"), L("Emphasis", "強調", "توكيد"), L("Exit", "終了", "خروج") }, SelectedIndex = 0 };
        var duration = new NumericUpDown { Minimum = 1, Maximum = 600000, Value = 700, Width = 120 }; var delay = new NumericUpDown { Minimum = 0, Maximum = 600000, Value = 0, Width = 120 };
        var repeat = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 1, Width = 100 }; var reverse = new CheckBox { Content = L("Auto reverse", "自動反転", "عكس تلقائي") };
        var append = new CheckBox { Content = L("Append another effect to this object", "このオブジェクトに効果を追加", "إلحاق تأثير آخر بهذا العنصر") };
        var path = new TextBox { Text = "M 0 0 L 0.25 0 E", Width = 310 }; var degrees = new NumericUpDown { Minimum = -3600, Maximum = 3600, Value = 360, Width = 120 }; var scale = new NumericUpDown { Minimum = .01m, Maximum = 100, Value = 1.5m, Increment = .1m, Width = 120 }; var color = new TextBox { Text = "#2563EB", Width = 120 };
        return NativeUi.Stack(Field(L("Effect", "効果", "التأثير"), type), Field(L("Start", "開始タイミング", "البدء"), trigger), Field(L("Category", "分類", "الفئة"), category), NativeUi.Row(Field(L("Duration (ms)", "時間（ms）", "المدة (مللي ثانية)"), duration), Field(L("Delay (ms)", "遅延（ms）", "التأخير (مللي ثانية)"), delay)), NativeUi.Row(Field(L("Repeat", "繰り返し", "تكرار"), repeat), reverse),
            Field(L("Motion path · slide-relative M/L/C/Q coordinates", "軌跡 · スライド相対 M/L/C/Q 座標", "مسار الحركة · إحداثيات M/L/C/Q نسبية للشريحة"), path), NativeUi.Row(Field(L("Rotation (degrees)", "回転角度", "التدوير (درجات)"), degrees), Field(L("Scale", "倍率", "المقياس"), scale)), Field(L("Target color", "変更後の色", "اللون المستهدف"), color), append,
            Action(L("Apply animation", "アニメーションを適用", "تطبيق الحركة"), () => Run("set_shape_animation", new() { ["shapeId"] = selectedShape, ["type"] = kinds[Math.Max(0, type.SelectedIndex)], ["trigger"] = new[] { "click", "with", "after" }[Math.Max(0, trigger.SelectedIndex)], ["category"] = new[] { "entr", "emph", "exit" }[Math.Max(0, category.SelectedIndex)], ["durationMs"] = (double)(duration.Value ?? 700), ["delayMs"] = (double)(delay.Value ?? 0), ["repeat"] = (double)(repeat.Value ?? 1), ["autoReverse"] = reverse.IsChecked == true, ["append"] = append.IsChecked == true, ["path"] = path.Text, ["degrees"] = (double)(degrees.Value ?? 360), ["scale"] = (double)(scale.Value ?? 1.5m), ["color"] = color.Text })),
            Action(L("Clear object animations", "オブジェクトのアニメーションを消去", "مسح حركات العنصر"), () => Run("clear_shape_animations", new() { ["shapeId"] = selectedShape })), Action(L("Present from this slide", "このスライドから再生", "العرض من هذه الشريحة"), Present, false));
    }
    private Control TransitionMenu()
    {
        var names = new[] { "none", "cut", "fade", "push", "wipe", "split", "cover", "pull", "zoom" };
        var type = new ComboBox { ItemsSource = new[] { L("None", "なし", "بلا"), L("Cut", "カット", "قطع"), L("Fade", "フェード", "تلاشي"), L("Push", "プッシュ", "دفع"), L("Wipe", "ワイプ", "مسح"), L("Split", "スプリット", "انقسام"), L("Cover", "カバー", "تغطية"), L("Pull", "プル", "سحب"), L("Zoom", "ズーム", "تكبير") }, SelectedIndex = Math.Max(0, Array.IndexOf(names, Current?.Text("transition", "none"))) };
        var direction = new ComboBox { ItemsSource = new[] { L("Left", "左", "يسار"), L("Right", "右", "يمين"), L("Up", "上", "أعلى"), L("Down", "下", "أسفل"), L("In", "内向き", "للداخل"), L("Out", "外向き", "للخارج") }, SelectedIndex = 0 };
        var duration = new NumericUpDown { Minimum = 0, Maximum = 10000, Value = 750, Width = 120 }; var advance = new NumericUpDown { Minimum = 0, Maximum = 86400, Value = 5, Width = 120 };
        var automatic = new CheckBox { Content = L("Advance automatically after (seconds)", "指定秒数後に自動で切り替える", "الانتقال تلقائيًا بعد (ثوانٍ)") }; var click = new CheckBox { Content = L("Allow click to advance", "クリックで切り替える", "السماح بالنقر للانتقال"), IsChecked = true };
        return NativeUi.Stack(Field(L("Transition", "画面切り替え", "الانتقال"), type), Field(L("Direction", "方向", "الاتجاه"), direction), Field(L("Duration (ms)", "時間（ms）", "المدة (مللي ثانية)"), duration), automatic, advance, click,
            Action(L("Apply transition", "切り替えを適用", "تطبيق الانتقال"), () => Run("set_transition", new() { ["type"] = names[Math.Max(0, type.SelectedIndex)], ["direction"] = new[] { "l", "r", "u", "d", "in", "out" }[Math.Max(0, direction.SelectedIndex)], ["durationMs"] = (double)(duration.Value ?? 750), ["advanceAfterMs"] = automatic.IsChecked == true ? (double)(advance.Value ?? 5) * 1000 : -1, ["advanceOnClick"] = click.IsChecked == true })));
    }
    private Control CropMenu()
    {
        var current = Shape?["crop"] as JsonObject;
        NumericUpDown Side(string side) => new() { Minimum = 0, Maximum = 98, Value = (decimal)((current?.Number(side) ?? 0) * 100), Width = 100 };
        var left = Side("left"); var top = Side("top"); var right = Side("right"); var bottom = Side("bottom");
        return NativeUi.Stack(new TextBlock { Text = L("Crop the original image without replacing its embedded bytes. Values are percentages of the original edges.", "埋め込み画像を置き換えずにトリミングします。値は元の画像の各辺からの割合です。", "اقتصاص الصورة الأصلية دون استبدال بياناتها المضمنة. القيم نسب مئوية من الحواف الأصلية."), TextWrapping = TextWrapping.Wrap },
            NativeUi.Row(Field(L("Left (%)", "左（%）", "يسار (%)"), left), Field(L("Right (%)", "右（%）", "يمين (%)"), right)), NativeUi.Row(Field(L("Top (%)", "上（%）", "أعلى (%)"), top), Field(L("Bottom (%)", "下（%）", "أسفل (%)"), bottom)),
            Action(L("Apply crop", "トリミングを適用", "تطبيق الاقتصاص"), () => Run("set_picture_crop", new() { ["shapeId"] = selectedShape, ["crop"] = new JsonObject { ["left"] = (double)(left.Value ?? 0) / 100, ["right"] = (double)(right.Value ?? 0) / 100, ["top"] = (double)(top.Value ?? 0) / 100, ["bottom"] = (double)(bottom.Value ?? 0) / 100 } })), Action(L("Reset crop", "トリミングを解除", "إعادة ضبط الاقتصاص"), () => Run("set_picture_crop", new() { ["shapeId"] = selectedShape, ["crop"] = new JsonObject() })));
    }
    private Control LayoutMenu()
    {
        var layouts = vm.Structure["layouts"].Objects().ToArray(); var choices = new ComboBox { ItemsSource = layouts.Select(l => l.Text("name")).ToArray(), SelectedIndex = Math.Max(0, Array.FindIndex(layouts, l => l.Text("part") == Current?.Text("layoutPart"))), MinWidth = 260 };
        var reset = new CheckBox { Content = L("Use the layout's placeholder positions", "レイアウトのプレースホルダー位置を使用", "استخدام مواضع العناصر النائبة في التخطيط") };
        return NativeUi.Stack(Field(L("Master layout", "マスターレイアウト", "تخطيط الشريحة الرئيسية"), choices), reset, Action(L("Apply layout", "レイアウトを適用", "تطبيق التخطيط"), () => { if (choices.SelectedIndex < 0 || choices.SelectedIndex >= layouts.Length) throw new ArgumentException(L("Choose an existing layout.", "既存のレイアウトを選択してください。", "اختر تخطيطًا موجودًا.")); return Run("set_slide_layout", new() { ["layoutPart"] = layouts[choices.SelectedIndex].Text("part"), ["resetPlaceholderBounds"] = reset.IsChecked == true }); }));
    }
    private async Task InsertMedia(string kind)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new() { Title = L("Insert embedded media", "メディアを埋め込む", "إدراج وسائط مضمنة"), AllowMultiple = false, FileTypeFilter = [new("Media") { Patterns = kind == "audio" ? ["*.mp3", "*.wav", "*.m4a", "*.flac", "*.ogg"] : ["*.mp4", "*.mov", "*.mkv", "*.webm", "*.ogg"] }] });
        if (files.Count == 0) return; await using var input = await files[0].OpenReadAsync(); var data = await ReadBounded(input, PresentationMedia.MaximumBytes);
        _ = PresentationMedia.Inspect(data); await Run("insert_media", new() { ["base64"] = Convert.ToBase64String(data), ["name"] = files[0].Name, ["kind"] = kind, ["x"] = 1, ["y"] = 1, ["width"] = kind == "audio" ? 1 : 6, ["height"] = kind == "audio" ? 1 : 3.375 });
    }
    private async Task PreviewMedia()
    {
        if (Shape is not { } shape) return; if (shape.Bool("mediaBlocked")) throw new InvalidOperationException(L("This media is linked externally. Embed the media file to play it.", "外部リンクのメディアです。再生するにはファイルを埋め込んでください。", "هذه الوسائط مرتبطة خارجيًا. ضمّن ملف الوسائط لتشغيله."));
        var asset = PresentationMedia.Read(await vm.ReadBytesAsync(), shape.Text("mediaPart")); var player = new NativeMediaPlayer(vm.Text.Language); var window = new Window { Title = shape.Text("name"), Width = 840, Height = 580, Content = player };
        window.Closed += (_, _) => player.Dispose(); window.Show(); player.Open(asset, true);
    }
    private static async Task<byte[]> ReadBounded(Stream input, int maximum)
    {
        using var output = new MemoryStream(); var buffer = new byte[65536]; int count;
        while ((count = await input.ReadAsync(buffer)) > 0) { if (output.Length + count > maximum) throw new InvalidDataException("The selected file exceeds the embedded-media size limit."); await output.WriteAsync(buffer.AsMemory(0, count)); } return output.ToArray();
    }
}
