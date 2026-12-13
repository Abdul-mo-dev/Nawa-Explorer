using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Primitives;
using ProEdit.Rendering.Skia;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Native Skia drawing shared by the slide canvas, slide show and vector PDF/image export.</summary>
public sealed partial class SlideRenderer : IDisposable
{
    private readonly Dictionary<string, SKBitmap> images = [];
    public void LoadImages(byte[] bytes, IEnumerable<string> parts)
    {
        foreach (var image in images.Values) image.Dispose(); images.Clear();
        using var input = new MemoryStream(bytes, false); using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        foreach (var name in parts.Distinct(StringComparer.Ordinal))
        {
            if (zip.GetEntry(name) is not { Length: <= 16 * 1024 * 1024 } entry) continue;
            using var data = entry.Open(); using var encoded = SKData.Create(data); using var codec = SKCodec.Create(encoded); if (codec is null || (long)codec.Info.Width * codec.Info.Height > 40_000_000) continue;
            var bitmap = SKBitmap.Decode(codec); if (bitmap is not null) images[name] = bitmap;
        }
    }
    public SlideRenderSnapshot Capture(JsonObject slide, double width, double height)
    {
        var shapes = new List<SlideRenderSnapshot.Shape>();
        try
        {
            foreach (var shape in slide["shapes"].Objects())
            {
                SKPicture Record(bool fillOnly) { using var recorder = new SKPictureRecorder(); var canvas = recorder.BeginRecording(new(0, 0, (float)width, (float)height)); DrawShape(canvas, shape, (float)width, (float)height, null, fillOnly, !fillOnly); return recorder.EndRecording(); }
                var fillPicture = Record(true); var picture = Record(false);
                var bounds = new SKRect((float)shape.Number("x") * 96, (float)shape.Number("y") * 96, (float)(shape.Number("x") + shape.Number("width", 4)) * 96, (float)(shape.Number("y") + shape.Number("height", 1)) * 96);
                var ids = new[] { shape.Text("sourceId", shape.Text("id")) }.Concat((shape["ancestorIds"] as JsonArray ?? []).Select(n => n?.ToString() ?? "")).ToArray();
                shapes.Add(new(picture, fillPicture, bounds, ids, shape.Bool("inherited")));
            }
            return new((float)width, (float)height, Color(slide.Text("background", "#FFFFFF"), SKColors.White), shapes);
        }
        catch { foreach (var shape in shapes) { shape.Picture.Dispose(); shape.FillPicture.Dispose(); } throw; }
    }
    public byte[] Png(JsonObject slide, double width, double height, float scale = 1)
    {
        using var surface = SKSurface.Create(new SKImageInfo(Math.Clamp((int)Math.Ceiling(width * scale), 1, 8192), Math.Clamp((int)Math.Ceiling(height * scale), 1, 8192)));
        surface.Canvas.Scale(scale); Draw(surface.Canvas, slide, (float)width, (float)height);
        using var image = surface.Snapshot(); using var data = image.Encode(SKEncodedImageFormat.Png, 95); return data.ToArray();
    }
    public byte[] Pdf(IEnumerable<JsonObject> slides, double width, double height)
    {
        using var output = new MemoryStream();
        using (var document = SKDocument.CreatePdf(output))
        {
            foreach (var slide in slides) { var canvas = document.BeginPage((float)width * .75f, (float)height * .75f); canvas.Scale(.75f); Draw(canvas, slide, (float)width, (float)height); document.EndPage(); }
            document.Close();
        }
        return output.ToArray();
    }
    public void Draw(SKCanvas canvas, JsonObject slide, float width, float height, IReadOnlyDictionary<string, SlideAnimationFrame>? frames = null)
    {
        using (var background = new SKPaint { Color = Color(slide.Text("background", "#FFFFFF"), SKColors.White) }) canvas.DrawRect(0, 0, width, height, background);
        canvas.Save(); canvas.ClipRect(new SKRect(0, 0, width, height));
        foreach (var shape in slide["shapes"].Objects()) DrawShape(canvas, shape, width, height, frames);
        canvas.Restore();
    }
    private void DrawShape(SKCanvas canvas, JsonObject shape, float slideWidth, float slideHeight, IReadOnlyDictionary<string, SlideAnimationFrame>? frames, bool paintFill = true, bool paintRest = true)
    {
        var rect = new SKRect((float)shape.Number("renderX", shape.Number("x")) * 96, (float)shape.Number("renderY", shape.Number("y")) * 96, (float)(shape.Number("renderX", shape.Number("x")) + shape.Number("renderWidth", shape.Number("width", 4))) * 96, (float)(shape.Number("renderY", shape.Number("y")) + shape.Number("renderHeight", shape.Number("height", 1))) * 96);
        if (rect.Width < 0 || rect.Height < 0) return;
        if (rect.Width == 0) rect.Right = rect.Left + .001f; if (rect.Height == 0) rect.Bottom = rect.Top + .001f;
        var frame = new SlideAnimationFrame();
        if (frames is not null && !shape.Bool("inherited"))
            foreach (var id in new[] { shape.Text("sourceId", shape.Text("id")) }.Concat((shape["ancestorIds"] as JsonArray ?? []).Select(n => n?.ToString() ?? "")))
                if (frames.TryGetValue(id, out var effect)) frame = new(frame.Opacity * effect.Opacity, frame.X + effect.X, frame.Y + effect.Y, frame.ScaleX * effect.ScaleX, frame.ScaleY * effect.ScaleY, frame.Rotation + effect.Rotation, Math.Min(frame.Reveal, effect.Reveal), effect.Direction, effect.Fill ?? frame.Fill);
        if (frame.Opacity <= 0 || frame.Reveal <= 0) return;
        var saved = canvas.Save();
        using var opacity = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Clamp(Math.Round(frame.Opacity * 255), 0, 255)) }; if (frame.Opacity < 1) canvas.SaveLayer(opacity);
        canvas.Translate((float)(frame.X * slideWidth), (float)(frame.Y * slideHeight));
        if (shape["matrix"] is JsonArray { Count: 6 } matrix)
        { float M(int i) => float.Parse(matrix[i]!.ToString(), CultureInfo.InvariantCulture); canvas.Concat(new SKMatrix(M(0), M(2), M(4) * 96, M(1), M(3), M(5) * 96, 0, 0, 1)); }
        canvas.RotateDegrees((float)(shape.Number("rotation") + frame.Rotation), rect.MidX, rect.MidY);
        canvas.Scale((float)(frame.ScaleX * (shape.Bool("flipH") ? -1 : 1)), (float)(frame.ScaleY * (shape.Bool("flipV") ? -1 : 1)), rect.MidX, rect.MidY);
        if (frame.Reveal < 1) { var clip = rect; if (frame.Direction == "right") clip.Left = rect.Right - rect.Width * (float)frame.Reveal; else if (frame.Direction == "down") clip.Bottom = rect.Top + rect.Height * (float)frame.Reveal; else if (frame.Direction == "up") clip.Top = rect.Bottom - rect.Height * (float)frame.Reveal; else clip.Right = rect.Left + rect.Width * (float)frame.Reveal; canvas.ClipRect(clip); }
        var kind = shape.Text("kind");
        if (kind is "image" or "media" or "model3d")
        {
            if (!paintRest) { canvas.RestoreToCount(saved); return; }
            if (images.TryGetValue(shape.Text("imagePart"), out var image))
            {
                var crop = shape["crop"] as JsonObject ?? new JsonObject(); var source = new SKRect((float)(crop.Number("left") * image.Width), (float)(crop.Number("top") * image.Height), (float)((1 - crop.Number("right")) * image.Width), (float)((1 - crop.Number("bottom")) * image.Height));
                if (source.Width > 0 && source.Height > 0) { canvas.Save(); canvas.ClipRect(rect); canvas.DrawBitmap(image, source, rect); canvas.Restore(); }
            }
            if (kind == "media") { using var overlay = new SKPaint { Color = SKColors.Black.WithAlpha(130), IsAntialias = true }; canvas.DrawCircle(rect.MidX, rect.MidY, Math.Min(24, rect.Height / 3), overlay); using var icon = new SKPaint { Color = SKColors.White, IsAntialias = true }; using var triangle = new SKPath(); triangle.AddPoly([new(rect.MidX - 5, rect.MidY - 9), new(rect.MidX + 9, rect.MidY), new(rect.MidX - 5, rect.MidY + 9)], true); canvas.DrawPath(triangle, icon); }
            canvas.RestoreToCount(saved); return;
        }
        using var fill = new SKPaint { IsAntialias = true, Color = Color(frame.Fill ?? shape.Text("fill", "transparent"), SKColors.Transparent) };
        if (shape["gradient"] is JsonObject gradient && gradient["stops"] is JsonArray stops && stops.Count > 1)
        {
            var values = stops.OfType<JsonObject>().OrderBy(stop => stop.Number("position")).ToArray(); var colors = values.Select(stop => Color(stop.Text("color"), SKColors.Transparent)).ToArray(); var positions = values.Select(stop => (float)Math.Clamp(stop.Number("position"), 0, 1)).ToArray();
            var angle = gradient.Number("angle") * Math.PI / 180; var dx = (float)Math.Cos(angle) * rect.Width / 2; var dy = (float)Math.Sin(angle) * rect.Height / 2;
            fill.Color = SKColors.White; fill.Shader = gradient.Bool("radial") ? SKShader.CreateRadialGradient(new(rect.MidX, rect.MidY), Math.Max(rect.Width, rect.Height) / 2, colors, positions, SKShaderTileMode.Clamp) : SKShader.CreateLinearGradient(new(rect.MidX - dx, rect.MidY - dy), new(rect.MidX + dx, rect.MidY + dy), colors, positions, SKShaderTileMode.Clamp);
        }
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Clamp((float)shape.Number("strokeWidth", 1), 0, 50), Color = Color(shape.Text("stroke", "transparent"), SKColors.Transparent), StrokeCap = shape.Text("strokeCap") switch { "rnd" => SKStrokeCap.Round, "sq" => SKStrokeCap.Square, _ => SKStrokeCap.Butt }, StrokeJoin = shape.Text("strokeJoin") switch { "round" => SKStrokeJoin.Round, "bevel" => SKStrokeJoin.Bevel, _ => SKStrokeJoin.Miter } };
        var paths = shape["paths"] as JsonArray;
        if (paths is null)
        {
            // Programmatically constructed scenes use the same normative geometry as
            // imported slides. An unknown preset has no invented rectangular fallback.
            try { paths = DrawingMlGeometry.Read(new System.Xml.Linq.XElement(System.Xml.Linq.XName.Get("prstGeom", "http://schemas.openxmlformats.org/drawingml/2006/main"), new System.Xml.Linq.XAttribute("prst", shape.Text("geometry", "rect"))), rect.Width, rect.Height); }
            catch (Exception error) when (error is NotSupportedException or InvalidDataException or ArgumentException) { paths = []; }
        }
        foreach (var descriptor in paths.OfType<JsonObject>())
        {
            using var path = SKPath.ParseSvgPathData(descriptor.Text("data")); if (path is null) continue;
            path.Transform(new SKMatrix(rect.Width / (float)descriptor.Number("width", rect.Width), 0, rect.Left, 0, rect.Height / (float)descriptor.Number("height", rect.Height), rect.Top, 0, 0, 1));
            var mode = descriptor.Text("fill", "norm");
            if (paintFill && fill.Color.Alpha > 0 && mode != "none")
            {
                using var pathFill = fill.Clone();
                var (factor, offset) = mode switch { "darken" => (.6f, 0f), "darkenLess" => (.8f, 0f), "lighten" => (.6f, 102f), "lightenLess" => (.8f, 51f), _ => (1f, 0f) };
                using var filter = factor == 1 ? null : SKColorFilter.CreateColorMatrix([factor, 0, 0, 0, offset, 0, factor, 0, 0, offset, 0, 0, factor, 0, offset, 0, 0, 0, 1, 0]);
                pathFill.ColorFilter = filter; canvas.DrawPath(path, pathFill);
            }
            if (paintRest && stroke.Color.Alpha > 0 && descriptor.Bool("stroke", true)) canvas.DrawPath(path, stroke);
        }
        if (!paintRest) { canvas.RestoreToCount(saved); return; }
        if (kind == "table") DrawTable(canvas, shape, rect);
        else if (kind == "chart") DrawChart(canvas, shape, rect);
        else if (shape.ContainsKey("text")) DrawText(canvas, shape, rect);
        canvas.RestoreToCount(saved);
    }
    internal static void DrawText(SKCanvas canvas, JsonObject shape, SKRect rect)
    {
        var left = (float)shape.Number("insetLeft", 8); var right = (float)shape.Number("insetRight", 8); var top = (float)shape.Number("insetTop", 8); var bottom = (float)shape.Number("insetBottom", 8);
        var width = rect.Width - left - right; var height = rect.Height - top - bottom;
        if (width <= 0 || height <= 0) return;
        var paragraphs = shape["paragraphs"].Objects().ToArray();
        if (paragraphs.Length == 0 || string.Join('\n', paragraphs.Select(p => p.Text("text"))) != shape.Text("text")) paragraphs = shape.Text("text").Split('\n').Select(line => new JsonObject { ["text"] = line, ["runs"] = shape["paragraphs"]?.AsArray().FirstOrDefault()?["runs"]?.DeepClone() }).ToArray();
        var document = new Document(); document.Blocks.Clear();
        document.DefaultTextStyle.FontFamily = "Arial"; document.DefaultTextStyle.FontSize = (float)shape.Number("baseFontSize", 20) * 4 / 3f;
        foreach (var paragraph in paragraphs)
        {
            var text = paragraph.Text("text"); var block = new ParagraphBlock(text);
            block.Properties.Alignment = paragraph.Text("alignment", "l") switch { "ctr" => ParagraphAlignment.Center, "r" => ParagraphAlignment.Right, "just" or "justLow" => ParagraphAlignment.Justify, _ => ParagraphAlignment.Left };
            block.Properties.SpacingBefore = (float)paragraph.Number("spaceBefore") * 4 / 3; block.Properties.SpacingAfter = (float)paragraph.Number("spaceAfter") * 4 / 3;
            block.Properties.IndentLeft = (float)paragraph.Number("marginLeft"); block.Properties.IndentRight = (float)paragraph.Number("marginRight"); block.Properties.FirstLineIndent = (float)paragraph.Number("indent");
            block.Properties.LineSpacing = (int)Math.Round(paragraph.Number("linePoints") > 0 ? paragraph.Number("linePoints") * 20 : paragraph.Number("linePercent", 1.2) * 240); block.Properties.LineSpacingRule = paragraph.Number("linePoints") > 0 ? DocLineSpacingRule.Exactly : DocLineSpacingRule.Auto;
            if (paragraph["rtl"] is JsonValue rtl && rtl.TryGetValue<bool>(out var isRtl)) block.Properties.Bidi = isRtl;
            var runs = paragraph["runs"].Objects().ToArray();
            if (runs.Length == 0 || string.Concat(runs.Select(run => run.Text("text"))) != text)
            {
                var style = (JsonObject?)(runs.FirstOrDefault()?.DeepClone()) ?? new JsonObject(); style["text"] = text; runs = [style];
            }
            foreach (var run in runs) { var runStyle = RunStyle(run); runStyle.FontSize *= (float)shape.Number("fontScale", 1); block.Inlines.Add(new RunInline(run.Text("text"), runStyle)); }
            document.Blocks.Add(block);
        }
        // Shape by Unicode bidi/script/font runs, exactly as native Word does. A font
        // chosen from one rune cannot render a mixed Latin/Japanese/Arabic paragraph.
        using var primary = new SkiaDocumentFontResolver(document.Fonts);
        var fonts = NativeDocumentFonts.CreateResolver(primary);
        var measurer = new SkiaTextMeasurer { TypefaceResolver = fonts };
        var layout = new DocumentLayouter().Layout(document, new LayoutSettings
        {
            UsePagination = false, ViewportWidth = width, ViewportHeight = height,
            PageWidth = width, PageHeight = height, PageGap = 0,
            MarginLeft = 0, MarginRight = 0, MarginTop = 0, MarginBottom = 0,
            HeaderOffset = 0, FooterOffset = 0, ParagraphSpacing = 0, BlockSpacing = 0
        }, measurer);
        canvas.Save();
        try
        {
            canvas.ClipRect(rect);
            var contentHeight = layout.Lines.Select(line => line.Y + line.LineHeight).DefaultIfEmpty(0).Max(); var offset = shape.Text("textAnchor", "t") switch { "ctr" => Math.Max(0, (height - contentHeight) / 2), "b" => Math.Max(0, height - contentHeight), _ => 0 };
            canvas.RotateDegrees((float)shape.Number("textRotation"), rect.MidX, rect.MidY);
            if (shape.Text("verticalText") is "vert" or "eaVert" or "vert270") canvas.RotateDegrees(shape.Text("verticalText") == "vert270" ? -90 : 90, rect.MidX, rect.MidY);
            canvas.Translate(rect.Left + left, rect.Top + top + offset);
            SlideParagraphPainter.Draw(canvas, document, layout, fonts);
        }
        finally { canvas.Restore(); }
    }
    private static TextStyleProperties RunStyle(JsonObject style)
    {
        var color = Color(style.Text("color", "#111111"), SKColors.Black);
        var highlight = Color(style.Text("highlight", "transparent"), SKColors.Transparent);
        return new TextStyleProperties
        {
            FontFamily = style.Text("fontFamily", "Arial"), FontSize = Math.Clamp((float)style.Number("fontSize", 20) * 4 / 3, 2, 600),
            FontWeight = style.Bool("bold") ? DocFontWeight.Bold : DocFontWeight.Normal,
            FontStyle = style.Bool("italic") ? DocFontStyle.Italic : DocFontStyle.Normal,
            Underline = style.Bool("underline"), Color = new DocColor(color.Red, color.Green, color.Blue, color.Alpha),
            Strikethrough = style.Bool("strike"), HighlightColor = highlight.Alpha == 0 ? null : new DocColor(highlight.Red, highlight.Green, highlight.Blue, highlight.Alpha),
            Language = style.Text("language") is { Length: > 0 } language ? language : null
        };
    }
    private static void DrawChart(SKCanvas canvas, JsonObject shape, SKRect rect)
        => NativeChartRenderer.Draw(canvas, shape["chart"] as JsonObject ?? shape, rect);
    private static SKColor Color(string value, SKColor fallback) => value == "transparent" ? SKColors.Transparent : SKColor.TryParse(value, out var color) ? color : fallback;
    public void Dispose() { foreach (var image in images.Values) image.Dispose(); images.Clear(); }
}
