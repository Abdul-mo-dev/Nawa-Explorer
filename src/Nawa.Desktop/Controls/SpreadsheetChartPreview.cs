using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Nawa.Documents;
using SkiaSharp;

namespace Nawa.Desktop.Controls;

/// <summary>The identical vector chart scene is used by the native editor and PDF export.</summary>
internal sealed class SpreadsheetChartPreview : Control
{
    private readonly JsonObject chart;
    private readonly string language;
    private ChartPicture? picture;
    private Size recordedSize;
    public SpreadsheetChartPreview(JsonObject chart, string language = "en")
    { this.chart = (JsonObject)chart.DeepClone(); this.language = language; DetachedFromVisualTree += (_, _) => { picture?.Release(); picture = null; }; }
    public override void Render(DrawingContext context)
    {
        base.Render(context); var size = Bounds.Size; if (size.Width < 30 || size.Height < 30) return;
        if (picture is null || size != recordedSize)
        {
            using var recorder = new SKPictureRecorder(); var canvas = recorder.BeginRecording(new(0, 0, (float)size.Width, (float)size.Height));
            NativeChartRenderer.Draw(canvas, chart, new(0, 0, (float)size.Width, (float)size.Height), language);
            var previous = picture; picture = new(recorder.EndRecording()); recordedSize = size; previous?.Release();
        }
        context.Custom(new Operation(new Rect(size), picture));
    }
    private sealed class ChartPicture(SKPicture value)
    {
        private int references = 1;
        public SKPicture Value { get; } = value;
        public void Retain() => Interlocked.Increment(ref references);
        public void Release() { if (Interlocked.Decrement(ref references) == 0) Value.Dispose(); }
    }
    private sealed class Operation : ICustomDrawOperation
    {
        private ChartPicture? picture;
        public Rect Bounds { get; }
        public Operation(Rect bounds, ChartPicture value) { Bounds = bounds; picture = value; value.Retain(); }
        public bool HitTest(Point point) => Bounds.Contains(point);
        public bool Equals(ICustomDrawOperation? other) => other is Operation o && ReferenceEquals(picture, o.picture) && Bounds == o.Bounds;
        public void Dispose() => Interlocked.Exchange(ref picture, null)?.Release();
        public void Render(ImmediateDrawingContext context)
        { if (picture is not { } value || context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return; using var lease = feature.Lease(); lease.SkCanvas.DrawPicture(value.Value); }
    }
}
