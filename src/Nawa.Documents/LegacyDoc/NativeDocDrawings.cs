// Native GenOffice doc2docx OfficeArt floating picture/text-box port. Apache-2.0.
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativeDocImporter
{
    private readonly record struct ShapeRect(double Left, double Top, double Right, double Bottom)
    { public double Width => Right - Left; public double Height => Bottom - Top; }
    private sealed class DrawingShape
    {
        public uint Id, Flags; public int Type;
        public Dictionary<int, uint> Properties = [];
        public ShapeRect? GroupBounds, ChildBounds;
        public List<DrawingShape> Children = [];
    }
    private sealed record TextBoxStory(int Index, uint ShapeId, int Start, int End);
    private sealed record Drawing(DrawingShape Shape, ShapeRect Bounds, string Horizontal, string Vertical, string Wrap, bool Behind, Media? Media, TextBoxStory? Text);
    private sealed partial class Reader
    {
        private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
        private readonly Dictionary<int, List<Drawing>> floating = [];
        private readonly List<(byte[] Source, int Offset)> blips = [];
        private readonly Dictionary<uint, Media?> blipCache = [];
        private readonly HashSet<(int, uint)> claimedTextBoxes = [];
        private int drawingNesting;
        private static int[] ShapeCrop(Dictionary<int, uint> properties)
        {
            int Fraction(int id) { var value = unchecked((int)properties.GetValueOrDefault(id)); return value is > -65536 and < 65536 ? (int)Math.Round(value * 100000d / 65536) : 0; }
            var crop = new[] { Fraction(0x102), Fraction(0x100), Fraction(0x103), Fraction(0x101) };
            return crop[0] + crop[2] >= 100000 || crop[1] + crop[3] >= 100000 ? new int[4] : crop;
        }
        private static ShapeRect Rect(byte[] bytes, int at) => new(I32(bytes, at), I32(bytes, at + 4), I32(bytes, at + 8), I32(bytes, at + 12));
        private DrawingShape Shape(byte[] bytes, ArtRecord record)
        {
            var shape = new DrawingShape();
            foreach (var child in ArtRecords(bytes, record.Offset, record.End))
            {
                if (child.Type == 0xf00a && child.Length >= 8) { shape.Id = U32(bytes, child.Offset); shape.Flags = U32(bytes, child.Offset + 4); shape.Type = child.Instance; }
                else if (child.Type == 0xf009 && child.Length >= 16) shape.GroupBounds = Rect(bytes, child.Offset);
                else if (child.Type == 0xf00f && child.Length >= 16) shape.ChildBounds = Rect(bytes, child.Offset);
                else if (child.Type is 0xf00b or 0xf121 or 0xf122)
                {
                    if (child.Instance * 6 > child.Length) throw Corrupt("An OfficeArt shape property directory is truncated.");
                    for (var i = 0; i < child.Instance; i++) { var at = child.Offset + i * 6; var id = U16(bytes, at); if ((id & 0x8000) != 0) continue; shape.Properties[id & 0x3fff] = U32(bytes, at + 2); }
                }
            }
            return shape;
        }
        private List<DrawingShape> Shapes(ArtRecord container, int depth)
        {
            if (depth > 64) throw Limit("OfficeArt groups exceed 64 levels."); var output = new List<DrawingShape>();
            foreach (var child in ArtRecords(table, container.Offset, container.End))
            {
                if (child.Type == 0xf004) output.Add(Shape(table, child));
                else if (child.Type == 0xf003)
                {
                    var nested = Shapes(child, depth + 1); if (nested.Count == 0) continue;
                    if ((nested[0].Flags & 1) != 0) { var group = nested[0]; group.Children.AddRange(nested.Skip(1)); output.Add(group); } else output.AddRange(nested);
                }
            }
            return output;
        }
        private void ReadDrawings()
        {
            var pair = TablePair(50); if (pair.Length == 0) { if (fib.Stories[5] + fib.Stories[6] > 0) Warn("Legacy text-box stories have no drawing positions; their source is preserved."); return; }
            var end = pair.Offset + pair.Length; var dgg = RecordAt(table, pair.Offset, end); if (dgg is null || dgg.Value.Type != 0xf000) { Warn("Legacy drawing data has no OfficeArt group container."); return; }
            foreach (var container in ArtRecords(table, dgg.Value.Offset, dgg.Value.End)) if (container.Type == 0xf001)
            {
                foreach (var record in ArtRecords(table, container.Offset, container.End))
                {
                    if (record.Type == 0xf007 && record.Length >= 36)
                    {
                        var embedded = record.Offset + 36 + table[record.Offset + 33];
                        if (RecordAt(table, embedded, record.End) is { } image && IsBlip(image.Type)) blips.Add((table, embedded));
                        else blips.Add((word, Int(U32(table, record.Offset + 28), "blip address")));
                    }
                    else if (IsBlip(record.Type)) blips.Add((table, record.Offset - 8));
                    else if (record.Type == 0xf007) blips.Add(([], -1));
                    if (blips.Count > 20_000) throw Limit("The Word file has too many OfficeArt media entries.");
                }
            }
            var byStory = new Dictionary<int, List<DrawingShape>>(); var at = dgg.Value.End;
            while (at + 9 <= end)
            {
                var label = table[at]; var group = RecordAt(table, at + 1, end); if (group is null || group.Value.Type != 0xf002) break; byStory[label] = Shapes(group.Value, 0); at = group.Value.End;
            }
            foreach (var (story, anchorIndex, textIndex, textStory) in new[] { (0, 40, 56, 5), (1, 41, 58, 6) })
            {
                var anchors = Bytes(anchorIndex); var textBoxes = ReadTextBoxes(textIndex, textStory); if (anchors.Length == 0) { if (textBoxes.Count > 0) Warn("A text-box story has no body/header anchor and could not be placed."); continue; }
                if (anchors.Length < 4 || (anchors.Length - 4) % 30 != 0) throw Corrupt("The Word drawing anchor table is malformed."); var count = (anchors.Length - 4) / 30; if (count > 20_000) throw Limit("The document has too many drawing anchors.");
                var byId = new Dictionary<uint, DrawingShape>();
                void Index(IEnumerable<DrawingShape> source) { foreach (var shape in source) { byId[shape.Id] = shape; Index(shape.Children); } }
                Index(byStory.GetValueOrDefault(story) ?? []);
                for (var i = 0; i < count; i++)
                {
                    Step(); var cp = Int(U32(anchors, i * 4), "shape anchor CP") + (story == 1 ? fib.Start(2) : 0); var start = (count + 1) * 4 + i * 26; var id = U32(anchors, start); var flags = U16(anchors, start + 20);
                    if (cp < 0 || cp >= text.Length) throw Corrupt("A drawing anchor points beyond the text story.");
                    if (!byId.TryGetValue(id, out var shape)) { Warn("An OfficeArt anchor references a missing shape."); continue; }
                    var rectangle = Rect(anchors, start + 4);
                    if (new[] { rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom }.Any(x => Math.Abs(x) > 10_000_000)) throw Limit("An OfficeArt shape exceeds the supported coordinate range.");
                    var h = (int)shape.Properties.GetValueOrDefault(0x390, (uint)((flags >> 1) & 3)); var v = (int)shape.Properties.GetValueOrDefault(0x392, (uint)((flags >> 3) & 3)); var wrap = (flags >> 5) & 15;
                    foreach (var leaf in Leaves(shape, rectangle, 0))
                    {
                        if (leaf.Bounds.Width <= 0 || leaf.Bounds.Height <= 0) { Warn("A legacy shape with no visible size was omitted."); continue; }
                        var pib = leaf.Shape.Properties.GetValueOrDefault(0x104); var media = pib > 0 ? Blip(pib) : null;
                        var own = textBoxes.FirstOrDefault(x => x.ShapeId == leaf.Shape.Id); var textBox = own ?? textBoxes.FirstOrDefault(x => x.Index == (int)(leaf.Shape.Properties.GetValueOrDefault(0x80) >> 16) - 1);
                        if (textBox is not null)
                        {
                            if (own is null && byId.ContainsKey(textBox.ShapeId) || !claimedTextBoxes.Add((story, textBox.ShapeId))) { Warn("Linked text-box content is retained in its first box; its continuation box has no duplicate text."); textBox = textBox with { End = textBox.Start }; }
                        }
                        if (media is null && pib > 0) Warn("A floating picture refers to unavailable image data; a native shape placeholder retains its geometry.");
                        if (!floating.TryGetValue(cp, out var list)) floating[cp] = list = [];
                        list.Add(new(leaf.Shape, leaf.Bounds, h switch { 0 => "margin", 1 => "page", 3 => "character", _ => "column" }, v switch { 0 => "margin", 1 => "page", 3 => "line", _ => "paragraph" }, story == 1 ? "none" : wrap switch { 1 => "topAndBottom", 3 => "none", 4 => "tight", 5 => "through", _ => "square" }, (flags & 0x4000) != 0, media, textBox));
                    }
                }
                if (textBoxes.Any(x => !claimedTextBoxes.Contains((story, x.ShapeId)))) Warn("A legacy text-box story has no matching shape; its text remains in the original source.");
            }
        }
        private List<TextBoxStory> ReadTextBoxes(int index, int story)
        {
            var source = Bytes(index); if (source.Length == 0) return [];
            if (source.Length < 4 || (source.Length - 4) % 26 != 0) throw Corrupt("The text-box story directory is malformed."); var count = (source.Length - 4) / 26; var output = new List<TextBoxStory>();
            if (count > 20_000) throw Limit("The Word file has too many text boxes.");
            for (var i = 0; i < count; i++)
            {
                var at = (count + 1) * 4 + i * 22; var reusable = U16(source, at + 8) != 0; var id = U32(source, at + 14); if (reusable || id == 0) continue;
                var start = Int(U32(source, i * 4), "text-box CP"); var end = Int(U32(source, (i + 1) * 4), "text-box CP"); if (start > end || end > fib.Stories[story]) throw Corrupt("A text box extends beyond its story.");
                start += fib.Start(story); end += fib.Start(story); if (end > start && text[end - 1] == '\r') end--; output.Add(new(i, id, start, end));
            }
            return output;
        }
        private IEnumerable<(DrawingShape Shape, ShapeRect Bounds)> Leaves(DrawingShape shape, ShapeRect bounds, int depth)
        {
            if (depth > 64) throw Limit("OfficeArt groups exceed 64 levels."); if ((shape.Flags & 8) != 0) yield break;
            if ((shape.Flags & 1) == 0) { yield return (shape, bounds); yield break; }
            if (shape.GroupBounds is not { Width: > 0, Height: > 0 } inner) { Warn("An OfficeArt group has no coordinate frame; its child shapes could not be placed."); yield break; }
            foreach (var child in shape.Children)
            {
                if (child.ChildBounds is not { } c) continue;
                var target = new ShapeRect(bounds.Left + (c.Left - inner.Left) * bounds.Width / inner.Width, bounds.Top + (c.Top - inner.Top) * bounds.Height / inner.Height, bounds.Left + (c.Right - inner.Left) * bounds.Width / inner.Width, bounds.Top + (c.Bottom - inner.Top) * bounds.Height / inner.Height);
                foreach (var leaf in Leaves(child, target, depth + 1)) yield return leaf;
            }
        }
        private Media? Blip(uint index)
        {
            if (blipCache.TryGetValue(index, out var existing)) return existing;
            if (index == 0 || index > blips.Count) return blipCache[index] = null; var source = blips[(int)index - 1];
            return blipCache[index] = RecordAt(source.Source, source.Offset, source.Source.Length) is { } record ? ReadBlip(source.Source, record) : null;
        }
        private static bool DrawingBool(Dictionary<int, uint> props, int property, uint bit, bool fallback)
        { var value = props.GetValueOrDefault(property); return (value & (bit << 16)) == 0 ? fallback : (value & bit) != 0; }
        private static string DrawingColor(uint raw, string fallback) => (raw & 0x19000000) != 0 ? fallback : $"{raw & 255:X2}{(raw >> 8) & 255:X2}{(raw >> 16) & 255:X2}";
        private XElement DrawingRun(Drawing drawing)
        {
            if (++drawingNesting > 32) throw Limit("Nested drawing stories exceed 32 levels.");
            try
            {
                var id = ++drawingSequence; var width = Math.Max(1, (long)Math.Round(drawing.Bounds.Width * 635)); var height = Math.Max(1, (long)Math.Round(drawing.Bounds.Height * 635));
                var props = drawing.Shape.Properties; XElement graphic;
                if (drawing.Media is not null) graphic = PictureGraphic(new(drawing.Media, (int)drawing.Bounds.Width, (int)drawing.Bounds.Height, ShapeCrop(props)), id, width, height);
                else
                {
                    var preset = drawing.Shape.Type switch { 2 => "roundRect", 3 => "ellipse", 4 => "diamond", 5 => "triangle", 6 => "rtTriangle", 7 => "parallelogram", 8 => "trapezoid", 9 => "hexagon", 10 => "octagon", 19 => "arc", 20 => "line", 13 => "rightArrow", _ => "rect" };
                    if (drawing.Shape.Type is not (0 or 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 13 or 19 or 20 or 202)) Warn("A legacy custom/autoshape uses a rectangular native outline; its text, position and ordinary fill are retained.");
                    var fill = DrawingBool(props, 0x1bf, 0x10, true) ? new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", DrawingColor(props.GetValueOrDefault(0x181, 0xffffffu), "FFFFFF")))) : new XElement(A + "noFill");
                    var line = new XElement(A + "ln", new XAttribute("w", props.GetValueOrDefault(0x1cb, 9525u)), DrawingBool(props, 0x1ff, 8, true) ? new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", DrawingColor(props.GetValueOrDefault(0x1c0), "000000")))) : new XElement(A + "noFill"));
                    var body = new XElement(Wps + "bodyPr", new XAttribute("lIns", props.GetValueOrDefault(0x81, 91440u)), new XAttribute("tIns", props.GetValueOrDefault(0x82, 45720u)), new XAttribute("rIns", props.GetValueOrDefault(0x83, 91440u)), new XAttribute("bIns", props.GetValueOrDefault(0x84, 45720u)), new XAttribute("anchor", (props.GetValueOrDefault(0x87) % 3) switch { 1 => "ctr", 2 => "b", _ => "t" }), new XAttribute("vert", props.GetValueOrDefault(0x88) switch { 2 => "vert270", 1 or 3 or 5 => "vert", _ => "horz" }), new XElement(A + (DrawingBool(props, 0xbf, 2, false) ? "spAutoFit" : "noAutofit")));
                    graphic = new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Wps.NamespaceName),
                        new XElement(Wps + "wsp", new XElement(Wps + "cNvSpPr", new XAttribute("txBox", "1")), new XElement(Wps + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", width), new XAttribute("cy", height))), new XElement(A + "prstGeom", new XAttribute("prst", preset), new XElement(A + "avLst")), fill, line),
                            new XElement(Wps + "txbx", E("txbxContent", drawing.Text is { } textBox ? BuildStory(textBox.Start, textBox.End) : [E("p")])), body)));
                }
                var transform = graphic.Descendants(A + "xfrm").FirstOrDefault(); if (transform is not null)
                {
                    if (props.TryGetValue(4, out var rotation)) transform.SetAttributeValue("rot", (long)Math.Round(unchecked((int)rotation) * 60000d / 65536));
                    if ((drawing.Shape.Flags & 64) != 0) transform.SetAttributeValue("flipH", "1"); if ((drawing.Shape.Flags & 128) != 0) transform.SetAttributeValue("flipV", "1");
                }
                var wrap = drawing.Wrap is "tight" or "through" ? new XElement(Wp + "wrapSquare", new XAttribute("wrapText", "bothSides")) : new XElement(Wp + ("wrap" + char.ToUpperInvariant(drawing.Wrap[0]) + drawing.Wrap[1..]), drawing.Wrap == "square" ? new XAttribute("wrapText", "bothSides") : null);
                if (drawing.Wrap is "tight" or "through") Warn("A legacy tight/through wrap contour uses its shape bounds; original text, position and media remain editable.");
                return E("r", E("drawing", new XElement(Wp + "anchor", new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 114300), new XAttribute("distR", 114300), new XAttribute("simplePos", "0"), new XAttribute("relativeHeight", id), new XAttribute("behindDoc", drawing.Behind ? "1" : "0"), new XAttribute("locked", "0"), new XAttribute("layoutInCell", "1"), new XAttribute("allowOverlap", "1"),
                    new XElement(Wp + "simplePos", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(Wp + "positionH", new XAttribute("relativeFrom", drawing.Horizontal), new XElement(Wp + "posOffset", (long)Math.Round(drawing.Bounds.Left * 635))),
                    new XElement(Wp + "positionV", new XAttribute("relativeFrom", drawing.Vertical), new XElement(Wp + "posOffset", (long)Math.Round(drawing.Bounds.Top * 635))), new XElement(Wp + "extent", new XAttribute("cx", width), new XAttribute("cy", height)), wrap,
                    new XElement(Wp + "docPr", new XAttribute("id", id), new XAttribute("name", "Imported drawing " + id)), graphic)));
            }
            finally { drawingNesting--; }
        }
    }
}
