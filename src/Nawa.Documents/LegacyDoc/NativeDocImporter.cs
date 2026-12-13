// Native C# port of GenOffice packages/doc2docx (Apache-2.0), exact source
// f444c55a2ca04a8581bf84645a9f95c64d1c65d3. See source-provenance.json.
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenMcdf;
using ProEdit.Documents;

namespace Nawa.Documents;

/// <summary>Bounded native MS-DOC import. Builds a new DOCX; source bytes, fields and macros are never executed.</summary>
public static partial class NativeDocImporter
{
    private const int MaximumCharacters = 16 * 1024 * 1024, MaximumRecords = 1_000_000;
    private static readonly byte[] Magic = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = ArchivePackage.RelationshipIds;
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".doc" or ".dot";

    public static LegacyOfficeImport Convert(byte[] source, string sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source); cancellationToken.ThrowIfCancellationRequested();
        if (!Supports(sourceName)) throw new DocumentOperationException("UNSUPPORTED_FORMAT", "Native legacy Word import accepts DOC and DOT documents.");
        if (source.Length is < 512 or > 64 * 1024 * 1024 || !source.AsSpan().StartsWith(Magic)) throw Corrupt("The Word source is not a bounded OLE compound document.");
        using var input = new MemoryStream(source, false); using var root = RootStorage.Open(input, StorageModeFlags.StrictValidation);
        if (root.ContainsEntry("EncryptedPackage") || root.ContainsEntry("EncryptionInfo")) throw Encrypted();
        var word = Stream(root, "WordDocument", true)!; var fib = ReadFib(word);
        var table = Stream(root, fib.OneTable ? "1Table" : "0Table", true)!;
        var reader = new Reader(word, table, Stream(root, "Data", false) ?? [], fib, cancellationToken);
        var bytes = reader.Import(); cancellationToken.ThrowIfCancellationRequested();
        if (bytes.Length > 64 * 1024 * 1024) throw Limit("The imported Word document exceeds 64 MiB.");
        var name = EmailReader.SafeFileName(sourceName, 0);
        return new(bytes, sourceName, Path.GetExtension(sourceName).ToLowerInvariant(), "docs", ".docx", Path.GetFileNameWithoutExtension(name) + ".docx",
            System.Convert.ToHexStringLower(SHA256.HashData(source)), ["Imported an editable DOCX copy using the native C# MS-DOC engine. The original DOC/DOT file is unchanged; save the copy under a new name.",
                "Binary styles, paragraph and character formatting, tables, numbering, sections, headers, footers, notes and supported pictures are reconstructed. Review pagination and unavailable original fonts before saving. Macro code and embedded OLE behavior are never executed or copied.", .. reader.Warnings]);
    }
    private static DocumentOperationException Corrupt(string message) => new("INVALID_LEGACY_DOC", message);
    private static DocumentOperationException Limit(string message) => new("LEGACY_DOC_LIMIT", message);
    private static DocumentOperationException Encrypted() => new("ENCRYPTED_DOCUMENT", "Encrypted or obfuscated legacy Word documents cannot be imported. Save an unencrypted copy in the original application.");
    private static byte[]? Stream(RootStorage root, string name, bool required)
    {
        if (!root.ContainsEntry(name)) { if (required) throw Corrupt("The compound document is missing its " + name + " stream."); return null; }
        using var stream = root.OpenStream(name); if (stream.Length > 64 * 1024 * 1024) throw Limit("A legacy Word stream exceeds 64 MiB.");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }
    private readonly record struct Pair(int Offset, int Length);
    private sealed record Fib(bool OneTable, int[] Stories, Pair[] Pairs, ushort Language)
    {
        public Pair Pair(int index) => index < Pairs.Length ? Pairs[index] : default;
        public int Body => Stories[0];
        public int Start(int story) => Stories.Take(story).Sum();
    }
    private static Fib ReadFib(byte[] bytes)
    {
        Require(bytes, 0, 34, "FIB header"); if (U16(bytes, 0) != 0xa5ec) throw Corrupt("The Word stream has an invalid FIB signature.");
        var version = U16(bytes, 2); if (version is < 0xc1 or > 0x112) throw new DocumentOperationException("UNSUPPORTED_LEGACY_DOC", "This native converter supports Word 97–2003 binary DOC/DOT files. Word 6/95 documents must first be saved as Word 97–2003 or RTF.");
        var flags = U16(bytes, 10); if ((flags & 0x8100) != 0) throw Encrypted();
        var at = checked(34 + U16(bytes, 32) * 2); Require(bytes, at, 2, "FIB long word count"); var count = U16(bytes, at); at += 2;
        if (count < 11 || count > 1024) throw Corrupt("The FIB story-length array is invalid."); Require(bytes, at, count * 4, "FIB story lengths");
        var stories = new[] { 3, 4, 5, 7, 8, 9, 10 }.Select(i => Int(U32(bytes, at + i * 4), "story length")).ToArray();
        if (stories.Sum(x => (long)x) > MaximumCharacters) throw Limit("Legacy Word text exceeds 16 million UTF-16 characters.");
        at += count * 4; Require(bytes, at, 2, "FIB pair count"); var pairsCount = U16(bytes, at); at += 2;
        if (pairsCount is < 34 or > 1024) throw Corrupt("The FIB table directory has an invalid length."); Require(bytes, at, pairsCount * 8, "FIB table directory");
        var pairs = new Pair[pairsCount]; for (var i = 0; i < pairs.Length; i++) { var length = Int(U32(bytes, at + i * 8 + 4), "table length"); pairs[i] = new(length == 0 ? 0 : Int(U32(bytes, at + i * 8), "table offset"), length); }
        return new((flags & 0x0200) != 0, stories, pairs, U16(bytes, 6));
    }
    private static int Int(uint value, string description) => value > int.MaxValue ? throw Corrupt("A " + description + " exceeds the supported range.") : (int)value;
    private static void Require(byte[] bytes, int start, int length, string where)
    { if (start < 0 || length < 0 || start > bytes.Length - length) throw Corrupt("The " + where + " extends beyond its containing stream."); }
    private static ushort U16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at, 2));
    private static short I16(byte[] bytes, int at) => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at, 2));
    private static uint U32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at, 4));
    private static int I32(byte[] bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at, 4));
    private static XElement E(string name, params object?[] content) => new(W + name, content);
    private static XElement V(string name, object value) => E(name, new XAttribute(W + "val", value));
    private static string XmlSafe(string text) => string.Concat(text.EnumerateRunes().Where(r => r.Value is 9 or 10 or 13 || r.Value >= 32 && r.Value is not 0xfffe and not 0xffff).Select(r => r.ToString()));

    private readonly record struct Piece(int Start, int End, int Offset, bool Compressed);
    private sealed record FormatRun(int Start, int End, int Style, byte[] Sprms);
    private readonly record struct Sprm(ushort Code, byte[] Data);
    private sealed partial class Reader(byte[] word, byte[] table, byte[] data, Fib fib, CancellationToken ct)
    {
        public HashSet<string> Warnings { get; } = new(StringComparer.Ordinal);
        private readonly List<Piece> pieces = []; private readonly List<FormatRun> chpx = [], papx = [];
        private string text = ""; private int records;
        private readonly ArchivePackage package = new(NativeWordDocumentCodec.Save(new Document()));
        private string currentPart = "word/document.xml";
        private int relationshipSequence, drawingSequence;
        private void Step() { if ((++records & 255) == 0) ct.ThrowIfCancellationRequested(); if (records > MaximumRecords) throw Limit("The Word file exceeds one million parsed records."); }
        private void Warn(string value) { if (Warnings.Count < 100) Warnings.Add(value); }
        private Pair TablePair(int index)
        { var pair = fib.Pair(index); if (pair.Length != 0) Require(table, pair.Offset, pair.Length, "FIB table " + index); return pair; }
        private byte[] Bytes(int index) { var p = TablePair(index); return table.AsSpan(p.Offset, p.Length).ToArray(); }
        private string Relation(string type, string target)
        { var id = "legacy" + (++relationshipSequence).ToString(CultureInfo.InvariantCulture); package.AddRelationship(currentPart, id, R.NamespaceName + "/" + type, target); return id; }
        public byte[] Import()
        {
            ReadPieces(); ReadFkp(12, chpx, false); ReadFkp(13, papx, true); ReadFonts(); ReadStyles(); ReadSections(); ReadNumbering(); ReadNotes(); ReadComments(); ReadImages(); ReadDrawings(); WriteAuxiliaryStories();
            var body = E("body", BuildStory(0, fib.Body)); AttachSections(body);
            package.SetXml("word/document.xml", new XDocument(new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "wp", Wp), new XAttribute(XNamespace.Xmlns + "pic", Pic), body)));
            WriteStyles(); WriteSettings(); ct.ThrowIfCancellationRequested(); return package.Build();
        }
        private void ReadPieces()
        {
            var pair = TablePair(33); if (pair.Length == 0) throw Corrupt("The Word file has no CLX text piece table.");
            var end = pair.Offset + pair.Length; var at = pair.Offset;
            while (at < end && table[at] == 1) { Require(table, at, 3, "CLX property record"); var n = U16(table, at + 1); if (n > end - at - 3) throw Corrupt("A CLX property record is truncated."); at += 3 + n; Step(); }
            if (at + 5 > end || table[at] != 2) throw Corrupt("The CLX has no text piece descriptor."); var length = Int(U32(table, at + 1), "CLX length"); at += 5;
            if (length < 4 || (length - 4) % 12 != 0 || length > end - at) throw Corrupt("The CLX piece directory is malformed.");
            var count = (length - 4) / 12; if (count > 200_000) throw Limit("The Word file has too many text pieces.");
            var allEnd = Int(U32(table, at + count * 4), "last text CP"); if (allEnd < fib.Body || allEnd > MaximumCharacters) throw Corrupt("The text pieces do not cover the declared body or exceed the text limit.");
            var output = new StringBuilder(allEnd); const string high = "€\ufffd‚ƒ„…†‡ˆ‰Š‹Œ\ufffdŽ\ufffd\ufffd‘’“”•–—˜™š›œ\ufffdžŸ";
            for (var i = 0; i < count; i++)
            {
                Step(); var start = Int(U32(table, at + i * 4), "piece CP"); var stop = Int(U32(table, at + (i + 1) * 4), "piece CP");
                if (start != output.Length || stop <= start) throw Corrupt("The text-piece CP ranges are not contiguous and increasing.");
                var raw = U32(table, at + (count + 1) * 4 + i * 8 + 2); if ((raw & 0x80000000) != 0) throw Corrupt("A text piece has an invalid reserved address bit.");
                var compressed = (raw & 0x40000000) != 0; var offset = Int(raw & 0x3fffffff, "piece address");
                if (compressed) { if ((offset & 1) != 0) throw Corrupt("A compressed text piece has an odd address."); offset /= 2; }
                Require(word, offset, checked((stop - start) * (compressed ? 1 : 2)), "text piece"); pieces.Add(new(start, stop, offset, compressed));
                if (compressed) for (var j = 0; j < stop - start; j++) { var value = word[offset + j]; output.Append(value is >= 0x80 and <= 0x9f ? high[value - 0x80] : (char)value); }
                else output.Append(Encoding.Unicode.GetString(word, offset, (stop - start) * 2));
            }
            text = output.ToString(); if (text.Length < fib.Stories.Sum()) throw Corrupt("The text pieces do not cover all declared Word stories.");
        }
        private void ReadFkp(int index, List<FormatRun> output, bool paragraph)
        {
            var pair = TablePair(index); if (pair.Length == 0) return;
            if (pair.Length < 4 || (pair.Length - 4) % 8 != 0) throw Corrupt("A formatting page directory is malformed."); var count = (pair.Length - 4) / 8;
            var seen = new HashSet<int>();
            for (var i = 0; i < count; i++)
            {
                var page = checked((int)(U32(table, pair.Offset + (count + 1) * 4 + i * 4) & 0x3fffff) * 512); if (!seen.Add(page)) continue;
                Require(word, page, 512, "formatting page"); var runCount = word[page + 511];
                if (runCount > (paragraph ? 29 : 101)) throw Corrupt("A formatting page has too many runs.");
                for (var j = 0; j < runCount; j++)
                {
                    Step(); var start = Int(U32(word, page + j * 4), "formatting run"); var stop = Int(U32(word, page + (j + 1) * 4), "formatting run");
                    if (stop < start) throw Corrupt("A formatting run has reversed bounds.");
                    var pos = word[page + (runCount + 1) * 4 + j * (paragraph ? 13 : 1)] * 2; var style = 0; byte[] sprms = [];
                    if (pos != 0)
                    {
                        if (pos < (runCount + 1) * 4 + runCount * (paragraph ? 13 : 1) || pos >= 511) throw Corrupt("A formatting record points outside its page's property data area.");
                        var rawSize = word[page + pos]; var header = 1; int n;
                        if (paragraph && rawSize == 0) { if (pos + 2 > 511) throw Corrupt("A paragraph property record is truncated."); header = 2; n = word[page + pos + 1] * 2; }
                        else n = paragraph ? rawSize * 2 - 1 : rawSize;
                        if (n < 0 || pos + header + n > 511) throw Corrupt("A formatting property record exceeds its page.");
                        if (paragraph) { if (n < 2) throw Corrupt("A paragraph style index is missing."); style = U16(word, page + pos + header); header += 2; n -= 2; }
                        sprms = word.AsSpan(page + pos + header, n).ToArray(); if (paragraph) sprms = ExpandPapx(sprms);
                    }
                    output.Add(new(start, stop, style, sprms));
                }
            }
            output.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
        private byte[] ExpandPapx(byte[] input)
        {
            foreach (var s in Sprms(input)) if (s.Code is 0x6645 or 0x6646 && s.Data.Length >= 4)
            {
                var at = Int(U32(s.Data, 0), "large paragraph property address"); Require(data, at, 2, "large paragraph properties"); var n = U16(data, at); Require(data, at + 2, n, "large paragraph properties"); return data.AsSpan(at + 2, n).ToArray();
            }
            return input;
        }
        private IEnumerable<Sprm> Sprms(byte[] bytes)
        {
            for (var at = 0; at < bytes.Length;)
            {
                Step(); if (at + 2 > bytes.Length) { Warn("One truncated legacy formatting property was omitted."); yield break; }
                var code = U16(bytes, at); at += 2; var spra = code >> 13; var n = spra switch { 0 or 1 => 1, 2 or 4 or 5 => 2, 3 => 4, 7 => 3, _ => 0 };
                if (spra == 6)
                {
                    if (code is 0xd608 or 0xc615)
                    { if (at + 2 > bytes.Length) { Warn("A variable legacy property is truncated."); yield break; } n = U16(bytes, at) - 1; at += 2; }
                    else { if (at >= bytes.Length) { Warn("A variable legacy property is truncated."); yield break; } n = bytes[at++]; }
                }
                if (n < 0 || n > bytes.Length - at) { Warn("A legacy formatting property exceeded its record; later properties in that record were omitted."); yield break; }
                yield return new(code, bytes.AsSpan(at, n).ToArray()); at += n;
            }
        }
        private int Fc(int cp)
        {
            if (pieces.Count == 0) throw Corrupt("There is no text piece."); var lo = 0; var hi = pieces.Count - 1;
            while (lo <= hi) { var mid = (lo + hi) / 2; var p = pieces[mid]; if (cp < p.Start) hi = mid - 1; else if (cp >= p.End) lo = mid + 1; else return p.Offset + (cp - p.Start) * (p.Compressed ? 1 : 2); }
            throw Corrupt("A story points outside the text pieces.");
        }
        private static FormatRun? At(List<FormatRun> runs, int fc)
        {
            var lo = 0; var hi = runs.Count - 1;
            while (lo <= hi) { var mid = (lo + hi) / 2; var run = runs[mid]; if (fc < run.Start) hi = mid - 1; else if (fc >= run.End) lo = mid + 1; else return run; } return null;
        }
        private FormatRun? CharacterAt(int cp) => cp >= 0 && cp < text.Length ? At(chpx, Fc(cp)) : null;
        private FormatRun? ParagraphAt(int cp) => cp >= 0 && cp < text.Length ? At(papx, Fc(cp)) : null;
    }
}
