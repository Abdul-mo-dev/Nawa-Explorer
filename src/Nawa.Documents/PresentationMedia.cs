using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SkiaSharp;

namespace Nawa.Documents;

public sealed record EmbeddedPresentationMedia(byte[] Bytes, string Extension, string Demuxer, string ContentType);

/// <summary>Bounded embedded-media access; linked URLs and playlist formats are excluded.</summary>
public static class PresentationMedia
{
    public const int MaximumBytes = 32 * 1024 * 1024;
    public static EmbeddedPresentationMedia Read(byte[] presentation, string part)
    {
        var package = new ArchivePackage(presentation);
        if (!part.StartsWith("ppt/media/", StringComparison.Ordinal) || part.Contains("..", StringComparison.Ordinal)) throw new ArgumentException("Choose an embedded presentation media part.");
        var bytes = package.Bytes(part); var type = Inspect(bytes); return type with { Bytes = bytes };
    }
    public static EmbeddedPresentationMedia Inspect(byte[] bytes)
    {
        if (bytes.Length is < 12 or > MaximumBytes) throw new DocumentOperationException("MEDIA_LIMIT", "Embedded media must contain 12 bytes–32 MiB.");
        bool At(string value, int position = 0) => position + value.Length <= bytes.Length && bytes.AsSpan(position, value.Length).SequenceEqual(Encoding.ASCII.GetBytes(value));
        if (At("RIFF") && At("WAVE", 8)) return new(bytes, "wav", "wav", "audio/wav");
        if (At("ftyp", 4)) return new(bytes, "mp4", "mp4", "video/mp4");
        if (bytes.AsSpan(0, 4).SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 })) return new(bytes, "mkv", "mkv", "video/x-matroska");
        if (At("OggS")) return new(bytes, "ogg", "ogg", "application/ogg");
        if (At("fLaC")) return new(bytes, "flac", "flac", "audio/flac");
        if (At("ID3") || bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0) return new(bytes, "mp3", "mpga", "audio/mpeg");
        throw new DocumentOperationException("MEDIA_FORMAT", "Choose embedded MP4/M4A, Matroska/WebM, WAV, MP3, FLAC or Ogg media. Linked URLs, playlists and unrecognized file signatures are not played.");
    }
}

