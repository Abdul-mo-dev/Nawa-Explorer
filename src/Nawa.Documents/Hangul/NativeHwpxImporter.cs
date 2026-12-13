// Managed adaptation of GenOffice packages/hwp2docx (Apache-2.0),
// f444c55a2ca04a8581bf84645a9f95c64d1c65d3. No Node, rhwp, WASM or Office process.
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Nawa.Documents;

/// <summary>Imports OWPML paragraphs, formatting, tables, pictures and sections as ordinary editable DOCX.</summary>
public static partial class NativeHwpxImporter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string WordMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
    private const int MaximumParts = 10000, MaximumXml = 32 * 1024 * 1024, MaximumExpanded = 128 * 1024 * 1024;
    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".hwpx" or ".hwp";

    public static LegacyOfficeImport Convert(byte[] source, string sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source); cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > DocumentEngine.MaximumDocumentBytes) throw Limit("Hangul imports are limited to 64 MiB.");
        if (source.AsSpan().StartsWith(new byte[] { 0xd0, 0xcf, 0x11, 0xe0 })) return ConvertBinary(source, sourceName, cancellationToken);
        if (source.AsSpan().StartsWith("HWP Document File"u8)) throw new DocumentOperationException("UNSUPPORTED_HWP_VERSION", "This is an older HWP stream. Native Hangul import accepts HWP 5.x and HWPX; save older HWP 3 files as HWPX first.");
        if (!source.AsSpan().StartsWith("PK"u8)) throw Bad("The Hangul file is not a readable HWPX ZIP package.");
        var input = new HwpxPackage(source, cancellationToken); return ConvertPackage(input, source, sourceName, cancellationToken);
    }
    private static LegacyOfficeImport ConvertPackage(HwpxPackage input, byte[] original, string name, CancellationToken ct)
    {
        var context = new Context(input, ct); context.Warnings.UnionWith(input.AdditionalWarnings); ReadHeader(context, input.Header); var body = new List<XElement>();
        foreach (var section in input.Sections)
        {
            ct.ThrowIfCancellationRequested(); var root = section.Root; if (root?.Name.LocalName != "sec") throw Bad("An HWPX section has no section root.");
            if (body.Count > 0) { SettleGaps(body, false); while (body.Count > 1 && EmptyParagraph(body[^1])) body.RemoveAt(body.Count - 1); EndSection(body, context.CurrentSection); context.Page++; context.LastY = -1; }
            foreach (var paragraph in Children(root, "p"))
            {
                var line = Child(paragraph, "linesegarray")?.Elements().FirstOrDefault(e => e.Name.LocalName == "lineseg");
                if (line is not null) { var y = Number(line, "vertpos"); if (Attr(paragraph, "pageBreak") == "1" || y < context.LastY) context.Page++; context.LastY = y; }
                body.AddRange(Paragraph(paragraph, context));
            }
        }
        SettleGaps(body, false); if (body.Count == 0) body.Add(new XElement(W + "p")); else if (body[^1].Name == W + "tbl") body.Add(GapParagraph(20));
        var finalSection = context.CurrentSection ?? DefaultSection(); body.Add(new XElement(finalSection));
        var document = new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "wp", Wp), new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "pic", Pic), new XElement(W + "body", body));
        AddHeaders(context, document); AddFontsAndSettings(context, document); OrderProperties(document);
        context.Output.SetXml("word/document.xml", new XDocument(document)); ct.ThrowIfCancellationRequested(); var bytes = context.Output.Build();
        if (bytes.Length > DocumentEngine.MaximumDocumentBytes) throw Limit("The converted Hangul document exceeds 64 MiB.");
        var warnings = new List<string> { "Imported an editable DOCX copy through Nawa’s managed Hangul engine. The source remains unchanged; use Save as to keep the converted document.", "Hangul typography, floating layout and unavailable original fonts can differ. Inspect the imported pages before sharing." };
        warnings.AddRange(context.Dropped.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => "Hangul import: " + pair.Key + " (" + pair.Value + ")."));
        warnings.AddRange(context.Warnings.Order(StringComparer.Ordinal)); var safe = EmailReader.SafeFileName(name, 0);
        return new(bytes, name, Path.GetExtension(name).ToLowerInvariant(), "docs", ".docx", Path.GetFileNameWithoutExtension(safe) + ".docx", System.Convert.ToHexStringLower(SHA256.HashData(original)), warnings);
    }
    private sealed class HwpxPackage
    {
        public Dictionary<string, byte[]> Parts { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Manifest { get; } = new(StringComparer.Ordinal);
        public XDocument Header { get; } public List<XDocument> Sections { get; } = [];
        public List<string> AdditionalWarnings { get; } = [];
        public HwpxPackage(XDocument header, List<XDocument> sections, Dictionary<string, byte[]> binaries)
        { Header = header; Sections.AddRange(sections); foreach (var pair in binaries) { Parts.Add(pair.Key, pair.Value); Manifest[Path.GetFileNameWithoutExtension(pair.Key)] = pair.Key; } }
        public HwpxPackage(byte[] bytes, CancellationToken ct)
        {
            using var stream = new MemoryStream(bytes, false); using var archive = new ZipArchive(stream, ZipArchiveMode.Read); if (archive.Entries.Count > MaximumParts) throw Limit("The HWPX package has too many parts.");
            long expanded = 0; var buffer = new byte[65536];
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested(); var path = entry.FullName; if (path.EndsWith('/')) continue; RequirePartPath(path);
                if (path.Contains("signature", StringComparison.OrdinalIgnoreCase) && (path.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase))) throw new DocumentOperationException("SIGNED_DOCUMENT", "Signed Hangul packages are not converted because conversion would discard their signatures.");
                if (entry.Length > DocumentEngine.MaximumDocumentBytes) throw Limit("One HWPX part exceeds 64 MiB.");
                using var input = entry.Open(); using var output = new MemoryStream(); var crc = uint.MaxValue; int read;
                while ((read = input.Read(buffer)) > 0) { ct.ThrowIfCancellationRequested(); expanded += read; if (expanded > MaximumExpanded || output.Length + read > entry.Length) throw Limit("The HWPX package exceeds its declared or expanded size limit."); crc = ZipEntryIntegrity.Update(crc, buffer.AsSpan(0, read)); output.Write(buffer, 0, read); }
                if (output.Length != entry.Length || ~crc != entry.Crc32) throw Bad("An HWPX part has an invalid length or CRC-32 checksum.");
                if (!Parts.TryAdd(path, output.ToArray())) throw Bad("The HWPX archive contains duplicate parts.");
            }
            if (Parts.TryGetValue("mimetype", out var mimeBytes)) { if (mimeBytes.Length > 256) throw Bad("Invalid HWPX MIME marker."); var mime = Encoding.UTF8.GetString(mimeBytes).Trim(); if (mime is not ("application/hwp+zip" or "application/haansofthwpx")) throw Bad("The archive identifies a different format."); }
            foreach (var path in Parts.Keys.Where(path => path.StartsWith("META-INF/", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            { var meta = ParseXml(Parts[path]); if (meta.Descendants().Any(e => e.Name.LocalName is "encryption-data" or "EncryptedData")) throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Encrypted HWPX packages cannot be imported."); }
            Header = Parts.TryGetValue("Contents/header.xml", out var header) ? ParseXml(header) : throw Bad("The HWPX style header is missing.");
            var sectionPaths = new List<string>();
            if (Parts.TryGetValue("Contents/content.hpf", out var manifest))
            {
                var xml = ParseXml(manifest);
                foreach (var item in Descendants(xml.Root, "item")) if (Attr(item, "id") is { Length: > 0 } id && Attr(item, "href") is { Length: > 0 } href) { var path = ResolvePart(href); if (path is not null) Manifest[id] = path; }
                foreach (var item in Descendants(xml.Root, "itemref")) { if (!Manifest.TryGetValue(Attr(item, "idref"), out var path)) throw Bad("The HWPX spine references a missing or external manifest item."); if (Regex.IsMatch(path, @"(?:^|/)section\d+\.xml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) sectionPaths.Add(path); }
            }
            if (sectionPaths.Count == 0) sectionPaths.AddRange(Parts.Keys.Where(path => Regex.IsMatch(path, @"^Contents/section\d+\.xml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).OrderBy(path => long.Parse(Regex.Match(path, @"\d+").Value, CultureInfo.InvariantCulture)));
            if (sectionPaths.Distinct(StringComparer.Ordinal).Count() != sectionPaths.Count) throw Bad("The HWPX spine repeats a body section.");
            if (sectionPaths.Count is 0 or > 1024) throw Bad("The HWPX package must contain between 1 and 1,024 body sections.");
            foreach (var path in sectionPaths) { ct.ThrowIfCancellationRequested(); if (!Parts.TryGetValue(path, out var part)) throw Bad("A section referenced by the HWPX spine is missing."); Sections.Add(ParseXml(part)); }
        }
        public (string Path, byte[] Bytes)? Binary(string id)
        {
            if (Manifest.TryGetValue(id, out var path) && Parts.TryGetValue(path, out var bytes)) return (path, bytes);
            path = Parts.Keys.FirstOrDefault(path => path.StartsWith("BinData/", StringComparison.Ordinal) && Path.GetFileNameWithoutExtension(path) == id); return path is null ? null : (path, Parts[path]);
        }
        private string? ResolvePart(string href)
        {
            if (href.Length > 4096 || href.Contains(':') || href.Contains('\0') || href.Contains('\\')) return null; var decoded = Uri.UnescapeDataString(href).TrimStart('/');
            if (decoded.Split('/').Any(piece => piece is "." or "..") || decoded.Contains(':') || decoded.Contains('\\')) return null;
            if (Parts.ContainsKey(decoded)) return decoded; if (Parts.ContainsKey("Contents/" + decoded)) return "Contents/" + decoded;
            if (decoded.StartsWith("Contents/", StringComparison.Ordinal) || decoded.StartsWith("BinData/", StringComparison.Ordinal)) return decoded;
            return Regex.IsMatch(decoded, @"^(section\d+|header)\.xml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? "Contents/" + decoded : null;
        }
    }
    private sealed class Context(HwpxPackage input, CancellationToken token)
    {
        public HwpxPackage Input = input; public CancellationToken Token = token;
        public ArchivePackage Output = new(new WordDocumentFormat().Create("Imported Hangul document", ""));
        public Dictionary<string, Character> Characters = new(StringComparer.Ordinal); public Dictionary<string, ParagraphStyle> Paragraphs = new(StringComparer.Ordinal); public Dictionary<string, Borders> Borders = new(StringComparer.Ordinal);
        public Dictionary<string, Heading> Bullets = new(StringComparer.Ordinal); public Dictionary<string, Dictionary<int, Heading>> Numberings = new(StringComparer.Ordinal); public Dictionary<string, long[]> Counts = new(StringComparer.Ordinal);
        public Dictionary<string, Picture?> Pictures = new(StringComparer.Ordinal); public HashSet<string> Fonts = new(StringComparer.Ordinal); public Dictionary<string, int> Dropped = new(StringComparer.Ordinal); public HashSet<string> Warnings = new(StringComparer.Ordinal);
        public XElement? CurrentSection; public string OutlineId = "1"; public List<XElement>? Header, Footer; public bool HeaderBoth, FooterBoth, HideFirst; public PageNumber? PageNumber; public int? PageStart; public int Page, TableDepth, Nodes, PictureId; public double LastY = -1; public CellContext? Cell; public Margins TableMargins = new();
        public void Step() { Token.ThrowIfCancellationRequested(); if (++Nodes > 200000) throw Limit("The Hangul document exceeds its 200,000-element import budget."); }
        public void Drop(string kind, int count = 1) { if (Dropped.Count < 100 || Dropped.ContainsKey(kind)) Dropped[kind] = Dropped.GetValueOrDefault(kind) + count; }
    }
    private sealed record Character(XElement Properties, int Size = 20, string? Hangul = null, string? Latin = null, double Scale = 100, double Spacing = 0);
    private sealed record ParagraphStyle(XElement Properties, double Percent = 0, string? Kind = null, string? HeadingId = null, int Level = 0);
    private sealed record Border(string Kind, int Width, string Color);
    private sealed record Borders(Border? Left, Border? Right, Border? Top, Border? Bottom, string? Fill);
    private sealed record Heading(string Text, long Start, string Format, bool AutoIndent, bool Percent, double Offset);
    private sealed record Picture(string Part, string Mime, int Width, int Height);
    private sealed record PageNumber(string Position, string Format, string Side);
    private sealed record Margins(double Top = 0, double Left = 0, double Bottom = 0, double Right = 0);
    private sealed class CellContext(double height, double width, double margin, string vertical)
    { public double Height = height, Width = width, Margin = margin, Over; public string Vertical = vertical; }
    private sealed record TableGaps(double Top, double Bottom);
    private static DocumentOperationException Bad(string message) => new("INVALID_HWPX", message);
    private static DocumentOperationException Limit(string message) => new("HANGUL_IMPORT_LIMIT", message);
    private static string Attr(XElement? node, string name, string fallback = "") => node?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? fallback;
    private static double Number(XElement? node, string name, double fallback = 0) => double.TryParse(Attr(node, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && Math.Abs(value) <= 1e12 ? value : fallback;
    private static XElement? Child(XElement? node, string local) => node?.Elements().FirstOrDefault(e => e.Name.LocalName == local);
    private static IEnumerable<XElement> Children(XElement? node, string local) => node?.Elements().Where(e => e.Name.LocalName == local) ?? [];
    private static IEnumerable<XElement> Descendants(XElement? node, string local) => node?.Descendants().Where(e => e.Name.LocalName == local) ?? [];
    private static long Round(double value) => checked((long)Math.Round(value, MidpointRounding.AwayFromZero));
    private static long Twips(double value) => Math.Clamp(Round(value / 5), -31680, 31680);
    private static long Emu(double value) => Math.Clamp(Round(value * 127), -27273042329600L, 27273042316900L);
    private static string Clean(string text) => string.Concat(text.EnumerateRunes().Where(r => r.Value is 9 or 10 or 13 || r.Value >= 32 && r.Value is not (0xfffe or 0xffff)).Select(r => r.ToString()));
    private static XElement Value(string name, object value) => new(W + name, new XAttribute(W + "val", value));
    private static XElement Property(XElement parent, string name) { var current = parent.Element(W + name); if (current is null) { current = new(W + name); parent.Add(current); } return current; }
    private static void RequirePartPath(string path) { if (path.Length > 4096 || path.StartsWith('/') || path.Contains('\\') || path.Contains(':') || path.Contains('\0') || path.Split('/').Any(piece => piece is "." or "..")) throw Bad("The HWPX package contains an invalid part path."); }
    private static XDocument ParseXml(byte[] bytes)
    {
        if (bytes.Length > MaximumXml) throw Limit("One Hangul XML part exceeds 32 MiB.");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumXml, IgnoreComments = true };
        using var stream = new MemoryStream(bytes, false); using (var scan = XmlReader.Create(stream, settings.Clone())) { var nodes = 0; while (scan.Read()) if (scan.Depth > 128 || ++nodes > 2_000_000) throw Limit("The Hangul XML exceeds its nesting or node budget."); }
        using var second = new MemoryStream(bytes, false); using var reader = XmlReader.Create(second, settings); return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
