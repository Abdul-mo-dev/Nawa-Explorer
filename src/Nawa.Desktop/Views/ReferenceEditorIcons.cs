// Native rendering adapter for Nawa-agent's Apache-2.0 editor icon geometry.
// Source and exact revision: content/licenses/Nawa-Agent-Editor-Icons-source.json.
using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Nawa.Desktop.Views;

internal static class ReferenceEditorIcons
{
    private static readonly ConcurrentDictionary<string, XElement> Sources = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["numbering"] = "Numbered", ["outdent"] = "IndentDec", ["indent"] = "IndentInc",
        ["ltr"] = "DirLtr", ["rtl"] = "DirRtl", ["image"] = "Picture", ["highlighter"] = "Highlight",
        ["align-top"] = "CellAlignTop", ["align-middle"] = "CellAlignMiddle", ["align-bottom"] = "CellAlignBottom",
        ["font-color"] = "FontColorA", ["font-grow"] = "GrowFont", ["font-shrink"] = "ShrinkFont", ["case"] = "ChangeCase",
        ["table-row"] = "RowInsertBelow", ["table-column"] = "ColInsertRight", ["insert-cells"] = "RowInsertBelow",
        ["delete-cells"] = "TableDelete", ["table-merge"] = "MergeCells", ["table-split"] = "SplitCells", ["merge-cells"] = "MergeCells",
        ["borders"] = "BorderAll", ["border"] = "BorderAll", ["table-properties"] = "TableProperties",
        ["rotate"] = "RotateRight", ["fill-color"] = "Shading", ["styles"] = "StylesPane", ["theme"] = "ThemeColors",
        ["background"] = "PageColor", ["paper-size"] = "PageSize", ["page-setup"] = "PageSize",
        ["preview"] = "Eye", ["paragraph"] = "Pilcrow", ["select"] = "Cursor", ["pointer"] = "Cursor",
        ["delete"] = "Trash", ["clear"] = "Eraser", ["drawing"] = "Pen", ["settings"] = "Gear",
        ["chat"] = "AiPanel", ["summary"] = "OutlineView", ["sign"] = "Pen", ["protect"] = "Lock",
        ["bibliography"] = "Book", ["index"] = "Book", ["notes"] = "Comment", ["page"] = "PrintLayout",
        ["compact"] = "ArrangeAll", ["format"] = "Wand", ["back"] = "ChevronLeft", ["forward"] = "ChevronRight"
    };

    internal static Control? Create(string name, double size)
    {
        var key = Names.GetValueOrDefault(name) ?? string.Concat(name.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        var uri = new Uri("avares://Nawa/Assets/EditorIcons/" + key + ".svg");
        if (!AssetLoader.Exists(uri)) return null;
        var source = Sources.GetOrAdd(key, _ => { using var input = AssetLoader.Open(uri); return XElement.Load(input); });
        var canvas = new Canvas { Width = 16, Height = 16, FlowDirection = FlowDirection.LeftToRight };
        var stroke = (size >= 20 ? 1.5 : size >= 13 ? 1.25 : 1.1) * 16 / size;
        foreach (var element in source.Elements()) Add(canvas, element, stroke, "none", "currentColor");
        return new Viewbox { Child = canvas, Width = size, Height = size, Stretch = Stretch.Uniform,
            IsHitTestVisible = false, FlowDirection = FlowDirection.LeftToRight,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    private static double N(XElement node, string name, double fallback = 0)
        => double.TryParse((string?)node.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static void Ink(AvaloniaObject target, AvaloniaProperty<IBrush?> property, string? color)
    {
        if (color is null or "none") return;
        if (color == "currentColor") target.Bind(property, new DynamicResourceExtension("NawaText"));
        else if (color.StartsWith("var(--surface", StringComparison.Ordinal)) target.Bind(property, new DynamicResourceExtension("NawaSurface"));
        else target.SetValue(property, Brush.Parse(color));
    }
    private static void Add(Canvas canvas, XElement element, double stroke, string inheritedFill, string inheritedStroke)
    {
        var fill = (string?)element.Attribute("fill") ?? inheritedFill;
        var line = (string?)element.Attribute("stroke") ?? inheritedStroke;
        var name = element.Name.LocalName;
        if (name == "g")
        {
            var group = new Canvas { Width = 16, Height = 16 };
            group.Opacity = N(element, "opacity", 1);
            if ((string?)element.Attribute("transform") is { } transform) group.RenderTransform = Transform.Parse(transform);
            canvas.Children.Add(group);
            foreach (var child in element.Elements()) Add(group, child, stroke, fill, line);
            return;
        }
        Control? control = null;
        switch (name)
        {
            case "path": control = new ShapePath { Data = Geometry.Parse((string?)element.Attribute("d") ?? "") }; break;
            case "circle":
                control = new Ellipse { Width = N(element, "r") * 2, Height = N(element, "r") * 2 };
                Canvas.SetLeft(control, N(element, "cx") - N(element, "r")); Canvas.SetTop(control, N(element, "cy") - N(element, "r")); break;
            case "ellipse":
                control = new Ellipse { Width = N(element, "rx") * 2, Height = N(element, "ry") * 2 };
                Canvas.SetLeft(control, N(element, "cx") - N(element, "rx")); Canvas.SetTop(control, N(element, "cy") - N(element, "ry")); break;
            case "rect":
                control = new Rectangle { Width = N(element, "width"), Height = N(element, "height"), RadiusX = N(element, "rx"), RadiusY = N(element, "ry", N(element, "rx")) };
                Canvas.SetLeft(control, N(element, "x")); Canvas.SetTop(control, N(element, "y")); break;
            case "line": control = new Line { StartPoint = new(N(element, "x1"), N(element, "y1")), EndPoint = new(N(element, "x2"), N(element, "y2")) }; break;
            case "polygon": case "polyline":
                control = new ShapePath { Data = Geometry.Parse("M" + (string?)element.Attribute("points") + (name == "polygon" ? "Z" : "")) }; break;
            case "text":
                var label = new TextBlock { Text = element.Value.Trim(), FontSize = N(element, "font-size", 8), FontFamily = new FontFamily((string?)element.Attribute("font-family") ?? "Segoe UI, sans-serif") };
                if ((string?)element.Attribute("font-weight") is "bold" or "700") label.FontWeight = FontWeight.Bold;
                Ink(label, TextBlock.ForegroundProperty, fill == "none" ? "currentColor" : fill);
                Canvas.SetLeft(label, N(element, "x")); Canvas.SetTop(label, N(element, "y") - label.FontSize * 1.05); control = label; break;
        }
        if (control is Shape shape)
        {
            shape.StrokeThickness = N(element, "stroke-width", stroke); shape.StrokeLineCap = PenLineCap.Round; shape.StrokeJoin = PenLineJoin.Round;
            Ink(shape, Shape.FillProperty, fill); Ink(shape, Shape.StrokeProperty, line);
            var dashes = (string?)element.Attribute("stroke-dasharray") ?? (string?)element.Attribute("strokeDasharray");
            if (dashes is not null and not "none")
                shape.StrokeDashArray = new AvaloniaList<double>(dashes.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                    .Select(value => double.Parse(value, CultureInfo.InvariantCulture) / Math.Max(shape.StrokeThickness, .1)));
        }
        if (control is not null)
        {
            control.Opacity = N(element, "opacity", 1);
            canvas.Children.Add(control);
        }
    }
}
