using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using OpenMcdf;

namespace Nawa.Documents.Tests;

public sealed class NativeHwpBinaryImportTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    [Theory]
    [InlineData("para-001")]
    [InlineData("test-image")]
    public void RealHwp5AndPairedHwpxPreserveTheSameEditableUnicodeText(string stem)
    {
        var binary = Fixture(stem + ".hwp"); var xml = Fixture(stem + ".hwpx"); var original = SHA256.HashData(binary);
        var result = NativeHwpxImporter.Convert(binary, stem + ".hwp"); var resultXml = NativeHwpxImporter.Convert(xml, stem + ".hwpx");
        var text = Text(result.Bytes); var sourceXml = Part(xml, "Contents/section0.xml"); var expected = string.Concat(sourceXml.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
        Assert.Equal(expected, text); Assert.Equal(Text(resultXml.Bytes), text); Assert.Equal(original, SHA256.HashData(binary)); Assert.Equal(Convert.ToHexStringLower(original), result.SourceHash);
        Assert.Equal("docs", result.Kind); Assert.Equal(".docx", result.TargetExtension); Assert.DoesNotContain("HWP5_IMPORT_UNAVAILABLE", string.Join(" ", result.Warnings)); Validate(result.Bytes); Validate(resultXml.Bytes);
        var body = Part(result.Bytes, "word/document.xml"); var paired = Part(resultXml.Bytes, "word/document.xml"); Assert.Equal(paired.Descendants(W + "drawing").Count(), body.Descendants(W + "drawing").Count());
        if (stem == "test-image") { Assert.Equal(5, body.Descendants(W + "drawing").Count()); Assert.Equal(5, body.Descendants(A + "blip").Count()); using var zip = new ZipArchive(new MemoryStream(result.Bytes)); Assert.Single(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal)); }
        else Assert.Contains("오호라, 건곤", text);
    }
    [Fact]
    public void RealMergedGridAndNestedTablesRemainRealWordCells()
    {
        var result = NativeHwpxImporter.Convert(Fixture("table-001.hwp"), "table.hwp"); var xml = Part(result.Bytes, "word/document.xml"); var table = Assert.Single(xml.Descendants(W + "tbl"));
        Assert.Equal(19, table.Elements(W + "tr").Count()); Assert.Equal(9, table.Element(W + "tblGrid")!.Elements().Count()); Assert.Contains("5월", Text(result.Bytes)); Assert.Contains("품질관리협의체", Text(result.Bytes)); Assert.Contains(xml.Descendants(W + "gridSpan"), e => (string?)e.Attribute(W + "val") == "3"); Validate(result.Bytes);
        var nested = NativeHwpxImporter.Convert(Fixture("inner-table-01.hwp"), "nested.hwp"); var nestedXml = Part(nested.Bytes, "word/document.xml"); Assert.True(nestedXml.Descendants(W + "tbl").Count() >= 2); Assert.Contains("K-water", Text(nested.Bytes)); Assert.Contains(nestedXml.Descendants(W + "tc"), e => e.Descendants(W + "tbl").Any()); Validate(nested.Bytes);
    }
    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public async Task OpeningHangulUsesNativeWordSessionAndProtectsTheOriginal(string extension)
    {
        var source = Fixture("test-image." + extension); var file = Path.Combine(Path.GetTempPath(), "nawa-hangul-" + Guid.NewGuid().ToString("N") + "." + extension);
        var copy = Path.ChangeExtension(file, ".docx");
        try
        {
            await File.WriteAllBytesAsync(file, source); var engine = new DocumentEngine(); await using var session = await engine.OpenAsync(file); var descriptor = session.Descriptor();
            Assert.Equal("docs", descriptor["kind"]!.GetValue<string>()); Assert.Equal("docs", Nawa.Core.Workspace.WorkspaceService.Kind(file)); Assert.True(descriptor["requiresSaveAs"]!.GetValue<bool>()); Assert.Contains("자리차지", (await session.ReadAsync())["text"]!.GetValue<string>());
            Assert.Equal("IMPORT_SOURCE_READ_ONLY", (await Assert.ThrowsAsync<DocumentOperationException>(() => session.SaveAsync())).Code);
            var extracted = await engine.ExtractAsync(file); Assert.Contains("자리차지", extracted["text"]!.GetValue<string>()); Assert.NotEmpty(extracted["blocks"]!.AsArray());
            await session.SaveAsync(copy); Assert.False(session.Descriptor()["requiresSaveAs"]!.GetValue<bool>()); Validate(await File.ReadAllBytesAsync(copy)); Assert.Equal(source, await File.ReadAllBytesAsync(file));
        }
        finally { File.Delete(file); File.Delete(copy); }
    }
    [Fact]
    public async Task DeflatedAndPlainRecordsRetainFormattingAndNeverUseThePreviewAsTheBody()
    {
        foreach (var compressed in new[] { false, true })
        {
            var source = Synthetic(compressed); var result = NativeHwpxImporter.Convert(source, "native.hwp"); var xml = Part(result.Bytes, "word/document.xml"); Assert.Equal("Native Hangul 한국어 日本語 العربية", Text(result.Bytes)); Assert.DoesNotContain("UNTRUSTED PREVIEW", Text(result.Bytes)); Assert.NotEmpty(xml.Descendants(W + "b")); Assert.NotEmpty(xml.Descendants(W + "i")); Assert.Contains(xml.Descendants(W + "color"), e => (string?)e.Attribute(W + "val") == "112233"); Validate(result.Bytes);
            if (compressed)
            {
                var pdf = await NativeDocumentRenderer.RenderPdfAsync("docs", result.Bytes); using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf); Assert.Contains("Native Hangul", parsed.GetPage(1).Text.Normalize(NormalizationForm.FormKC));
                using var bitmap = SkiaSharp.SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdf, 1, 900)); Assert.True(bitmap.Pixels.Count(pixel => Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) < 210) > 100);
            }
        }
    }
    [Theory]
    [InlineData(2u, "ENCRYPTED_DOCUMENT")]
    [InlineData(4u, "RESTRICTED_HWP_DOCUMENT")]
    [InlineData(16u, "ENCRYPTED_DOCUMENT")]
    [InlineData(128u, "SIGNED_DOCUMENT")]
    [InlineData(256u, "ENCRYPTED_DOCUMENT")]
    [InlineData(8192u, "RESTRICTED_HWP_DOCUMENT")]
    public void RestrictedProtectedAndSignedFilesFailBeforeReadingBodyRecords(uint flag, string code)
    { var error = Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Synthetic(false, flag), "protected.hwp")); Assert.Equal(code, error.Code); }
    [Fact]
    public void TruncatedCompressedRecordsBadStylesAndCancellationFailExplicitly()
    {
        Assert.ThrowsAny<Exception>(() => NativeHwpxImporter.Convert(Synthetic(false, body: [66, 0, 240, 255, 0, 0, 0, 127]), "broken.hwp"));
        Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Synthetic(false, body: Record(66, 65, new byte[22])), "deep.hwp"));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel(); Assert.Throws<OperationCanceledException>(() => NativeHwpxImporter.Convert(Fixture("para-001.hwp"), "cancel.hwp", cancellation.Token));
        var old = Encoding.ASCII.GetBytes("HWP Document File V3.00"); Assert.Equal("UNSUPPORTED_HWP_VERSION", Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(old, "old.hwp")).Code);
    }
    [Fact]
    public void TruncatedOptionalPictureEffectHeaderCannotBeReadAsACompleteRecord()
    {
        var source = Fixture("test-image.hwp"); using var original = new MemoryStream(source, false); using var root = RootStorage.Open(original, StorageModeFlags.StrictValidation);
        using var compressed = root.OpenStorage("BodyText").OpenStream("Section0"); using var deflate = new DeflateStream(compressed, CompressionMode.Decompress); using var raw = new MemoryStream(); deflate.CopyTo(raw); var body = raw.ToArray(); var at = 0; var patched = false;
        while (at < body.Length)
        {
            var headerAt = at; var header = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)); at += 4; var size = (int)(header >> 20); if (size == 4095) { size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at))); at += 4; }
            if ((header & 1023) == 85)
            {
                Assert.True(size >= 82); var replacement = body[..(at + 80)].Concat(body[(at + size)..]).ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(replacement.AsSpan(headerAt), (header & 0xfffff) | 80u << 20); body = replacement; patched = true; break;
            }
            at += size;
        }
        Assert.True(patched); using var newBody = new MemoryStream(); using (var encoder = new DeflateStream(newBody, CompressionLevel.SmallestSize, true)) encoder.Write(body);
        using var output = new MemoryStream(); using (var target = RootStorage.Create(output, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            void Copy(Storage from, Storage to, string prefix)
            {
                foreach (var entry in from.EnumerateEntries())
                {
                    if (entry.Type == EntryType.Storage) { Copy(from.OpenStorage(entry.Name), to.CreateStorage(entry.Name), prefix + entry.Name + "/"); continue; }
                    using var destination = to.CreateStream(entry.Name); if (prefix + entry.Name == "BodyText/Section0") destination.Write(newBody.ToArray()); else { using var input = from.OpenStream(entry.Name); input.CopyTo(destination); }
                }
            }
            Copy(root, target, ""); target.Flush(true);
        }
        var error = Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(output.ToArray(), "short-picture.hwp")); Assert.Equal("INVALID_HWP5", error.Code); Assert.Contains("picture-effect header", error.Message);
    }
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyOffice", "hangul-" + name));
    private static string Text(byte[] bytes) => string.Concat(Part(bytes, "word/document.xml").Descendants(W + "t").Select(e => e.Value));
    private static XDocument Part(byte[] bytes, string name) { using var input = new MemoryStream(bytes); using var zip = new ZipArchive(input); using var part = zip.GetEntry(name)!.Open(); return XDocument.Load(part, LoadOptions.PreserveWhitespace); }
    private static void Validate(byte[] bytes) { using var word = WordprocessingDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator().Validate(word).Take(8).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
    private static byte[] Record(int tag, int level, byte[] payload)
    { var longSize = payload.Length >= 4095; var output = new byte[payload.Length + (longSize ? 8 : 4)]; BinaryPrimitives.WriteUInt32LittleEndian(output, (uint)(tag | level << 10 | Math.Min(payload.Length, 4095) << 20)); if (longSize) BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)payload.Length); payload.CopyTo(output, longSize ? 8 : 4); return output; }
    private static byte[] Join(params byte[][] bytes) => bytes.SelectMany(x => x).ToArray();
    private static byte[] Synthetic(bool compressed, uint flags = 0, byte[]? body = null)
    {
        var header = new byte[256]; "HWP Document File"u8.CopyTo(header); BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), 0x05000304); BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), flags | (compressed ? 1u : 0u));
        var props = new byte[26]; BinaryPrimitives.WriteUInt16LittleEndian(props, 1); var charStyle = new byte[74]; Array.Fill(charStyle, (byte)100, 14, 7); BinaryPrimitives.WriteInt32LittleEndian(charStyle.AsSpan(42), 1400); BinaryPrimitives.WriteUInt32LittleEndian(charStyle.AsSpan(46), 3); BinaryPrimitives.WriteUInt32LittleEndian(charStyle.AsSpan(52), 0x00332211); BinaryPrimitives.WriteUInt32LittleEndian(charStyle.AsSpan(60), uint.MaxValue);
        var paraStyle = new byte[54]; BinaryPrimitives.WriteUInt32LittleEndian(paraStyle.AsSpan(0), 4); BinaryPrimitives.WriteInt32LittleEndian(paraStyle.AsSpan(24), 160); BinaryPrimitives.WriteInt32LittleEndian(paraStyle.AsSpan(50), 160);
        var docInfo = Join(Record(16, 0, props), Record(17, 0, new byte[64]), Record(21, 1, charStyle), Record(25, 1, paraStyle));
        const string text = "Native Hangul 한국어 日本語 العربية\r"; var paragraph = new byte[24]; BinaryPrimitives.WriteUInt32LittleEndian(paragraph, (uint)text.Length); BinaryPrimitives.WriteUInt16LittleEndian(paragraph.AsSpan(12), 1);
        body ??= Join(Record(66, 0, paragraph), Record(67, 1, Encoding.Unicode.GetBytes(text)), Record(68, 1, new byte[8]));
        byte[] Encode(byte[] bytes) { if (!compressed) return bytes; using var output = new MemoryStream(); using (var deflater = new DeflateStream(output, CompressionLevel.SmallestSize, true)) deflater.Write(bytes); return output.ToArray(); }
        using var stream = new MemoryStream(); using (var root = RootStorage.Create(stream, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        { using (var item = root.CreateStream("FileHeader")) item.Write(header); using (var item = root.CreateStream("DocInfo")) item.Write(Encode(docInfo)); var folder = root.CreateStorage("BodyText"); using (var item = folder.CreateStream("Section0")) item.Write(Encode(body)); using (var item = root.CreateStream("PrvText")) item.Write(Encoding.Unicode.GetBytes("UNTRUSTED PREVIEW must never become body content")); root.Flush(true); }
        return stream.ToArray();
    }
}
