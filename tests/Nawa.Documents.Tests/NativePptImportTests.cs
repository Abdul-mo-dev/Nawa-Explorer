using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using OpenMcdf;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class NativePptImportTests
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    [Fact]
    public async Task RealPowerPointFixtureBecomesEditableNativeSlidesWithoutExternalConverter()
    {
        var source = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyOffice", "legacy-sample.ppt")); var before = SHA256.HashData(source);
        var result = NativePptImporter.Convert(source, "original.ppt"); Assert.Equal(before, SHA256.HashData(source)); Assert.Equal(Convert.ToHexStringLower(before), result.SourceHash); Assert.Equal("original.pptx", result.SuggestedName);
        using var input = new MemoryStream(result.Bytes); using var document = PresentationDocument.Open(input, false); var root = document.PresentationPart!.Presentation!;
        Assert.Equal(10080625, root.SlideSize!.Cx!.Value); Assert.Equal(5670550, root.SlideSize.Cy!.Value); var ids = root.SlideIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideId>().ToArray(); Assert.Equal(2, ids.Length);
        var first = (SlidePart)document.PresentationPart.GetPartById(ids[0].RelationshipId!); var second = (SlidePart)document.PresentationPart.GetPartById(ids[1].RelationshipId!);
        Assert.Contains("Legacy PPT title", first.Slide!.InnerText); Assert.Contains("First slide body", first.Slide!.InnerText); Assert.Contains("Second legacy slide", second.Slide!.InnerText);
        Assert.Empty(new OpenXmlValidator().Validate(document).Take(10));
        var renderedPdf = await NativeDocumentRenderer.RenderPdfAsync("slides", result.Bytes);
        using (var parsedPdf = UglyToad.PdfPig.PdfDocument.Open(renderedPdf)) Assert.Contains("Legacy PPT title", parsedPdf.GetPage(1).Text.Normalize(NormalizationForm.FormKC));
        using (var raster = SKBitmap.Decode(await PdfRendering.RenderPageAsync(renderedPdf, 1, 800))) Assert.True(raster.Pixels.Count(pixel => Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) < 220) > 100, "The imported slide must render visible content.");
        var file = Path.Combine(Path.GetTempPath(), "nawa-native-ppt-" + Guid.NewGuid().ToString("N") + ".ppt");
        try
        {
            await File.WriteAllBytesAsync(file, source); await using var session = await new DocumentEngine().OpenAsync(file); var descriptor = session.Descriptor();
            Assert.True(descriptor["requiresSaveAs"]!.GetValue<bool>()); Assert.Equal("slides", descriptor["kind"]!.GetValue<string>()); Assert.Contains("Legacy PPT title", (await session.ReadAsync())["text"]!.GetValue<string>());
            Assert.Equal(source, await File.ReadAllBytesAsync(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void CurrentEditDirectoryWinsAndStaleGenerationDoesNotLeak()
    {
        var parts = new List<byte[]>(); var length = 0; var previousEdit = 0; var currentEdit = 0;
        void Add(byte[] bytes) { parts.Add(bytes); length += bytes.Length; }
        foreach (var text in new[] { "STALE hidden save", "CURRENT 日本語 العربية" })
        {
            var docOffset = length; Add(Document(R(0xff0, R(0x3f3, Join(U32(2), U32(0), U32(1), U32(256), U32(0))), 0, 15)));
            var slideOffset = length; Add(Slide(Shape(text)));
            var persist = length; Add(R(0x1772, Join(U32(1 | 1 << 20), U32((uint)docOffset), U32(2 | 1 << 20), U32((uint)slideOffset))));
            currentEdit = length; Add(R(0xff5, Join(U32(0), U32(0x030000f4), U32((uint)previousEdit), U32((uint)persist), U32(1), U32(3), U32(0)))); previousEdit = currentEdit;
        }
        var user = R(0xff6, Join(U32(0x14), U32(0xe391c05f), U32((uint)currentEdit), U32(0), U32(0)));
        var result = NativePptImporter.Convert(Archive(Join(parts.ToArray()), user), "current.pps"); var slide = Slides(result.Bytes).Single();
        Assert.Contains("CURRENT 日本語 العربية", string.Concat(slide.Descendants(A + "t").Select(x => x.Value))); Assert.DoesNotContain("STALE", slide.ToString());
    }

    [Fact]
    public void NativeShapesCarryGeometryFillLineAndFormattedEditableUnicodeText()
    {
        const string content = "日本語 العربية & styled";
        var style = R(0xfa1, Join(U32((uint)content.Length + 1), U16(0), U32(0x801), U16(1), U16(2), U32((uint)content.Length + 1), U32(0x60003), U16(3), U16(28), U32(0xfe332211)));
        var shape = Shape(content, 3, new() { [0x181] = 0x008000, [0x1c0] = 0x0000ff, [0x1cb] = 25400, [0x1ce] = 6, [0x1cd] = 1 }, anchor: [100, 200, 1800, 900], extraText: style);
        var result = NativePptImporter.Convert(Flat(Slide(shape)), "styled.pot"); var xml = Slides(result.Bytes).Single();
        var properties = xml.Descendants(P + "spPr").Single(); Assert.Equal("ellipse", properties.Element(A + "prstGeom")!.Attribute("prst")!.Value);
        Assert.Equal("317500", properties.Element(A + "xfrm")!.Element(A + "off")!.Attribute("x")!.Value); Assert.Equal("008000", properties.Element(A + "solidFill")!.Element(A + "srgbClr")!.Attribute("val")!.Value);
        Assert.Equal("FF0000", properties.Element(A + "ln")!.Element(A + "solidFill")!.Element(A + "srgbClr")!.Attribute("val")!.Value); Assert.Equal("dash", properties.Element(A + "ln")!.Element(A + "prstDash")!.Attribute("val")!.Value); Assert.Equal("dbl", properties.Element(A + "ln")!.Attribute("cmpd")!.Value);
        var paragraph = xml.Descendants(A + "pPr").Single(); Assert.Equal("r", paragraph.Attribute("algn")!.Value); Assert.NotNull(paragraph.Element(A + "buChar"));
        var run = xml.Descendants(A + "rPr").First(); Assert.Equal("1", run.Attribute("b")!.Value); Assert.Equal("1", run.Attribute("i")!.Value); Assert.Equal("2800", run.Attribute("sz")!.Value); Assert.Equal(content, xml.Descendants(A + "t").Single().Value);
        Validate(result.Bytes);
    }

    [Theory]
    [InlineData(0, false, 1200, 300)]
    [InlineData(0, true, 2000, 300)]
    [InlineData(90, false, 2000, 0)]
    public void GroupCoordinateSpaceRotationAndMirrorAreBakedIntoEditableMembers(int rotation, bool flip, int expectedX, int expectedY)
    {
        var group = C(0xf003,
            C(0xf004, R(0xf009, Join(U32(0), U32(0), U32(1000), U32(1000))), Fsp(0, (uint)(0x201 | (flip ? 0x40 : 0))), Opt(new() { [4] = (uint)(rotation * 65536) }), Anchor([100, 1000, 3000, 1100])),
            C(0xf004, Fsp(202, 0xa02), R(0xf00f, Join(U32(100), U32(200), U32(500), U32(600))), TextBox("Grouped")));
        var result = NativePptImporter.Convert(Flat(Slide(group)), "group.ppt"); var shape = Slides(result.Bytes).Single().Descendants(P + "sp").Single(); var xfrm = shape.Element(P + "spPr")!.Element(A + "xfrm")!;
        Assert.Equal((expectedX * 1587.5).ToString("0", System.Globalization.CultureInfo.InvariantCulture), xfrm.Element(A + "off")!.Attribute("x")!.Value);
        Assert.Equal((expectedY * 1587.5).ToString("0", System.Globalization.CultureInfo.InvariantCulture), xfrm.Element(A + "off")!.Attribute("y")!.Value);
        Assert.Equal(flip ? "1" : null, (string?)xfrm.Attribute("flipH")); Assert.Equal(rotation == 0 ? null : (rotation * 60000).ToString(), (string?)xfrm.Attribute("rot"));
    }

    [Fact]
    public void PictureBytesCropTextureAndFreeformPathAreRetained()
    {
        using var bitmap = new SKBitmap(12, 8); using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.Magenta); using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100); var png = encoded.ToArray();
        var picture = C(0xf004, Fsp(75, 0xa00), Opt(new() { [0x104] = 1, [0x102] = 8192, [0x1ff] = 0x00080000 }), Anchor([20, 30, 230, 220]));
        var vertices = Join(U16(3), U16(3), U16(0xfff0), U16(0), U16(0), U16(21600), U16(0), U16(10800), U16(21600));
        var triangle = Shape("", 0, new() { [0x181] = 0xff0000, [0x1bf] = 0x00100010 }, new() { [0x145] = vertices }, [600, 800, 1600, 1400]);
        var texture = Shape("", 1, new() { [0x180] = 2, [0x186] = 1 }, anchor: [0, 0, 500, 500]);
        var bytes = Archive(Join(Document(), Slide(picture, triangle, texture)), pictures: R(0xf01e, Join(new byte[16], [0xff], png), 0x6e0));
        var result = NativePptImporter.Convert(bytes, "pictures.ppt"); using var input = new MemoryStream(result.Bytes); using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var media = Assert.Single(zip.Entries, entry => entry.FullName.StartsWith("ppt/media/", StringComparison.Ordinal)); using var stored = media.Open(); using var buffer = new MemoryStream(); stored.CopyTo(buffer); Assert.Equal(png, buffer.ToArray());
        var xml = Slides(result.Bytes).Single(); Assert.Equal("12500", xml.Descendants(A + "srcRect").Single().Attribute("l")!.Value); Assert.Single(xml.Descendants(A + "custGeom")); Assert.Single(xml.Descendants(A + "tile")); Validate(result.Bytes);
    }

    [Fact]
    public void GradientPatternAndBackgroundFillsHaveTheirNativeDrawingMlSemantics()
    {
        var gradient = Shape("", 1, new() { [0x180] = 6, [0x181] = 0x0000ff, [0x183] = 0xff0000, [0x18c] = 50, [0x18d] = 16384, [0x18e] = 32768, [0x18f] = 49152, [0x190] = 65536 }, anchor: [0, 0, 600, 600]);
        var background = C(0xf004, Fsp(1, 0xc00), Opt(new() { [0x181] = 0xabc123, [0x1bf] = 0x00100010 }));
        var useBackground = Shape("", 1, new() { [0x180] = 9 }, anchor: [700, 0, 600, 1300]);
        var result = NativePptImporter.Convert(Flat(Slide(gradient, useBackground, background)), "gradients.ppt"); var xml = Slides(result.Bytes).Single();
        Assert.Equal("23C1AB", xml.Descendants(P + "bgPr").Single().Descendants(A + "srgbClr").Single().Attribute("val")!.Value);
        var grad = xml.Descendants(A + "gradFill").Single(); Assert.Equal(3, grad.Descendants(A + "gs").Count()); Assert.Equal("shape", grad.Element(A + "path")!.Attribute("path")!.Value); Assert.Equal("25000", grad.Descendants(A + "fillToRect").Single().Attribute("l")!.Value);
        Assert.Contains(xml.Descendants(P + "sp"), shape => (string?)shape.Attribute("useBgFill") == "1"); Validate(result.Bytes);
    }

    [Fact]
    public void LegacyEightByEightBitmapBecomesAnEditablePatternFill()
    {
        byte[] rows = [0x55, 0xaa, 0x55, 0xaa, 0x55, 0xaa, 0x55, 0xaa]; var pixels = new byte[32]; for (var y = 0; y < 8; y++) pixels[(7 - y) * 4] = rows[y];
        var dib = Join(U32(40), U32(8), U32(8), U16(1), U16(1), U32(0), U32(32), U32(2835), U32(2835), U32(2), U32(2), [255, 255, 255, 0, 0, 0, 0, 0], pixels);
        var shape = Shape("", 1, new() { [0x180] = 1, [0x186] = 1, [0x181] = 0x0000ff, [0x183] = 0xff0000 });
        var result = NativePptImporter.Convert(Archive(Join(Document(), Slide(shape)), pictures: R(0xf01f, Join(new byte[16], [255], dib), 0x7a8)), "pattern.ppt");
        var pattern = Slides(result.Bytes).Single().Descendants(A + "pattFill").Single(); Assert.Equal("pct50", pattern.Attribute("prst")!.Value);
        Assert.Equal("FF0000", pattern.Element(A + "fgClr")!.Element(A + "srgbClr")!.Attribute("val")!.Value); Assert.Equal("0000FF", pattern.Element(A + "bgClr")!.Element(A + "srgbClr")!.Attribute("val")!.Value); Validate(result.Bytes);
    }

    [Fact]
    public void MasterPlaceholdersSupplyAnchorsButNotPromptText()
    {
        var prompt = C(0xf004, Fsp(202, 0xa00), Anchor([100, 300, 2000, 700]), R(0xf011, R(0xbc3, Join(U32(0), [1, 0, 0, 0]))), TextBox("MASTER PROMPT"));
        var decoration = Shape("Decoration", 202, anchor: [2000, 100, 600, 2300]);
        var master = R(0x3f8, C(0x40c, C(0xf002, C(0xf003, prompt, decoration))), 0, 15);
        var real = C(0xf004, Fsp(202, 0xa00), R(0xf011, R(0xbc3, Join(U32(0), [13, 0, 0, 0]))), TextBox("Slide title", 0));
        var result = NativePptImporter.Convert(Archive(Join(Document(), master, Slide(real))), "master.ppt"); var xml = Slides(result.Bytes).Single();
        Assert.DoesNotContain("MASTER PROMPT", xml.ToString()); Assert.Contains("Decoration", xml.ToString()); Assert.Contains("Slide title", xml.ToString());
        var target = xml.Descendants(P + "sp").Single(element => element.Descendants(A + "t").Any(text => text.Value == "Slide title")); Assert.Equal("476250", target.Element(P + "spPr")!.Element(A + "xfrm")!.Element(A + "off")!.Attribute("x")!.Value);
    }

    [Fact]
    public void Pp9NumbersFieldsAndMetroParagraphOffsetsRemainEditable()
    {
        const string text = "* numbered"; var p9 = R(0x1388, R(0x138a, Join(R(0xfba, Encoding.Unicode.GetBytes("___PPT9")), R(0x138b, R(0xfac, Join(U32(0x3000000), U16(1), U16(3), U16(5), U32(0), U32(0))), 0, 15)), 0, 15), 0, 15);
        var style = R(0xfa1, Join(U32((uint)text.Length + 1), U16(0), U32(1), U16(1), U32((uint)text.Length + 1), U32(0)));
        var blob = Metro("<p:sp xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:spPr><a:ln><a:noFill/></a:ln></p:spPr><p:txBody><a:p><a:pPr marL=\"317500\" indent=\"-158750\"/></a:p></p:txBody></p:sp>");
        var shape = C(0xf004, Fsp(1, 0xa00), Anchor([0, 0, 1000, 500]), Opt([], new() { [0x3a9] = blob }), R(0xf011, p9), TextBox(text, 4, Join(style, R(0xfd8, U32(0)))));
        var result = NativePptImporter.Convert(Flat(Slide(shape)), "fields.ppt"); var xml = Slides(result.Bytes).Single(); Assert.Equal("1", xml.Descendants(A + "fld").Single().Element(A + "t")!.Value);
        var props = xml.Descendants(A + "pPr").Single(); Assert.Equal("317500", props.Attribute("marL")!.Value); Assert.Equal("-158750", props.Attribute("indent")!.Value); Assert.Equal("5", props.Element(A + "buAutoNum")!.Attribute("startAt")!.Value); Assert.NotNull(xml.Descendants(A + "ln").Single().Element(A + "noFill")); Validate(result.Bytes);
    }

    [Fact]
    public void MalformedEncryptedCanceledAndExcessivelyDeepInputsFailExplicitly()
    {
        Assert.Throws<DocumentOperationException>(() => NativePptImporter.Convert(new byte[600], "bad.ppt"));
        var encrypted = Archive(Document(), R(0xff6, Join(U32(20), U32(0xf3d1c4df), U32(0)))); Assert.Equal("ENCRYPTED_DOCUMENT", Assert.Throws<DocumentOperationException>(() => NativePptImporter.Convert(encrypted, "locked.ppt")).Code);
        Assert.Throws<OperationCanceledException>(() => NativePptImporter.Convert(Flat(Slide(Shape("text"))), "canceled.ppt", new CancellationToken(true)));
        var depth = C(0xf004, Fsp(202, 0xa00), TextBox("Nested")); for (var i = 0; i < 70; i++) depth = C(0xf003, depth);
        Assert.Equal("LEGACY_PPT_LIMIT", Assert.Throws<DocumentOperationException>(() => NativePptImporter.Convert(Flat(R(0x3ee, C(0x40c, C(0xf002, depth)), 0, 15)), "depth.ppt")).Code);
        var truncated = R(0x3e8, []); BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(4), 200); Assert.Equal("INVALID_LEGACY_PPT", Assert.Throws<DocumentOperationException>(() => NativePptImporter.Convert(Archive(truncated), "truncated.ppt")).Code);
    }

    private static void Validate(byte[] bytes) { using var input = new MemoryStream(bytes); using var document = PresentationDocument.Open(input, false); Assert.Empty(new OpenXmlValidator().Validate(document).Take(10)); }
    private static XDocument[] Slides(byte[] bytes)
    {
        using var input = new MemoryStream(bytes); using var document = PresentationDocument.Open(input, false); return document.PresentationPart!.Presentation!.SlideIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideId>().Select(id => { var slide = (SlidePart)document.PresentationPart.GetPartById(id.RelationshipId!); using var stream = slide.GetStream(); return XDocument.Load(stream); }).ToArray();
    }
    private static byte[] Metro(string xml) { using var memory = new MemoryStream(); using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true)) { using var entry = new StreamWriter(zip.CreateEntry("drs/shapexml.xml").Open(), new UTF8Encoding(false)); entry.Write(xml); } return memory.ToArray(); }
    private static byte[] Flat(params byte[][] slides) => Archive(Join([Document(), .. slides]));
    private static byte[] Document(params byte[][] children) => R(0x3e8, Join([R(0x3e9, Join(U32(5760), U32(4320), U32(5760), U32(4320))), .. children]), 0, 15);
    private static byte[] Slide(params byte[][] shapes) => R(0x3ee, Join(R(0x3ef, new byte[20]), C(0x40c, C(0xf002, C(0xf003, shapes)))), 0, 15);
    private static byte[] Shape(string text, int type = 202, Dictionary<int, uint>? props = null, Dictionary<int, byte[]>? complex = null, short[]? anchor = null, byte[]? extraText = null) => C(0xf004, Fsp(type, 0xa00), Opt(props ?? [], complex), Anchor(anchor ?? [100, 100, 2000, 800]), TextBox(text, 4, extraText));
    private static byte[] TextBox(string text, int kind = 4, byte[]? extra = null) => R(0xf00d, Join(R(0xf9f, U32((uint)kind)), R(0xfa0, Encoding.Unicode.GetBytes(text)), extra ?? []));
    private static byte[] Fsp(int type, uint flags) => R(0xf00a, Join(U32(1024), U32(flags)), type, 2);
    private static byte[] Anchor(short[] values) => R(0xf010, Join(values.Select(v => U16(unchecked((ushort)v))).ToArray()));
    private static byte[] Opt(Dictionary<int, uint> props, Dictionary<int, byte[]>? complex = null)
    {
        var fixedParts = props.Select(pair => Join(U16((ushort)pair.Key), U32(pair.Value))).ToList(); var extra = new List<byte[]>();
        foreach (var pair in complex ?? []) { fixedParts.Add(Join(U16((ushort)(pair.Key | 0x8000)), U32((uint)pair.Value.Length))); extra.Add(pair.Value); } return R(0xf00b, Join([.. fixedParts, .. extra]), fixedParts.Count, 3);
    }
    private static byte[] C(int type, params byte[][] children) => R(type, Join(children), 0, 15);
    private static byte[] R(int type, byte[] body, int instance = 0, int version = 0) { var bytes = new byte[body.Length + 8]; BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)((instance << 4) | version)); BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)type); BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)body.Length); body.CopyTo(bytes, 8); return bytes; }
    private static byte[] U16(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(bytes, value); return bytes; }
    private static byte[] U32(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(bytes, value); return bytes; }
    private static byte[] Join(params byte[][] parts) { var output = new byte[parts.Sum(p => p.Length)]; var at = 0; foreach (var part in parts) { part.CopyTo(output, at); at += part.Length; } return output; }
    private static byte[] Archive(byte[] document, byte[]? user = null, byte[]? pictures = null)
    {
        using var output = new MemoryStream(); using (var root = RootStorage.Create(output, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            using (var stream = root.CreateStream("PowerPoint Document")) stream.Write(document);
            if (user is not null) { using var stream = root.CreateStream("Current User"); stream.Write(user); } if (pictures is not null) { using var stream = root.CreateStream("Pictures"); stream.Write(pictures); } root.Flush(true);
        }
        return output.ToArray();
    }
}