internal sealed partial class PresentationDocumentFormat
{
    private static bool ApplyMediaOrLayout(ArchivePackage package, string part, XDocument xml, XElement tree, string operation, JsonObject args)
    {
        if (operation is not ("insert_media" or "set_picture_crop" or "set_slide_layout")) return false;
        if (operation == "set_picture_crop")
        {
            var shape = tree.Elements(Pn + "pic").FirstOrDefault(s => ShapeId(s) == args.Required("shapeId", 32)) ?? throw new ArgumentException("Choose a slide picture.");
            var crop = args["crop"] as JsonObject ?? args; var left = crop.Number("left"); var right = crop.Number("right"); var top = crop.Number("top"); var bottom = crop.Number("bottom");
            if (new[] { left, right, top, bottom }.Any(v => v is < 0 or >= 1) || left + right >= .99 || top + bottom >= .99) throw new ArgumentException("Picture crop fractions must retain at least one percent of each image dimension.");
            var fill = shape.Element(Pn + "blipFill") ?? throw new InvalidDataException("The picture has no image fill."); fill.Element(A + "srcRect")?.Remove();
            var rectangle = new XElement(A + "srcRect", new XAttribute("l", (int)Math.Round(left * 100000)), new XAttribute("t", (int)Math.Round(top * 100000)), new XAttribute("r", (int)Math.Round(right * 100000)), new XAttribute("b", (int)Math.Round(bottom * 100000)));
            if (fill.Element(A + "blip") is { } blip) blip.AddAfterSelf(rectangle); else fill.AddFirst(rectangle); return true;
        }
        if (operation == "set_slide_layout")
        {
            var destination = args.Required("layoutPart", 1024); if (!package.Names.Contains(destination, StringComparer.Ordinal) || package.Xml(destination).Root?.Name != Pn + "sldLayout") throw new ArgumentException("Choose a slide layout returned by documents.read.");
            var relationshipPart = ArchivePackage.RelationshipsPart(part); var relationships = package.Xml(relationshipPart); var relation = relationships.Root!.Elements().FirstOrDefault(r => r.Attribute("Type")?.Value.EndsWith("/slideLayout", StringComparison.Ordinal) == true);
            if (relation is null) package.AddRelationship(part, "rNawaLayout" + Guid.NewGuid().ToString("N"), R.NamespaceName + "/slideLayout", "/" + destination);
            else { relation.SetAttributeValue("Target", "/" + destination); relation.Attribute("TargetMode")?.Remove(); package.SetXml(relationshipPart, relationships); }
            if (args.Flag("resetPlaceholderBounds")) foreach (var shape in tree.Elements(Pn + "sp").Where(s => s.Descendants(Pn + "ph").Any())) shape.Element(Pn + "spPr")?.Element(A + "xfrm")?.Remove();
            return true;
        }
        var bytes = Convert.FromBase64String(args.Required("base64", 45 * 1024 * 1024)); var media = PresentationMedia.Inspect(bytes); var kind = args.Text("kind", media.ContentType.StartsWith("audio/", StringComparison.Ordinal) ? "audio" : "video"); if (kind is not ("audio" or "video")) throw new ArgumentException("Choose audio or video.");
        var mediaPart = "ppt/media/nawa-" + Guid.NewGuid().ToString("N") + "." + media.Extension; package.SetBytes(mediaPart, bytes); package.AddContentType(mediaPart, media.ContentType);
        byte[] poster;
        if (args.Text("posterBase64") is { Length: > 0 } supplied) { poster = Convert.FromBase64String(supplied); _ = new ImageDocumentFormat().Read(poster); if (poster.Length > 4 * 1024 * 1024) throw new ArgumentException("Choose a poster smaller than 4 MiB."); }
        else { using var surface = SKSurface.Create(new SKImageInfo(kind == "audio" ? 160 : 320, 180)); surface.Canvas.Clear(SKColor.Parse("#253247")); using var image = surface.Snapshot(); using var data = image.Encode(SKEncodedImageFormat.Png, 90); poster = data.ToArray(); }
        using (var decoded = SKBitmap.Decode(poster)) { if (decoded is null) throw new ArgumentException("The poster cannot be decoded."); using var image = SKImage.FromBitmap(decoded); using var data = image.Encode(SKEncodedImageFormat.Png, 90); poster = data.ToArray(); }
        var posterPart = "ppt/media/nawa-" + Guid.NewGuid().ToString("N") + ".png"; package.SetBytes(posterPart, poster); package.AddContentType(posterPart, "image/png");
        var imageRid = "rNawaPoster" + Guid.NewGuid().ToString("N"); var legacyRid = "rNawaMedia" + Guid.NewGuid().ToString("N"); var mediaRid = "rNawaMedia14" + Guid.NewGuid().ToString("N");
        package.AddRelationship(part, imageRid, R.NamespaceName + "/image", "/" + posterPart); package.AddRelationship(part, legacyRid, R.NamespaceName + "/" + kind, "/" + mediaPart); package.AddRelationship(part, mediaRid, "http://schemas.microsoft.com/office/2007/relationships/media", "/" + mediaPart);
        var id = tree.Descendants(Pn + "cNvPr").Select(n => (uint?)n.Attribute("id") ?? 0).DefaultIfEmpty().Max() + 1;
        long Unit(string key, double fallback, bool dimension = false) { var value = args.Number(key, fallback); if (dimension ? value is <= 0 or > 100 : value is < -100 or > 100) throw new ArgumentException("Media dimensions exceed the supported canvas."); return (long)Math.Round(value * 914400); }
        var p14 = (XNamespace)"http://schemas.microsoft.com/office/powerpoint/2010/main";
        tree.Add(new XElement(Pn + "pic", new XElement(Pn + "nvPicPr", new XElement(Pn + "cNvPr", new XAttribute("id", id), new XAttribute("name", args.Text("name", kind + " " + id))), new XElement(Pn + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1"))), new XElement(Pn + "nvPr", new XElement(A + (kind == "video" ? "videoFile" : "audioFile"), new XAttribute(R + "link", legacyRid)), new XElement(Pn + "extLst", new XElement(Pn + "ext", new XAttribute("uri", "{DAA4B4D4-6D71-4841-9C94-3DE7FCFB941C}"), new XElement(p14 + "media", new XAttribute(R + "embed", mediaRid)))))), new XElement(Pn + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", imageRid)), new XElement(A + "stretch", new XElement(A + "fillRect"))), new XElement(Pn + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", Unit("x", 1)), new XAttribute("y", Unit("y", 1))), new XElement(A + "ext", new XAttribute("cx", Unit("width", kind == "audio" ? 1 : 6, true)), new XAttribute("cy", Unit("height", kind == "audio" ? 1 : 3.375, true)))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")))));
        return true;
    }
}
