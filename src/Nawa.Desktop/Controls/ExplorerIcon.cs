using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Nawa.Desktop.Controls;

/// <summary>
/// Small native vector illustrations for the Explorer shell. The geometry is
/// authored here; no Windows icon font, shell resource extraction or image
/// runtime is required. File content keeps its own document renderer.
/// </summary>
public static class ExplorerIcon
{
    public static Control Create(string name, double size = 16)
    {
        name = name.ToLowerInvariant();
        if (name is "folder" or "folder-open" or "folder-color") return Folder(size, name == "folder-open");
        if (name is "home") return Home(size);
        if (name is "drive" or "disk") return Drive(size);
        if (name is "this-pc" or "computer" or "desktop") return Computer(size);
        if (name is "file" or "text" or "docs" or "doc" or "docx" or "sheets" or "xlsx" or "slides" or "pptx" or "pdf" or "markdown" or "html" or "email" or "image" or "pictures" or "documents" or "audio" or "music" or "video" or "videos") return File(name, size);
        var data = name switch
        {
            "back" => "M19 12H5M11 6l-6 6 6 6",
            "forward" => "M5 12h14M13 6l6 6-6 6",
            "up" => "M12 20V4M6 10l6-6 6 6",
            "refresh" => "M20 8a8 8 0 1 0 .3 7M20 3v5h-5",
            "chevron-right" => "m9 6 6 6-6 6",
            "chevron-down" => "m6 9 6 6 6-6",
            "close" => "m6 6 12 12M18 6 6 18",
            "minimize" => "M5 12h14",
            "maximize" => "M5 5h14v14H5Z",
            "restore" => "M8 5V3h13v13h-2M3 8h13v13H3Z",
            "plus" or "new" => "M12 5v14M5 12h14",
            "cut" => "M8 8 20 20M8 16 20 4M8 7a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM8 17a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z",
            "copy" => "M8 7h11a2 2 0 0 1 2 2v11H8ZM16 4V2H3v13h2",
            "paste" => "M8 5H5a2 2 0 0 0-2 2v14h15v-3M9 3h5v4H9ZM11 10h10v11H11Z",
            "rename" => "M10 4H4a2 2 0 0 0-2 2v12h8M16 4h4a2 2 0 0 1 2 2v12h-6M10 2h6M13 2v20M10 22h6",
            "share" or "external" => "M13 3h8v8M21 3 10 14M10 5H3v16h16v-7",
            "trash" or "delete" => "M4 6h16M9 3h6v3M6 6l1 15h10l1-15M10 10v7M14 10v7",
            "sort" => "M6 3v18M3 18l3 3 3-3M12 5h9M12 10h6M12 15h3",
            "view" => "M3 4h7v7H3ZM14 4h7v7h-7ZM3 15h7v6H3ZM14 15h7v6h-7Z",
            "details" => "M3 4h18v16H3ZM14 4v16M16 8h3M16 11h3M16 14h3",
            "preview" => "M3 4h18v16H3ZM9 4v16M12 15l3-4 3 4M17 8h.01",
            "more" => "M4 12h.01M12 12h.01M20 12h.01",
            "search" => "M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0ZM15 15l7 7",
            "save" => "M4 3h13l4 4v14H3V3ZM7 3v7h10V3M7 21v-7h10v7",
            "open" => "M3 20V5h7l3 3h8M3 20l4-10h15l-4 10Z",
            "folder-plus" => "M3 6V4h6l3 3h9v13H3ZM12 10v7M8.5 13.5h7",
            "check" => "m4 12 5 5L20 6",
            "warning" => "m12 3 10 18H2ZM12 9v5M12 17h.01",
            "pin" => "M9 3h6v4l3 5v2H6v-2l3-5ZM12 14v8",
            "info" => "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20ZM12 11v6M12 7h.01",
            "link" or "connections" => "M9 15l6-6M8 12l-2 2a4 4 0 0 0 6 6l2-2M10 6l2-2a4 4 0 0 1 6 6l-2 2",
            "filter" => "M3 4h18l-7 8v7l-4 2v-9Z",
            "select-all" => "M3 7V3h4M17 3h4v4M21 17v4h-4M7 21H3v-4M7 12l3 3 7-7",
            "downloads" or "download" => "M12 3v13M6 10l6 6 6-6M4 20h16",
            "favorites" or "star" => "m12 3 2.8 5.7 6.3.9-4.6 4.5 1.1 6.3-5.6-3-5.6 3 1.1-6.3L3 9.6l6.2-.9Z",
            "history" or "recent" => "M3 11a9 9 0 1 1 2 7M3 5v6h6M12 6v6l4 3",
            "chat" or "agent" => "M4 3h16a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H8l-5 3V5a2 2 0 0 1 1-2ZM7 8h11M7 12h8",
            "knowledge" or "library" => "M3 4h4v16H3ZM10 4h4v16h-4ZM17 5l3-1 3 15-3 1Z",
            "analytics" or "chart" => "M3 3v18h18M7 17v-6M12 17V6M17 17V9",
            "media" => "M3 4h18v16H3ZM9 8l7 4-7 4Z",
            "settings" => "M9 3h6l1 3 3 1 2 5-2 5-3 1-1 3H9l-1-3-3-1-2-5 2-5 3-1ZM15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z",
            "help" => "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20ZM9 9a3 3 0 0 1 6 0c0 2-3 3-3 4M12 17h.01",
            "network" => "M9 2h6v6H9ZM2 16h6v6H2ZM16 16h6v6h-6ZM12 8v5M5 16v-3h14v3",
            "cloud" => "M7 18h12a4 4 0 0 0 0-8 7 7 0 0 0-13-1 4.5 4.5 0 0 0 1 9Z",
            _ => "M5 2h10l5 5v15H5ZM15 2v5h5M8 12h9M8 16h9"
        };
        var canvas = new Canvas { Width = 24, Height = 24 };
        var path = new ShapePath { Data = Geometry.Parse(data), Stroke = Brush.Parse("#444444"), StrokeThickness = 1.4, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        path.Bind(Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(TemplatedControl) } });
        canvas.Children.Add(path);
        return Box(canvas, size);
    }

    private static Control Folder(double size, bool open)
    {
        var canvas = new Canvas { Width = 32, Height = 28 };
        canvas.Children.Add(Fill("M2 6a3 3 0 0 1 3-3h7l3 3h12a3 3 0 0 1 3 3v14H2Z", "#C68C16"));
        canvas.Children.Add(Fill("M4 8h24v13H4Z", "#FFF1BD"));
        canvas.Children.Add(Fill(open ? "M2 11h29l-3 12a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2Z" : "M2 11h28v12a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2Z", "#F6C344"));
        canvas.Children.Add(Fill("M2 11h28v3H2Z", "#FFD970"));
        return Box(canvas, size);
    }

    private static Control Home(double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(Fill("M4 10 12 3l8 7v11H4Z", "#418FE6"));
        canvas.Children.Add(Fill("m2 10 10-9 10 9-2 2-8-7-8 7Z", "#1768C5"));
        canvas.Children.Add(Fill("M9 14h6v7H9Z", "#F7FAFF"));
        return Box(canvas, size);
    }

    private static Control Computer(double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(Fill("M2 3h20v14H2Z", "#667682"));
        canvas.Children.Add(Fill("M3 4h18v11H3Z", "#61B7E8"));
        canvas.Children.Add(Fill("M10 17h4v3h4v2H6v-2h4Z", "#8B959E"));
        canvas.Children.Add(Fill("M3 4h18v3L3 14Z", "#8ACFF1"));
        return Box(canvas, size);
    }

    private static Control Drive(double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(Fill("M5 5h14l3 10v5H2v-5Z", "#A0ABB5"));
        canvas.Children.Add(Fill("M5 5h14l3 10H2Z", "#D5DDE3"));
        canvas.Children.Add(Fill("M3 16h18v3H3Z", "#E9EEF1"));
        canvas.Children.Add(Fill("M17 17h2v1h-2Z", "#48A895"));
        return Box(canvas, size);
    }

    private static Control File(string kind, double size)
    {
        var canvas = new Canvas { Width = 28, Height = 32 };
        var color = kind switch
        {
            "docs" or "doc" or "docx" or "documents" => "#2E75CB",
            "sheets" or "xlsx" => "#2C9862",
            "slides" or "pptx" => "#D77740",
            "pdf" => "#CE4A4A",
            "image" or "pictures" => "#4889B3",
            "audio" or "music" => "#875BB6",
            "video" or "videos" => "#9B65C0",
            "markdown" or "html" => "#6D79B6",
            "email" => "#4C9BC2",
            _ => "#82909C"
        };
        canvas.Children.Add(new ShapePath { Data = Geometry.Parse("M5 1h13l7 7v23H5Z"), Fill = Brushes.White, Stroke = Brush.Parse("#B8C1C9"), StrokeThickness = 1 });
        canvas.Children.Add(Fill("M18 1v7h7Z", "#DDE6ED"));
        canvas.Children.Add(Fill("M5 23h20v8H5Z", color));
        var details = kind switch
        {
            "sheets" or "xlsx" => "M9 11h12v9H9ZM9 14h12M9 17h12M13 11v9M17 11v9",
            "image" or "pictures" => "M8 19l4-5 3 3 3-4 4 6M10 11h.01",
            "slides" or "pptx" => "M8 11h14v9H8ZM11 13l6 3-6 2Z",
            "video" or "videos" => "M11 11l9 5-9 5Z",
            "audio" or "music" => "M13 19V11l7-2v8M13 19a2 2 0 1 1-4 0 2 2 0 0 1 4 0M20 17a2 2 0 1 1-4 0 2 2 0 0 1 4 0",
            "email" => "M8 12h14v8H8ZM8 12l7 5 7-5",
            _ => "M9 12h11M9 16h11M9 20h7"
        };
        canvas.Children.Add(new ShapePath { Data = Geometry.Parse(details), Stroke = Brush.Parse(color), StrokeThickness = 1.2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round });
        return Box(canvas, size);
    }

    private static ShapePath Fill(string data, string color) => new() { Data = Geometry.Parse(data), Fill = Brush.Parse(color) };
    private static Control Box(Control child, double size) => new Viewbox { Child = child, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
}
