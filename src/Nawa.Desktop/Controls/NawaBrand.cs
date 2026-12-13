using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Nawa.Desktop.Controls;

/// <summary>The product mark, traced directly from Nawa's original logo SVG.</summary>
public sealed class NawaBrandMark : Control
{
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#141414"));
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#e8663f"));
    private static readonly Geometry Diagonal = Geometry.Parse("M67 67 L97 67 L187 152 L187 182 L157 182 L67 97 Z");
    public NawaBrandMark() { Width = Height = 32; IsHitTestVisible = false; }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 240;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            context.DrawRectangle(Ink, null, new Rect(8, 8, 224, 224), 52, 52);
            context.DrawRectangle(Brushes.White, null, new Rect(67, 67, 30, 106));
            context.DrawRectangle(Brushes.White, null, new Rect(157, 67, 30, 106));
            context.DrawGeometry(Orange, null, Diagonal);
        }
    }
}

/// <summary>Nawa's original 120-unit ornament tiles rendered using native geometry.</summary>
public sealed class NawaPattern : Control
{
    public static readonly StyledProperty<string> PatternProperty = AvaloniaProperty.Register<NawaPattern, string>(nameof(Pattern), "arabesque");
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<NawaPattern, IBrush?>(nameof(Stroke), new SolidColorBrush(Color.Parse("#1469bc")));
    private static readonly Geometry[] Arabesque = Parse(
        "M60 12 74 26 94 26 94 46 108 60 94 74 94 94 74 94 60 108 46 94 26 94 26 74 12 60 26 46 26 26 46 26Z",
        "M60 28 70 42 87 37 82 54 96 60 82 66 87 83 70 78 60 92 50 78 33 83 38 66 24 60 38 54 33 37 50 42Z",
        "m60 42 18 18-18 18-18-18Z M47 47h26v26H47Z",
        "M0 0 26 26M120 0 94 26M120 120 94 94M0 120 26 94M60 0v12M120 60h-12M60 120v-12M0 60h12",
        "m0 42 18 18L0 78m120-36-18 18 18 18M42 0l18 18L78 0M42 120l18-18 18 18");
    private static readonly Geometry[] Lattice = Parse(
        "M60 0 120 60 60 120 0 60Z M60 20l40 40-40 40-40-40Z",
        "M0 0h30L0 30m90-30h30v30m0 60v30H90m-60 0H0V90",
        "M60 40 80 60 60 80 40 60Z");
    private static readonly Geometry Petal = Geometry.Parse("M60 54C46 42 48 23 60 12c12 11 14 30 0 42Zm0-8V25");
    private static readonly Geometry[] Floral = Parse(
        "M0 0C17 0 18 18 30 30M120 0c-17 0-18 18-30 30M0 120c17 0 18-18 30-30M120 120c-17 0-18-18-30-30",
        "M0 60c17-14 27-14 37 0-10 14-20 14-37 0Zm120 0c-17-14-27-14-37 0 10 14 20 14 37 0Z");
    static NawaPattern() => AffectsRender<NawaPattern>(PatternProperty, StrokeProperty);
    public NawaPattern() { IsHitTestVisible = false; ClipToBounds = true; }
    public string Pattern { get => GetValue(PatternProperty); set => SetValue(PatternProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Pattern == "none" || Stroke is null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var pen = new Pen(Stroke, 1.35, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 360;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            for (var y = 0; y < 3; y++)
                for (var x = 0; x < 3; x++)
                    using (context.PushTransform(Matrix.CreateTranslation(x * 120, y * 120)))
                    {
                        var shapes = Pattern switch { "floral" => Floral, "lattice" or "geometric" => Lattice, _ => Arabesque };
                        foreach (var shape in shapes) context.DrawGeometry(null, pen, shape);
                        if (Pattern != "floral") continue;
                        context.DrawEllipse(null, pen, new Point(60, 60), 6, 6);
                        for (var angle = 0; angle < 360; angle += 45)
                        {
                            var rotate = Matrix.CreateTranslation(-60, -60) * Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(60, 60);
                            using (context.PushTransform(rotate)) context.DrawGeometry(null, pen, Petal);
                        }
                    }
    }
    private static Geometry[] Parse(params string[] paths) => paths.Select(Geometry.Parse).ToArray();
}
