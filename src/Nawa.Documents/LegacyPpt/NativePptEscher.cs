// C# adaptation of GenOffice ppt2pptx/escher.ts and patterns.ts (Apache-2.0).
using System.IO.Compression;
using System.Numerics;

namespace Nawa.Documents;

public static partial class NativePptImporter
{
    private static Rect Rect32(byte[] bytes, int at) => new(I32(bytes, at), I32(bytes, at + 4), I32(bytes, at + 8), I32(bytes, at + 12));
    private static Rect? ClientAnchor(byte[] bytes, Rec r) => r.Length >= 16 ? new Rect(I32(bytes, r.Offset + 4), I32(bytes, r.Offset), I32(bytes, r.Offset + 8), I32(bytes, r.Offset + 12))
        : r.Length >= 8 ? new Rect(I16(bytes, r.Offset + 2), I16(bytes, r.Offset), I16(bytes, r.Offset + 4), I16(bytes, r.Offset + 6)) : null;
    private static void ReadOptions(Context doc, Rec r, EscherShape shape)
    {
        var bytes = doc.Bytes; var atComplex = r.Offset + r.Instance * 6; var pending = new List<(int Id, uint Length)>();
        for (var i = 0; i < r.Instance && r.Offset + i * 6 + 6 <= r.End; i++)
        {
            doc.Step(); var at = r.Offset + i * 6; var head = U16(bytes, at); var value = U32(bytes, at + 2); var id = head & 0x3fff;
            if ((head & 0x8000) != 0) pending.Add((id, value)); else shape.Props[id] = value;
        }
        foreach (var (id, size) in pending)
        {
            var take = (long)size;
            if (atComplex + 6L <= r.End)
            {
                var count = U16(bytes, atComplex); var element = U16(bytes, atComplex + 4); var unit = element == 0xfff0 ? 4 : element;
                if (unit > 0 && (long)count * unit == take && atComplex + take + 6 <= r.End) take += 6;
            }
            if (take > 64 * 1024 * 1024 || atComplex + take > r.End) { doc.Warn("A damaged OfficeArt complex property was omitted."); break; }
            shape.Complex[id] = bytes.AsSpan(atComplex, (int)take).ToArray(); atComplex += (int)take;
        }
    }
    private static EscherShape ReadShape(Context doc, Rec r)
    {
        var shape = new EscherShape(); var bytes = doc.Bytes;
        foreach (var item in Records(bytes, r.Offset, r.End, true))
        {
            doc.Step(); switch (item.Type)
            {
                case 0xf00a when item.Length >= 8: shape.Id = U32(bytes, item.Offset); shape.Flags = U32(bytes, item.Offset + 4); shape.Type = item.Instance; break;
                case 0xf009 when item.Length >= 16: shape.GroupBounds = Rect32(bytes, item.Offset); break;
                case 0xf00f when item.Length >= 16: shape.ChildAnchor = Rect32(bytes, item.Offset); break;
                case 0xf010: shape.Anchor = ClientAnchor(bytes, item); break;
                case 0xf00b or 0xf121 or 0xf122: ReadOptions(doc, item, shape); break;
                case 0xf00d: shape.TextBox = item; break;
                case 0xf011: shape.ClientData = item; break;
            }
        }
        return shape;
    }
    private static List<EscherShape> ReadGroup(Context doc, Rec r, int depth = 0)
    {
        var shapes = new List<EscherShape>(); if (depth >= MaximumDepth) throw Limit("A legacy drawing exceeds 64 group levels.");
        foreach (var child in Records(doc.Bytes, r.Offset, r.End, true))
        {
            doc.Step(); if (shapes.Count >= MaximumShapes) throw Limit("A legacy drawing has more than 20,000 shapes.");
            if (child.Type == 0xf004) shapes.Add(ReadShape(doc, child));
            else if (child.Type == 0xf003)
            {
                var members = ReadGroup(doc, child, depth + 1); if (members.Count == 0) continue;
                var own = members[0]; own.Children = members.Skip(1).ToList(); shapes.Add(own);
            }
        }
        return shapes;
    }
    private static List<EscherShape> ReadDrawing(Context doc, Rec drawing)
    {
        var shapes = new List<EscherShape>();
        foreach (var child in Records(doc.Bytes, drawing.Offset, drawing.End, true))
        {
            doc.Step(); if (child.Type == 0xf004) shapes.Add(ReadShape(doc, child));
            else if (child.Type == 0xf003) foreach (var shape in ReadGroup(doc, child)) { if ((shape.Flags & 4) != 0) shapes.AddRange(shape.Children); else shapes.Add(shape); }
        }
        if (shapes.Count > MaximumShapes) throw Limit("A legacy drawing has more than 20,000 shapes."); return shapes;
    }
    private sealed class PictureStore
    {
        private readonly Context doc; private readonly byte[]? pictures; private readonly List<(byte[] Bytes, int Offset)> slots = [];
        private readonly Dictionary<uint, Media?> cache = [];
        public PictureStore(Context context, byte[]? stream, Rec? drawingGroup)
        {
            doc = context; pictures = stream;
            if (drawingGroup is { } group)
                foreach (var child in Records(doc.Bytes, group.Offset, group.End, true).Where(item => item.Type == 0xf001))
                    foreach (var entry in Records(doc.Bytes, child.Offset, child.End, true))
                    {
                        doc.Step(); if (slots.Count >= 20000) throw Limit("The legacy picture directory is too large.");
                        if (entry.Type != 0xf007 || entry.Length < 36) { slots.Add(([], -1)); continue; }
                        var offset = U32(doc.Bytes, entry.Offset + 28); var embedded = entry.Offset + 36 + doc.Bytes[entry.Offset + 33];
                        if (offset == uint.MaxValue && embedded + 8 <= entry.End) slots.Add((doc.Bytes, embedded));
                        else slots.Add((pictures ?? [], offset > int.MaxValue ? -1 : (int)offset));
                    }
            if (slots.Count == 0 && pictures is not null)
            {
                var at = 0; while (IsBlip(pictures, at))
                {
                    doc.Step(); if (slots.Count >= 20000) throw Limit("The legacy picture directory is too large."); slots.Add((pictures, at));
                    var length = U32(pictures, at + 4); if (length > pictures.Length - at - 8) break; at += 8 + (int)length;
                }
            }
        }
        public Media? Get(uint index)
        {
            if (cache.TryGetValue(index, out var media)) return media;
            if (index == 0 || index > slots.Count) return null;
            var (bytes, offset) = slots[(int)index - 1]; media = ReadBlip(doc, bytes, offset); cache[index] = media;
            if (media is null) doc.Warn("One or more legacy picture blips could not be decoded and were omitted."); return media;
        }
    }
    private static bool IsBlip(byte[] bytes, int at) => at >= 0 && at + 8L <= bytes.Length && (U16(bytes, at) & 15) == 0 && U16(bytes, at + 2) is 0xf01a or 0xf01b or 0xf01c or 0xf01d or 0xf01e or 0xf01f or 0xf029 or 0xf02a;
    private static Media? ReadBlip(Context doc, byte[] bytes, int at)
    {
        if (!IsBlip(bytes, at)) return null; var type = U16(bytes, at + 2); var length = U32(bytes, at + 4); if (length > bytes.Length - at - 8) return null;
        var instance = U16(bytes, at) >> 4; var end = at + 8 + (int)length;
        var (mime, ext, meta, two) = type switch
        {
            0xf01a => ("image/x-emf", "emf", true, instance == 0x3d5), 0xf01b => ("image/x-wmf", "wmf", true, instance == 0x217),
            0xf01d or 0xf02a => ("image/jpeg", "jpeg", false, instance is 0x46b or 0x6e3), 0xf01e => ("image/png", "png", false, instance == 0x6e1),
            0xf01f => ("image/bmp", "bmp", false, instance == 0x7a9), 0xf029 => ("image/tiff", "tiff", false, instance == 0x6e5), _ => ("", "", false, false)
        };
        if (mime.Length == 0) return null; var start = at + 8 + (two ? 32 : 16); byte[] payload;
        if (meta)
        {
            if (start + 34 > end) return null; var saved = U32(bytes, start + 28); var compression = bytes[start + 32]; start += 34;
            if (saved > end - start) return null;
            if (compression == 0)
            {
                try { using var input = new MemoryStream(bytes, start, (int)saved, false); using var inflater = new ZLibStream(input, CompressionMode.Decompress); payload = BoundedInflate(inflater, 32 * 1024 * 1024, doc.Token); }
                catch (InvalidDataException) { doc.Warn("A compressed legacy metafile was invalid and was omitted."); return null; }
            }
            else if (compression == 0xfe) payload = bytes.AsSpan(start, (int)saved).ToArray(); else return null;
        }
        else
        {
            start++; if (start >= end) return null; payload = bytes.AsSpan(start, end - start).ToArray();
            if (mime == "image/bmp") { payload = DibToBmp(payload) ?? []; if (payload.Length == 0) return null; }
        }
        if (payload.Length == 0) return null; doc.ExpandedMedia += payload.Length;
        if (doc.ExpandedMedia > 128 * 1024 * 1024) throw Limit("Decoded legacy picture data exceeds 128 MiB."); return new(mime, ext, payload);
    }
    private static byte[] BoundedInflate(Stream input, int limit, CancellationToken ct)
    {
        using var result = new MemoryStream(); var buffer = new byte[65536]; int read;
        while ((read = input.Read(buffer)) != 0) { ct.ThrowIfCancellationRequested(); if (result.Length + read > limit) throw Limit("A compressed legacy object exceeds its expanded limit."); result.Write(buffer, 0, read); } return result.ToArray();
    }
    private static byte[]? DibToBmp(byte[] dib)
    {
        if (dib.Length < 40) return null; var header = U32(dib, 0); var bits = U16(dib, 14); var compression = U32(dib, 16); var used = U32(dib, 32);
        if (header < 40 || header > dib.Length || bits is not (1 or 4 or 8 or 16 or 24 or 32)) return null;
        var colors = bits <= 8 ? (used == 0 ? 1u << bits : used) * 4L : 0;
        if (compression == 3 && header == 40) colors += 12; var pixelOffset = 14L + header + colors;
        if (pixelOffset > dib.Length + 14L) return null;
        var result = new byte[dib.Length + 14]; result[0] = 0x42; result[1] = 0x4d;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), (uint)result.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(10), (uint)pixelOffset); dib.CopyTo(result, 14); return result;
    }
    private static bool? Bool(Dictionary<int, uint> props, int id, uint bit) => props.TryGetValue(id, out var value) && (value & (bit << 16)) != 0 ? (value & bit) != 0 : null;
    private static string? Color(uint value, string[] scheme, Dictionary<int, uint>? props = null, int depth = 0)
    {
        var flags = value >> 24; var index = (int)(value & 255); if ((flags & 8) != 0) return scheme[index % scheme.Length];
        if ((flags & 16) != 0)
        {
            if (depth > 2) return null; uint? source; int slot;
            switch (index)
            {
                case 0xf0 or 0xf7 or 0xf4: source = Property(props, 0x181); slot = 4; break;
                case 0xf5: source = Property(props, 0x183); slot = 4; break;
                case 0xf2 or 0xf6: source = Property(props, 0x1c0); slot = 1; break;
                case 0xf1: source = Property(props, 0x1c0) ?? Property(props, 0x181); slot = 4; break;
                case 0xf3: source = null; slot = 2; break; default: return null;
            }
            var color = source is { } raw ? Color(raw, scheme, props, depth + 1) : scheme[slot];
            if (color is null) return null; var modifier = (value >> 8) & 255; var param = (value >> 16) & 255;
            if (modifier is < 1 or > 5) return color;
            return string.Concat(new[] { 0, 2, 4 }.Select(i => { var c = System.Convert.ToInt32(color.Substring(i, 2), 16); var n = modifier switch { 1 => c * param / 255d, 2 => 255 - (255 - c) * param / 255d, 3 => c + param, 4 => c - (double)param, _ => param - (double)c }; return Math.Clamp(Round(n), 0, 255).ToString("X2"); }));
        }
        if ((flags & 1) != 0) return null; return $"{value & 255:X2}{value >> 8 & 255:X2}{value >> 16 & 255:X2}";
    }
    private static string? IndexedColor(uint value, string[] scheme) => value >> 24 == 0xfe ? Color(value & 0xffffff, scheme) : value >> 24 == 0xff ? null : scheme[(int)(value >> 24) % scheme.Length];
    private static uint? Property(Dictionary<int, uint>? values, int key) => values?.TryGetValue(key, out var value) == true ? value : null;
    private static (int Count, int Size, byte[] Bytes)? ReadArray(byte[] bytes)
    {
        if (bytes.Length < 6) return null; var count = U16(bytes, 0); var size = U16(bytes, 4); if (size == 0xfff0) size = 4;
        return size == 0 || (long)count * size > bytes.Length - 6 ? null : (count, size, bytes.AsSpan(6).ToArray());
    }
    private static CustomPath? Freeform(EscherShape shape)
    {
        if (!shape.Complex.TryGetValue(0x145, out var raw) || ReadArray(raw) is not { } v || v.Count == 0 || v.Size < 4) return null;
        var points = new List<(double, double)>();
        for (var i = 0; i < v.Count; i++) { var at = i * v.Size; points.Add(v.Size >= 8 ? (I32(v.Bytes, at), I32(v.Bytes, at + 4)) : (I16(v.Bytes, at), I16(v.Bytes, at + 2))); }
        var width = shape.Props.GetValueOrDefault(0x142, 21600u); var height = shape.Props.GetValueOrDefault(0x143, 21600u);
        var commands = new List<PathCommand>(); var segment = shape.Complex.TryGetValue(0x146, out var bytes) ? ReadArray(bytes) : null;
        if (segment is not { } s || s.Size < 2) { commands.Add(new("move", [points[0]])); commands.Add(new("line", points.Skip(1).ToList())); commands.Add(new("close", [])); }
        else
        {
            var cursor = 0; var open = false;
            for (var i = 0; i < s.Count; i++)
            {
                var word = U16(s.Bytes, i * s.Size); var kind = word >> 13; var count = word & 0x1fff; if (kind == 4) break;
                if (kind == 2) { if (cursor < points.Count) { commands.Add(new("move", [points[cursor++]])); open = true; } continue; }
                if (kind == 3) { if (open) commands.Add(new("close", [])); open = false; continue; }
                if (kind is not (0 or 1)) continue; var take = Math.Min(count * (kind == 1 ? 3 : 1), points.Count - cursor); if (take <= 0) continue;
                if (!open) { commands.Add(new("move", [points[Math.Max(0, cursor - 1)]])); open = true; }
                commands.Add(new(kind == 1 ? "curve" : "line", points.Skip(cursor).Take(take).ToList())); cursor += take;
            }
        }
        return commands.Count == 0 ? null : new(width == 0 ? 21600 : width, height == 0 ? 21600 : height, commands);
    }
    private static (string Preset, string? Foreground, string? Background)? Pattern(Media? media, bool usePalette)
    {
        if (media is not { Mime: "image/bmp" } || media.Bytes.Length < 62) return null; var b = media.Bytes;
        var h = I32(b, 22); if (I32(b, 18) != 8 || h is not (8 or -8) || U16(b, 28) != 1) return null;
        var offset = U32(b, 10); if (offset + 32L > b.Length) return null; var invert = b[58] == 0 && b[59] == 0 && b[60] == 0;
        var rows = Enumerable.Range(0, 8).Select(y => { var value = b[(int)offset + (h > 0 ? 7 - y : y) * 4]; return invert ? (byte)~value : value; }).ToArray();
        string? preset = null;
        foreach (var (name, mask) in PatternMasks)
        {
            var match = false;
            for (var dy = 0; dy < 8 && !match; dy++) for (var dx = 0; dx < 8 && !match; dx++) match = Enumerable.Range(0, 8).All(y => (byte)((mask[(y + dy) % 8] << dx) | (mask[(y + dy) % 8] >> (8 - dx))) == rows[y]);
            if (match) { preset = name; break; }
        }
        preset ??= PatternMasks.Where(pair => pair.Key.StartsWith("pct", StringComparison.Ordinal)).MinBy(pair => Math.Abs(pair.Value.Sum(n => BitOperations.PopCount(n)) - rows.Sum(n => BitOperations.PopCount(n)))).Key;
        string Entry(int at) => $"{b[at + 2]:X2}{b[at + 1]:X2}{b[at]:X2}";
        return (preset, usePalette ? Entry(invert ? 54 : 58) : null, usePalette ? Entry(invert ? 58 : 54) : null);
    }
}
