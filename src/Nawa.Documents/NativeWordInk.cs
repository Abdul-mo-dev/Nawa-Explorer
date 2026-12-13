using System.Globalization;
using System.Text;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Documents;

public enum NativeWordInkTool { Pen, Highlighter }
public sealed record NativeWordInkStroke(string Key, NativeWordInkTool Tool, string Color, float Thickness,
    float Width, float Height, IReadOnlyList<DocPoint> Points);
public sealed record NativeWordInkItem(ParagraphBlock Paragraph, FloatingObject Object, NativeWordInkStroke Stroke);

/// <summary>Bounded vector ink, stored as ordinary paragraph-anchored Word pictures and changed in the native undo history.</summary>
public static class NativeWordInk
{
    public const int MaximumPoints = 4096;
    public const int MaximumStrokes = 1000;
    public const int MaximumStrokeBytes = 256 * 1024;
    private const int MaximumDocumentBytes = 16 * 1024 * 1024;
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XNamespace Ink = "urn:nawa:word-ink:1";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static IReadOnlyList<NativeWordInkItem> Strokes(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return NativeWordEditingActions.Paragraphs(document).SelectMany(paragraph => paragraph.FloatingObjects
            .Select(floating => TryRead(floating.Content as ImageInline, out var stroke) ? new NativeWordInkItem(paragraph, floating, stroke!) : null))
            .OfType<NativeWordInkItem>().ToArray();
    }

    public static FloatingObject Add(ProEditDocumentHost host, IReadOnlyList<DocPoint> points, NativeWordInkTool tool, string color, float widthPoints)
    {
        ValidateHost(host); ArgumentNullException.ThrowIfNull(points);
        if (!Enum.IsDefined(tool) || !float.IsFinite(widthPoints) || widthPoints is < .25f or > 36)
            throw new ArgumentException("Choose a pen or highlighter width between 0.25 and 36 points.");
        color = Color(color);
        if (points.Count is < 1 or > MaximumPoints || points.Any(point => !float.IsFinite(point.X) || !float.IsFinite(point.Y)))
            throw new ArgumentException("Draw between 1 and 4,096 finite points per stroke.");
        var layout = host.Layout;
        var page = layout.Pages.FirstOrDefault(page => Contains(page.Bounds, points[0]));
        if (page is null || points.Any(point => !Contains(page.Bounds, point))) throw new ArgumentException("Keep each ink stroke on a single document page.");
        // Anchoring at the chosen text offset keeps multi-page paragraphs on the
        // correct page, and follows the same text when earlier content reflows.
        var candidates = Enumerable.Range(0, layout.Lines.Count)
            .Where(index => layout.LineIndex.GetPageForLine(index) == page.Index && !layout.Lines[index].IsInTable
                && layout.Lines[index].ParagraphIndex >= 0 && layout.Lines[index].ParagraphIndex < layout.Paragraphs.Count)
            .ToArray();
        if (candidates.Length == 0) throw new InvalidOperationException("Draw on a page with a body paragraph. Add a paragraph outside its table first.");
        var anchorIndex = candidates.OrderBy(index => layout.Lines[index].Y <= points[0].Y ? 0 : 1)
            .ThenBy(index => Math.Abs(layout.Lines[index].Y - points[0].Y)).First();
        var anchorLine = layout.Lines[anchorIndex]; var paragraph = layout.Paragraphs[anchorLine.ParagraphIndex];
        var thickness = widthPoints * 96 / 72;
        var padding = thickness / 2 + 1;
        var left = points.Min(point => point.X) - padding; var top = points.Min(point => point.Y) - padding;
        var width = points.Max(point => point.X) - left + padding; var height = points.Max(point => point.Y) - top + padding;
        if (width > 10_000 || height > 10_000) throw new ArgumentException("Ink is limited to 10,000 document pixels on each axis.");
        var relative = points.Select(point => new DocPoint(point.X - left, point.Y - top)).ToList();
        if (relative.Count == 1) relative.Add(new(relative[0].X + .01f, relative[0].Y));
        var stroke = new NativeWordInkStroke(Guid.NewGuid().ToString("N"), tool, color, thickness, width, height, relative);
        var data = Serialize(stroke);
        var existing = Strokes(host.Document);
        if (existing.Count >= MaximumStrokes || existing.Sum(item => (long)((ImageInline)item.Object.Content).Data.Length) + data.Length > MaximumDocumentBytes)
            throw new InvalidOperationException("This document reached its ink limit (1,000 strokes or 16 MiB). Clear some ink before adding more.");
        var image = new ImageInline(data, width, height, "image/svg+xml"); var floating = new FloatingObject(image);
        floating.Anchor.HorizontalReference = FloatingHorizontalReference.Page;
        floating.Anchor.VerticalReference = FloatingVerticalReference.Paragraph;
        floating.Anchor.OffsetX = left - page.Bounds.X; floating.Anchor.OffsetY = top - anchorLine.Y;
        floating.Anchor.AnchorOffset = anchorLine.StartOffset; floating.Anchor.WrapStyle = FloatingWrapStyle.None;
        floating.Anchor.AllowOverlap = true; floating.Anchor.BehindText = false;
        var highest = NativeWordEditingActions.Paragraphs(host.Document).SelectMany(value => value.FloatingObjects).Select(value => value.Anchor.ZOrder).DefaultIfEmpty().Max();
        floating.Anchor.ZOrder = highest == uint.MaxValue ? highest : highest + 1;
        NativeWordEditingActions.Run(host, _ => paragraph.FloatingObjects.Add(floating));
        return floating;
    }

