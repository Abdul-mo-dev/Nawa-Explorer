using System.Collections;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Localization;

namespace Nawa.Desktop.Views;

internal static class NativeUi
{
    public static void Theme(StyledElement control) => control.Styles.Add(new StyleInclude(new Uri("avares://Nawa/")) { Source = new Uri("avares://Nawa/Themes/NawaTheme.axaml") });
    public static NawaBrandMark BrandMark(double size = 32) => new() { Width = size, Height = size };
    public static Control Brand(double size = 28, bool wordmark = true)
    {
        var row = Row(BrandMark(size)); row.Spacing = 8;
        if (wordmark) row.Children.Add(new TextBlock { Text = "Nawa", FontSize = size * .68, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(row, "Nawa"); return row;
    }
    public static NawaPattern Pattern(string pattern = "arabesque", double opacity = .16)
    {
        var artwork = new NawaPattern { Pattern = pattern, Opacity = opacity, Width = 360, Height = 360 };
        artwork.Bind(NawaPattern.StrokeProperty, new DynamicResourceExtension("NawaAccent")); return artwork;
    }
    public static TextBlock Key(UiText text, string key, string? css = null)
    {
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.TextProperty, Localize(text, key));
        if (css is not null) label.Classes.Add(css); return label;
    }
    public static TextBlock Bound(string path, string? css = null)
    {
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }; label.Bind(TextBlock.TextProperty, new Binding(path));
        if (css is not null) label.Classes.Add(css); return label;
    }
    public static StackPanel Stack(params Control[] children) { var panel = new StackPanel { Spacing = 12 }; foreach (var child in children) panel.Children.Add(child); return panel; }
    public static StackPanel Row(params Control[] children) { var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center }; foreach (var child in children) panel.Children.Add(child); return panel; }
    public static WrapPanel Wrap(params Control[] children) { var panel = new WrapPanel { Orientation = Orientation.Horizontal }; foreach (var child in children) { child.Margin = new(0, 0, 8, 7); panel.Children.Add(child); } return panel; }
    public static Border Card(Control content) { var card = new Border { Child = content }; card.Classes.Add("card"); return card; }
    public static Control Field(UiText text, string label, Control content, string? hint = null)
    {
        content.Bind(AutomationProperties.NameProperty, Localize(text, label));
        var panel = Stack(Key(text, label, "label"), content); panel.Spacing = 6;
        if (hint is not null) panel.Children.Add(Key(text, hint, "muted")); return panel;
    }
    public static TextBox Input(string path, bool multiline = false, bool secret = false)
    {
        var input = new TextBox { AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 90 : 36, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (secret) input.PasswordChar = '•';
        input.Bind(TextBox.TextProperty, new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }); return input;
    }
    public static Binding Localize(UiText text, string key) => new(nameof(UiText.Language)) { Source = text, Converter = new FuncValueConverter<string, string>(_ => text[key]) };
    public static void Placeholder(TextBox input, UiText text, string key) => input.Bind(TextBox.PlaceholderTextProperty, Localize(text, key));
    public static ComboBox Choices(string selectedPath, IEnumerable values)
    {
        var combo = new ComboBox { ItemsSource = values, MinWidth = 120 };
        combo.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(selectedPath) { Mode = BindingMode.TwoWay, Converter = SelectionId }); return combo;
    }
    public static ComboBox Options(UiText text, string selectedPath, string[] values, string[] labelKeys)
    {
        var combo = new ComboBox { MinWidth = 120, ItemsSource = values.Select((value, index) => new LocalizedOption(value, text, labelKeys[index])).ToArray(), SelectedValueBinding = new Binding("Id"), ItemTemplate = new FuncDataTemplate<LocalizedOption>((_, _) => Bound("Name")) };
        combo.Bind(SelectingItemsControl.SelectedValueProperty, new Binding(selectedPath) { Mode = BindingMode.TwoWay, Converter = SelectionId }); return combo;
    }
    public static ComboBox Items(string sourcePath, string selectedPath, string labelPath, bool selectedValue = false)
    {
        var combo = new ComboBox { MinWidth = 160, ItemTemplate = new FuncDataTemplate<object>((_, _) => Bound(labelPath)) };
        combo.Bind(ItemsControl.ItemsSourceProperty, new Binding(sourcePath));
        if (selectedValue) { combo.SelectedValueBinding = new Binding("Id"); combo.Bind(SelectingItemsControl.SelectedValueProperty, new Binding(selectedPath) { Mode = BindingMode.TwoWay, Converter = SelectionId }); }
        else combo.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(selectedPath) { Mode = BindingMode.TwoWay });
        return combo;
    }
    public static NumericUpDown Number(string path, decimal minimum = 0, decimal maximum = 1000000, decimal step = 1)
    {
        var input = new NumericUpDown { Minimum = minimum, Maximum = maximum, Increment = step, FormatString = step < 1 ? "0.##" : "0" };
        input.Bind(NumericUpDown.ValueProperty, new Binding(path) { Mode = BindingMode.TwoWay }); return input;
    }
    public static CheckBox Check(UiText text, string label, string path)
    {
        var control = new CheckBox { Content = Key(text, label), VerticalAlignment = VerticalAlignment.Center }; control.Bind(ToggleButton.IsCheckedProperty, new Binding(path) { Mode = BindingMode.TwoWay }); return control;
    }
    public static Button Action(UiText text, string label, ICommand command, object? parameter = null, string? css = null, string? icon = null)
    {
        var button = new Button { Command = command, CommandParameter = parameter, Content = icon is null ? Key(text, label) : Row(Icon(icon), Key(text, label)) };
        if (css is not null) button.Classes.Add(css); button.Bind(AutomationProperties.NameProperty, Localize(text, label)); return button;
    }
    public static Button Action(UiText text, string label, string commandPath, string? css = null, string? icon = null)
    {
        var button = new Button { Content = icon is null ? Key(text, label) : Row(Icon(icon), Key(text, label)) }; button.Bind(Button.CommandProperty, new Binding(commandPath));
        if (css is not null) button.Classes.Add(css); button.Bind(AutomationProperties.NameProperty, Localize(text, label)); return button;
    }
    public static Button IconButton(UiText text, string label, string icon, ICommand command, object? parameter = null, string? css = null, double size = 18)
    {
        var button = new Button { Content = Icon(icon, size), Command = command, CommandParameter = parameter, Width = 32, Height = 32, MinHeight = 32, Padding = new(6) };
        button.Classes.Add("quiet"); if (css is not null) button.Classes.Add(css);
        button.Bind(AutomationProperties.NameProperty, Localize(text, label)); ToolTip.SetTip(button, Key(text, label)); return button;
    }
    public static ScrollViewer Scroll(Control content) => new() { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public static Control Page(UiText text, string title, string? hint, Control body, Control? actions = null)
    {
        var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16, Margin = new(0, 0, 0, 18) };
        header.Children.Add(hint is null ? Key(text, title, "title") : Stack(Key(text, title, "title"), Key(text, hint, "muted")));
        if (actions is not null) { Grid.SetColumn(actions, 1); header.Children.Add(actions); }
        var grid = new Grid { RowDefinitions = new("Auto,*"), Margin = new(24, 20) }; grid.Children.Add(header); Grid.SetRow(body, 1); grid.Children.Add(body); return grid;
    }
    public static void Visible(Control control, string path, bool inverse = false) => control.Bind(Visual.IsVisibleProperty, new Binding(path) { Converter = inverse ? Invert : null });
    public static ItemsControl Repeater<T>(string path, Func<T, Control> template)
    {
        var items = new ItemsControl { ItemTemplate = new FuncDataTemplate<T>((item, _) => item is null ? new Border() : template(item)) };
        items.Bind(ItemsControl.ItemsSourceProperty, new Binding(path)); return items;
    }
    public static Control Icon(string name, double size = 18)
    {
        if (name is "docs" or "word" or "docx" or "sheets" or "sheet" or "xlsx" or "slides" or "slide" or "pptx" or "pdf" or "markdown" or "html" or "text") return DocumentIcon(name, size);
        if (name == "folder-color") return FolderIcon(size);
        var data = name switch
        {
            "chart" => "M3 3v18h18M7 16v-4M12 16V6M17 16V9",
            "sparkles" => "M12 3 L14.7 9.3 L21 12 L14.7 14.7 L12 21 L9.3 14.7 L3 12 L9.3 9.3 Z M20 2 L20 6 M18 4 L22 4",
            "chat" => "M21 11.5a8.5 8.5 0 0 1-8.5 8.5H4l-2 2V11.5a9.5 9.5 0 0 1 19 0ZM7 10h9M7 14h6",
            "new-chat" => "M14 3H6a3 3 0 0 0-3 3v12a3 3 0 0 0 3 3h12a3 3 0 0 0 3-3v-8 M16 3l5 5 M10 14l1-5 7-7 5 5-7 7Z",
            "folder" => "M3 6 L9 6 L11 9 L21 9 L21 20 L3 20 Z M3 6 L3 4 L10 4 L12 6 L21 6 L21 9",
            "folder-plus" => "M3 6V4h6l3 3h9v13H3ZM12 10v7M8.5 13.5h7",
            "menu" => "M4 6h16M4 12h16M4 18h16",
            "minus" => "M5 12h14",
            "database" => "M3 5 C3 1 21 1 21 5 C21 9 3 9 3 5 Z M3 5 L3 19 C3 23 21 23 21 19 L21 5 M3 12 C3 16 21 16 21 12",
            "history" => "M3 11 A9 9 0 1 1 5 18 M3 5 L3 11 L9 11 M12 6 L12 12 L16 15",
            "book" => "M12 5 C8 2 3 3 3 3 L3 20 C6 19 9 19 12 21 C15 19 18 19 21 20 L21 3 C18 3 15 2 12 5 Z M12 5 L12 21",
            "library" => "M3 4h4v16H3ZM10 4h4v16h-4ZM16 5l3-1 4 15-3 1Z",
            "image" or "media" => "M3 3 L21 3 L21 21 L3 21 Z M3 17 L9 11 L13 15 L17 11 L21 15 M8 7 A1 1 0 1 1 8 9 A1 1 0 1 1 8 7",
            "audio" => "M9 18V5l12-2v13 M9 8l12-2 M9 18a3 3 0 1 1-6 0 3 3 0 0 1 6 0 M21 16a3 3 0 1 1-6 0 3 3 0 0 1 6 0",
            "video" => "M3 4h18v16H3Z M3 8h18 M3 16h18 M7 4v4 M13 4v4 M19 4v4 M7 16v4 M13 16v4 M19 16v4 M10 10l5 2-5 2Z",
            "settings" => "M9 3h6l1 3 3 1 2 5-2 5-3 1-1 3H9l-1-3-3-1-2-5 2-5 3-1ZM15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0",
            "help" => "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20Z M9.1 9a3 3 0 0 1 5.8 1c0 2-3 3-3 3 M12 17h.01",
            "more" => "M5 12h.01 M12 12h.01 M19 12h.01",
            "copy" => "M8 8h13v13H8Z M16 8V3H3v13h5",
            "star" => "m12 3 2.8 5.7 6.3.9-4.6 4.5 1.1 6.3-5.6-3-5.6 3 1.1-6.3L3 9.6l6.2-.9Z",
            "check" => "m4 12 5 5L20 6",
            "warning" => "m12 3 10 18H2Z M12 9v5 M12 17h.01",
            "chevron-right" => "m9 5 7 7-7 7",
            "chevron-down" => "m5 9 7 7 7-7",
            "up" => "M12 20V4 M5 11l7-7 7 7",
            "globe" => "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20Z M2 12h20 M12 2c-6 6-6 14 0 20 M12 2c6 6 6 14 0 20",
            "connections" => "M8 12a4 4 0 0 1 0-6l3-3a4 4 0 0 1 6 6l-1 1 M16 12a4 4 0 0 1 0 6l-3 3a4 4 0 0 1-6-6l1-1 M8 16l8-8",
            "undo" => "M3 10h11a7 7 0 0 1 7 7v3 M3 10l6-6 M3 10l6 6",
            "redo" => "M21 10H10a7 7 0 0 0-7 7v3 M21 10l-6-6 M21 10l-6 6",
            "info" => "M12 11v6 M12 7h.01 M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0",
            "plus" => "M12 4 L12 20 M4 12 L20 12",
            "send" => "M3 3 L22 12 L3 21 L7 12 Z M7 12 L22 12",
            "stop" => "M5 5 L19 5 L19 19 L5 19 Z",
            "paperclip" => "M8 14 L15 7 C18 4 22 8 19 11 L10 20 C5 25 -1 18 4 13 L14 3 M8 14 L14 8",
            "print" => "M6 9V3H18V9 M6 17H3V9H21V17H18 M6 14H18V21H6Z M17 11H18",
            "save" => "M4 3 L17 3 L21 7 L21 21 L3 21 L3 3 Z M7 3 L7 9 L17 9 L17 3 M7 21 L7 14 L17 14 L17 21",
            "close" => "M6 6 L18 18 M18 6 L6 18",
            "search" => "M3 10 A7 7 0 1 1 17 10 A7 7 0 1 1 3 10 M15 15 L22 22",
            "external" => "M14 3 L21 3 L21 10 M21 3 L10 14 M10 3 L3 3 L3 21 L21 21 L21 14",
            "download" => "M12 3 L12 16 M6 10 L12 16 L18 10 M3 16 L3 21 L21 21 L21 16",
            "trash" => "M3 6 L21 6 M8 6 L8 3 L16 3 L16 6 M5 6 L6 21 L18 21 L19 6 M10 10 L10 17 M14 10 L14 17",
            "back" => "M19 12 L5 12 M11 6 L5 12 L11 18",
            "refresh" => "M20 7 A9 9 0 1 0 21 15 M20 2 L20 7 L15 7",
            "file" => "M5 3 L15 3 L21 9 L21 21 L3 21 L3 3 Z M15 3 L15 9 L21 9",
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No native icon has been defined for this action.")
        };
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Stretch = Stretch.None, Stroke = new SolidColorBrush(Color.Parse("#606366")), StrokeThickness = 1.55, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        path.Bind(Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(TemplatedControl) } });
        var canvas = new Canvas { Width = 24, Height = 24 }; canvas.Children.Add(path);
        return new Viewbox { Child = canvas, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    }
    private static Control DocumentIcon(string kind, double size)
    {
        var (mark, color) = kind switch
        {
            "docs" or "word" or "docx" => ("W", "#286bbb"),
            "sheets" or "sheet" or "xlsx" => ("X", "#2e8454"),
            "slides" or "slide" or "pptx" => ("P", "#ce653b"),
            "pdf" => ("PDF", "#cb484e"), "markdown" => ("M↓", "#6665b9"), "html" => ("</>", "#467c86"), _ => ("TXT", "#6c7d91")
        };
        var canvas = new Canvas { Width = 32, Height = 36 };
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M8 1h14l8 8v24a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V3a2 2 0 0 1 2-2Z"), Fill = Brushes.White, Stroke = Brush.Parse("#D9D9D9"), StrokeThickness = 1 });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M22 1v8h8"), Fill = Brush.Parse("#E5EAF2"), Stroke = Brush.Parse("#D9D9D9"), StrokeThickness = 1 });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M14 15h10M14 20h10M14 25h10"), Stroke = Brush.Parse(color), Opacity = .32, StrokeThickness = 1.5 });
        var badge = new Border { Width = 21, Height = 18, CornerRadius = new(2.5), Background = Brush.Parse(color), Child = new TextBlock { Text = mark, Foreground = Brushes.White, FontSize = mark.Length > 2 ? 7.5 : 12, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } }; Canvas.SetLeft(badge, 1); Canvas.SetTop(badge, 13); canvas.Children.Add(badge);
        return new Viewbox { Child = canvas, Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    }
    private static Control FolderIcon(double size)
    {
        var canvas = new Canvas { Width = 32, Height = 28 };
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M2 5a3 3 0 0 1 3-3h7l3 3h12a3 3 0 0 1 3 3v14a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3Z"), Fill = Brush.Parse("#D5A03B") });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M4 8h24v12H4Z"), Fill = Brush.Parse("#FFF2C8") });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M2 11a3 3 0 0 1 3-3h7l3 3h15v11a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3Z"), Fill = Brush.Parse("#F7CB61") });
        return new Viewbox { Child = canvas, Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    }
    public static readonly IValueConverter Invert = new FuncValueConverter<bool, bool>(value => !value);
    private static readonly IValueConverter SelectionId = new SelectionIdConverter();
    public static readonly IValueConverter BytesToImage = new FuncValueConverter<byte[]?, IImage?>(value => value is { Length: > 0 } ? new Bitmap(new MemoryStream(value, false)) : null);
}

// A temporarily empty or refreshing ItemsSource must not turn a saved ID into a
// new settings draft. Explicit clearing is handled by the view model's action.
internal sealed class SelectionIdConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string { Length: > 0 } ? value : BindingOperations.DoNothing;
}

internal sealed class LocalizedOption : System.ComponentModel.INotifyPropertyChanged
{
    private readonly UiText _text;
    private readonly string _key;
    public LocalizedOption(string id, UiText text, string key) { Id = id; _text = text; _key = key; text.Changed += () => PropertyChanged?.Invoke(this, new(nameof(Name))); }
    public string Id { get; }
    public string Name => _text[_key];
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
