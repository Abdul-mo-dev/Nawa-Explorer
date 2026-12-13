using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Nawa.Desktop.Views;

/// <summary>Locally authored native vector command icons; no shell font or bitmap dependency.</summary>
internal static class OfficeRibbonIcon
{
    internal static Control Create(string name, double size = 16)
    {
        name = name.ToLowerInvariant();
        if (ReferenceEditorIcons.Create(name, size) is { } reference) return reference;
        // Directional formatting glyphs describe document operations, so shell
        // RTL must not turn Align Left into a right-aligned illustration.
        var canvas = new Canvas { Width = 24, Height = 24, FlowDirection = FlowDirection.LeftToRight };
        void Path(string data, string? color = null, string? fill = null, double stroke = 1.5)
        {
            var path = new ShapePath { Data = Geometry.Parse(data), StrokeThickness = stroke, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
            if (color != null) path.Stroke = Brush.Parse(color);
            else path.Bind(Shape.StrokeProperty, new DynamicResourceExtension("NawaText"));
            if (fill != null) path.Fill = Brush.Parse(fill);
            canvas.Children.Add(path);
        }
        void Text(string text, double x = 3, double y = -1, double font = 20, FontWeight? weight = null, FontStyle style = FontStyle.Normal)
        {
            var label = new TextBlock { Text = text, FontSize = font, FontFamily = new("Segoe UI, Arial, sans-serif"), FontWeight = weight ?? FontWeight.Normal, FontStyle = style };
            label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("NawaText"));
            Canvas.SetLeft(label, x); Canvas.SetTop(label, y); canvas.Children.Add(label);
        }
        switch (name)
        {
            case "bold": Text("B", 4, -1, 20, FontWeight.Bold); break;
            case "italic": Text("I", 7, -1, 20, FontWeight.Normal, FontStyle.Italic); break;
            case "underline": Text("U", 3, -2, 20); Path("M4 21h15"); break;
            case "strike": Text("ab", 1, 1, 16); Path("M1 12h22"); break;
            case "subscript": Text("x", 2, 0, 18); Text("2", 15, 11, 11); break;
            case "superscript": Text("x", 2, 4, 18); Text("2", 15, -2, 11); break;
            case "font": case "font-size": Text("A", 3, -1, 21); break;
            case "font-grow": Text("A", 0, 1, 21); Path("m16 6 3-4 3 4Z", "#3377BE", "#3377BE"); break;
            case "font-shrink": Text("A", 0, 1, 18); Path("m16 3 3 4 3-4Z", "#3377BE", "#3377BE"); break;
            case "case": Text("Aa", 0, 2, 17); break;
            case "font-color": Text("A", 4, -3, 21); Path("M3 21h18", "#D44742", stroke: 3); break;
            case "highlight": case "highlighter": Path("m7 14 8-11 6 4-8 11ZM7 14l-3 7 8-3M3 22h18", "#B88613"); Path("m10 9 6 4", "#B88613", stroke: 3); break;
            case "paste": Path("M7 4H4v17h15V4h-5", "#AE7F29", "#FFF0CE"); Path("M8 2h7v5H8Z", "#AE7F29", "#FFE2A2"); Path("M10 10h12v12H10Z", "#4B77A6", "#EEF5FD"); Path("M13 14h6M13 17h6", "#4B77A6"); break;
            case "copy": Path("M3 2h13v16H3Z", "#5680A9", "#E8F3FD"); Path("M8 7h13v15H8Z", "#5680A9", "#F5FAFF"); Path("M11 11h7M11 15h7M11 18h4", "#5680A9"); break;
            case "cut": Path("M8 8 20 20M8 16 20 4"); Path("M8 7a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM8 17a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z", "#367AB4"); break;
            case "clear-format": Text("A", 1, -2, 20); Path("m11 16 7-7 5 5-7 7h-5l-3-3Z", "#9B62A9", "#EEDCF4"); break;
            case "fill-color": Path("m11 3 9 9-9 9-9-9ZM7 1l8 8M2 12h18"); Path("M2 23h21", "#E1B528", stroke: 3); break;
            case "styles": case "cell-styles": case "theme": Path("M2 3h20v18H2Z", "#6C7C90"); Path("M2 3h20v5H2Z", "#477CB6", "#477CB6"); Text("Aa", 5, 8, 13); break;
            case "paragraph": Text("¶", 4, -2, 23); break;
            case "percent": Text("%", 2, 0, 20); break;
            case "currency": Text("$", 4, 0, 21); break;
            case "sum": Text("Σ", 3, -2, 23); break;
            case "function": Text("ƒx", 1, -2, 20, style: FontStyle.Italic); break;
            case "equation": Text("π", 3, -2, 23); break;
            case "number-format": Text("123", 0, 3, 13); break;
            case "heading": Text("H", 4, -1, 21, FontWeight.SemiBold); break;
            case "quote": Text("❞", 3, -2, 23); break;
            case "table": case "table-row": case "table-column": case "insert-cells": case "delete-cells": case "sheet":
                Path("M2 3h20v18H2ZM2 9h20M2 15h20M9 3v18M16 3v18", "#5583A7");
                if (name == "table") Path("M2 3h20v6H2Z", "#4484BB", "#BDDDF4");
                if (name == "table-row") Path("M2 9h20v6H2Z", "#57966A", "#C3E3CE");
                if (name == "table-column") Path("M9 3h7v18H9Z", "#57966A", "#C3E3CE");
                if (name is "insert-cells" or "delete-cells") { Path("M12 16h11", name == "insert-cells" ? "#248149" : "#C44B42", stroke: 2.5); if (name == "insert-cells") Path("M17.5 10.5v11", "#248149", stroke: 2.5); }
                break;
            case "chart": Path("M3 2v20h20"); Path("M7 20V11h3v9Z", "#478AC6", "#78B0DC"); Path("M13 20V5h3v15Z", "#E59A36", "#F6BB65"); Path("M19 20V8h3v12Z", "#589665", "#87BD91"); break;
            case "image": case "picture": Path("M2 3h20v18H2Z", "#5784A7", "#EAF4FD"); Path("m3 20 6-8 5 5 3-4 5 7", "#528B65", "#A3CAA9"); Path("M18 8a2 2 0 1 1-4 0 2 2 0 0 1 4 0Z", "#D9A849", "#F8D987"); break;
            case "new-slide": Path("M2 5h19v16H2ZM2 9h19", "#B96E48", "#FFF0E6"); Path("M17 1v10M12 6h10", "#D59429", stroke: 2); break;
            case "layout": Path("M2 3h20v18H2ZM5 6h14v3H5ZM5 12h6v6H5ZM14 12h5v6h-5Z", "#B67951"); break;
            case "shapes": Path("M2 3h12v12H2Z", "#4E7BB0", "#C5DCEF"); Path("M22 16a6 6 0 1 1-12 0 6 6 0 0 1 12 0Z", "#B3823A", "#FFE1A8"); break;
            case "background": Path("M2 3h20v18H2Z", "#7A83A3", "#D8E3F5"); Path("m2 21 9-14 11 14", "#8D91B7", "#B5B9D9"); break;
            default:
                var key = name switch
                {
                    "find" => "search", "format" => "styles", "text-box" => "text",
                    "picture" => "image", "docx" or "html" or "document" or "whole-page" => "page",
                    "page-width" => "zoom", "merge-cells" or "table-merge" => "merge", "table-split" => "split",
                    "slide-size" or "paper-size" => "page-setup", "select" => "pointer", "delete-cells" => "delete",
                    "borders" => "border", "named-range" or "slicer" => "table", "caption" => "text", "mail-merge" => "mail",
                    "animation" or "transition" => "star", "conditional-format" => "chart", "master" => "layout",
                    "calculate" => "refresh", "bibliography" => "citation", "index" => "library", "recipients" => "people",
                    "model-3d" => "cube", "clear" => "eraser", "notes" => "comment", "preview" => "eye",
                    "form" => "text", "protect" => "lock", "sign" => "pen", "drawing" => "pen", "export" => "download",
                    _ => name
                };
                Path(Paths.GetValueOrDefault(key, Paths["command"]), AccentKeys.Contains(key) ? "#477FB1" : null);
                break;
        }
        return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, FlowDirection = FlowDirection.LeftToRight };
    }

    private static readonly HashSet<string> AccentKeys = ["search", "link", "comment", "page", "download", "present", "video", "audio", "graph", "citation", "mail", "people", "rotate", "track-changes"];
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["command"] = "M3 3h18v18H3ZM7 8h10M7 12h10M7 16h6",
        ["chevron-down"] = "m6 9 6 6 6-6", ["chevron-up"] = "m6 15 6-6 6 6",
        ["chevron-left"] = "m15 6-6 6 6 6", ["chevron-right"] = "m9 6 6 6-6 6",
        ["back"] = "M20 12H4M10 6l-6 6 6 6", ["forward"] = "M4 12h16M14 6l6 6-6 6",
        ["stop"] = "M5 5h14v14H5Z",
        ["pin"] = "M9 3h6v4l3 5v2H6v-2l3-5ZM12 14v8",
        ["align-left"] = "M3 4h18M3 9h12M3 14h18M3 19h12",
        ["align-center"] = "M3 4h18M6 9h12M3 14h18M6 19h12",
        ["align-right"] = "M3 4h18M9 9h12M3 14h18M9 19h12",
        ["align-justify"] = "M3 4h18M3 9h18M3 14h18M3 19h18",
        ["align-top"] = "M2 3h20M6 7v10M12 7v14M18 7v10",
        ["align-middle"] = "M2 12h20M6 7v10M12 3v18M18 7v10",
        ["align-bottom"] = "M2 21h20M6 7v10M12 3v14M18 7v10",
        ["bullets"] = "M3 5h1M3 12h1M3 19h1M8 5h13M8 12h13M8 19h13",
        ["numbering"] = "M1 3h2v4M1 7h4M1 11h4l-4 6h4M9 5h12M9 12h12M9 19h12",
        ["indent"] = "M11 4h10M11 9h10M11 14h10M11 19h10M2 7l5 5-5 5",
        ["outdent"] = "M11 4h10M11 9h10M11 14h10M11 19h10M7 7l-5 5 5 5",
        ["ltr"] = "M3 4h18M3 9h18M3 14h18M3 20h12M11 17l4 3-4 3",
        ["rtl"] = "M3 4h18M3 9h18M3 14h18M9 20h12M13 17l-4 3 4 3",
        ["line-spacing"] = "M5 3v18M2 6l3-3 3 3M2 18l3 3 3-3M12 4h10M12 12h10M12 20h10",
        ["wrap-text"] = "M2 4h20M2 10h15a5 5 0 0 1 0 10h-5M2 16h5M15 17l-3 3 3 3",
        ["merge"] = "M2 4h20v16H2ZM2 12h7M22 12h-7M6 9l3 3-3 3M18 9l-3 3 3 3",
        ["split"] = "M2 3h20v18H2ZM12 3v18M5 7h4M15 7h4M5 12h4M15 12h4M5 17h4M15 17h4",
        ["border"] = "M3 3h18v18H3ZM3 12h18M12 3v18",
        ["table"] = "M2 3h20v18H2ZM2 9h20M2 15h20M9 3v18M16 3v18",
        ["chart"] = "M3 2v20h20M7 18v-7M12 18V5M18 18V9",
        ["sort"] = "M6 3v18M3 18l3 3 3-3M12 4h10M12 10h7M12 16h4",
        ["filter"] = "M3 4h18l-7 8v7l-4 2v-9Z",
        ["search"] = "M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0ZM15 15l7 7",
        ["replace"] = "M15 7a5 5 0 1 1-10 0 5 5 0 0 1 10 0ZM13 11l6 6M2 18h10M9 15l3 3-3 3",
        ["link"] = "M9 15l6-6M8 12l-2 2a4 4 0 0 0 6 6l2-2M10 6l2-2a4 4 0 0 1 6 6l-2 2",
        ["page"] = "M5 2h10l5 5v15H5ZM15 2v5h5M8 12h9M8 16h9",
        ["page-break"] = "M5 9V2h14v7M5 15v7h14v-7M2 12h4M10 12h4M18 12h4",
        ["page-setup"] = "M6 2h14v20H6ZM2 2v20M1 2h3M1 22h3M7 6h9M7 10h9",
        ["orientation"] = "M2 4h9v15H2ZM14 12h9v7h-9M14 4a5 5 0 0 1 7 5M18 7l3 2 1-4",
        ["margins"] = "M3 2h18v20H3ZM7 2v20M17 2v20M3 6h18M3 18h18",
        ["columns"] = "M2 3h20v18H2ZM6 7h3M6 11h3M6 15h3M15 7h3M15 11h3M15 15h3",
        ["header"] = "M4 2h16v20H4ZM7 6h10M7 9h10M4 11h16",
        ["footer"] = "M4 2h16v20H4ZM7 15h10M7 18h10M4 12h16",
        ["page-number"] = "M4 2h16v20H4ZM9 5l-1 14M16 5l-1 14M6 9h12M6 15h12",
        ["footnote"] = "M4 3h16v18H4ZM7 7h10M7 11h10M7 16h7M17 14v4",
        ["endnote"] = "M4 3h16v18H4ZM7 7h10M7 11h10M7 16h5M16 14v4M18 14v4",
        ["citation"] = "M4 3h7v18H4ZM14 3h7v18h-7ZM6 7h3M16 7h3M6 16h3M16 16h3",
        ["library"] = "M3 4h4v16H3ZM10 4h4v16h-4ZM17 5l3-1 3 15-3 1Z",
        ["comment"] = "M3 3h18v14H9l-6 5ZM7 7h10M7 11h7",
        ["track-changes"] = "M3 2h13v6M3 2v20h15v-8M7 7h4M7 11h4M11 16l7-10 4 3-7 10-5 2Z",
        ["accept"] = "m3 12 6 6L21 5", ["reject"] = "M5 5l14 14M19 5 5 19",
        ["watermark"] = "M4 2h16v20H4ZM7 18 16 6M7 7h5M12 17h5",
        ["zoom"] = "M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0ZM15 15l7 7M6 10h8M10 6v8",
        ["undo"] = "M7 4 2 9l5 5M2 9h12a7 7 0 0 1 0 14", ["redo"] = "M17 4l5 5-5 5M22 9H10a7 7 0 0 0 0 14",
        ["refresh"] = "M20 8a8 8 0 1 0 .3 7M20 3v5h-5",
        ["delete"] = "M4 6h16M9 3h6v3M6 6l1 15h10l1-15M10 10v7M14 10v7",
        ["duplicate"] = "M8 7h13v15H8ZM16 4V2H3v13h2",
        ["text"] = "M2 3h20v18H2ZM6 7h12M12 7v11M9 18h6",
        ["arrange"] = "M2 2h13v13H2ZM9 9h13v13H9ZM15 9v6H9",
        ["bring-front"] = "M2 2h13v13H2ZM15 9h7v13H9v-7M5 5h7v7H5Z",
        ["send-back"] = "M2 2h13v7M2 2v13h7M9 9h13v13H9ZM12 12h7v7h-7Z",
        ["layout"] = "M2 3h20v18H2ZM5 6h14v3H5ZM5 12h6v6H5ZM14 12h5v6h-5Z",
        ["star"] = "m12 2 3 6 7 1-5 5 1 8-6-4-6 4 1-8-5-5 7-1Z",
        ["present"] = "M2 3h20v14H2ZM12 17v5M6 22l6-5 6 5M10 7l5 3-5 3Z",
        ["record"] = "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0ZM16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z",
        ["video"] = "M2 5h14v14H2ZM16 9l6-4v14l-6-4", ["audio"] = "M4 9h5l6-5v16l-6-5H4ZM18 7a7 7 0 0 1 0 10M21 4a11 11 0 0 1 0 16",
        ["cube"] = "m12 2 10 5v10l-10 5-10-5V7ZM2 7l10 5 10-5M12 12v10",
        ["crop"] = "M6 2v16h16M2 6h16v16",
        ["pen"] = "m4 17 12-14 5 4L9 21l-6 1ZM13 6l5 4M4 17l5 4",
        ["eraser"] = "m3 15 11-12 8 7-10 12H9ZM7 11l9 7M12 22h10",
        ["pointer"] = "M4 2v18l5-5 4 7 4-2-4-7h7Z",
        ["mail"] = "M2 5h20v15H2ZM2 5l10 8L22 5", ["people"] = "M10 6a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM1 22v-5a5 5 0 0 1 10 0v5M17 3a4 4 0 1 1 0 8M15 14a6 6 0 0 1 8 5v3",
        ["download"] = "M12 2v14M6 10l6 6 6-6M3 20h18",
        ["eye"] = "M1 12s4-7 11-7 11 7 11 7-4 7-11 7S1 12 1 12ZM16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z",
        ["settings"] = "M9 3h6l1 3 3 1 2 5-2 5-3 1-1 3H9l-1-3-3-1-2-5 2-5 3-1ZM15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z",
        ["source"] = "m8 5-6 7 6 7M16 5l6 7-6 7M14 2l-4 20", ["code"] = "m8 5-6 7 6 7M16 5l6 7-6 7",
        ["task-list"] = "M2 4h5v5H2ZM2 15h5v5H2ZM11 6h11M11 17h11M2 16l2 3 5-5",
        ["divider"] = "M2 12h20", ["section"] = "M2 3h20v18H2ZM2 9h20M7 12h10M7 16h7",
        ["button"] = "M2 6h20v12H2ZM7 12h10", ["diagram"] = "M8 2h8v5H8ZM2 17h7v5H2ZM15 17h7v5h-7ZM12 7v5M5 17v-5h14v5",
        ["graph"] = "M6 7a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM23 7a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM15 20a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM6 7h11M5 10l5 7M18 10l-5 7",
        ["backlinks"] = "M10 5 3 12l7 7M3 12h12a6 6 0 0 0 6-6",
        ["pdf"] = "M5 2h10l5 5v15H5ZM15 2v5h5M7 16c6-2 6-10 4-9-2 0 0 9 6 9-1-3-9-3-10 0Z",
        ["rotate"] = "M4 9a8 8 0 1 1 0 6M4 3v6h6", ["lock"] = "M5 10h14v12H5ZM8 10V6a4 4 0 0 1 8 0v4M12 14v4",
        ["ocr"] = "M3 8V3h5M16 3h5v5M21 16v5h-5M8 21H3v-5M7 16l5-10 5 10M9 13h6",
        ["freeze-panes"] = "M2 3h20v18H2ZM2 9h20M9 3v18M9 15h13M16 9v12",
        ["pivot-table"] = "M2 3h20v18H2ZM2 9h20M9 3v18M12 13h7M16 10l3 3-3 3M12 13v5",
        ["trace"] = "M2 2h7v7H2ZM15 15h7v7h-7ZM9 5h10v10M16 12l3 3 3-3",
        ["validation"] = "m2 6 3 3 5-6M14 4l7 7M21 4l-7 7M3 17h18M3 21h13",
        ["goal-seek"] = "M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0ZM17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0ZM12 12 22 2"
    };
}
