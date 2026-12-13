using System.Text.Json.Nodes;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView
{
    private async Task InsertPreset(string preset)
    {
        var existing = EditableObjects().Select(s => s.Text("id")).ToHashSet(StringComparer.Ordinal);
        await Run("insert_shape", new() { ["geometry"] = preset, ["x"] = 2, ["y"] = 2, ["width"] = 3, ["height"] = 2, ["fill"] = "#4472C4", ["stroke"] = "#2F5597" });
        await Reload(); if (EditableObjects().LastOrDefault(s => !existing.Contains(s.Text("id"))) is { } inserted) SelectObject(inserted, false);
    }
    private Button ShapePreviewButton(string preset, string label, double width = 72, double height = 68, bool tracked = true)
    {
        var button = tracked ? RibbonAction(label, () => InsertPreset(preset)) : Action(label, () => InsertPreset(preset));
        button.Name = "NawaSlideShape_" + preset; button.Width = width; button.Height = height; button.MinHeight = height; button.Padding = new(4); button.Classes.Add("ribbon-gallery-item");
        button.Content = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Children = { ShapePreview(preset, Math.Min(50, width - 12), height - 25), new TextBlock { Text = label, FontSize = 10, MaxWidth = width - 8, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, HorizontalAlignment = HorizontalAlignment.Center } } };
        AutomationProperties.SetName(button, label); ToolTip.SetTip(button, label); return button;
    }
    private static Control ShapePreview(string preset, double width, double height)
    {
        var canvas = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        XNamespace drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var paths = DrawingMlGeometry.Read(new XElement(drawing + "prstGeom", new XAttribute("prst", preset)), width - 2, height - 2);
        foreach (var descriptor in paths.Objects())
        {
            var path = new ShapePath { Data = Geometry.Parse(descriptor.Text("data")), Fill = descriptor.Text("fill") == "none" ? null : Brush.Parse("#D9E5F7"), Stroke = descriptor.Bool("stroke") ? Brush.Parse("#4472C4") : null, StrokeThickness = 1.5 };
            Canvas.SetLeft(path, 1); Canvas.SetTop(path, 1); canvas.Children.Add(path);
        }
        return canvas;
    }
    private Control ShapeGallery()
    {
        var presets = new (string Preset, string Label)[] {
            ("rect", L("Rectangle", "四角形", "مستطيل")), ("roundRect", L("Rounded rectangle", "角丸四角形", "مستطيل مستدير")), ("ellipse", L("Oval", "楕円", "شكل بيضوي")), ("triangle", L("Triangle", "三角形", "مثلث")),
            ("diamond", L("Diamond", "ひし形", "معين")), ("parallelogram", L("Parallelogram", "平行四辺形", "متوازي أضلاع")), ("trapezoid", L("Trapezoid", "台形", "شبه منحرف")), ("hexagon", L("Hexagon", "六角形", "سداسي")),
            ("octagon", L("Octagon", "八角形", "ثماني")), ("pentagon", L("Pentagon", "五角形", "خماسي")), ("star5", L("Star", "星", "نجمة")), ("heart", L("Heart", "ハート", "قلب")),
            ("rightArrow", L("Right arrow", "右矢印", "سهم لليمين")), ("leftArrow", L("Left arrow", "左矢印", "سهم لليسار")), ("upArrow", L("Up arrow", "上矢印", "سهم لأعلى")), ("downArrow", L("Down arrow", "下矢印", "سهم لأسفل")),
            ("leftRightArrow", L("Left-right arrow", "左右矢印", "سهم أفقي مزدوج")), ("chevron", L("Chevron", "山形", "شارة")), ("cloud", L("Cloud", "雲", "سحابة")), ("wedgeRectCallout", L("Callout", "吹き出し", "وسيلة شرح")) };
        var gallery = new WrapPanel { Width = 360, Orientation = Orientation.Horizontal };
        foreach (var (preset, label) in presets) gallery.Children.Add(ShapePreviewButton(preset, label, tracked: false));
        var choice = new ComboBox { ItemsSource = DrawingMlGeometry.PresetNames, SelectedItem = "rect", MinWidth = 270, MaxDropDownHeight = 420 };
        return NativeUi.Stack(new TextBlock { Text = L("Common shapes", "よく使う図形", "أشكال شائعة"), FontWeight = FontWeight.SemiBold }, gallery,
            Field(L("All DrawingML shapes", "すべての DrawingML 図形", "جميع أشكال DrawingML"), choice), Action(L("Insert shape", "図形を挿入", "إدراج شكل"), () => InsertPreset(choice.SelectedItem?.ToString() ?? "rect")));
    }
    private Button ThemePreviewButton(OfficeThemePreset preset, bool tracked = true)
    {
        var button = tracked ? RibbonAction(preset.Name, () => Run("set_theme", new() { ["preset"] = preset.Id })) : Action(preset.Name, () => Run("set_theme", new() { ["preset"] = preset.Id }));
        button.Name = "NawaSlideTheme_" + preset.Id; button.Width = 116; button.Height = 64; button.MinHeight = 64; button.Padding = new(4); button.Classes.Add("ribbon-gallery-item");
        var palette = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var key in new[] { "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6" }) palette.Children.Add(new Border { Width = 13, Height = 7, Background = Brush.Parse("#" + preset.Colors[key]) });
        var sample = new Grid { RowDefinitions = new("*,Auto"), Width = 102, Height = 38, Background = Brush.Parse("#" + preset.Colors["lt1"]) };
        sample.Children.Add(new TextBlock { Text = "Aa", FontSize = 22, FontFamily = new FontFamily(preset.HeadingFont), Foreground = Brush.Parse("#" + preset.Colors["dk2"]), Margin = new(7, 0), VerticalAlignment = VerticalAlignment.Center }); Grid.SetRow(palette, 1); sample.Children.Add(palette);
        button.Content = new StackPanel { Spacing = 2, Children = { sample, new TextBlock { Text = preset.Name, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } } };
        AutomationProperties.SetName(button, preset.Name); ToolTip.SetTip(button, preset.Name + " · " + preset.HeadingFont + " / " + preset.BodyFont); return button;
    }
    private Control ShapeStylesMenu()
    {
        var gallery = new WrapPanel { Width = 330, Orientation = Orientation.Horizontal };
        foreach (var (fill, stroke, text, title) in new[] { ("transparent", "#4472C4", "#4472C4", L("Outline", "枠線", "مخطط")), ("#D9E5F7", "#4472C4", "#203864", L("Light blue", "淡い青", "أزرق فاتح")), ("#4472C4", "#2F5597", "#FFFFFF", L("Blue", "青", "أزرق")), ("#70AD47", "#548235", "#FFFFFF", L("Green", "緑", "أخضر")), ("#ED7D31", "#C55A11", "#FFFFFF", L("Orange", "オレンジ", "برتقالي")), ("#44546A", "#333F50", "#FFFFFF", L("Slate", "スレート", "رمادي داكن")) })
        {
            var button = Action(title, () => SelectedShapeCommand("format_shape", new() { ["fill"] = fill, ["stroke"] = stroke, ["strokeWidth"] = 1.5, ["color"] = text })); button.Width = 104; button.Height = 60; button.MinHeight = 60; button.Padding = new(5); button.Classes.Add("ribbon-gallery-item");
            button.Content = new Border { Background = Brush.Parse(fill == "transparent" ? "#FFFFFF" : fill), BorderBrush = Brush.Parse(stroke), BorderThickness = new(1.5), Padding = new(10), Child = new TextBlock { Text = "Abc", Foreground = Brush.Parse(text), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center } }; AutomationProperties.SetName(button, title); ToolTip.SetTip(button, title); gallery.Children.Add(button);
        }
        var fontColor = Menu(L("Text color", "文字色", "لون النص"), () => ShapeColorMenu("color")); fontColor.IsEnabled = HasTextShape && vm.CanSave;
        return NativeUi.Stack(gallery, NativeRibbon.Column(NativeRibbon.Small(Menu(L("Shape fill", "図形の塗りつぶし", "تعبئة الشكل"), () => ShapeColorMenu("fill")), "fill-color"), NativeRibbon.Small(Menu(L("Shape outline", "図形の枠線", "مخطط الشكل"), () => ShapeColorMenu("stroke")), "borders"), NativeRibbon.Small(fontColor, "font-color")));
    }
    private Control ShapeColorMenu(string key)
    {
        Task ApplyColor(string color) => key == "color" ? FormatText("color", color) : Shape?.Text("kind") == "table" ? TableCommand("format_cell", new() { [key] = color }) : SelectedShapeCommand("format_shape", new() { [key] = color });
        var palette = new WrapPanel { Width = 216, Orientation = Orientation.Horizontal };
        foreach (var color in new[] { "#000000", "#FFFFFF", "#44546A", "#E7E6E6", "#4472C4", "#ED7D31", "#A5A5A5", "#FFC000", "#5B9BD5", "#70AD47", "#C00000", "#FF0000", "#FFFF00", "#00B050", "#00B0F0", "#0070C0", "#7030A0", "#F2CEEF" })
        {
            var button = Action(color, () => ApplyColor(color)); button.Content = new Border { Background = Brush.Parse(color), Width = 18, Height = 18, BorderBrush = Brush.Parse("#808080"), BorderThickness = new(1) }; button.Width = button.Height = 30; button.MinHeight = 30; button.Padding = new(4); button.Margin = new(3); button.Classes.Add("ribbon-gallery-item"); AutomationProperties.SetName(button, color); ToolTip.SetTip(button, color); palette.Children.Add(button);
        }
        var custom = new TextBox { Text = key == "color" ? TextRuns.FirstOrDefault()?.Text("color", "#000000") ?? "#000000" : Shape?.Text(key, "#4472C4") ?? "#4472C4", Width = 140, MaxLength = 11 };
        var content = NativeUi.Stack(palette, Field(L("Custom color", "その他の色", "لون مخصص"), custom), Action(L("Apply color", "色を適用", "تطبيق اللون"), () => ApplyColor(custom.Text ?? "#000000")));
        if (key != "color") content.Children.Add(Action(L("None", "なし", "بلا"), () => ApplyColor("transparent")));
        return content;
    }
    private Button TransitionPreview(string kind, string title)
    {
        var button = RibbonAction(title, () =>
        {
            var transition = Current?["playback"]?["transition"] as JsonObject;
            return Run("set_transition", new() { ["type"] = kind, ["direction"] = transition.Text("direction", "l"), ["durationMs"] = transition.Number("durationMs", 750), ["advanceOnClick"] = transition.Bool("advanceOnClick", true), ["advanceAfterMs"] = transition?["advanceAfterMs"]?.DeepClone() ?? JsonValue.Create(-1), ["orientation"] = transition.Text("orientation", "horz") });
        });
        button.Name = "NawaSlideTransition_" + kind; button.Width = 86; button.Height = 64; button.MinHeight = 64; button.Padding = new(5); button.Classes.Add("ribbon-gallery-item");
        var canvas = new Canvas { Width = 64, Height = 39, IsHitTestVisible = false };
        var back = new Border { Width = 48, Height = 29, Background = Brush.Parse("#CBD5E1"), BorderBrush = Brush.Parse("#94A3B8"), BorderThickness = new(1) }; Canvas.SetLeft(back, 2); Canvas.SetTop(back, 2); canvas.Children.Add(back);
        var front = new Border { Width = kind == "wipe" ? 26 : 48, Height = 29, Background = Brush.Parse("#4472C4"), BorderBrush = Brush.Parse("#2F5597"), BorderThickness = new(1), Opacity = kind == "fade" ? .55 : 1 }; Canvas.SetLeft(front, kind == "none" ? 2 : 14); Canvas.SetTop(front, kind == "none" ? 2 : 8); canvas.Children.Add(front);
        if (kind == "push") { var arrow = new ShapePath { Data = Geometry.Parse("M 4 21 L 31 21 M 23 14 L 31 21 L 23 28"), Stroke = Brushes.White, StrokeThickness = 2 }; Canvas.SetLeft(arrow, 16); canvas.Children.Add(arrow); }
        button.Content = new StackPanel { Spacing = 2, Children = { canvas, new TextBlock { Text = title, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } } }; AutomationProperties.SetName(button, title); ToolTip.SetTip(button, title);
        return Checked(button, () => Current?.Text("transition", "none") == kind);
    }
}
