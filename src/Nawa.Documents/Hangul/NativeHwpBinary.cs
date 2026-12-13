// Managed HWP 5.x reader written against Hancom's public HWP 5.0 revision 1.3 specification.
// 본 제품은 한글과컴퓨터의 글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다.
// No rhwp/Rust/WASM, Hangul automation, external converter or process execution.
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using OpenMcdf;

namespace Nawa.Documents;

public static partial class NativeHwpxImporter
{
    private static LegacyOfficeImport ConvertBinary(byte[] source, string name, CancellationToken token)
    {
        using var input = new MemoryStream(source, false); using var storage = RootStorage.Open(input, StorageModeFlags.StrictValidation);
        var reader = new BinaryHangul(storage, token); var package = reader.Read(); return ConvertPackage(package, source, name, token);
    }
    private sealed class BinaryRecord(int tag, int level, ReadOnlyMemory<byte> data)
    {
        public int Tag = tag, Level = level; public ReadOnlyMemory<byte> Data = data; public List<BinaryRecord> Children = [];
        public IEnumerable<BinaryRecord> Descendants() { foreach (var child in Children) { yield return child; foreach (var item in child.Descendants()) yield return item; } }
    }
    private sealed class HwpBytes(ReadOnlyMemory<byte> bytes)
    {
        public int Position; public int Length => bytes.Length; public int Remaining => bytes.Length - Position;
        public ReadOnlySpan<byte> Span => bytes.Span;
        public void Require(int at, int count) { if (at < 0 || count < 0 || at > Length - count) throw BinaryBad("A binary Hangul record is truncated."); }
        public byte Byte(int at) { Require(at, 1); return Span[at]; }
        public ushort U16(int at) { Require(at, 2); return BinaryPrimitives.ReadUInt16LittleEndian(Span.Slice(at, 2)); }
        public short I16(int at) { Require(at, 2); return BinaryPrimitives.ReadInt16LittleEndian(Span.Slice(at, 2)); }
        public uint U32(int at) { Require(at, 4); return BinaryPrimitives.ReadUInt32LittleEndian(Span.Slice(at, 4)); }
        public int I32(int at) { Require(at, 4); return BinaryPrimitives.ReadInt32LittleEndian(Span.Slice(at, 4)); }
        public ushort Next16() { var n = U16(Position); Position += 2; return n; }
        public uint Next32() { var n = U32(Position); Position += 4; return n; }
        public string Text(int count) { if (count > 32767) throw Limit("A binary Hangul string is too long."); Require(Position, count * 2); var text = Encoding.Unicode.GetString(Span.Slice(Position, count * 2)); Position += count * 2; return Clean(text); }
        public string SizedText() => Text(Next16());
    }
    private static DocumentOperationException BinaryBad(string message) => new("INVALID_HWP5", message);
    private static string ControlId(ReadOnlySpan<byte> data) => data.Length < 4 ? "" : new string([(char)data[3], (char)data[2], (char)data[1], (char)data[0]]);
    private static string HwpColor(uint value) => "#" + (value & 255).ToString("X2", CultureInfo.InvariantCulture) + ((value >> 8) & 255).ToString("X2", CultureInfo.InvariantCulture) + ((value >> 16) & 255).ToString("X2", CultureInfo.InvariantCulture);
    private static XElement H(string name, params object?[] values) => new(name, values);
    private static XAttribute At(string name, object value) => new(name, value);
    private sealed partial class BinaryHangul(Storage storage, CancellationToken token)
    {
        private readonly Dictionary<string, int> warnings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> binaries = new(StringComparer.Ordinal);
        private readonly Dictionary<int, string> binaryIds = [];
        private uint version; private bool compressed; private long expanded; private int recordCount, work; private ushort sectionCount, pageStart;
        private int characterCount, paragraphStyleCount; private readonly List<(int Paragraph, int Character)> namedStyles = [];
        private void Step() { token.ThrowIfCancellationRequested(); if (++work > 500000) throw Limit("Binary Hangul conversion exceeds its 500,000-element work budget."); }
        private void Warn(string name, int count = 1) { if (warnings.Count < 100 || warnings.ContainsKey(name)) warnings[name] = warnings.GetValueOrDefault(name) + count; }
        public HwpxPackage Read()
        {
            ValidateStorage(storage, 0); var header = ReadStream(storage, "FileHeader", false); var h = new HwpBytes(header);
            if (header.Length < 256 || !header.AsSpan(0, 32).StartsWith("HWP Document File"u8)) throw BinaryBad("This compound document has no valid HWP FileHeader.");
            version = h.U32(32); if (version >> 24 != 5) throw new DocumentOperationException("UNSUPPORTED_HWP_VERSION", "Native binary Hangul import supports HWP 5.x. Save older HWP 3 documents as HWPX first.");
            var flags = h.U32(36); compressed = (flags & 1) != 0;
            if ((flags & ((1u << 1) | (1u << 4) | (1u << 8) | (1u << 10))) != 0) throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Password, DRM or certificate-encrypted Hangul documents cannot be imported. Obtain an unprotected copy from its owner.");
            if ((flags & (1u << 2)) != 0) throw new DocumentOperationException("RESTRICTED_HWP_DOCUMENT", "Distribution-only Hangul documents are not converted; obtain an editable source from its owner.");
            if ((flags & ((1u << 7) | (1u << 9))) != 0) throw new DocumentOperationException("SIGNED_DOCUMENT", "Signed Hangul files are not converted because conversion would discard their signatures.");
            if ((flags & 0xfffc0000u) != 0) Warn("unknown newer document flags require source comparison");
            if ((flags & (1u << 3)) != 0) Warn("scripts are not copied or executed"); if ((flags & (1u << 6)) != 0) Warn("document history is not retained"); if ((flags & (1u << 14)) != 0) Warn("track-change metadata is not retained; review the reconstructed visible text");
            if ((flags & (1u << 13)) != 0) throw new DocumentOperationException("RESTRICTED_HWP_DOCUMENT", "Personal-information-protected Hangul documents need an unrestricted editable source before import.");
            var records = Records(ReadStream(storage, "DocInfo", compressed)); var head = ReadBinaryStyles(records);
            if (!storage.TryGetEntryInfo("BodyText", out var bodyInfo) || bodyInfo.Type != EntryType.Storage) throw BinaryBad("The HWP document has no editable BodyText storage.");
            var body = storage.OpenStorage("BodyText"); var entries = body.EnumerateEntries().Where(e => e.Type == EntryType.Stream && e.Name.StartsWith("Section", StringComparison.Ordinal)).Select(e => (Entry: e, Index: ParseSection(e.Name))).OrderBy(e => e.Index).ToArray();
            if (entries.Length is < 1 or > 1024 || entries.Select(e => e.Index).Distinct().Count() != entries.Length || entries.Where((entry, index) => entry.Index != index).Any()) throw BinaryBad("The HWP body sections are missing, repeated or out of range.");
            if (sectionCount != 0 && sectionCount != entries.Length) throw BinaryBad("The HWP document section count does not match its body streams.");
            var sections = new List<XDocument>(); foreach (var entry in entries)
            {
                Step(); var section = H("sec"); foreach (var record in Records(ReadStream(body, entry.Entry.Name, compressed)))
                { if (record.Tag == 66) section.Add(BinaryParagraph(record, 0)); else Warn("unrecognized top-level body record " + record.Tag); }
                if (!section.Elements().Any()) section.Add(H("p", H("run", At("charPrIDRef", 0), H("t", "")))); sections.Add(new(section));
            }
            var package = new HwpxPackage(new XDocument(head), sections, binaries);
            foreach (var warning in warnings.OrderBy(x => x.Key, StringComparer.Ordinal)) package.AdditionalWarnings.Add("Binary Hangul import: " + warning.Key + " (" + warning.Value + ").");
            package.AdditionalWarnings.Add("HWP 5.x records are reconstructed as editable Word paragraphs, tables and embedded pictures; the binary source, scripts and OLE behavior are never executed or overwritten.");
            return package;
        }
        private static int ParseSection(string name) => int.TryParse(name.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 0 and < 1024 ? number : throw BinaryBad("Invalid HWP body section name.");
        private void ValidateStorage(Storage parent, int depth)
        {
            if (depth > 32) throw Limit("The Hangul compound storage is nested too deeply.");
            foreach (var item in parent.EnumerateEntries()) { Step(); if (work > 10000) throw Limit("The Hangul compound document has too many storage entries."); if (item.Length > DocumentEngine.MaximumDocumentBytes || item.Length < 0) throw Limit("A Hangul compound stream exceeds 64 MiB."); if (item.Type == EntryType.Storage) ValidateStorage(parent.OpenStorage(item.Name), depth + 1); }
        }
        private byte[] ReadStream(Storage parent, string name, bool deflate)
        {
            Step(); if (!parent.TryGetEntryInfo(name, out var info) || info.Type != EntryType.Stream) throw BinaryBad("The Hangul document is missing the " + name + " stream.");
            using var source = parent.OpenStream(name); if (source.Length > DocumentEngine.MaximumDocumentBytes) throw Limit("A Hangul stream exceeds 64 MiB.");
            using var decoded = deflate ? new DeflateStream(source, CompressionMode.Decompress, true) : null; Stream input = decoded is null ? source : decoded;
            using var output = new MemoryStream(); var buffer = new byte[65536]; int read;
            while ((read = input.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); expanded += read; if (output.Length + read > DocumentEngine.MaximumDocumentBytes || expanded > MaximumExpanded) throw Limit("Decompressed Hangul streams exceed the 128 MiB import budget."); output.Write(buffer, 0, read); }
            return output.ToArray();
        }
        private List<BinaryRecord> Records(byte[] bytes)
        {
            var result = new List<BinaryRecord>(); var stack = new List<BinaryRecord>(); var data = new HwpBytes(bytes); var at = 0;
            while (at < bytes.Length)
            {
                token.ThrowIfCancellationRequested(); if (++recordCount > 2_000_000) throw Limit("The Hangul document has too many binary records."); var header = data.U32(at); at += 4; var length = (long)(header >> 20); if (length == 4095) { length = data.U32(at); at += 4; }
                if (length > bytes.Length - at) throw BinaryBad("A Hangul record exceeds its containing stream."); var level = (int)((header >> 10) & 1023); if (level > 64) throw Limit("The Hangul record nesting exceeds 64 levels.");
                var record = new BinaryRecord((int)(header & 1023), level, bytes.AsMemory(at, (int)length)); at += (int)length;
                while (stack.Count > 0 && stack[^1].Level >= level) stack.RemoveAt(stack.Count - 1);
                if (stack.Count == 0) result.Add(record); else stack[^1].Children.Add(record); stack.Add(record);
            }
            return result;
        }
        private static IEnumerable<BinaryRecord> Flat(IEnumerable<BinaryRecord> roots) { foreach (var item in roots) { yield return item; foreach (var child in item.Descendants()) yield return child; } }
        private static IEnumerable<BinaryRecord> TopParagraphs(BinaryRecord node)
        { foreach (var child in node.Children) { if (child.Tag == 66) yield return child; else foreach (var paragraph in TopParagraphs(child)) yield return paragraph; } }
    }
}
