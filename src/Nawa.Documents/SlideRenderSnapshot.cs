using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Retains native drawing commands so playback never relays out slide text each frame.</summary>
public sealed class SlideRenderSnapshot : IDisposable
{
    internal sealed record Shape(SKPicture Picture, SKPicture FillPicture, SKRect Bounds, string[] Targets, bool Inherited);
    private readonly object gate = new();
    private readonly List<Shape> shapes;
    private readonly SKColor background;
    private bool disposed;
    public float Width { get; }
    public float Height { get; }
    internal SlideRenderSnapshot(float width, float height, SKColor background, List<Shape> shapes) { Width = width; Height = height; this.background = background; this.shapes = shapes; }
    public void Draw(SKCanvas canvas, IReadOnlyDictionary<string, SlideAnimationFrame>? frames = null)
    {
        lock (gate)
        {
            if (disposed) return; using var fill = new SKPaint { Color = background }; canvas.DrawRect(0, 0, Width, Height, fill);
            var saved = canvas.Save(); canvas.ClipRect(new(0, 0, Width, Height));
            foreach (var shape in shapes)
            {
                var frame = new SlideAnimationFrame();
                if (frames is not null && !shape.Inherited) foreach (var id in shape.Targets) if (frames.TryGetValue(id, out var effect)) frame = new(frame.Opacity * effect.Opacity, frame.X + effect.X, frame.Y + effect.Y, frame.ScaleX * effect.ScaleX, frame.ScaleY * effect.ScaleY, frame.Rotation + effect.Rotation, Math.Min(frame.Reveal, effect.Reveal), effect.Direction, effect.Fill ?? frame.Fill);
                if (frame.Opacity <= 0 || frame.Reveal <= 0) continue;
                var state = canvas.Save(); using var opacity = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Clamp(Math.Round(frame.Opacity * 255), 0, 255)) };
                if (frame.Opacity < 1) canvas.SaveLayer(opacity);
                canvas.Translate((float)(frame.X * Width), (float)(frame.Y * Height)); canvas.RotateDegrees((float)frame.Rotation, shape.Bounds.MidX, shape.Bounds.MidY); canvas.Scale((float)frame.ScaleX, (float)frame.ScaleY, shape.Bounds.MidX, shape.Bounds.MidY);
                if (frame.Reveal < 1)
                {
                    var clip = shape.Bounds;
                    if (frame.Direction == "right") clip.Left = clip.Right - clip.Width * (float)frame.Reveal; else if (frame.Direction == "up") clip.Top = clip.Bottom - clip.Height * (float)frame.Reveal; else if (frame.Direction == "down") clip.Bottom = clip.Top + clip.Height * (float)frame.Reveal; else clip.Right = clip.Left + clip.Width * (float)frame.Reveal;
                    canvas.ClipRect(clip);
                }
                if (frame.Fill is { } color && SKColor.TryParse(color, out var tint))
                {
                    // A fill animation is applied to the recorded shape's color while
                    // preserving its alpha mask and vector edges.
                    using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateBlendMode(tint, SKBlendMode.SrcATop) }; canvas.DrawPicture(shape.FillPicture, paint);
                }
                else canvas.DrawPicture(shape.FillPicture);
                canvas.DrawPicture(shape.Picture);
                canvas.RestoreToCount(state);
            }
            canvas.RestoreToCount(saved);
        }
    }
    public static void Transition(SKCanvas canvas, SlideRenderSnapshot? previous, SlideRenderSnapshot next, JsonObject? transition, double progress, IReadOnlyDictionary<string, SlideAnimationFrame>? frames = null, IReadOnlyDictionary<string, SlideAnimationFrame>? previousFrames = null)
    {
        progress = Math.Clamp(progress, 0, 1); if (previous is null || progress >= 1 || transition?.Text("type") is null or "none" or "cut") { next.Draw(canvas, frames); return; }
        var type = transition.Text("type"); var direction = transition.Text("direction", "l"); var p = (float)progress; var width = next.Width; var height = next.Height;
        previous.Draw(canvas, previousFrames); var saved = canvas.Save();
        if (type == "fade" || type is not ("push" or "wipe" or "split" or "cover" or "pull" or "zoom"))
        { using var opacity = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(p * 255)) }; canvas.SaveLayer(opacity); next.Draw(canvas, frames); }
        else if (type is "push" or "cover" or "pull")
        {
            var dx = direction.Contains('r') ? width : direction.Contains('l') ? -width : 0; var dy = direction.Contains('d') ? height : direction.Contains('u') ? -height : 0;
            if (type is "push" or "pull") { canvas.Clear(SKColors.Black); if (type == "pull") next.Draw(canvas, frames); var shift = canvas.Save(); canvas.Translate(dx * p, dy * p); previous.Draw(canvas, previousFrames); canvas.RestoreToCount(shift); }
            if (type != "pull") { canvas.Translate(-dx * (1 - p), -dy * (1 - p)); next.Draw(canvas, frames); }
        }
        else if (type == "wipe")
        {
            var clip = direction switch { "r" => new SKRect(0, 0, width * p, height), "u" => new SKRect(0, height * (1 - p), width, height), "d" => new SKRect(0, 0, width, height * p), _ => new SKRect(width * (1 - p), 0, width, height) }; canvas.ClipRect(clip); next.Draw(canvas, frames);
        }
        else if (type == "split")
        {
            var vertical = transition.Text("orientation", "horz") == "vert"; var inward = direction == "in";
            using var clip = new SKPath();
            if (vertical) { if (inward) { clip.AddRect(new(0, 0, width * p / 2, height)); clip.AddRect(new(width * (1 - p / 2), 0, width, height)); } else clip.AddRect(new(width * (1 - p) / 2, 0, width * (1 + p) / 2, height)); }
            else { if (inward) { clip.AddRect(new(0, 0, width, height * p / 2)); clip.AddRect(new(0, height * (1 - p / 2), width, height)); } else clip.AddRect(new(0, height * (1 - p) / 2, width, height * (1 + p) / 2)); }
            canvas.ClipPath(clip); next.Draw(canvas, frames);
        }
        else if (type == "zoom")
        { using var opacity = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(p * 255)) }; canvas.SaveLayer(opacity); var scale = direction == "out" ? 1.3f - p * .3f : .7f + p * .3f; canvas.Scale(scale, scale, width / 2, height / 2); next.Draw(canvas, frames); }
        canvas.RestoreToCount(saved);
    }
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; foreach (var shape in shapes) { shape.Picture.Dispose(); shape.FillPicture.Dispose(); } shapes.Clear(); } }
}
