// C# adaptation of GenOffice ppt2pptx/ppt.ts record, persist and master handling (Apache-2.0).
using System.Text;

namespace Nawa.Documents;

public static partial class NativePptImporter
{
    private static (uint Token, uint? Edit)? CurrentUser(byte[] bytes)
    {
        foreach (var r in Records(bytes)) if (r.Type == 0xff6) return r.Length < 12 ? (0, null) : (U32(bytes, r.Offset + 4), U32(bytes, r.Offset + 8) is { } edit && edit != 0 ? edit : null); return null;
    }
    private static uint? PersistDirectory(Context doc, byte[]? user)
    {
        var info = user is null ? null : CurrentUser(user); if (info is not { Token: 0xe391c05f, Edit: not null }) return null;
        var offset = info.Value.Edit.Value; var seen = new HashSet<uint>(); uint? documentId = null;
        for (var generation = 0; offset != 0; generation++)
        {
            doc.Step(); if (generation >= 1024 || !seen.Add(offset)) throw Corrupt("The legacy PowerPoint edit chain is cyclic or too long.");
            var edit = offset > int.MaxValue ? null : At(doc.Bytes, (int)offset);
            if (edit is not { Type: 0xff5, Length: >= 28 }) { if (generation == 0) throw Corrupt("The current PowerPoint edit record is missing."); doc.Warn("An unreadable older edit generation was skipped."); break; }
            var r = edit.Value; if (r.Length >= 32 && U32(doc.Bytes, r.Offset + 28) != 0) throw Encrypted();
            if (generation == 0 && U32(doc.Bytes, r.Offset + 16) is > 0 and var id) documentId = id;
            var nextDirectory = U32(doc.Bytes, r.Offset + 12); var at = nextDirectory <= int.MaxValue ? (int)nextDirectory : -1;
            for (var block = 0; block < 1024; block++)
            {
                var record = At(doc.Bytes, at); if (record is not { Type: 0x1772 }) break; var persist = record.Value;
                for (var cursor = persist.Offset; cursor + 4 <= persist.End;)
                {
                    doc.Step(); var head = U32(doc.Bytes, cursor); cursor += 4; var first = head & 0xfffff; var count = head >> 20;
                    if (count == 0 || cursor + count * 4L > persist.End || first + count - 1 > 0xfffff) throw Corrupt("A legacy persist directory entry exceeds its block.");
                    for (var i = 0u; i < count; i++, cursor += 4) { var target = U32(doc.Bytes, cursor); if (target < doc.Bytes.Length) doc.Directory.TryAdd(first + i, (int)target); }
                }
                at = persist.End;
            }
            offset = U32(doc.Bytes, r.Offset + 8);
        }
        return documentId;
    }
    private static Rec? PersistAt(Context doc, uint id) => doc.Directory.TryGetValue(id, out var offset) ? At(doc.Bytes, offset) : null;
    private static Presentation ParsePresentation(Context doc, byte[]? user, byte[]? pictures)
    {
        var documentId = PersistDirectory(doc, user); var chained = doc.Directory.Count != 0; Rec? container;
        if (documentId is { } id) { container = PersistAt(doc, id); if (container is not { Type: 0x3e8 }) throw Corrupt("The live document reference does not name a PowerPoint DocumentContainer."); }
        else container = chained ? null : Records(doc.Bytes).Select(r => (Rec?)r).FirstOrDefault(r => r!.Value.Type == 0x3e8);
        if (container is not { } main) throw Corrupt("The legacy presentation has no readable DocumentContainer.");
        var children = Records(doc.Bytes, main.Offset, main.End).ToList(); Rec? drawingGroup = null;
        foreach (var r in children)
        {
            doc.Step();
            if (r.Type == 0x3e9 && r.Length >= 8)
            {
                var width = U32(doc.Bytes, r.Offset); var height = U32(doc.Bytes, r.Offset + 4);
                if (width is > 0 and <= 1000000 && height is > 0 and <= 1000000) { doc.Width = width; doc.Height = height; }
                else doc.Warn("The legacy slide dimensions were invalid; the default slide surface was used.");
            }
            if (r.Type == 0x3f2)
                foreach (var inner in Records(doc.Bytes, r.Offset, r.End, true))
                {
                    doc.Step(); if (inner.Type == 0x7d5)
                        foreach (var font in Records(doc.Bytes, inner.Offset, inner.End, true).Where(value => value.Type == 0xfb7))
                        { if (doc.Fonts.Count >= 4096) throw Limit("The legacy font collection exceeds 4096 entries."); doc.Fonts.Add(Encoding.Unicode.GetString(doc.Bytes, font.Offset, Math.Min(64, font.Length) & ~1).Split('\0')[0]); }
                    else if (inner.Type == 0xfa3) doc.Styles[inner.Instance] = ReadMasterStyle(Payload(doc.Bytes, inner), inner.Instance);
                }
            if (r.Type == 0x40b) drawingGroup = Records(doc.Bytes, r.Offset, r.End, true).Where(value => value.Type == 0xf000).Select(value => (Rec?)value).FirstOrDefault();
            if (r.Type == 0xff0 && r.Instance == 1)
                foreach (var entry in Records(doc.Bytes, r.Offset, r.End, true).Where(value => value.Type == 0x3f3 && value.Length >= 16)) doc.MasterIds[U32(doc.Bytes, entry.Offset + 12)] = U32(doc.Bytes, entry.Offset);
        }
        doc.Pictures = new PictureStore(doc, pictures, drawingGroup);
        var pp9 = OutlineNumbers(doc, children); var entries = new List<(uint PersistId, List<Outline> Text)>();
        foreach (var list in children.Where(r => r.Type == 0xff0 && r.Instance == 0))
        {
            List<Outline>? text = null; List<(int Kind, List<AutoNumber?> Numbers)> extensions = [];
            foreach (var r in Records(doc.Bytes, list.Offset, list.End))
            {
                doc.Step(); if (r.Type == 0x3f3)
                {
                    if (r.Length < 4) continue; if (entries.Count >= MaximumSlides) throw Limit("The legacy presentation has more than 4096 slides.");
                    text = []; entries.Add((U32(doc.Bytes, r.Offset), text)); extensions = r.Length >= 16 ? [.. pp9.GetValueOrDefault(U32(doc.Bytes, r.Offset + 12)) ?? []] : []; continue;
                }
                if (text is null) continue;
                if (r.Type == 0xf9f && r.Length >= 4)
                {
                    if (text.Count >= 100000) throw Limit("A slide outline has too many text entries."); var kind = I32(doc.Bytes, r.Offset); var outline = new Outline(kind); var at = extensions.FindIndex(value => value.Kind == kind);
                    if (at >= 0) { outline.Numbers = extensions[at].Numbers; extensions.RemoveAt(at); } text.Add(outline); continue;
                }
                if (text.LastOrDefault() is not { } current) continue;
                if (r.Type is 0xfa0 or 0xfa8 && current.Text.Length == 0) current.Text = RawText(doc.Bytes, r);
                else if (r.Type == 0xfa1 && current.Styles is null && current.Text.Length != 0) current.Styles = ReadStyles(Payload(doc.Bytes, r), current.Text.Length);
                else if (r.Type == 0xfa6) current.Ruler = ReadRuler(Payload(doc.Bytes, r));
                else if (ReadField(doc.Bytes, r) is { } field) current.Fields.Add(field);
            }
        }
        var top = chained ? doc.Directory.Values.Distinct().Select(offset => At(doc.Bytes, offset)).Where(r => r is not null).Select(r => r!.Value).OrderBy(r => r.Offset).ToList() : Records(doc.Bytes).ToList();
        foreach (var r in top.Where(r => r.Type == 0x3f8)) doc.Masters[r.Offset] = ReadMaster(doc, r, null);
        var firstMaster = doc.Masters.Values.FirstOrDefault(); var slideRecords = new List<(Rec Record, List<Outline> Text)>();
        if (chained && entries.Count > 0)
            foreach (var entry in entries) { var slide = PersistAt(doc, entry.PersistId); if (slide is not { Type: 0x3ee }) throw Corrupt("A slide reference in the current edit directory is missing or has the wrong record type."); slideRecords.Add((slide.Value, entry.Text)); }
        else
        {
            var masterOffsets = doc.MasterIds.Values.Select(id => PersistAt(doc, id)?.Offset).Where(offset => offset is not null).ToHashSet();
            var slides = top.Where(r => r.Type == 0x3ee && !masterOffsets.Contains(r.Offset)).ToList();
            for (var i = 0; i < slides.Count; i++) slideRecords.Add((slides[i], !chained && entries.Count == slides.Count ? entries[i].Text : []));
        }
        if (slideRecords.Count > MaximumSlides) throw Limit("The legacy presentation has more than 4096 slides.");
        if (top.Any(r => r.Type == 0x3f0)) doc.Warn("Legacy speaker-notes records were detected but are not carried into the editable PPTX copy.");
        var result = new List<Slide>(); foreach (var (record, outline) in slideRecords) { doc.Token.ThrowIfCancellationRequested(); result.Add(ReadSlide(doc, record, outline, firstMaster)); } return new(result);
    }
    private static Rec? Extension9(Context doc, int from, int to, int depth = 0)
    {
        if (depth >= MaximumDepth) throw Limit("A legacy extension exceeds 64 nesting levels.");
        foreach (var r in Records(doc.Bytes, from, to, true))
        {
            doc.Step(); if (r.Type is 0x1388 or 0x7d0) { var nested = Extension9(doc, r.Offset, r.End, depth + 1); if (nested is not null) return nested; }
            if (r.Type != 0x138a) continue; var name = "";
            foreach (var child in Records(doc.Bytes, r.Offset, r.End, true)) { if (child.Type == 0xfba) name = RawText(doc.Bytes, child); else if (child.Type == 0x138b && name == "___PPT9") return child; }
        }
        return null;
    }
    private static Dictionary<uint, List<(int Kind, List<AutoNumber?> Numbers)>> OutlineNumbers(Context doc, List<Rec> children)
    {
        var result = new Dictionary<uint, List<(int, List<AutoNumber?>)>>();
        foreach (var record in children.Where(r => r.Type is 0x1388 or 0x7d0))
        {
            if (Extension9(doc, record.Offset, record.End) is not { } extension) continue;
            foreach (var container in Records(doc.Bytes, extension.Offset, extension.End, true).Where(r => r.Type == 0xfae))
            {
                (uint Slide, int Kind)? header = null;
                foreach (var child in Records(doc.Bytes, container.Offset, container.End, true))
                {
                    if (child.Type == 0xfaf && child.Length >= 8) header = (U32(doc.Bytes, child.Offset), I32(doc.Bytes, child.Offset + 4));
                    else if (child.Type == 0xfac && header is { } h) { if (!result.TryGetValue(h.Slide, out var list)) result[h.Slide] = list = []; list.Add((h.Kind, ReadAutoNumbers(Payload(doc.Bytes, child)))); header = null; }
                }
            }
        }
        return result;
    }
    private static List<AutoNumber?>? ShapeNumbers(Context doc, EscherShape shape)
    {
        if (shape.ClientData is not { } client || Extension9(doc, client.Offset, client.End) is not { } extension) return null;
        foreach (var r in Records(doc.Bytes, extension.Offset, extension.End, true)) if (r.Type == 0xfac) return ReadAutoNumbers(Payload(doc.Bytes, r)); return null;
    }
    private static TextField? ReadField(byte[] bytes, Rec r)
    {
        var kind = r.Type switch { 0xfd8 => "slidenum", 0xff7 or 0xff8 or 0x1015 => "datetime1", 0xff9 => "header", 0xffa => "footer", _ => null };
        return kind is not null && r.Length >= 4 ? new(I32(bytes, r.Offset), kind) : null;
    }
    private static SlideInfo? SlideAtom(Context doc, Rec container)
    {
        foreach (var r in Records(doc.Bytes, container.Offset, container.End, true)) if (r.Type == 0x3ef && r.Length >= 22) { var flags = U16(doc.Bytes, r.Offset + 20); return new(U32(doc.Bytes, r.Offset + 12), (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0); } return null;
    }
    private static string[]? Scheme(Context doc, Rec container)
    {
        foreach (var r in Records(doc.Bytes, container.Offset, container.End, true)) if (r is { Type: 0x7f0, Instance: 1, Length: >= 32 }) return Enumerable.Range(0, 8).Select(i => Color(U32(doc.Bytes, r.Offset + i * 4) & 0xffffff, DefaultScheme) ?? "000000").ToArray(); return null;
    }
    private static List<EscherShape> Drawing(Context doc, Rec container)
    {
        foreach (var r in Records(doc.Bytes, container.Offset, container.End, true).Where(r => r.Type == 0x40c)) foreach (var drawing in Records(doc.Bytes, r.Offset, r.End, true)) if (drawing.Type == 0xf002) return ReadDrawing(doc, drawing); return [];
    }
    private static int? Placeholder(Context doc, EscherShape shape)
    {
        if (shape.ClientData is not { } client) return null;
        foreach (var r in Records(doc.Bytes, client.Offset, client.End, true)) if (r.Type == 0xbc3 && r.Length >= 8) return doc.Bytes[r.Offset + 4]; return null;
    }
    private static int MasterPlaceholder(int type) => type switch { 13 or 17 => 1, 15 => 3, 14 or 18 or 19 or 20 or 21 or 22 or 23 or 24 => 2, 16 => 4, 28 => 7, 25 => 8, 26 => 9, 27 => 10, _ => type };
    private static Master ReadMaster(Context doc, Rec record, Master? parent)
    {
        var master = new Master { Shapes = Drawing(doc, record), Info = SlideAtom(doc, record), Scheme = Scheme(doc, record) ?? parent?.Scheme, Styles = new(parent?.Styles ?? []), Placeholders = new(parent?.Placeholders ?? []) };
        foreach (var r in Records(doc.Bytes, record.Offset, record.End, true)) if (r.Type == 0xfa3) master.Styles[r.Instance] = ReadMasterStyle(Payload(doc.Bytes, r), r.Instance);
        foreach (var shape in master.Shapes) if (Placeholder(doc, shape) is { } type) master.Placeholders[type] = shape;
        foreach (var (to, from) in new[] { (3, 1), (4, 2), (1, 3) }) if (!master.Placeholders.ContainsKey(to) && master.Placeholders.TryGetValue(from, out var shape)) master.Placeholders[to] = shape;
        master.Background = Background(doc, master.Shapes, master.Scheme ?? DefaultScheme) ?? parent?.Background; return master;
    }
    private static Master? MasterFor(Context doc, SlideInfo? info, Master? fallback)
    {
        if (info is null || info.MasterId == 0 || !doc.MasterIds.TryGetValue(info.MasterId, out var id) || PersistAt(doc, id) is not { } record) return fallback;
        if (doc.Masters.TryGetValue(record.Offset, out var cached)) return cached;
        if (record.Type != 0x3ee) return fallback;
        if (doc.VisitingMasters.Count >= MaximumDepth || !doc.VisitingMasters.Add(info.MasterId)) { doc.Warn("A cyclic or excessively deep master relationship was ignored."); return fallback; }
        try { var own = SlideAtom(doc, record); var parent = own is not null && own.MasterId != info.MasterId ? MasterFor(doc, own, fallback) : fallback; var master = ReadMaster(doc, record, parent); doc.Masters[record.Offset] = master; return master; }
        finally { doc.VisitingMasters.Remove(info.MasterId); }
    }
    private static Slide ReadSlide(Context doc, Rec record, List<Outline> outline, Master? first)
    {
        var atom = SlideAtom(doc, record); var master = MasterFor(doc, atom, first); var own = Scheme(doc, record); var scheme = (atom?.MasterScheme == true ? master?.Scheme ?? own : own ?? master?.Scheme) ?? DefaultScheme;
        var shapes = Drawing(doc, record); var ctx = new ShapeContext(doc, scheme, master, outline); var result = new List<Shape>();
        if (master is not null && (atom?.MasterObjects ?? true)) { var masterCtx = new ShapeContext(doc, scheme, master, [], true); foreach (var shape in master.Shapes) CollectShapes(masterCtx, shape, null, 0, result); }
        foreach (var shape in shapes) CollectShapes(ctx, shape, null, 0, result);
        var background = Background(doc, shapes, scheme); background = (atom?.MasterBackground == true ? master?.Background ?? background : background ?? master?.Background) ?? new Fill("solid", scheme[0]);
        for (var i = 0; i < outline.Count; i++)
        {
            var item = outline[i]; if (ctx.Used.Contains(i) || string.IsNullOrWhiteSpace(item.Text)) continue;
            var rect = master?.Placeholders.GetValueOrDefault(MasterPlaceholder(item.Kind == 0 ? 13 : 14))?.Anchor ?? StackedRect(ctx);
            var shape = NewShape(rect); shape.Text = TextFor(ctx, item.Kind, item.Text, item.Styles, [], item.Fields, item.Ruler, null, item.Numbers); result.Add(shape);
        }
        if (result.Count > MaximumShapes) throw Limit("The imported slide has more than 20,000 shapes."); return new(result, background);
    }
}
