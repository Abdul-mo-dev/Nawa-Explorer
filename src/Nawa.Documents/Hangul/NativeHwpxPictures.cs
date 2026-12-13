// HWPX picture placement adapted from GenOffice hwp2docx (Apache-2.0).
using System.Xml.Linq;
using SkiaSharp;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private static XElement? PictureRun(XElement source, Context context, XElement paragraph)
    {
        var id = Attr(Descendants(source, "img").FirstOrDefault(element => Attr(element, "binaryItemIDRef").Length > 0), "binaryItemIDRef"); if (id.Length == 0) { context.Drop("image without a binary reference"); return null; }
        if (!context.Pictures.TryGetValue(id, out var picture)) { picture = ReadPicture(id, context); context.Pictures[id] = picture; }
        if (picture is null) return null;
        if (++context.PictureId > 10000) throw Limit("The Hangul document has more than 10,000 picture placements.");
        var size = Child(source, "sz") ?? Child(source, "curSz"); var widthHwp = Number(size, "width", picture.Width * 75d); var heightHwp = Number(size, "height", picture.Height * 75d);
        var width = Math.Clamp(Emu(widthHwp > 0 ? widthHwp : picture.Width * 75d), 1, 91440000); var height = Math.Clamp(Emu(heightHwp > 0 ? heightHwp : picture.Height * 75d), 1, 91440000);
        var relationship = "rIdHwpImage" + Path.GetFileNameWithoutExtension(picture.Part); var position = Child(source, "pos"); var floating = position is not null && Attr(position, "treatAsChar") != "1"; var over = context.Cell is not null && !floating && heightHwp > context.Cell.Height;
        if (context.Cell is not null && (floating || over)) context.Cell.Over = Math.Max(context.Cell.Over, heightHwp + context.Cell.Margin);
        var drawing = new XElement(Wp + (floating || over ? "anchor" : "inline"));
        var margins = Child(source, "outMargin"); foreach (var (attr, side) in new[] { ("distT", "top"), ("distB", "bottom"), ("distL", "left"), ("distR", "right") }) drawing.SetAttributeValue(attr, floating ? Math.Max(0, Emu(Number(margins, side))) : 0);
        if (floating || over)
        {
            var wrap = Attr(source, "textWrap", "TOP_AND_BOTTOM"); drawing.SetAttributeValue("simplePos", 0); drawing.SetAttributeValue("relativeHeight", Math.Clamp(Round(251659264 + Math.Max(0, Number(source, "zOrder"))), 0, uint.MaxValue)); drawing.SetAttributeValue("behindDoc", over || wrap == "BEHIND_TEXT" ? 1 : 0); drawing.SetAttributeValue("locked", 0); drawing.SetAttributeValue("layoutInCell", 1); drawing.SetAttributeValue("allowOverlap", over || Attr(position, "allowOverlap") == "1" ? 1 : 0);
            drawing.Add(new XElement(Wp + "simplePos", new XAttribute("x", 0), new XAttribute("y", 0)));
            var hRel = Attr(position, "horzRelTo") switch { "PAPER" => "page", "PAGE" => "margin", _ => "column" }; var vRel = Attr(position, "vertRelTo") switch { "PAPER" => "page", "PAGE" => "margin", _ => "paragraph" };
            var hAlign = Attr(position, "horzAlign") switch { "CENTER" => "center", "RIGHT" => "right", "INSIDE" => "inside", "OUTSIDE" => "outside", _ => null }; var vAlign = Attr(position, "vertAlign") switch { "CENTER" => "center", "BOTTOM" => "bottom", "INSIDE" => "inside", "OUTSIDE" => "outside", _ => null };
            long Offset(string attr) { var value = Number(position, attr); if (value > int.MaxValue && value <= uint.MaxValue) value -= 4294967296; return Math.Clamp(Emu(value), int.MinValue, int.MaxValue); }
            var horizontal = new XElement(Wp + "positionH", new XAttribute("relativeFrom", over ? "column" : hRel)); horizontal.Add(over ? new XElement(Wp + "align", (string?)paragraph.Element(W + "jc")?.Attribute(W + "val") is "left" or "right" ? (string)paragraph.Element(W + "jc")!.Attribute(W + "val")! : "center") : hAlign is not null ? new XElement(Wp + "align", hAlign) : new XElement(Wp + "posOffset", Offset("horzOffset")));
            var vertical = new XElement(Wp + "positionV", new XAttribute("relativeFrom", over ? "paragraph" : vRel));
            if (over && context.Cell is { } cell) { var line = ReadAttribute(paragraph.Element(W + "spacing"), "line"); var offset = cell.Vertical == "top" ? 0 : cell.Vertical == "bottom" ? line - Twips(heightHwp) : (line - Twips(heightHwp)) / 2d; vertical.Add(new XElement(Wp + "posOffset", Math.Clamp(Round(offset * 635), int.MinValue, int.MaxValue))); }
            else vertical.Add(vAlign is not null ? new XElement(Wp + "align", vAlign) : new XElement(Wp + "posOffset", Offset("vertOffset"))); drawing.Add(horizontal, vertical);
        }
        drawing.Add(new XElement(Wp + "extent", new XAttribute("cx", width), new XAttribute("cy", height)), new XElement(Wp + "effectExtent", new XAttribute("l", 0), new XAttribute("t", 0), new XAttribute("r", 0), new XAttribute("b", 0)));
        if (floating || over)
        {
            var wrap = over ? "IN_FRONT_OF_TEXT" : Attr(source, "textWrap", "TOP_AND_BOTTOM");
            drawing.Add(wrap is "BEHIND_TEXT" or "IN_FRONT_OF_TEXT" ? new XElement(Wp + "wrapNone") : wrap == "TOP_AND_BOTTOM" ? new XElement(Wp + "wrapTopAndBottom") : new XElement(Wp + "wrapSquare", new XAttribute("wrapText", "bothSides")));
        }
        drawing.Add(new XElement(Wp + "docPr", new XAttribute("id", context.PictureId), new XAttribute("name", "Hangul image " + context.PictureId)), new XElement(Wp + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noChangeAspect", 1))),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName), new XElement(Pic + "pic",
                new XElement(Pic + "nvPicPr", new XElement(Pic + "cNvPr", new XAttribute("id", 0), new XAttribute("name", "Picture")), new XElement(Pic + "cNvPicPr")),
                new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", relationship)), new XElement(A + "stretch", new XElement(A + "fillRect"))),
                new XElement(Pic + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")))))));
        return new XElement(W + "r", new XElement(W + "drawing", drawing));
    }
    private static Picture? ReadPicture(string id, Context context)
    {
        context.Step(); var source = context.Input.Binary(id); if (source is null || source.Value.Bytes.Length == 0) { context.Drop("missing embedded image"); return null; }
        var bytes = source.Value.Bytes; if (bytes.Length > 32 * 1024 * 1024) { context.Drop("image exceeding 32 MiB"); return null; }
        string? extension = bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47 }) ? "png" : bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff }) ? "jpg" : bytes.AsSpan().StartsWith("GIF"u8) ? "gif" : bytes.AsSpan().StartsWith("BM"u8) ? "bmp" : null;
        if (extension is null) { context.Drop("unsupported vector or unknown image format"); return null; }
        try
        {
            using var encoded = new SKMemoryStream(bytes); using var codec = SKCodec.Create(encoded); if (codec is null || codec.Info.Width is < 1 or > 16384 || codec.Info.Height is < 1 or > 16384 || (long)codec.Info.Width * codec.Info.Height > 32000000) { context.Drop("invalid or oversized image dimensions"); return null; }
            var width = codec.Info.Width; var height = codec.Info.Height;
            if (extension == "bmp") { using var bitmap = SKBitmap.Decode(codec); if (bitmap is null) { context.Drop("invalid bitmap"); return null; } using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100); bytes = png.ToArray(); extension = "png"; }
            var mime = extension switch { "jpg" => "image/jpeg", "gif" => "image/gif", _ => "image/png" }; var stem = "hwp" + (context.Pictures.Count + 1); var part = "word/media/" + stem + "." + extension;
            context.Output.SetBytes(part, bytes); context.Output.AddContentType(part, mime); context.Output.AddRelationship("word/document.xml", "rIdHwpImage" + stem, Rel + "image", "media/" + stem + "." + extension); return new(part, mime, width, height);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { context.Drop("unreadable image"); return null; }
    }
}
