using System.Xml.Linq;
using ProEdit.Documents;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>Adds the standard Office SVG extension with a PNG fallback; native reopen keeps the editable vector path.</summary>
internal static class NativeWordInkPackage
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Svg = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    internal static bool CompleteExport(ArchivePackage package)
    {
        var changed = false; var ordinal = 0;
        var fallbackParts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var owner in package.Names.Where(name => name.StartsWith("word/", StringComparison.Ordinal) && name.EndsWith(".xml", StringComparison.Ordinal)).ToArray())
        {
            var xml = package.Xml(owner); var modified = false;
            foreach (var blip in xml.Descendants(W + "drawing").SelectMany(drawing => drawing.Descendants(A + "blip")))
            {
                if ((string?)blip.Attribute(R + "embed") is not { Length: > 0 } id) continue;
                var part = package.RelatedPart(owner, id);
                if (!part.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || !NativeWordInk.TryRead(new ImageInline(package.Bytes(part), 1, 1, "image/svg+xml"), out var stroke)) continue;
                if (!fallbackParts.TryGetValue(part, out var pngPart))
                {
                    do { pngPart = "word/media/nawa-word-ink-" + ++ordinal + ".png"; } while (package.Contains(pngPart));
                    package.SetBytes(pngPart, Rasterize(stroke!)); package.AddContentType(pngPart, "image/png"); fallbackParts.Add(part, pngPart);
                }
                var relationships = package.Xml(ArchivePackage.RelationshipsPart(owner)); var existing = relationships.Root!.Elements().Select(value => (string?)value.Attribute("Id")).ToHashSet(StringComparer.Ordinal);
                var next = 1; while (existing.Contains("rIdNawaWordInk" + next)) next++;
                var pngId = "rIdNawaWordInk" + next;
                package.AddRelationship(owner, pngId, "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", "/" + pngPart);
                blip.SetAttributeValue(R + "embed", pngId);
                var extensions = blip.Element(A + "extLst"); if (extensions is null) { extensions = new XElement(A + "extLst"); blip.Add(extensions); }
                extensions.Add(new XElement(A + "ext", new XAttribute("uri", "{96DAC541-7B7A-43D3-8B79-37D633B846F1}"),
                    new XElement(Svg + "svgBlip", new XAttribute(R + "embed", id))));
                modified = true;
            }
            if (modified) { package.SetXml(owner, xml); changed = true; }
        }
        return changed;
    }
    private static byte[] Rasterize(NativeWordInkStroke stroke)
    {
        var scale = Math.Min(2, 2048 / Math.Max(stroke.Width, stroke.Height));
        using var bitmap = new SKBitmap(Math.Max(1, (int)Math.Ceiling(stroke.Width * scale)), Math.Max(1, (int)Math.Ceiling(stroke.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Transparent); canvas.Scale(scale);
        using var path = new SKPath(); path.MoveTo(stroke.Points[0].X, stroke.Points[0].Y); foreach (var point in stroke.Points.Skip(1)) path.LineTo(point.X, point.Y);
        using var paint = new SKPaint { Color = SKColor.Parse(stroke.Color).WithAlpha(stroke.Tool == NativeWordInkTool.Highlighter ? (byte)89 : (byte)255),
            Style = SKPaintStyle.Stroke, StrokeWidth = stroke.Thickness, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
        canvas.DrawPath(path, paint); using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100); return data.ToArray();
    }
}
