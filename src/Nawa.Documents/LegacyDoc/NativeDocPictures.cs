// Native GenOffice doc2docx PICF/OfficeArt image decoding port. Apache-2.0.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeDocImporter
{
    private sealed record Media(byte[] Bytes, string Extension, string Type);
    private sealed record Picture(Media Media, int Width, int Height, int[] Crop);
    private readonly record struct ArtRecord(int Offset, int Length, int Version, int Instance, int Type) { public int End => Offset + Length; }
    private sealed partial class Reader
    {
        private readonly Dictionary<int, Picture> images = [];
        private readonly Dictionary<string, string> mediaParts = new(StringComparer.Ordinal);
        private long mediaBytes;
        private void ReadImages()
        {
            var cache = new Dictionary<int, Picture?>(); var fields = new List<bool>();
            for (var cp = 0; cp < text.Length; cp++)
            {
                if ((cp & 16383) == 0) ct.ThrowIfCancellationRequested();
                if (text[cp] == '\u0013') { if (fields.Count >= 64) throw Limit("Legacy fields exceed 64 nesting levels."); fields.Add(true); continue; }
                if (text[cp] == '\u0014') { if (fields.Count > 0) fields[^1] = false; continue; }
                if (text[cp] == '\u0015') { if (fields.Count > 0) fields.RemoveAt(fields.Count - 1); continue; }
                if (text[cp] != '\u0001' || fields.Contains(true)) continue;
                int? offset = null; var special = false;
                foreach (var s in Sprms(CharacterAt(cp)?.Sprms ?? [])) { if (s.Code == 0x6a03 && s.Data.Length >= 4) offset = I32(s.Data, 0); if (s.Code == 0x0855 && s.Data.Length > 0) special = s.Data[0] != 0; }
                if (!special || offset is null) { Warn("An inline object has no readable picture address; its original object remains in the source."); continue; }
                if (!cache.TryGetValue(offset.Value, out var picture)) cache[offset.Value] = picture = ReadPicture(offset.Value);
                if (picture is not null) images[cp] = picture;
            }
        }
        private Picture? ReadPicture(int offset)
        {
            Require(data, offset, 0x24, "PICF picture header"); var length = Int(U32(data, offset), "picture length"); var header = U16(data, offset + 4);
            if (header < 0x24 || length < header) throw Corrupt("An inline picture has an invalid PICF header."); Require(data, offset, length, "inline picture");
            if (length > 32 * 1024 * 1024) throw Limit("One embedded picture exceeds 32 MiB.");
            var end = offset + length; Media? media = null; int[] crop = new int[4]; var foundCrop = false;
            for (var at = offset + header; at + 8 <= end; at++)
            {
                if ((at & 16383) == 0) ct.ThrowIfCancellationRequested();
                if (at < offset + header + 512 && U16(data, at + 2) == 0xf004 && (U16(data, at) & 15) == 15 && RecordAt(data, at, end) is { } shapeRecord)
                { crop = ShapeCrop(Shape(data, shapeRecord).Properties); foundCrop = crop.Any(x => x != 0); }
                if ((U16(data, at) & 15) == 0 && IsBlip(U16(data, at + 2)) && RecordAt(data, at, end) is { } rec) { media = ReadBlip(data, rec); if (media is not null) break; }
            }
            media ??= SignatureImage(data.AsSpan(offset + header, length - header).ToArray());
            if (media is null) { Warn("An inline picture uses unsupported or damaged image data and could not be reconstructed."); return null; }
            var goalWidth = I16(data, offset + 0x1c); var goalHeight = I16(data, offset + 0x1e);
            if (!foundCrop && header >= 0x2c && goalWidth > 0 && goalHeight > 0)
            {
                int Fraction(int n, int size) => n > 0 && n < size ? (int)Math.Round(n * 100000d / size) : 0;
                crop = [Fraction(I16(data, offset + 0x24), goalWidth), Fraction(I16(data, offset + 0x26), goalHeight), Fraction(I16(data, offset + 0x28), goalWidth), Fraction(I16(data, offset + 0x2a), goalHeight)];
                if (crop[0] + crop[2] >= 100000 || crop[1] + crop[3] >= 100000) crop = new int[4];
            }
            var width = goalWidth > 0 ? (int)Math.Round(goalWidth * U16(data, offset + 0x20) / 1000d * (foundCrop ? 1 : (100000 - crop[0] - crop[2]) / 100000d)) : 0;
            var height = goalHeight > 0 ? (int)Math.Round(goalHeight * U16(data, offset + 0x22) / 1000d * (foundCrop ? 1 : (100000 - crop[1] - crop[3]) / 100000d)) : 0;
            if (width <= 0) width = Math.Max(11, Math.Max((int)I16(data, offset + 8), goalWidth)); if (height <= 0) height = Math.Max(11, Math.Max((int)I16(data, offset + 10), goalHeight));
            if (width > 1_000_000 || height > 1_000_000) throw Limit("An embedded picture declares an excessive display size."); return new(media, width, height, crop);
        }
        private static bool IsBlip(int type) => type is 0xf01a or 0xf01b or 0xf01c or 0xf01d or 0xf01e or 0xf01f or 0xf029 or 0xf02a;
        private static ArtRecord? RecordAt(byte[] source, int at, int end)
        {
            if (at < 0 || at + 8L > end || end > source.Length) return null; var length = U32(source, at + 4); if (length > end - at - 8) return null;
            var flags = U16(source, at); return new(at + 8, (int)length, flags & 15, flags >> 4, U16(source, at + 2));
        }
        private IEnumerable<ArtRecord> ArtRecords(byte[] source, int at, int end)
        {
            while (at + 8L <= end)
            {
                Step(); var record = RecordAt(source, at, end); if (record is null) { Warn("A truncated OfficeArt record was omitted."); yield break; }
                yield return record.Value; at = record.Value.End;
            }
        }
        private Media? ReadBlip(byte[] source, ArtRecord record)
        {
            var type = record.Type; if (type == 0xf01c) { Warn("A legacy PICT picture is preserved only in the original DOC because the native image engine cannot decode it."); return null; }
            var extension = type switch { 0xf01a => "emf", 0xf01b => "wmf", 0xf01d or 0xf02a => "jpeg", 0xf01e => "png", 0xf01f => "bmp", 0xf029 => "tiff", _ => null }; if (extension is null) return null;
            var two = type switch { 0xf01a => record.Instance == 0x3d5, 0xf01b => record.Instance == 0x217, 0xf01d or 0xf02a => record.Instance is 0x46b or 0x6e3, 0xf01e => record.Instance == 0x6e1, 0xf01f => record.Instance == 0x7a9, 0xf029 => record.Instance == 0x6e5, _ => false };
            var at = record.Offset + (two ? 32 : 16); byte[] bytes;
            if (type is 0xf01a or 0xf01b)
            {
                if (at + 34 > record.End) { Warn("A metafile image has a truncated header."); return null; }
                var expected = U32(source, at); var stored = U32(source, at + 28); var compression = source[at + 32]; at += 34;
                if (stored > record.End - at || expected > 32 * 1024 * 1024) throw Corrupt("A metafile image has invalid compressed/expanded bounds.");
                if (compression == 0)
                {
                    using var input = new MemoryStream(source, at, (int)stored, false); using var decoder = new ZLibStream(input, CompressionMode.Decompress); using var output = new MemoryStream(); var buffer = new byte[32768]; int n;
                    while ((n = decoder.Read(buffer)) > 0) { ct.ThrowIfCancellationRequested(); if (output.Length + n > 32 * 1024 * 1024) throw Limit("A compressed metafile exceeds 32 MiB."); output.Write(buffer, 0, n); }
                    bytes = output.ToArray(); if (expected != 0 && bytes.Length != expected) throw Corrupt("A metafile image does not match its declared expanded length.");
                }
                else if (compression == 0xfe) bytes = source.AsSpan(at, (int)stored).ToArray();
                else { Warn("A metafile uses an unknown compression method."); return null; }
            }
            else
            {
                at++; if (at >= record.End) return null; bytes = source.AsSpan(at, record.End - at).ToArray();
                if (extension == "bmp")
                {
                    if (bytes.Length < 40) return null; var header = U32(bytes, 0); var bits = U16(bytes, 14); var compression = U32(bytes, 16); var colors = U32(bytes, 32); var palette = bits <= 8 ? (colors == 0 ? 1u << bits : colors) * 4 : 0; if (compression == 3 && header == 40) palette += 12;
                    if (header > bytes.Length || palette > bytes.Length - header) throw Corrupt("A DIB color table extends beyond its image."); var bitmap = new byte[bytes.Length + 14]; bitmap[0] = 0x42; bitmap[1] = 0x4d; BinaryPrimitives.WriteUInt32LittleEndian(bitmap.AsSpan(2, 4), (uint)bitmap.Length); BinaryPrimitives.WriteUInt32LittleEndian(bitmap.AsSpan(10, 4), 14 + header + palette); bytes.CopyTo(bitmap, 14); bytes = bitmap;
                }
            }
            if (bytes.Length > 32 * 1024 * 1024) throw Limit("One embedded image exceeds 32 MiB.");
            return new(bytes, extension, extension is "emf" or "wmf" ? "image/x-" + extension : "image/" + extension);
        }
        private Media? SignatureImage(byte[] source)
        {
            var png = source.AsSpan().IndexOf(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            if (png >= 0)
            {
                for (var at = png + 8; at + 12 <= source.Length;)
                {
                    var length = BinaryPrimitives.ReadUInt32BigEndian(source.AsSpan(at, 4)); if (length > source.Length - at - 12) return null; var end = at + 12 + (int)length;
                    if (source.AsSpan(at + 4, 4).SequenceEqual("IEND"u8)) return new(source.AsSpan(png, end - png).ToArray(), "png", "image/png"); at = end;
                }
                return null;
            }
            var jpeg = source.AsSpan().IndexOf(new byte[] { 255, 216, 255 }); if (jpeg >= 0)
            { var end = source.AsSpan(jpeg + 3).IndexOf(new byte[] { 255, 217 }); if (end >= 0) return new(source.AsSpan(jpeg, end + 5).ToArray(), "jpeg", "image/jpeg"); }
            return null;
        }
        private string StoreMedia(Media media)
        {
            var hash = System.Convert.ToHexStringLower(SHA256.HashData(media.Bytes)); if (mediaParts.TryGetValue(hash, out var existing)) return existing;
            mediaBytes += media.Bytes.Length; if (mediaBytes > 64 * 1024 * 1024 || mediaParts.Count >= 10_000) throw Limit("Legacy document media exceeds its total size/count limit.");
            var part = $"word/media/legacy-{mediaParts.Count + 1}.{media.Extension}"; package.SetBytes(part, media.Bytes); package.AddContentType(part, media.Type); mediaParts[hash] = part;
            if (media.Extension is "wmf" or "emf") Warn("A legacy vector metafile is retained as editable document media; its preview depends on the native renderer's metafile support.");
            return part;
        }
        private XElement PictureGraphic(Picture picture, int id, long width, long height)
        {
            var part = StoreMedia(picture.Media); var rel = Relation("image", part["word/".Length..]);
            return new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName),
                new XElement(Pic + "pic", new XElement(Pic + "nvPicPr", new XElement(Pic + "cNvPr", new XAttribute("id", id), new XAttribute("name", "Imported picture " + id)), new XElement(Pic + "cNvPicPr")),
                    new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", rel)),
                        picture.Crop.Any(x => x != 0) ? new XElement(A + "srcRect", new XAttribute("l", picture.Crop[0]), new XAttribute("t", picture.Crop[1]), new XAttribute("r", picture.Crop[2]), new XAttribute("b", picture.Crop[3])) : null,
                        new XElement(A + "stretch", new XElement(A + "fillRect"))),
                    new XElement(Pic + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))))));
        }
        private XElement ImageRun(Picture picture)
        {
            var id = ++drawingSequence; var width = picture.Width * 635L; var height = picture.Height * 635L;
            return E("r", E("drawing", new XElement(Wp + "inline", new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 0), new XAttribute("distR", 0),
                new XElement(Wp + "extent", new XAttribute("cx", width), new XAttribute("cy", height)), new XElement(Wp + "docPr", new XAttribute("id", id), new XAttribute("name", "Imported picture " + id)), PictureGraphic(picture, id, width, height))));
        }
    }
}
