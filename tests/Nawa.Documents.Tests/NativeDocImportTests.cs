using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using OpenMcdf;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class NativeDocImportTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyOffice", "doc2docx-" + name + ".doc"));
    private static string Golden(string name) => System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyOffice", "doc2docx-" + name + ".txt")).Replace("\r\n", "\n", StringComparison.Ordinal), @"\\u([0-9a-fA-F]{4})", match => ((char)Convert.ToInt32(match.Groups[1].Value, 16)).ToString());

    [Theory]
    [InlineData("text-basic")]
    [InlineData("text-long")]
    [InlineData("word97-sample")]
    [InlineData("formatting")]
    [InlineData("styles")]
    [InlineData("page-setup")]
    [InlineData("header-footer")]
    public void RealWordBinaryFixturesPreserveAllBodyTextAndProduceSchemaValidNativeDocuments(string name)
    {
        var source = Fixture(name); var before = source.ToArray(); var result = NativeDocImporter.Convert(source, name + ".doc");
        var xml = Xml(result.Bytes, "word/document.xml"); var body = xml.Root!.Element(W + "body")!;
        var text = string.Join("\n", body.Elements(W + "p").Select(ParagraphText)) + "\n";
        Assert.Equal(Golden(name).TrimStart('\ufeff'), text);
        Assert.Equal(before, source); Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(source)), result.SourceHash); Assert.Equal(name + ".docx", result.SuggestedName);
        Validate(result.Bytes); var native = NativeWordDocumentCodec.Load(result.Bytes); Assert.NotEmpty(native.Blocks);
    }

    [Fact]
    public void RealStylesAndDirectFormattingKeepTypographyAlignmentAndParagraphSpacing()
    {
        var bytes = NativeDocImporter.Convert(Fixture("styles"), "styles.dot").Bytes; var paragraphs = Xml(bytes, "word/document.xml").Root!.Element(W + "body")!.Elements(W + "p").ToArray();
        Assert.Equal("52", (string?)paragraphs[0].Element(W + "r")?.Element(W + "rPr")?.Element(W + "sz")?.Attribute(W + "val"));
        Assert.Equal("center", (string?)paragraphs[2].Element(W + "pPr")?.Element(W + "jc")?.Attribute(W + "val"));
        Assert.Equal("240", (string?)paragraphs[2].Element(W + "pPr")?.Element(W + "spacing")?.Attribute(W + "before"));
        Assert.Equal("1", (string?)paragraphs[2].Element(W + "r")?.Element(W + "rPr")?.Element(W + "b")?.Attribute(W + "val"));
        Assert.Equal("right", (string?)paragraphs[4].Element(W + "pPr")?.Element(W + "jc")?.Attribute(W + "val"));
        Assert.Contains(paragraphs[3].Elements(W + "r"), run => run.Element(W + "rPr")?.Element(W + "i") is not null && run.Descendants(W + "t").Any(t => t.Value.Contains("styled emphasis", StringComparison.Ordinal)));
        Assert.Contains(Xml(bytes, "word/styles.xml").Descendants(W + "name"), name => (string?)name.Attribute(W + "val") == "Body Bold");
        Validate(bytes);
    }

    [Fact]
    public void RealTablesListsLinksAndPicturesStayStructuredRatherThanFlattenedText()
    {
        var table = NativeDocImporter.Convert(Fixture("table"), "table.doc").Bytes; var tableXml = Xml(table, "word/document.xml");
        Assert.NotEmpty(tableXml.Descendants(W + "tbl")); Assert.True(tableXml.Descendants(W + "tc").Count() >= 4); Assert.NotEmpty(tableXml.Descendants(W + "tblGrid")); Validate(table);
        var lists = NativeDocImporter.Convert(Fixture("lists-link"), "lists.doc").Bytes; var listsXml = Xml(lists, "word/document.xml");
        Assert.NotEmpty(listsXml.Descendants(W + "numPr")); Assert.NotEmpty(Xml(lists, "word/numbering.xml").Descendants(W + "lvl"));
        Assert.Contains(listsXml.Descendants(W + "instrText"), instruction => instruction.Value.Contains("HYPERLINK", StringComparison.OrdinalIgnoreCase)); Assert.Contains("https://", listsXml.ToString()); Validate(lists);
        var image = NativeDocImporter.Convert(Fixture("image"), "image.doc").Bytes; var imageXml = Xml(image, "word/document.xml"); Assert.Single(imageXml.Descendants(W + "drawing"));
        Assert.Equal("457200", imageXml.Descendants(Wp + "extent").Single().Attribute("cx")!.Value);
        using var archive = new ZipArchive(new MemoryStream(image, false)); var media = Assert.Single(archive.Entries, entry => entry.FullName.StartsWith("word/media/", StringComparison.Ordinal)); using var stream = media.Open(); using var output = new MemoryStream(); stream.CopyTo(output);
        Assert.Equal(70, output.Length); Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, output.ToArray()[..8]); Validate(image);
        var rich = NativeDocImporter.Convert(Fixture("rich"), "rich.doc").Bytes; Assert.NotEmpty(Xml(rich, "word/document.xml").Descendants(W + "tbl")); Assert.Single(Xml(rich, "word/document.xml").Descendants(W + "drawing")); Validate(rich);
    }

    [Fact]
    public async Task NativeLegacyCopyOpensEditsSavesAndRendersWithoutCallingAConverterOrChangingSource()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nawa-doc-native-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            var original = Fixture("word97-sample"); var path = Path.Combine(folder, "original.doc"); await File.WriteAllBytesAsync(path, original);
            await using var session = await new DocumentEngine().OpenAsync(path); Assert.True(session.Descriptor()["requiresSaveAs"]!.GetValue<bool>()); Assert.Equal("docs", session.Descriptor()["kind"]!.GetValue<string>());
            var bytes = NativeDocImporter.Convert(original, "original.doc").Bytes; var pdf = await NativeDocumentRenderer.RenderPdfAsync("docs", bytes);
            using (var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf)) Assert.Contains("Legacy Report", parsed.GetPage(1).Text);
            using (var raster = SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdf, 1, 800))) Assert.True(raster.Pixels.Count(pixel => Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) < 200) > 100, "The independently rendered imported Word page must contain real visible ink.");
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void FootnotesEndnotesAndCommentStoriesKeepReferencesUnicodeAndFormatting()
    {
        const string body = "Text\u0002 and note\u0002 comment\u0005.\r";
        var source = new BinaryWord(body) { Footnotes = "\u0002Footnote 日本語\r\r", Endnotes = "\u0002Endnote العربية\r\r", Comments = "\u0005Comment content\r\r" };
        source.Tables[2] = Join(Dwords(4, (uint)body.Length), U16(1)); source.Tables[3] = Dwords(0, (uint)source.Footnotes.Length - 1, (uint)source.Footnotes.Length);
        source.Tables[46] = Join(Dwords(14, (uint)body.Length), U16(1)); source.Tables[47] = Dwords(0, (uint)source.Endnotes.Length - 1, (uint)source.Endnotes.Length);
        var atrd = new byte[30]; Set16(atrd, 0, 2); Encoding.Unicode.GetBytes("NA").CopyTo(atrd, 2); Set32(atrd, 26, uint.MaxValue);
        source.Tables[4] = Join(Dwords((uint)body.IndexOf('\u0005'), (uint)body.Length), atrd); source.Tables[5] = Dwords(0, (uint)source.Comments.Length - 1, (uint)source.Comments.Length);
        source.Tables[51] = Join(U16(0xffff), U16(1), U16(0), U16(4), Encoding.Unicode.GetBytes("Nawa"));
        var result = NativeDocImporter.Convert(source.Build(), "notes.doc").Bytes; var xml = Xml(result, "word/document.xml");
        Assert.Single(xml.Descendants(W + "footnoteReference")); Assert.Single(xml.Descendants(W + "endnoteReference")); Assert.Single(xml.Descendants(W + "commentReference"));
        Assert.Contains("Footnote 日本語", Xml(result, "word/footnotes.xml").ToString()); Assert.Contains("Endnote العربية", Xml(result, "word/endnotes.xml").ToString()); Assert.Contains("Comment content", Xml(result, "word/comments.xml").ToString());
        Assert.Equal("Nawa", Xml(result, "word/comments.xml").Descendants(W + "comment").Single().Attribute(W + "author")!.Value); Validate(result);
    }

    [Fact]
    public void SectionsKeepColumnGeometryAndHeaderFooterVariants()
    {
        var result = NativeDocImporter.Convert(Fixture("page-setup"), "setup.doc").Bytes; var sect = Xml(result, "word/document.xml").Descendants(W + "sectPr").Single();
        Assert.Equal("8640", (string?)sect.Element(W + "pgSz")?.Attribute(W + "w")); Assert.Equal("12983", (string?)sect.Element(W + "pgSz")?.Attribute(W + "h"));
        Assert.Equal("720", (string?)sect.Element(W + "pgMar")?.Attribute(W + "left")); Assert.Equal("1008", (string?)sect.Element(W + "pgMar")?.Attribute(W + "top"));
        var headerBytes = NativeDocImporter.Convert(Fixture("header-footer"), "hf.doc").Bytes;
        using var zip = new ZipArchive(new MemoryStream(headerBytes, false)); Assert.Contains(zip.Entries, entry => entry.FullName.StartsWith("word/header-", StringComparison.Ordinal)); Assert.Contains(zip.Entries, entry => entry.FullName.StartsWith("word/footer-", StringComparison.Ordinal)); Validate(headerBytes);
        var synthetic = new BinaryWord("First\rSecond\r"); synthetic.Sections.Add((0, 6, Join(Sprm(0x500b, U16(1)), Sprm(0x900c, U16(480)))));
        synthetic.Sections.Add((6, 13, Join(Sprm(0x3009, [0]), Sprm(0x301d, [1])))); var multi = NativeDocImporter.Convert(synthetic.Build(), "columns.doc").Bytes; var sections = Xml(multi, "word/document.xml").Descendants(W + "sectPr").ToArray();
        Assert.Equal(2, sections.Length); Assert.Equal("2", (string?)sections[0].Element(W + "cols")?.Attribute(W + "num")); Assert.Equal("480", (string?)sections[0].Element(W + "cols")?.Attribute(W + "space")); Assert.Equal("continuous", (string?)sections[1].Element(W + "type")?.Attribute(W + "val")); Validate(multi);
    }

    [Fact]
    public async Task UnicodeBidiFieldsAndNativeFormattingSurviveBinaryImportAndIndependentPdf()
    {
        const string text = "العربية English 日本語\rValue \u0013 MERGEFIELD Name \u0014Alice\u0015\r";
        var binary = new BinaryWord(text); binary.CharacterProperties = Join(Sprm(0x0835, [1]), Sprm(0x4a43, U16(32)), Sprm(0x6870, [0x11, 0x22, 0x33, 0]));
        binary.Paragraphs.Add((0, text.IndexOf('\r') + 1, 0, Join(Sprm(0x2441, [1]), Sprm(0x2461, [2])))); binary.Paragraphs.Add((text.IndexOf('\r') + 1, text.Length, 0, []));
        var result = NativeDocImporter.Convert(binary.Build(), "unicode.doc").Bytes; var xml = Xml(result, "word/document.xml"); Assert.NotNull(xml.Descendants(W + "bidi").FirstOrDefault()); Assert.Contains("MERGEFIELD", xml.ToString()); Assert.Contains("Alice", xml.ToString()); Validate(result);
        var native = NativeWordDocumentCodec.Load(result); Assert.Contains(NativeWordEditingActions.Paragraphs(native), p => p.Text.Contains("العربية English 日本語", StringComparison.Ordinal));
        var pdfBytes = NativeDocumentRenderer.RenderPdf("docs", result, new()); using var pdf = UglyToad.PdfPig.PdfDocument.Open(pdfBytes, new UglyToad.PdfPig.ParsingOptions { UseActualText = true });
        var actual = string.Concat(pdf.GetPages().Select(p => p.Text)).Normalize(NormalizationForm.FormKC); Assert.Contains("English", actual); Assert.Contains("日本語", actual);
        // PDF content streams use visual glyph order. Read an RTL run from its
        // independently parsed physical right edge; do not accept reversed source.
        var arabic = pdf.GetPage(1).Letters.Where(letter => letter.Value.Normalize(NormalizationForm.FormKC).EnumerateRunes().Any(rune => rune.Value is >= 0x600 and <= 0x8ff)).OrderByDescending(letter => letter.BoundingBox.Left).ToArray();
        Assert.Equal("العربية", string.Concat(arabic.Select(letter => letter.Value)).Normalize(NormalizationForm.FormKC));
        Assert.True(arabic.Max(letter => letter.BoundingBox.Right) - arabic.Min(letter => letter.BoundingBox.Left) > 20);
        using var raster = SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdfBytes, 1, 800)); Assert.True(raster.Pixels.Count(pixel => Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) < 220) > 150);
    }

    [Fact]
    public void TableCellShadingAndRepeatedHeadersRemainEditable()
    {
        const string text = "A\u0007B\u0007\u0007C\u0007D\u0007\u0007";
        var binary = new BinaryWord(text); var inTable = Sprm(0x2416, [1]); var definition = Join([2], U16(0), U16(1800), U16(3600), new byte[40]);
        var row = Join(inTable, Sprm(0x2417, [1]), Sprm(0xd608, definition), Sprm(0x3404, [1]), Sprm(0xd609, Join(U16(7 << 5), U16(8 << 5))));
        binary.Paragraphs.Add((0, 2, 0, inTable)); binary.Paragraphs.Add((2, 4, 0, inTable)); binary.Paragraphs.Add((4, 5, 0, row));
        binary.Paragraphs.Add((5, 7, 0, inTable)); binary.Paragraphs.Add((7, 9, 0, inTable)); binary.Paragraphs.Add((9, 10, 0, row));
        var result = NativeDocImporter.Convert(binary.Build(), "table.doc").Bytes; var xml = Xml(result, "word/document.xml"); var table = xml.Descendants(W + "tbl").Single(); Assert.Equal(2, table.Elements(W + "tr").Count()); Assert.Equal(4, table.Descendants(W + "tc").Count());
        Assert.Contains(table.Descendants(W + "shd"), shade => (string?)shade.Attribute(W + "fill") == "FFFF00"); Assert.Equal(2, table.Descendants(W + "tblHeader").Count()); Validate(result);
        var native = NativeWordDocumentCodec.Load(result); Assert.Contains(native.Blocks, block => block is ProEdit.Documents.TableBlock);
    }

    [Theory]
    [InlineData("encrypted")]
    [InlineData("obfuscated")]
    [InlineData("piece-outside")]
    [InlineData("piece-length")]
    [InlineData("cyclic-CP")]
    [InlineData("bad-fkp")]
    public void CorruptOrEncryptedInputsRejectBeforeProducingAPartialDocument(string mutation)
    {
        var binary = new BinaryWord("Safe text\r"); binary.CharacterProperties = Sprm(0x0835, [1]);
        var source = binary.Build((word, table) =>
        {
            switch (mutation)
            {
                case "encrypted": Set16(word, 10, 0x300); break; case "obfuscated": Set16(word, 10, 0x8200); break;
                case "piece-outside": Set32(table, 5 + 8 + 2, 0x7ffffffe); break;
                case "piece-length": Set32(table, 1, uint.MaxValue); break;
                case "cyclic-CP": Set32(table, 5 + 4, 0); break;
                case "bad-fkp": var at = (int)BinaryPrimitives.ReadUInt32LittleEndian(word.AsSpan(154 + 12 * 8, 4)); Set32(table, at + 8, 0x3fffff); break;
            }
        });
        var error = Assert.Throws<DocumentOperationException>(() => NativeDocImporter.Convert(source, "bad.doc"));
        Assert.Equal(mutation is "encrypted" or "obfuscated" ? "ENCRYPTED_DOCUMENT" : "INVALID_LEGACY_DOC", error.Code);
    }

    [Fact]
    public void CancellationAndSourceSizeHaveExplicitBounds()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); Assert.Throws<OperationCanceledException>(() => NativeDocImporter.Convert(Fixture("text-basic"), "a.doc", cancel.Token));
        Assert.Throws<DocumentOperationException>(() => NativeDocImporter.Convert(new byte[64 * 1024 * 1024 + 1], "a.doc"));
    }

    [Fact]
    public void HorizontalVerticalMergesAndNestedTablesKeepTheirEditableCellStructure()
    {
        byte[] CellDefinition(int count, params ushort[] flags)
        {
            var cells = new byte[count * 20]; for (var i = 0; i < flags.Length; i++) Set16(cells, i * 20, flags[i]);
            return Join([(byte)count], Join(Enumerable.Range(0, count + 1).Select(i => U16((ushort)(i * 1800))).ToArray()), cells);
        }
        var table = new BinaryWord("A\u0007B\u0007\u0007C\u0007D\u0007\u0007"); var inside = Sprm(0x2416, [1]);
        var row1 = Join(inside, Sprm(0x2417, [1]), Sprm(0xd608, CellDefinition(2, 0x40, 0)));
        var row2 = Join(inside, Sprm(0x2417, [1]), Sprm(0xd608, CellDefinition(2, 0x20, 0)));
        table.Paragraphs.AddRange([(0,2,0,inside),(2,4,0,inside),(4,5,0,row1),(5,7,0,inside),(7,9,0,inside),(9,10,0,row2)]);
        var bytes = NativeDocImporter.Convert(table.Build(), "merged.doc").Bytes; var xml = Xml(bytes,"word/document.xml");
        Assert.Equal(new[] {"restart","continue"},xml.Descendants(W+"vMerge").Select(x=>(string?)x.Attribute(W+"val")).ToArray()); Validate(bytes);
        var horizontal = new BinaryWord("Left\u0007Right\u0007\u0007"); horizontal.Paragraphs.AddRange([(0,5,0,inside),(5,11,0,inside),(11,12,0,Join(inside,Sprm(0x2417,[1]),Sprm(0xd608,CellDefinition(2,1,2))))]);
        var wide = NativeDocImporter.Convert(horizontal.Build(),"horizontal.doc").Bytes; var cell = Xml(wide,"word/document.xml").Descendants(W+"tc").Single();
        Assert.Equal("2",(string?)cell.Element(W+"tcPr")?.Element(W+"gridSpan")?.Attribute(W+"val")); Assert.Contains("Left",cell.Value); Assert.Contains("Right",cell.Value); Validate(wide);

        const string content = "Outer\rInner A\u0007Inner B\u0007\u0007End\u0007\u0007"; var nested = new BinaryWord(content); var start=0; var item=0;
        for (var cp=0;cp<content.Length;cp++) if(content[cp] is '\r' or '\u0007')
        {
            var level = item is 1 or 2 or 3 ? 2 : 1; var props=Join(inside,Sprm(0x6649,Dwords((uint)level)));
            if(item is 3 or 5) props=Join(props,Sprm(0x2417,[1]),Sprm(0xd608,CellDefinition(level==2?2:1)));
            nested.Paragraphs.Add((start,cp+1,0,props));start=cp+1;item++;
        }
        var nestedBytes=NativeDocImporter.Convert(nested.Build(),"nested.doc").Bytes;Assert.Equal(2,Xml(nestedBytes,"word/document.xml").Descendants(W+"tbl").Count());Validate(nestedBytes);
        var native=NativeWordDocumentCodec.Load(nestedBytes);var outer=Assert.Single(native.Blocks.OfType<ProEdit.Documents.TableBlock>());
        Assert.Contains(outer.Rows[0].Cells[0].Blocks,block=>block is ProEdit.Documents.TableBlock);
    }

    [Fact]
    public async Task OfficeArtGroupedTextBoxAndFloatingPictureKeepBoundsContentAndActualMedia()
    {
        byte[] Record(ushort type,byte[] payload,int instance=0,int version=0)=>Join(U16((ushort)((instance<<4)|version)),U16(type),Dwords((uint)payload.Length),payload);
        byte[] Container(ushort type,params byte[][] children)=>Record(type,Join(children),0,15);
        byte[] Shape(uint id,uint flags,int type,params byte[][] children)=>Container(0xf004,[Record(0xf00a,Dwords(id,flags),type),..children]);
        byte[] Props(params (ushort Id,uint Value)[] values)=>Record(0xf00b,Join(values.Select(pair=>Join(U16(pair.Id),Dwords(pair.Value))).ToArray()),values.Length,3);
        var picture=NativeDocImporter.Convert(Fixture("image"),"picture.doc").Bytes; byte[] png;
        using(var zip=new ZipArchive(new MemoryStream(picture,false))){using var stream=zip.Entries.Single(entry=>entry.FullName.StartsWith("word/media/",StringComparison.Ordinal)).Open();using var output=new MemoryStream();stream.CopyTo(output);png=output.ToArray();}
        var blip=Record(0xf01e,Join(new byte[16],[255],png),0x6e0);var bse=new byte[36];Set32(bse,28,uint.MaxValue);
        var dgg=Container(0xf000,Container(0xf001,Record(0xf007,Join(bse,blip),6,2)));
        var group=Container(0xf003,Shape(1100,0x201,0,Record(0xf009,Dwords(0,0,1000,1000))),
            Shape(1101,0xa00,202,Record(0xf00f,Dwords(100,200,900,800)),Props((0x181,0xffeeee),(0x1c0,0x333333),(0x80,65536))));
        var image=Shape(1200,0xa00,75,Props((0x104,1),(0x102,8192)));
        var binary=new BinaryWord("Anchor \u0008 after.\r"){TextBoxes="日本語 box العربية\r\r"};
        binary.Tables[50]=Join(dgg,[0],Container(0xf002,Container(0xf003,Shape(1,5,0),group,image)));
        byte[] Anchor(uint id,uint left,uint top,uint right,uint bottom)=>Join(Dwords(id,left,top,right,bottom),U16(3<<5),Dwords(0));
        binary.Tables[40]=Join(Dwords(7,7,16),Anchor(1100,1440,720,7200,3600),Anchor(1200,200,200,920,920));
        var story=new byte[22];Set32(story,14,1101);binary.Tables[56]=Join(Dwords(0,(uint)binary.TextBoxes.Length),story);
        var result=NativeDocImporter.Convert(binary.Build(),"drawings.doc").Bytes;var xml=Xml(result,"word/document.xml");Validate(result);
        Assert.Equal(2,xml.Descendants(Wp+"anchor").Count());Assert.Contains("日本語 box العربية",xml.ToString());Assert.Equal("12500",xml.Descendants(A+"srcRect").Single().Attribute("l")!.Value);
        var textAnchor=xml.Descendants(Wp+"anchor").Single(anchor=>anchor.Descendants(W+"txbxContent").Any());
        Assert.Equal((2016L*635).ToString(),textAnchor.Element(Wp+"positionH")!.Element(Wp+"posOffset")!.Value);
        Assert.Equal((1296L*635).ToString(),textAnchor.Element(Wp+"positionV")!.Element(Wp+"posOffset")!.Value);
        var native=NativeWordDocumentCodec.Load(result);Assert.Contains(NativeWordEditingActions.Paragraphs(native),paragraph=>paragraph.Text.Contains("日本語 box العربية",StringComparison.Ordinal));
        var pdf=await NativeDocumentRenderer.RenderPdfAsync("docs",result);using var parsed=UglyToad.PdfPig.PdfDocument.Open(pdf);Assert.Contains("box",string.Concat(parsed.GetPages().Select(page=>page.Text)));
        using var raster=SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdf,1,800));Assert.True(raster.Pixels.Count(pixel=>pixel.Red<220||pixel.Green<220||pixel.Blue<220)>200);
    }

    private static string ParagraphText(XElement paragraph) => string.Concat(paragraph.Descendants().Where(x => x.Name == W + "t" || x.Name == W + "tab" || x.Name == W + "br").Select(x => x.Name.LocalName switch { "tab" => "\t", "br" => "\n", _ => x.Value }));
    private static XDocument Xml(byte[] bytes, string part) { using var zip = new ZipArchive(new MemoryStream(bytes, false)); using var input = zip.GetEntry(part)!.Open(); return XDocument.Load(input); }
    private static void Validate(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, false); using var document = WordprocessingDocument.Open(input, false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2013).Validate(document).Take(10).Select(e => e.Description + " @ " + e.Path?.XPath).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors));
    }
    private static byte[] U16(ushort value) { var b = new byte[2]; Set16(b, 0, value); return b; }
    private static byte[] Dwords(params uint[] values) { var b = new byte[values.Length * 4]; for (var i = 0; i < values.Length; i++) Set32(b, i * 4, values[i]); return b; }
    private static void Set16(byte[] b, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at, 2), value);
    private static void Set32(byte[] b, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at, 4), value);
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(x => x).ToArray();
    private static byte[] Sprm(ushort code, byte[] data) => (code >> 13) == 6 ? Join(U16(code), code is 0xd608 or 0xc615 ? U16((ushort)(data.Length + 1)) : [(byte)data.Length], data) : Join(U16(code), data);

    private sealed class BinaryWord(string body)
    {
        public string Footnotes = "", Headers = "", Comments = "", Endnotes = "", TextBoxes = "", HeaderTextBoxes = "";
        public Dictionary<int, byte[]> Tables = [];
        public byte[]? CharacterProperties;
        public List<(int Start, int End, int Style, byte[] Props)> Paragraphs = [];
        public List<(int Start, int End, byte[] Props)> Sections = [];
        public byte[] Build(Action<byte[], byte[]>? mutate = null)
        {
            var stories = new[] { body, Footnotes, Headers, Comments, Endnotes, TextBoxes, HeaderTextBoxes }; var text = string.Concat(stories); var raw = Encoding.Unicode.GetBytes(text);
            using var word = new MemoryStream(); word.Write(new byte[2048]); word.Write(raw);
            using var table = new MemoryStream(); var clx = Join([2], Dwords(16), Dwords(0, (uint)text.Length), new byte[2], Dwords(2048), new byte[2]); table.Write(clx);
            var directory = new Dictionary<int, (int Offset, int Length)> { [33] = (0, clx.Length) };
            void Put(int index, byte[] bytes) { directory[index] = ((int)table.Position, bytes.Length); table.Write(bytes); }
            if (CharacterProperties is not null) AddFkp(false, [(0, text.Length, 0, CharacterProperties)]);
            if (Paragraphs.Count > 0) AddFkp(true, Paragraphs);
            if (Sections.Count > 0)
            {
                var addresses = new List<uint>(); foreach (var section in Sections) { addresses.Add((uint)word.Position); word.Write(U16((ushort)section.Props.Length)); word.Write(section.Props); }
                var part = Join(Dwords(Sections.Select(x => (uint)x.Start).Append((uint)Sections[^1].End).ToArray()), Join(addresses.Select(address => Join(U16(0), Dwords(address), U16(0), Dwords(uint.MaxValue))).ToArray())); Put(6, part);
            }
            foreach (var pair in Tables) Put(pair.Key, pair.Value);
            var w = word.ToArray(); Set16(w, 0, 0xa5ec); Set16(w, 2, 0x101); Set16(w, 6, 0x409); Set16(w, 10, 0x200); Set16(w, 32, 14); Set16(w, 62, 22); Set16(w, 152, 136);
            var slots = new[] { 3, 4, 5, 7, 8, 9, 10 }; for (var i = 0; i < slots.Length; i++) Set32(w, 64 + slots[i] * 4, (uint)stories[i].Length);
            foreach (var pair in directory) { Set32(w, 154 + pair.Key * 8, (uint)pair.Value.Offset); Set32(w, 158 + pair.Key * 8, (uint)pair.Value.Length); }
            var t = table.ToArray(); mutate?.Invoke(w, t);
            using var output = new MemoryStream(); using (var root = RootStorage.Create(output, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
            { using (var stream = root.CreateStream("WordDocument")) stream.Write(w); using (var stream = root.CreateStream("1Table")) stream.Write(t); root.Flush(true); }
            return output.ToArray();
            void AddFkp(bool paragraph, List<(int Start, int End, int Style, byte[] Props)> entries)
            {
                while (word.Position % 512 != 0) word.WriteByte(0); var pn = (uint)(word.Position / 512); var page = new byte[512]; var cursor = 510;
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i]; Set32(page, i * 4, (uint)(2048 + entry.Start * 2)); Set32(page, (i + 1) * 4, (uint)(2048 + entry.End * 2));
                    var props = paragraph ? Join(U16((ushort)entry.Style), entry.Props) : entry.Props;
                    var record = paragraph ? props.Length % 2 == 0 ? Join([0, (byte)(props.Length / 2)], props) : Join([(byte)((props.Length + 1) / 2)], props) : Join([(byte)props.Length], props);
                    cursor = (cursor - record.Length) & ~1; if (cursor < (entries.Count + 1) * 4 + entries.Count * (paragraph ? 13 : 1)) throw new InvalidOperationException("Synthetic FKP is too large.");
                    record.CopyTo(page, cursor); page[(entries.Count + 1) * 4 + i * (paragraph ? 13 : 1)] = (byte)(cursor / 2);
                }
                page[511] = (byte)entries.Count; word.Write(page); Put(paragraph ? 13 : 12, Dwords((uint)(2048 + entries[0].Start * 2), (uint)(2048 + entries[^1].End * 2), pn));
            }
        }
    }
}
