// C# adaptation of GenOffice ppt2pptx shape/fill/text resolution and metro.ts (Apache-2.0).
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Documents;

public static partial class NativePptImporter
{
    private sealed record GroupTransform(double Rotation, bool FlipH, bool FlipV, double CenterX, double CenterY);
    private static readonly HashSet<int> BooleanPropertyIds = [0xbf, 0x1bf, 0x1ff, 0x23f, 0x3bf, 0x33f];
    private static readonly HashSet<int> LineShapeTypes = [20, 32, 33, 34, 35, 36, 37, 38, 39, 40];
    private static readonly string?[] LineDashes = [null, "sysDash", "sysDot", "sysDashDot", "sysDashDotDot", "dot", "dash", "lgDash", "dashDot", "lgDashDot", "lgDashDotDot"];
    private static readonly string?[] LineCompounds = [null, "dbl", "thickThin", "thinThick", "tri"];
    private static Dictionary<int, uint> MergeProperties(Dictionary<int, uint> basis, Dictionary<int, uint> own)
    {
        var result = new Dictionary<int, uint>(basis);
        foreach (var (id, value) in own)
        {
            if (result.TryGetValue(id, out var inherited) && BooleanPropertyIds.Contains(id)) { var used = value >> 16; result[id] = (inherited & ~used & ~(used << 16)) | (value & used) | (used << 16); }
            else result[id] = value;
        }
        return result;
    }
    private static Rect StackedRect(ShapeContext ctx)
    {
        var height = Math.Max(380, Math.Floor((ctx.Doc.Height - 576) / 6)); var top = 288 + ctx.Stacked++ * height;
        ctx.Doc.Warn("Some legacy text lacked a usable anchor; it was placed in stacked editable text boxes."); return new(288, top, ctx.Doc.Width - 288, top + height);
    }
    private static Shape NewShape(Rect rect) => new() { X = Round(Math.Min(rect.Left, rect.Right) * EmuPerMaster), Y = Round(Math.Min(rect.Top, rect.Bottom) * EmuPerMaster), Width = Round(Math.Abs(rect.Width) * EmuPerMaster), Height = Round(Math.Abs(rect.Height) * EmuPerMaster) };
    private static bool Quarter(double value) => value is > 45 and < 135 or > 225 and < 315;
    private static double Rotation(EscherShape shape) => NormalizeDegrees(Fixed(shape.Props.GetValueOrDefault(4)));
    private static double NormalizeDegrees(double value) => (value % 360 + 360) % 360;
    private static Rect SwapSides(Rect r) => new(r.CenterX - Math.Abs(r.Height) / 2, r.CenterY - Math.Abs(r.Width) / 2, r.CenterX + Math.Abs(r.Height) / 2, r.CenterY + Math.Abs(r.Width) / 2);
    private static Rect? MapChild(Rect child, Rect bounds, Rect outer)
    {
        if (bounds.Width == 0 || bounds.Height == 0) return null; var x = outer.Width / bounds.Width; var y = outer.Height / bounds.Height;
        return new(outer.Left + (child.Left - bounds.Left) * x, outer.Top + (child.Top - bounds.Top) * y, outer.Left + (child.Right - bounds.Left) * x, outer.Top + (child.Bottom - bounds.Top) * y);
    }
    private static Rect TransformRect(Rect rect, GroupTransform transform)
    {
        var x = transform.FlipH ? 2 * transform.CenterX - rect.CenterX : rect.CenterX; var y = transform.FlipV ? 2 * transform.CenterY - rect.CenterY : rect.CenterY;
        var radians = transform.Rotation * Math.PI / 180; var dx = x - transform.CenterX; var dy = y - transform.CenterY;
        x = transform.CenterX + dx * Math.Cos(radians) - dy * Math.Sin(radians); y = transform.CenterY + dx * Math.Sin(radians) + dy * Math.Cos(radians);
        return new(x - Math.Abs(rect.Width) / 2, y - Math.Abs(rect.Height) / 2, x + Math.Abs(rect.Width) / 2, y + Math.Abs(rect.Height) / 2);
    }
    private static GroupTransform? Combined(GroupTransform? outer, GroupTransform? inner, Rect rect)
    {
        if (outer is null) return inner;
        if (inner is null) return outer with { CenterX = rect.CenterX, CenterY = rect.CenterY };
        return new(NormalizeDegrees(outer.Rotation + (outer.FlipH != outer.FlipV ? -inner.Rotation : inner.Rotation)), outer.FlipH != inner.FlipH, outer.FlipV != inner.FlipV, rect.CenterX, rect.CenterY);
    }
    private static void CollectShapes(ShapeContext ctx, EscherShape shape, Rect? rectangle, int depth, List<Shape> result, GroupTransform? inherited = null)
    {
        ctx.Doc.Step(); if (depth > 32) throw Limit("The legacy shape tree exceeds 32 nested transform groups."); if (result.Count >= MaximumShapes) throw Limit("A legacy slide exceeds 20,000 rendered shapes.");
        if ((shape.Flags & (8 | 0x400)) != 0 || Bool(shape.Props, 0x3bf, 2) == true) return;
        var own = rectangle ?? shape.Anchor;
        if ((shape.Flags & 1) != 0)
        {
            if (own is not { } box || shape.GroupBounds is not { } bounds) { ctx.Doc.Warn("A legacy group without usable bounds was omitted."); return; }
            var rotation = Rotation(shape); if (Quarter(rotation)) box = SwapSides(box); var h = (shape.Flags & 0x40) != 0; var v = (shape.Flags & 0x80) != 0;
            var group = rotation != 0 || h || v ? new GroupTransform(rotation, h, v, box.CenterX, box.CenterY) : null; var combined = Combined(inherited, group, box);
            foreach (var child in shape.Children)
            {
                if (child.ChildAnchor is not { } anchor || MapChild(anchor, bounds, box) is not { } mapped) { ctx.Doc.Warn("A legacy group member without a usable child anchor was omitted."); continue; }
                CollectShapes(ctx, child, combined is null ? mapped : TransformRect(mapped, combined), depth + 1, result, combined);
            }
            return;
        }
        var built = BuildShape(ctx, shape, own, inherited); if (built is not null) result.Add(built);
    }
    private static Shape? BuildShape(ShapeContext ctx, EscherShape raw, Rect? rectangle, GroupTransform? group)
    {
        var placeholder = Placeholder(ctx.Doc, raw); int? masterType = placeholder is { } ph ? MasterPlaceholder(ph) : null;
        if (masterType is null && !ctx.IsMaster) masterType = TextKind(ctx, raw) switch { 0 or 6 => 1, 1 or 5 or 7 or 8 => 2, _ => null };
        var inherited = masterType is { } mt && !ctx.IsMaster ? ctx.Master?.Placeholders.GetValueOrDefault(mt) : null; var shape = raw;
        if (inherited is not null)
        {
            var basis = new Dictionary<int, uint>(inherited.Props); if (placeholder is null) basis.Remove(0x87); shape = raw.Copy(); shape.Props = MergeProperties(basis, raw.Props);
            shape.Complex = new(inherited.Complex); foreach (var pair in raw.Complex) shape.Complex[pair.Key] = pair.Value;
        }
        var text = TextBodyOf(ctx, shape);
        if (text is not null && placeholder is >= 25 and <= 28 && string.Concat(text.Paragraphs.SelectMany(p => p.Runs).Select(r => r.Text)).Trim() == "*" && !text.Paragraphs.SelectMany(p => p.Runs).Any(r => r.Field is not null)) text = null;
        var pib = Property(shape.Props, 0x104); var media = pib is { } pi ? ctx.Doc.Pictures.Get(pi) : null;
        var anchor = rectangle ?? inherited?.Anchor; if (anchor is null && text is not null && !ctx.IsMaster) anchor = StackedRect(ctx);
        if (anchor is null || placeholder is not null && (ctx.IsMaster || text is null && media is null)) return null;
        var result = NewShape(anchor.Value); var ownRotation = Rotation(shape);
        result.Rotation = group is null ? ownRotation : NormalizeDegrees(group.Rotation + (group.FlipH != group.FlipV ? -ownRotation : ownRotation));
        result.FlipH = ((shape.Flags & 0x40) != 0) != (group?.FlipH ?? false); result.FlipV = ((shape.Flags & 0x80) != 0) != (group?.FlipV ?? false);
        if (Quarter(ownRotation)) { var cx = result.X + result.Width / 2d; var cy = result.Y + result.Height / 2d; (result.Width, result.Height) = (result.Height, result.Width); result.X = Round(cx - result.Width / 2d); result.Y = Round(cy - result.Height / 2d); }
        if (shape.Type == 19) PlaceArc(shape, result);
        result.Line = LineOf(ctx, shape);
        if (pib is { } picture && text is null && (media is not null || shape.Type == 75))
        {
            result.IsPicture = true; result.Picture = picture; result.Crop = Crop(shape);
            if (media is not null && media.Extension is not ("emf" or "wmf") && Property(shape.Props, 0x107) is { } transparency) result.Transparent = Color(transparency, ctx.Scheme, shape.Props);
            return result;
        }
        result.Fill = FillOf(ctx, shape, raw, placeholder is not null); result.Text = text; result.Preset = ShapePresets.GetValueOrDefault(shape.Type);
        if (shape.Type == 0 || result.Preset is null)
        {
            result.Path = Freeform(shape); if (result.Path is null) { result.Preset = "rect"; if (shape.Type is not (0 or 202)) ctx.Doc.Warn("One or more unsupported legacy autoshapes were represented by rectangular bounds."); }
        }
        return result.Fill is null && result.Line is null && result.Text is null ? null : result;
    }
    private static void PlaceArc(EscherShape source, Shape shape)
    {
        var props = source.Props; var box = new Rect(props.GetValueOrDefault(0x140), props.GetValueOrDefault(0x141), props.GetValueOrDefault(0x142, 21600u), props.GetValueOrDefault(0x143, 21600u));
        if (box.Width <= 0 || box.Height <= 0) return;
        var ellipse = new Rect(-21600, 0, 21600, 43200); (double X, double Y) start = (0, 0), end = (21600, 21600);
        if (source.Complex.TryGetValue(0x145, out var bytes) && ReadArray(bytes) is { Count: >= 4, Size: >= 4 } vertices)
        {
            (double X, double Y) Point(int i) { var at = i * vertices.Size; return vertices.Size >= 8 ? (I32(vertices.Bytes, at), I32(vertices.Bytes, at + 4)) : (U16(vertices.Bytes, at), U16(vertices.Bytes, at + 2)); }
            var a = Point(0); var b = Point(1); if (a.X != b.X && a.Y != b.Y) { ellipse = new(a.X, a.Y, b.X, b.Y); start = Point(2); end = Point(3); }
        }
        var sx = shape.Width / box.Width; var sy = shape.Height / box.Height;
        double MapX(double value) => shape.FlipH ? shape.X + shape.Width - (value - box.Left) * sx : shape.X + (value - box.Left) * sx;
        double MapY(double value) => shape.FlipV ? shape.Y + shape.Height - (value - box.Top) * sy : shape.Y + (value - box.Top) * sy;
        var width = Math.Abs(ellipse.Width) * sx; var height = Math.Abs(ellipse.Height) * sy;
        var cx = Math.Min(MapX(ellipse.Left), MapX(ellipse.Right)) + width / 2; var cy = Math.Min(MapY(ellipse.Top), MapY(ellipse.Bottom)) + height / 2;
        var anchorX = shape.X + shape.Width / 2d; var anchorY = shape.Y + shape.Height / 2d; var angle = shape.Rotation * Math.PI / 180; var dx = cx - anchorX; var dy = cy - anchorY;
        cx = anchorX + dx * Math.Cos(angle) - dy * Math.Sin(angle); cy = anchorY + dx * Math.Sin(angle) + dy * Math.Cos(angle);
        shape.X = Round(cx - width / 2); shape.Y = Round(cy - height / 2); shape.Width = Round(width); shape.Height = Round(height);
        long Angle((double X, double Y) point) => Round(NormalizeDegrees(Math.Atan2((point.Y - ellipse.CenterY) / ellipse.Height, (point.X - ellipse.CenterX) / ellipse.Width) * 180 / Math.PI) * 60000);
        shape.Adjust["adj1"] = Angle(start); shape.Adjust["adj2"] = Angle(end);
    }
    private static long[]? Crop(EscherShape shape)
    {
        long Fraction(int id) { var raw = unchecked((int)shape.Props.GetValueOrDefault(id)); return raw is <= -65536 or >= 65536 ? 0 : Round(raw * 100000d / 65536); }
        long[] crop = [Fraction(0x102), Fraction(0x100), Fraction(0x103), Fraction(0x101)]; return crop[0] + crop[2] >= 100000 || crop[1] + crop[3] >= 100000 || crop.All(v => v == 0) ? null : crop;
    }
    private static Fill? FillOf(ShapeContext ctx, EscherShape shape, EscherShape own, bool placeholder)
    {
        var defaultFilled = shape.Type is not (202 or 75) && !LineShapeTypes.Contains(shape.Type) && (shape.Type != 0 || shape.Complex.ContainsKey(0x145));
        var ownColor = Property(own.Props, 0x181); var opted = own.Props.GetValueOrDefault(0x180) != 0 || ownColor is { } color && ((color >> 24) & 0x19) == 0;
        var filled = Bool(own.Props, 0x1bf, 16) ?? (opted || (Bool(shape.Props, 0x1bf, 16) ?? (!placeholder && defaultFilled)));
        return filled ? FillFromProps(ctx.Doc, shape, ctx.Scheme) : null;
    }
    private static Fill FillFromProps(Context doc, EscherShape shape, string[] scheme)
    {
        var p = shape.Props; var type = p.GetValueOrDefault(0x180); var color = Color(p.GetValueOrDefault(0x181, 0xffffffu), scheme, p) ?? "FFFFFF";
        var back = Color(p.GetValueOrDefault(0x183, 0xffffffu), scheme, p) ?? "FFFFFF"; var alpha = Property(p, 0x182) is { } opacity ? Math.Clamp(Fixed(opacity), 0, 1) : (double?)null;
        if (type == 1)
        {
            var pic = Property(p, 0x186) is { } id ? doc.Pictures.Get(id) : null; var usePalette = (p.GetValueOrDefault(0x181) >> 24 & 8) != 0 || (p.GetValueOrDefault(0x183) >> 24 & 8) != 0;
            if (Pattern(pic, usePalette) is { } pattern) return new("pattern", pattern.Foreground ?? color) { Pattern = pattern.Preset, Background = pattern.Background ?? back };
            doc.Warn("An unsupported legacy pattern fill was approximated with its foreground color."); return new("solid", color, alpha);
        }
        if (type is 2 or 3)
        {
            if (Property(p, 0x186) is { } id && doc.Pictures.Get(id) is not null) return new("picture") { Picture = id, Tile = type == 2 };
            return new("solid", color, alpha);
        }
        if (type is >= 4 and <= 8)
        {
            var stops = new List<(double, string)>();
            if (shape.Complex.TryGetValue(0x197, out var bytes) && bytes.Length >= 6)
                for (var i = 0; i < U16(bytes, 0) && 6 + i * 8 + 8 <= bytes.Length; i++) { var at = 6 + i * 8; if (Color(U32(bytes, at), scheme, p) is { } stop) stops.Add((Math.Clamp(Fixed(U32(bytes, at + 4)) * 100, 0, 100), stop)); }
            stops.Sort((a, b) => a.Item1.CompareTo(b.Item1)); var escher = Fixed(p.GetValueOrDefault(0x18b));
            if (stops.Count < 2)
            {
                var focus = Math.Abs(Math.Clamp(unchecked((int)p.GetValueOrDefault(0x18c)), -100, 100));
                stops = focus == 100 ? [(0, color), (100, back)] : focus == 0 ? [(0, back), (100, color)] : Math.Abs(escher) > 180 ? [(0, back), (focus, color), (100, back)] : [(0, color), (focus, back), (100, color)];
            }
            var fill = new Fill("gradient") { Stops = stops, Angle = NormalizeDegrees(90 - escher) };
            if (type is 5 or 6) { double To(int id) => Math.Clamp(Fixed(p.GetValueOrDefault(id)), 0, 1); fill.Radial = [To(0x18d), To(0x18e), 1 - To(0x18f), 1 - To(0x190)]; fill.RadialPath = type == 6 ? "shape" : "rect"; }
            return fill;
        }
        return type == 9 ? new("background") : new("solid", color, alpha);
    }
    private static Line? LineOf(ShapeContext ctx, EscherShape shape)
    {
        var explicitLine = Bool(shape.Props, 0x1ff, 8); if (!(explicitLine ?? shape.Type is not (0 or 75 or 202))) return null;
        if (explicitLine is null && shape.Complex.TryGetValue(0x3a9, out var blob) && MetroXml(ctx.Doc, blob)?.Descendants(P + "spPr").FirstOrDefault()?.Element(A + "ln")?.Element(A + "noFill") is not null) return null;
        var color = Color(shape.Props.GetValueOrDefault(0x1c0), ctx.Scheme, shape.Props) ?? "000000";
        return new(color, Math.Min(shape.Props.GetValueOrDefault(0x1cb, 9525u), 20116800), LineDashes.ElementAtOrDefault((int)Math.Min(shape.Props.GetValueOrDefault(0x1ce), int.MaxValue)), LineCompounds.ElementAtOrDefault((int)Math.Min(shape.Props.GetValueOrDefault(0x1cd), int.MaxValue)));
    }
    private static Fill? Background(Context doc, List<EscherShape> shapes, string[] scheme)
    {
        var shape = shapes.FirstOrDefault(item => (item.Flags & 0x400) != 0); if (shape is null || Bool(shape.Props, 0x1bf, 16) == false) return null;
        var fill = FillFromProps(doc, shape, scheme); return fill.Kind == "background" ? null : fill;
    }
    private static int? TextKind(ShapeContext ctx, EscherShape shape)
    {
        if (shape.TextBox is not { } box) return null;
        foreach (var r in Records(ctx.Doc.Bytes, box.Offset, box.End, true))
        {
            if (r.Type == 0xf9f && r.Length >= 4) return I32(ctx.Doc.Bytes, r.Offset);
            if (r.Type == 0xf9e && r.Length >= 4) { var i = I32(ctx.Doc.Bytes, r.Offset); return i >= 0 && i < ctx.Outline.Count ? ctx.Outline[i].Kind : null; }
        }
        return null;
    }
    private static TextBody? TextBodyOf(ShapeContext ctx, EscherShape shape)
    {
        if (shape.TextBox is not { } box) return null; var bytes = ctx.Doc.Bytes; var kind = 4; string? raw = null; Styles? styles = null; Ruler? ruler = null; int? outlineIndex = null;
        var fields = new List<TextField>(); var numbers = ShapeNumbers(ctx.Doc, shape);
        foreach (var r in Records(bytes, box.Offset, box.End, true))
        {
            ctx.Doc.Step(); if (r.Type == 0xf9f && r.Length >= 4) kind = I32(bytes, r.Offset);
            else if (r.Type is 0xfa0 or 0xfa8) raw = RawText(bytes, r);
            else if (r.Type == 0xfa1 && raw is not null) styles = ReadStyles(Payload(bytes, r), raw.Length);
            else if (r.Type == 0xfa6) ruler = ReadRuler(Payload(bytes, r));
            else if (r.Type == 0xf9e && r.Length >= 4) outlineIndex = I32(bytes, r.Offset);
            else if (ReadField(bytes, r) is { } field) fields.Add(field);
        }
        if (raw is null && outlineIndex is >= 0 && outlineIndex < ctx.Outline.Count)
        {
            var entry = ctx.Outline[outlineIndex.Value]; ctx.Used.Add(outlineIndex.Value); kind = entry.Kind; raw = entry.Text; styles = entry.Styles; ruler ??= entry.Ruler; fields = entry.Fields; numbers ??= entry.Numbers;
        }
        return string.IsNullOrWhiteSpace(raw) ? null : TextFor(ctx, kind, raw, styles, shape.Props, fields, ruler, shape.Complex.GetValueOrDefault(0x3a9), numbers);
    }
    private static TextBody TextFor(ShapeContext ctx, int kind, string raw, Styles? styles, Dictionary<int, uint> p, List<TextField> fields, Ruler? ruler, byte[]? metro, List<AutoNumber?>? numbers)
    {
        var paragraphs = ResolveText(ctx, kind, raw, styles, ruler, numbers); if (metro is not null) ApplyMetroIndents(ctx.Doc, paragraphs, metro); MarkFields(paragraphs, fields);
        var anchor = p.GetValueOrDefault(0x87); string[] anchors = ["t", "ctr", "b", "t", "ctr", "b", "t", "b", "t", "b"]; var flow = p.GetValueOrDefault(0x88);
        return new(kind, paragraphs, [p.GetValueOrDefault(0x81, 91440u), p.GetValueOrDefault(0x82, 45720u), p.GetValueOrDefault(0x83, 91440u), p.GetValueOrDefault(0x84, 45720u)], anchor < anchors.Length ? anchors[anchor] : "t", anchor is >= 3 and <= 5 or 8 or 9, p.GetValueOrDefault(0x85) != 2, Bool(p, 0xbf, 2) ?? false, flow is 1 or 3 ? "vert" : flow == 5 ? "eaVert" : null);
    }
    private static XDocument? MetroXml(Context doc, byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, false); using var zip = new ZipArchive(stream, ZipArchiveMode.Read); if (zip.Entries.Count > 1000) throw Limit("A legacy Metro shape package has too many parts.");
            var entry = zip.GetEntry("drs/shapexml.xml"); if (entry is null) return null; if (entry.Length > 4 * 1024 * 1024) throw Limit("A legacy Metro shape XML exceeds 4 MiB.");
            using var input = entry.Open(); var data = BoundedInflate(input, 4 * 1024 * 1024, doc.Token); using var source = new MemoryStream(data, false);
            using var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 }); return XDocument.Load(reader);
        }
        catch (InvalidDataException) { doc.Warn("A malformed legacy Metro shape extension was ignored."); return null; }
        catch (XmlException) { doc.Warn("A malformed legacy Metro shape XML was ignored."); return null; }
    }
    private static void ApplyMetroIndents(Context doc, List<ResolvedParagraph> paragraphs, byte[] bytes)
    {
        var list = MetroXml(doc, bytes)?.Descendants(P + "txBody").FirstOrDefault()?.Elements(A + "p").ToArray();
        if (list is null || list.Length < paragraphs.Count || list.Length > paragraphs.Count + 1) return;
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var p = list[i].Element(A + "pPr"); if (p is null) continue;
            if (long.TryParse((string?)p.Attribute("marL"), out var margin)) paragraphs[i].Props["leftMargin"] = Round(margin / EmuPerMaster);
            if (long.TryParse((string?)p.Attribute("indent"), out var indent)) paragraphs[i].Props["indent"] = paragraphs[i].Props.Value("leftMargin") + Round(indent / EmuPerMaster);
        }
    }
}
