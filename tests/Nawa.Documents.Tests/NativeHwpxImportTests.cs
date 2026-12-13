// Fixtures exercise OWPML mappings also covered by GenOffice hwp2docx (Apache-2.0).
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;

namespace Nawa.Documents.Tests;

public sealed class NativeHwpxImportTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private const string Namespaces = "xmlns:hp=\"http://www.hancom.co.kr/hwpml/2011/paragraph\" xmlns:hs=\"http://www.hancom.co.kr/hwpml/2011/section\" xmlns:hh=\"http://www.hancom.co.kr/hwpml/2011/head\" xmlns:hc=\"http://www.hancom.co.kr/hwpml/2011/core\"";
    private static readonly string Header = "<hh:head " + Namespaces + "><hh:refList>" + """
        <hh:fontfaces><hh:fontface lang="HANGUL"><hh:font id="0" face="함초롬바탕"/></hh:fontface><hh:fontface lang="LATIN"><hh:font id="0" face="Times New Roman"/></hh:fontface></hh:fontfaces>
        <hh:charProperties><hh:charPr id="0" height="1000" textColor="#000000"><hh:fontRef hangul="0" latin="0"/><hh:ratio hangul="100"/><hh:spacing hangul="0"/><hh:strikeout shape="3D"/></hh:charPr><hh:charPr id="1" height="1600" textColor="#0000FF" shadeColor="#FFDDAA"><hh:fontRef hangul="0" latin="0"/><hh:ratio hangul="95"/><hh:spacing hangul="-5"/><hh:bold/><hh:italic/><hh:underline type="BOTTOM"/><hh:strikeout shape="SOLID"/></hh:charPr></hh:charProperties>
        <hh:paraProperties><hh:paraPr id="0"><hh:align horizontal="JUSTIFY"/><hh:margin><hc:intent value="0"/><hc:left value="0"/><hc:right value="0"/><hc:prev value="0"/><hc:next value="0"/></hh:margin><hh:lineSpacing type="PERCENT" value="160"/></hh:paraPr>
        <hh:paraPr id="1"><hh:align horizontal="CENTER"/><hp:switch><hp:case hp:required-namespace="http://www.hancom.co.kr/hwpml/2016/HwpUnitChar"><hh:margin><hc:intent value="-2000"/><hc:left value="1000"/><hc:right value="500"/><hc:prev value="500"/><hc:next value="1000"/></hh:margin><hh:lineSpacing type="FIXED" value="2000"/></hp:case><hp:default><hh:margin><hc:left value="9000"/></hh:margin></hp:default></hp:switch><hh:breakSetting keepWithNext="1"/></hh:paraPr>
        <hh:paraPr id="2"><hh:heading type="NUMBER" idRef="1" level="0"/><hh:lineSpacing type="PERCENT" value="100"/></hh:paraPr></hh:paraProperties>
        <hh:borderFills><hh:borderFill id="1"><hh:leftBorder type="SOLID" width="0.12 mm" color="#112233"/><hh:rightBorder type="NONE"/><hh:topBorder type="DOUBLE_SLIM" width="0.5 mm" color="#FF0000"/><hh:bottomBorder type="SOLID" width="0.1 mm" color="#000000"/><hc:fillBrush><hc:winBrush faceColor="#D9D9D9"/></hc:fillBrush></hh:borderFill></hh:borderFills>
        <hh:numberings><hh:numbering id="1"><hh:paraHead level="1" start="2" numFormat="HANGUL_SYLLABLE" autoIndent="1" textOffset="50" textOffsetType="PERCENT">^1.</hh:paraHead></hh:numbering></hh:numberings>
        </hh:refList></hh:head>
        """;
    private const string Page = "<hp:secPr><hp:pagePr width=\"59528\" height=\"84188\" landscape=\"WIDELY\"><hp:margin top=\"5668\" bottom=\"4252\" left=\"8504\" right=\"8504\" header=\"4252\" footer=\"4252\" gutter=\"0\"/></hp:pagePr></hp:secPr>";

    [Fact]
    public async Task StyledMultilingualTextProducesValidEditableAndRenderedDocx()
    {
        var input = Package([Section(Paragraph("Native Hangul import 한국어 日本語 العربية", "1", Page, "1") + Paragraph("After<hp:tab/>tab<hp:lineBreak/>next<hp:fwSpace/>space<hp:nbSpace/>end"))]); var hash = SHA256.HashData(input);
        var result = NativeHwpxImporter.Convert(input, "한국어.hwpx"); Assert.Equal(hash, SHA256.HashData(input)); Assert.Equal(Convert.ToHexStringLower(hash), result.SourceHash); Assert.Equal("한국어.docx", result.SuggestedName);
        Validate(result.Bytes); var xml = Part(result.Bytes, "word/document.xml"); var paragraph = xml.Descendants(W + "p").First(); var properties = paragraph.Element(W + "pPr")!;
        Assert.Equal("600", properties.Element(W + "ind")!.Attribute(W + "left")!.Value); Assert.Equal("400", properties.Element(W + "ind")!.Attribute(W + "hanging")!.Value); Assert.Equal("400", properties.Element(W + "spacing")!.Attribute(W + "line")!.Value);
        var run = paragraph.Element(W + "r")!.Element(W + "rPr")!; Assert.NotNull(run.Element(W + "b")); Assert.NotNull(run.Element(W + "i")); Assert.NotNull(run.Element(W + "u")); Assert.Equal("95", run.Element(W + "w")!.Attribute(W + "val")!.Value); Assert.Equal("함초롬바탕", run.Element(W + "rFonts")!.Attribute(W + "eastAsia")!.Value);
        Assert.Single(xml.Descendants(W + "tab")); Assert.Single(xml.Descendants(W + "br")); Assert.Contains("한국어 日本語 العربية", string.Concat(xml.Descendants(W + "t").Select(e => e.Value)));
        var pdf = await NativeDocumentRenderer.RenderPdfAsync("docs", result.Bytes); using var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf); Assert.Contains("Native Hangul import", parsed.GetPage(1).Text.Normalize(NormalizationForm.FormKC));
        using var raster = SKBitmap.Decode(await PdfRendering.RenderPageAsync(pdf, 1, 700)); Assert.True(raster.Pixels.Count(pixel => Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue)) < 220) > 100);
    }
    [Fact]
    public void ManifestSpineOrderAndEachSectionsPageGeometryArePreserved()
    {
        var portrait = Section(Paragraph("Second in spine", before: Page)); var landscape = Section(Paragraph("First in spine", before: Page.Replace("WIDELY", "NARROWLY", StringComparison.Ordinal)));
        var result = NativeHwpxImporter.Convert(Package([portrait, landscape], order: [1, 0]), "wrong-extension.hwp"); var xml = Part(result.Bytes, "word/document.xml"); var text = string.Concat(xml.Descendants(W + "t").Select(e => e.Value));
        Assert.True(text.IndexOf("First", StringComparison.Ordinal) < text.IndexOf("Second", StringComparison.Ordinal)); var sections = xml.Descendants(W + "sectPr").ToArray(); Assert.Equal(2, sections.Length);
        Assert.Equal("landscape", sections[0].Element(W + "pgSz")!.Attribute(W + "orient")!.Value); Assert.Equal("11906", sections[1].Element(W + "pgSz")!.Attribute(W + "w")!.Value); Assert.Equal("1984", sections[1].Element(W + "pgMar")!.Attribute(W + "top")!.Value); Validate(result.Bytes);
    }
    [Fact]
    public void TablesKeepSpansNestedContentGridBordersMarginsAndCaptions()
    {
        var nested = "<hp:tbl rowCnt=\"1\" colCnt=\"1\"><hp:sz width=\"5000\" height=\"1000\"/><hp:tr>" + Cell(0, 0, "Nested", width: 5000) + "</hp:tr></hp:tbl>";
        var table = "<hp:tbl rowCnt=\"2\" colCnt=\"3\"><hp:sz width=\"30000\" height=\"6000\"/><hp:pos treatAsChar=\"1\"/><hp:inMargin top=\"100\" left=\"200\" bottom=\"100\" right=\"200\"/><hp:caption side=\"TOP\"><hp:subList>" + Paragraph("Caption") + "</hp:subList></hp:caption><hp:tr>" + Cell(0, 0, "Merged", 2, 2, 20000) + Cell(2, 0, "Right") + "</hp:tr><hp:tr>" + Cell(2, 1, "Bottom", after: nested) + "</hp:tr></hp:tbl>";
        var result = NativeHwpxImporter.Convert(Package([Section(Paragraph("", before: Page + table))]), "tables.hwpx"); var xml = Part(result.Bytes, "word/document.xml"); var outer = xml.Descendants(W + "tbl").First();
        Assert.Equal(3, outer.Element(W + "tblGrid")!.Elements().Count()); Assert.Contains(xml.Descendants(W + "gridSpan"), e => (string?)e.Attribute(W + "val") == "2"); Assert.Contains(xml.Descendants(W + "vMerge"), e => (string?)e.Attribute(W + "val") == "restart"); Assert.Contains(xml.Descendants(W + "vMerge"), e => !e.HasAttributes);
        Assert.Equal(2, xml.Descendants(W + "tbl").Count()); Assert.Contains("Nested", xml.ToString()); Assert.Equal("D9D9D9", outer.Descendants(W + "shd").First().Attribute(W + "fill")!.Value); Assert.Equal("double", outer.Descendants(W + "top").First(e => e.Parent?.Name == W + "tcBorders").Attribute(W + "val")!.Value);
        Assert.Contains("Caption", xml.Root!.Element(W + "body")!.Elements().First().Value); Validate(result.Bytes);
    }
    [Fact]
    public void ImagesHeadersFootersAndPageFieldsHaveIndependentRelationships()
    {
        using var bitmap = new SKBitmap(12, 8); bitmap.Erase(SKColors.CornflowerBlue); using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100); var png = encoded.ToArray();
        var image = "<hp:pic textWrap=\"SQUARE\"><hp:sz width=\"7200\" height=\"3600\"/><hp:pos treatAsChar=\"0\" horzRelTo=\"PAPER\" vertRelTo=\"PARA\" horzOffset=\"720\" vertOffset=\"4294967196\"/><hp:img><hc:img binaryItemIDRef=\"image1\"/></hp:img></hp:pic>";
        var controls = "<hp:ctrl><hp:header applyPageType=\"BOTH\"><hp:subList>" + Paragraph("Header", before: image) + "</hp:subList></hp:header><hp:footer><hp:subList>" + Paragraph("Footer") + "</hp:subList></hp:footer><hp:pageNum pos=\"BOTTOM_CENTER\" formatType=\"ROMAN_CAPITAL\" sideChar=\"-\"/><hp:pageHiding hidePageNum=\"1\"/><hp:newNum numType=\"PAGE\" num=\"3\"/></hp:ctrl>";
        var result = NativeHwpxImporter.Convert(Package([Section(Paragraph("Body", before: Page + controls + image))], new() { ["BinData/image1.png"] = png }), "images.hwpx");
        var document = Part(result.Bytes, "word/document.xml"); Assert.Single(document.Descendants(Wp + "anchor")); Assert.Equal("91440", document.Descendants(Wp + "positionH").Single().Value); Assert.Equal("-12700", document.Descendants(Wp + "positionV").Single().Value);
        Assert.Contains("Header", Part(result.Bytes, "word/header1.xml").ToString()); Assert.Contains("PAGE", Part(result.Bytes, "word/footer1.xml").ToString()); Assert.DoesNotContain("PAGE", Part(result.Bytes, "word/footer2.xml").ToString());
        using var zip = new ZipArchive(new MemoryStream(result.Bytes, false)); Assert.NotNull(zip.GetEntry("word/_rels/header1.xml.rels")); Assert.Equal(png, Bytes(result.Bytes, "word/media/hwp1.png")); Assert.Single(document.Descendants(W + "titlePg")); Validate(result.Bytes);
    }
    [Fact]
    public void NumberingTextboxesAndUnsupportedControlsAreReportedWithoutInventingContent()
    {
        var shape = "<hp:rect><hp:pos treatAsChar=\"1\"/><hp:drawText><hp:subList>" + Paragraph("Editable box") + "</hp:subList></hp:drawText></hp:rect><hp:equation/><hp:ole/><hp:ctrl><hp:footNote/><hp:endNote/></hp:ctrl>";
        var result = NativeHwpxImporter.Convert(Package([Section(Paragraph("One", para: "2", before: Page) + Paragraph("Two", para: "2") + Paragraph("", before: shape))]), "counts.hwpx"); var text = string.Concat(Part(result.Bytes, "word/document.xml").Descendants(W + "t").Select(e => e.Value));
        Assert.Contains("나.\u2002One", text); Assert.Contains("다.\u2002Two", text); Assert.Contains("Editable box", text);
        Assert.Contains(result.Warnings, warning => warning.Contains("static text (2)", StringComparison.Ordinal)); Assert.Contains(result.Warnings, warning => warning.Contains("equations not converted (1)", StringComparison.Ordinal)); Assert.Contains(result.Warnings, warning => warning.Contains("footnote not converted (1)", StringComparison.Ordinal)); Validate(result.Bytes);
    }
    [Fact]
    public void HostileXmlInvalidTableGeometryAndArchivePathsStopBeforeProducingADocx()
    {
        var badDtd = "<!DOCTYPE sec [<!ENTITY secret SYSTEM \"file:///etc/passwd\">]><hs:sec " + Namespaces + "><hp:p><hp:run><hp:t>&secret;</hp:t></hp:run></hp:p></hs:sec>";
        Assert.ThrowsAny<Exception>(() => NativeHwpxImporter.Convert(Package([badDtd]), "hostile.hwpx"));
        Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Package([Section(Paragraph("", before: "<hp:tbl rowCnt=\"1000000000\" colCnt=\"1\"/>"))]), "large.hwpx"));
        Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Package([Section(Paragraph("safe"))], new() { ["../escape"] = [1] }), "path.hwpx"));
        Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Package([Section(Paragraph("safe"))], order: [5]), "missing-spine.hwpx"));
        Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Package([Section(Paragraph("safe"))], order: [0, 0]), "duplicate-spine.hwpx"));
        var deep = Section(string.Concat(Enumerable.Repeat("<hp:container>", 130)) + string.Concat(Enumerable.Repeat("</hp:container>", 130))); Assert.Throws<DocumentOperationException>(() => NativeHwpxImporter.Convert(Package([deep]), "deep.hwpx"));
        Assert.Throws<OperationCanceledException>(() => NativeHwpxImporter.Convert(Package([Section(Paragraph("body"))]), "cancel.hwpx", new CancellationToken(true)));
    }
    private static string Cell(int column, int row, string text, int columns = 1, int rows = 1, int width = 10000, string after = "") => "<hp:tc borderFillIDRef=\"1\" hasMargin=\"1\"><hp:cellAddr colAddr=\"" + column + "\" rowAddr=\"" + row + "\"/><hp:cellSpan colSpan=\"" + columns + "\" rowSpan=\"" + rows + "\"/><hp:cellSz width=\"" + width + "\" height=\"3000\"/><hp:cellMargin left=\"510\" right=\"510\" top=\"141\" bottom=\"141\"/><hp:subList vertAlign=\"CENTER\">" + Paragraph(text, before: after) + "</hp:subList></hp:tc>";
    private static string Paragraph(string text, string character = "0", string before = "", string para = "0") => "<hp:p paraPrIDRef=\"" + para + "\"><hp:run charPrIDRef=\"" + character + "\">" + before + "<hp:t>" + text + "</hp:t></hp:run></hp:p>";
    private static string Section(string body) => "<hs:sec " + Namespaces + ">" + body + "</hs:sec>";
    private static byte[] Package(string[] sections, Dictionary<string, byte[]>? extra = null, int[]? order = null)
    {
        using var memory = new MemoryStream(); using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            void Write(string name, byte[] value) { using var stream = zip.CreateEntry(name).Open(); stream.Write(value); }
            Write("mimetype", "application/hwp+zip"u8.ToArray()); Write("Contents/header.xml", Encoding.UTF8.GetBytes(Header)); for (var i = 0; i < sections.Length; i++) Write("Contents/section" + i + ".xml", Encoding.UTF8.GetBytes(sections[i]));
            foreach (var (path, bytes) in extra ?? []) Write(path, bytes);
            var manifest = "<opf:package xmlns:opf=\"http://www.idpf.org/2007/opf/\"><opf:manifest>" + string.Concat(Enumerable.Range(0, sections.Length).Select(i => "<opf:item id=\"section" + i + "\" href=\"Contents/section" + i + ".xml\"/>")) + string.Concat((extra ?? []).Keys.Select(path => "<opf:item id=\"" + Path.GetFileNameWithoutExtension(path) + "\" href=\"" + path + "\"/>")) + "</opf:manifest><opf:spine>" + string.Concat((order ?? Enumerable.Range(0, sections.Length).ToArray()).Select(i => "<opf:itemref idref=\"section" + i + "\"/>")) + "</opf:spine></opf:package>";
            Write("Contents/content.hpf", Encoding.UTF8.GetBytes(manifest));
        }
        return memory.ToArray();
    }
    private static byte[] Bytes(byte[] archive, string name) { using var zip = new ZipArchive(new MemoryStream(archive, false)); using var input = zip.GetEntry(name)!.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray(); }
    private static XDocument Part(byte[] archive, string name) => XDocument.Load(new MemoryStream(Bytes(archive, name), false));
    private static void Validate(byte[] bytes) { using var word = WordprocessingDocument.Open(new MemoryStream(bytes, false), false); var errors = new OpenXmlValidator().Validate(word).Take(8).Select(e => e.Description + " " + e.Path?.XPath).ToArray(); Assert.True(errors.Length == 0, string.Join('\n', errors)); }
}
