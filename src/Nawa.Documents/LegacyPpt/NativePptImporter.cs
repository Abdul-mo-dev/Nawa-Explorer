// Native C# port of GenOffice packages/ppt2pptx (Apache-2.0), source commit
// f444c55a2ca04a8581bf84645a9f95c64d1c65d3. Modified: bounded managed parsing,
// OpenMcdf container access and native OPC output; no external process runs.
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenMcdf;

namespace Nawa.Documents;

/// <summary>Bounded MS-PPT/OfficeArt import into an editable, macro-free PPTX copy.</summary>
public static partial class NativePptImporter
{
    private const int MaximumSlides = 4096, MaximumShapes = 20000, MaximumDepth = 64;
    private const double EmuPerMaster = 1587.5;
    private static readonly byte[] CompoundMagic = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
    private static readonly string[] DefaultScheme = ["FFFFFF", "000000", "808080", "000000", "00CC99", "3333CC", "CCCCFF", "B2B2B2"];
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ppt" or ".pps" or ".pot";

    public static LegacyOfficeImport Convert(byte[] source, string sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source); cancellationToken.ThrowIfCancellationRequested();
        if (!Supports(sourceName)) throw new DocumentOperationException("UNSUPPORTED_FORMAT", "Native legacy PowerPoint import accepts PPT, PPS and POT files.");
        if (source.Length is < 512 or > 64 * 1024 * 1024 || !source.AsSpan().StartsWith(CompoundMagic)) throw new DocumentOperationException("INVALID_LEGACY_PPT", "The PowerPoint source is not a bounded OLE compound document.");
        using var input = new MemoryStream(source, false); using var root = RootStorage.Open(input, StorageModeFlags.StrictValidation);
        if (root.ContainsEntry("EncryptedPackage") || root.ContainsEntry("EncryptionInfo")) throw Encrypted();
        var document = ReadStream(root, "PowerPoint Document", true)!;
        var user = ReadStream(root, "Current User", false); var pictures = ReadStream(root, "Pictures", false);
        var context = new Context(document, cancellationToken);
        if (user is not null && CurrentUser(user)?.Token == 0xf3d1c4df) throw Encrypted();
        var presentation = ParsePresentation(context, user, pictures);
        if (presentation.Slides.Count == 0) throw new DocumentOperationException("EMPTY_LEGACY_PPT", "The legacy presentation contains no readable slides.");
        var bytes = WritePresentation(context, presentation); cancellationToken.ThrowIfCancellationRequested();
        if (bytes.Length > 64 * 1024 * 1024) throw Limit("The imported presentation exceeds 64 MiB.");
        var validate = new ArchivePackage(bytes); _ = validate.Xml("ppt/presentation.xml");
        var name = EmailReader.SafeFileName(sourceName, 0);
        var warnings = new List<string>
        {
            "Imported an editable PPTX copy using the native C# MS-PPT/OfficeArt engine. The original PPT/PPS/POT file is unchanged; save the copy under a new name.",
            "Legacy slide and master shapes, pictures, text runs, fills and supported geometry are reconstructed. Groups are flattened while preserving their transforms. Fonts can change layout when an original font is unavailable.",
            "Legacy notes, animation timelines, transitions, hyperlinks, embedded OLE behavior, shadows, 3-D effects and unsupported header/footer fields are not recreated. Embedded macro code is never executed or copied. Review format warnings and the converted slides before saving."
        };
        warnings.AddRange(context.Warnings);
        return new(bytes, sourceName, Path.GetExtension(sourceName).ToLowerInvariant(), "slides", ".pptx", Path.GetFileNameWithoutExtension(name) + ".pptx", System.Convert.ToHexStringLower(SHA256.HashData(source)), warnings);
    }
    private static DocumentOperationException Encrypted() => new("ENCRYPTED_DOCUMENT", "Encrypted legacy PowerPoint presentations cannot be imported. Save an unencrypted copy in the original application.");
    private static DocumentOperationException Limit(string message) => new("LEGACY_PPT_LIMIT", message);
    private static DocumentOperationException Corrupt(string message) => new("INVALID_LEGACY_PPT", message);
    private static byte[]? ReadStream(RootStorage root, string name, bool required)
    {
        if (!root.ContainsEntry(name)) { if (required) throw Corrupt("The compound document has no PowerPoint Document stream."); return null; }
        using var stream = root.OpenStream(name); if (stream.Length > 64 * 1024 * 1024) throw Limit("A legacy PowerPoint stream exceeds 64 MiB.");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }
    private sealed class Context(byte[] bytes, CancellationToken token)
    {
        public byte[] Bytes { get; } = bytes; public CancellationToken Token { get; } = token;
        public HashSet<string> Warnings { get; } = new(StringComparer.Ordinal);
        public Dictionary<uint, int> Directory { get; } = []; public Dictionary<uint, uint> MasterIds { get; } = [];
        public Dictionary<int, Master> Masters { get; } = []; public HashSet<uint> VisitingMasters { get; } = [];
        public Dictionary<int, List<LevelStyle>> Styles { get; } = []; public List<string> Fonts { get; } = [];
        public PictureStore Pictures { get; set; } = null!; public double Width { get; set; } = 5760; public double Height { get; set; } = 4320;
        private int records; public long ExpandedMedia;
        public void Step() { if ((++records & 255) == 0) Token.ThrowIfCancellationRequested(); if (records > 2_000_000) throw Limit("The legacy presentation exceeds the record traversal limit."); }
        public void Warn(string value) { if (Warnings.Count < 100) Warnings.Add(value); }
    }
    private readonly record struct Rec(int Version, int Instance, int Type, int Offset, int Length) { public int End => Offset + Length; }
    private static IEnumerable<Rec> Records(byte[] bytes, int from = 0, int? end = null, bool lenient = false)
    {
        var count = 0; var limit = end ?? bytes.Length; if (from < 0 || limit < from || limit > bytes.Length) throw Corrupt("Invalid legacy record boundary.");
        for (var at = from; at + 8L <= limit;)
        {
            if (++count > 1_000_000) throw Limit("One legacy record container exceeds one million entries.");
            var length = U32(bytes, at + 4); if (length > limit - at - 8) { if (lenient) yield break; throw Corrupt("A legacy PowerPoint record extends beyond its container."); }
            var head = U16(bytes, at); var item = new Rec(head & 15, head >> 4, U16(bytes, at + 2), at + 8, (int)length); yield return item; at = item.End;
        }
    }
    private static Rec? At(byte[] bytes, int at)
    {
        if (at < 0 || at + 8L > bytes.Length) return null; var length = U32(bytes, at + 4); if (length > bytes.Length - at - 8) return null;
        var head = U16(bytes, at); return new(head & 15, head >> 4, U16(bytes, at + 2), at + 8, (int)length);
    }
    private static byte[] Payload(byte[] bytes, Rec r) => bytes.AsSpan(r.Offset, r.Length).ToArray();
    private static ushort U16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at, 2));
    private static short I16(byte[] bytes, int at) => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at, 2));
    private static uint U32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at, 4));
    private static int I32(byte[] bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at, 4));
    private static double Fixed(uint value) => unchecked((int)value) / 65536d;
    private static long Round(double value) => checked((long)Math.Round(value, MidpointRounding.AwayFromZero));
    private static string Num(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string RawText(byte[] bytes, Rec r)
    {
        if (r.Length > 4 * 1024 * 1024) throw Limit("One legacy text record exceeds 4 MiB.");
        var text = r.Type is 0xfa0 or 0xfba ? Encoding.Unicode.GetString(bytes, r.Offset, r.Length & ~1) : Encoding.Latin1.GetString(bytes, r.Offset, r.Length);
        const string special = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";
        return string.Concat(text.Select(ch => ch is '\u001e' or '\u001f' ? ' ' : ch >= 0x80 && ch <= 0x9f ? special[ch - 0x80] : ch));
    }
    private readonly record struct Rect(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Right - Left; public double Height => Bottom - Top;
        public double CenterX => (Left + Right) / 2; public double CenterY => (Top + Bottom) / 2;
    }
    private sealed class EscherShape
    {
        public uint Id, Flags; public int Type; public Dictionary<int, uint> Props = []; public Dictionary<int, byte[]> Complex = [];
        public Rect? Anchor, ChildAnchor, GroupBounds; public Rec? TextBox, ClientData; public List<EscherShape> Children = [];
        public EscherShape Copy() => new() { Id = Id, Flags = Flags, Type = Type, Props = new(Props), Complex = new(Complex), Anchor = Anchor, ChildAnchor = ChildAnchor, GroupBounds = GroupBounds, TextBox = TextBox, ClientData = ClientData, Children = Children };
    }
    private sealed record Media(string Mime, string Extension, byte[] Bytes);
    private sealed record Fill(string Kind, string Color = "FFFFFF", double? Alpha = null)
    { public List<(double Position, string Color)> Stops = []; public double Angle; public double[]? Radial; public string? RadialPath; public uint Picture; public bool Tile; public string? Pattern, Background; }
    private sealed record Line(string Color, uint Width, string? Dash, string? Compound);
    private sealed record PathCommand(string Kind, List<(double X, double Y)> Points);
    private sealed record CustomPath(double Width, double Height, List<PathCommand> Commands);
    private sealed class Shape
    {
        public long X, Y, Width, Height; public double Rotation; public bool FlipH, FlipV, IsPicture; public uint Picture;
        public string? Preset, Transparent; public CustomPath? Path; public Dictionary<string, long> Adjust = []; public long[]? Crop;
        public Fill? Fill; public Line? Line; public TextBody? Text;
    }
    private sealed record Slide(List<Shape> Shapes, Fill Background);
    private sealed record Presentation(List<Slide> Slides);
    private sealed record SlideInfo(uint MasterId, bool MasterObjects, bool MasterScheme, bool MasterBackground);
    private sealed class Master
    {
        public List<EscherShape> Shapes = []; public string[]? Scheme; public Dictionary<int, List<LevelStyle>> Styles = [];
        public Dictionary<int, EscherShape> Placeholders = []; public Fill? Background; public SlideInfo? Info;
    }
    private sealed class Outline(int kind)
    {
        public int Kind = kind; public string Text = ""; public Styles? Styles; public Ruler? Ruler;
        public List<TextField> Fields = []; public List<AutoNumber?>? Numbers;
    }
    private sealed record TextField(int Position, string Type);
    private sealed class ShapeContext(Context doc, string[] scheme, Master? master, List<Outline> outline, bool isMaster = false)
    {
        public Context Doc = doc; public string[] Scheme = scheme; public Master? Master = master; public List<Outline> Outline = outline;
        public HashSet<int> Used = []; public bool IsMaster = isMaster; public int Stacked;
    }
}