    public static int Erase(ProEditDocumentHost host, IEnumerable<FloatingObject> objects)
    {
        ValidateHost(host); ArgumentNullException.ThrowIfNull(objects);
        var targets = objects.Distinct(ReferenceEqualityComparer.Instance).ToArray(); if (targets.Length == 0) return 0;
        var strokes = Strokes(host.Document);
        var removals = targets.Select(target => strokes.SingleOrDefault(item => ReferenceEquals(item.Object, target))
            ?? throw new ArgumentException("An ink stroke changed or the selection contains a picture that is not Nawa ink.")).ToArray();
        NativeWordEditingActions.Run(host, _ => { foreach (var item in removals) item.Paragraph.FloatingObjects.Remove(item.Object); });
        return removals.Length;
    }
    public static int Clear(ProEditDocumentHost host) => Erase(host, Strokes(host.Document).Select(item => item.Object));

    /// <summary>Hit-tests the actual current picture geometry, including resizing, cropping and rotation.</summary>
    public static FloatingObject? HitTest(ProEditDocumentHost host, DocPoint point, float radius = 6)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(radius) || radius is < 0 or > 100) return null;
        foreach (var item in host.Layout.FloatingObjects.Reverse())
        {
            if (item.Object.Content is not ImageInline image || !TryRead(image, out var stroke)) continue;
            var bounds = item.Bounds; if (bounds.Width <= 0 || bounds.Height <= 0 || !float.IsFinite(image.Rotation)) continue;
            var angle = -image.Rotation * MathF.PI / 180; var dx = point.X - bounds.X - bounds.Width / 2; var dy = point.Y - bounds.Y - bounds.Height / 2;
            var local = new DocPoint(dx * MathF.Cos(angle) - dy * MathF.Sin(angle) + bounds.Width / 2, dx * MathF.Sin(angle) + dy * MathF.Cos(angle) + bounds.Height / 2);
            if (local.X < -radius || local.Y < -radius || local.X > bounds.Width + radius || local.Y > bounds.Height + radius) continue;
            var crop = image.Crop; var xStart = crop?.Left ?? 0; var yStart = crop?.Top ?? 0;
            var xSpan = 1 - xStart - (crop?.Right ?? 0); var ySpan = 1 - yStart - (crop?.Bottom ?? 0);
            if (!float.IsFinite(xSpan + ySpan) || xSpan <= 0 || ySpan <= 0) continue;
            var xScale = bounds.Width / (stroke!.Width * xSpan); var yScale = bounds.Height / (stroke.Height * ySpan);
            DocPoint Transform(DocPoint p) => new((p.X - xStart * stroke.Width) * xScale, (p.Y - yStart * stroke.Height) * yScale);
            var distance = radius + stroke.Thickness * Math.Max(xScale, yScale) / 2;
            for (var i = 1; i < stroke.Points.Count; i++) if (Distance(local, Transform(stroke.Points[i - 1]), Transform(stroke.Points[i])) <= distance) return item.Object;
        }
        return null;
    }

    public static bool TryRead(ImageInline? image, out NativeWordInkStroke? stroke)
    {
        stroke = null;
        if (image is null || image.EmbeddedObject is not null || image.Data.Length is < 1 or > MaximumStrokeBytes
            || !string.Equals(image.ContentType, "image/svg+xml", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var input = new MemoryStream(image.Data, false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumStrokeBytes });
            var document = XDocument.Load(reader); var root = document.Root;
            if (root?.Name != Svg + "svg" || (string?)root.Attribute(Ink + "version") != "1" || root.Elements().Count() != 1
                || root.Element(Svg + "path") is not { } path || path.HasElements
                || !Guid.TryParseExact((string?)root.Attribute(Ink + "key"), "N", out var key)) return false;
            // A strict generated subset prevents a marked arbitrary SVG from being
            // mistaken for ink (including hidden pictures, scripts and external data).
            var rootAttributes = new HashSet<XName> { Ink + "version", Ink + "key", Ink + "tool", Ink + "anchor-offset", Ink + "anchor-text", "width", "height", "viewBox" };
            if (root.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && !rootAttributes.Contains(attribute.Name))) return false;
            var pathAttributes = new HashSet<XName> { "d", "fill", "stroke", "stroke-width", "stroke-opacity", "stroke-linecap", "stroke-linejoin" };
            if (path.Attributes().Any(attribute => !pathAttributes.Contains(attribute.Name)) || (string?)path.Attribute("fill") != "none"
                || (string?)path.Attribute("stroke-linecap") != "round" || (string?)path.Attribute("stroke-linejoin") != "round") return false;
            var tool = (string?)root.Attribute(Ink + "tool") switch { "pen" => NativeWordInkTool.Pen, "highlighter" => NativeWordInkTool.Highlighter, _ => (NativeWordInkTool)(-1) };
            if (!Enum.IsDefined(tool)) return false;
            var width = Number((string?)root.Attribute("width")); var height = Number((string?)root.Attribute("height"));
            var thickness = Number((string?)path.Attribute("stroke-width")); var opacity = Number((string?)path.Attribute("stroke-opacity"));
            if (width is <= 0 or > 10_000 || height is <= 0 or > 10_000 || thickness is < (float)(.25 * 96 / 72) or > 48
                || opacity != (tool == NativeWordInkTool.Highlighter ? .35f : 1f) || (string?)root.Attribute("viewBox") != "0 0 " + Format(width) + " " + Format(height)) return false;
            var color = Color((string?)path.Attribute("stroke") ?? "");
            var values = ((string?)path.Attribute("d") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (values.Length < 6 || values.Length > MaximumPoints * 3 || values.Length % 3 != 0) return false;
            var points = new DocPoint[values.Length / 3];
            for (var i = 0; i < points.Length; i++)
            {
                if (values[i * 3] != (i == 0 ? "M" : "L")) return false;
                var x = Number(values[i * 3 + 1]); var y = Number(values[i * 3 + 2]); if (x < 0 || y < 0 || x > width || y > height) return false;
                points[i] = new(x, y);
            }
            stroke = new(key.ToString("N"), tool, color, thickness, width, height, points); return true;
        }
        catch (Exception error) when (error is XmlException or ArgumentException or FormatException or OverflowException or DecoderFallbackException) { return false; }
    }

    private static byte[] Serialize(NativeWordInkStroke stroke, int? anchorOffset = null, string? paragraphText = null)
    {
        var path = string.Join(' ', stroke.Points.Select((point, index) => $"{(index == 0 ? "M" : "L")} {Format(point.X)} {Format(point.Y)}"));
        var root = new XElement(Svg + "svg", new XAttribute(XNamespace.Xmlns + "nawa", Ink), new XAttribute(Ink + "version", "1"),
            new XAttribute(Ink + "key", stroke.Key), new XAttribute(Ink + "tool", stroke.Tool == NativeWordInkTool.Highlighter ? "highlighter" : "pen"),
            new XAttribute("width", Format(stroke.Width)), new XAttribute("height", Format(stroke.Height)), new XAttribute("viewBox", $"0 0 {Format(stroke.Width)} {Format(stroke.Height)}"),
            new XElement(Svg + "path", new XAttribute("d", path), new XAttribute("fill", "none"), new XAttribute("stroke", stroke.Color),
                new XAttribute("stroke-width", Format(stroke.Thickness)), new XAttribute("stroke-opacity", stroke.Tool == NativeWordInkTool.Highlighter ? ".35" : "1"),
                new XAttribute("stroke-linecap", "round"), new XAttribute("stroke-linejoin", "round")));
        if (anchorOffset is { } offset) { root.SetAttributeValue(Ink + "anchor-offset", offset); root.SetAttributeValue(Ink + "anchor-text", TextHash(paragraphText ?? "")); }
        var data = Utf8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
        if (data.Length > MaximumStrokeBytes) throw new ArgumentException("This stroke exceeds 256 KiB. Draw shorter strokes.");
        return data;
    }
    // The pinned exporter inserts floating drawings at a whole-run boundary. An
    // export-only copy carries the exact native offset; the live edit model and
    // undo history are never mutated by saving. The text hash avoids applying an
    // old offset after another application changes the anchoring paragraph.
    internal static Document PrepareExport(Document document)
    {
        var source = Strokes(document); if (source.Count == 0) return document;
        if (source.Count > MaximumStrokes || source.Sum(item => (long)((ImageInline)item.Object.Content).Data.Length) > MaximumDocumentBytes)
            throw new InvalidDataException("The document exceeds the supported ink budget (1,000 strokes or 16 MiB).");
        var copy = DocumentClone.Clone(document);
        foreach (var item in Strokes(copy))
        {
            var original = (ImageInline)item.Object.Content;
            var data = Serialize(item.Stroke, item.Object.Anchor.AnchorOffset ?? 0, DocumentEditHelpers.GetParagraphText(item.Paragraph));
            var image = new ImageInline(data, original.Width, original.Height, "image/svg+xml") { NodeId = original.NodeId,
                Rotation = original.Rotation, Crop = original.Crop?.Clone(), Effects = original.Effects?.Clone(), Hyperlink = original.Hyperlink is null ? null : original.Hyperlink with { } };
            var replacement = new FloatingObject(image); var a = item.Object.Anchor; var b = replacement.Anchor;
            b.HorizontalReference = a.HorizontalReference; b.VerticalReference = a.VerticalReference;
            b.HorizontalAlignment = a.HorizontalAlignment; b.VerticalAlignment = a.VerticalAlignment;
            b.OffsetX = a.OffsetX; b.OffsetY = a.OffsetY; b.WrapStyle = a.WrapStyle; b.WrapSide = a.WrapSide; b.WrapPolygon = a.WrapPolygon;
            b.BehindText = a.BehindText; b.AllowOverlap = a.AllowOverlap; b.ZOrder = a.ZOrder; b.Distance = a.Distance; b.AnchorOffset = a.AnchorOffset;
            item.Paragraph.FloatingObjects[item.Paragraph.FloatingObjects.IndexOf(item.Object)] = replacement;
        }
        return copy;
    }
    internal static void RestoreAnchors(Document document)
    {
        foreach (var item in Strokes(document))
        {
            // TryRead already checked this bounded XML and prohibited DTDs.
            using var input = new MemoryStream(((ImageInline)item.Object.Content).Data, false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumStrokeBytes });
            var root = XElement.Load(reader);
            if (int.TryParse((string?)root.Attribute(Ink + "anchor-offset"), NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                && offset >= 0 && offset <= item.Paragraph.Inlines.Sum(DocumentEditHelpers.GetInlineLength)
                && (string?)root.Attribute(Ink + "anchor-text") == TextHash(DocumentEditHelpers.GetParagraphText(item.Paragraph)))
                item.Object.Anchor.AnchorOffset = offset;
        }
    }
    private static string TextHash(string value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value)));
    private static void ValidateHost(ProEditDocumentHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.IsReadOnly) throw new DocumentOperationException("READ_ONLY", "This document is read-only.");
        if (host.Document.TrackChangesEnabled) throw new InvalidOperationException("Turn off Track changes before drawing or erasing ink. Existing revisions are retained.");
    }
    private static float Number(string? value) => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && float.IsFinite(result) ? result : throw new FormatException("Invalid ink coordinate.");
    private static string Format(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Color(string color)
    {
        if (color is not { Length: 7 } || color[0] != '#' || !color.AsSpan(1).ToString().All(Uri.IsHexDigit)) throw new ArgumentException("Enter an ink color as #RRGGBB.");
        return color.ToUpperInvariant();
    }
    private static bool Contains(DocRect bounds, DocPoint point) => point.X >= bounds.X && point.Y >= bounds.Y && point.X <= bounds.Right && point.Y <= bounds.Bottom;
    private static float Distance(DocPoint point, DocPoint start, DocPoint end)
    {
        var dx = end.X - start.X; var dy = end.Y - start.Y; var length = dx * dx + dy * dy;
        var t = length == 0 ? 0 : Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / length, 0, 1);
        return MathF.Sqrt(MathF.Pow(point.X - start.X - t * dx, 2) + MathF.Pow(point.Y - start.Y - t * dy, 2));
    }
}
