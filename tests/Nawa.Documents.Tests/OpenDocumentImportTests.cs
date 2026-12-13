using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace Nawa.Documents.Tests;

public sealed class OpenDocumentImportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-odf-test-" + Guid.NewGuid().ToString("N"));
    private const string Namespaces = """
        xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0" xmlns:xlink="http://www.w3.org/1999/xlink" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0"
        """;
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j1xoAAAAASUVORK5CYII=");
    public OpenDocumentImportTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    private static byte[] Odf(string body, bool slides = false, string extra = "", bool encrypted = false)
    {
        var mime = "application/vnd.oasis.opendocument." + (slides ? "presentation" : "text"); var type = slides ? "presentation" : "text";
        var styles = """
            <office:styles><style:style style:name="Base" style:family="paragraph"><style:text-properties fo:font-weight="bold" fo:font-size="16pt" fo:color="#134e4a"/><style:paragraph-properties fo:text-align="center" fo:margin-bottom="6pt"/></style:style><style:style style:name="Emphasis" style:family="text"><style:text-properties fo:font-style="italic"/></style:style><style:style style:name="Filled" style:family="table-cell"><style:table-cell-properties fo:background-color="#d1fae5"/></style:style><text:list-style style:name="Bullet"><text:list-level-style-bullet text:level="1" text:bullet-char="•"/></text:list-style></office:styles><office:automatic-styles><style:page-layout style:name="Page"><style:page-layout-properties fo:page-width="10in" fo:page-height="7.5in" fo:margin="1in"/></style:page-layout></office:automatic-styles><office:master-styles><style:master-page style:name="Master" style:page-layout-name="Page"/></office:master-styles>
            """;
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            void Add(string name, byte[] bytes) { using var stream = zip.CreateEntry(name).Open(); stream.Write(bytes); }
            void Xml(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));
            Xml("mimetype", mime); Xml("META-INF/manifest.xml", "<manifest:manifest xmlns:manifest='urn:oasis:names:tc:opendocument:xmlns:manifest:1.0'><manifest:file-entry manifest:full-path='/' manifest:media-type='" + mime + "'/>" + (encrypted ? "<manifest:encryption-data/>" : "") + "</manifest:manifest>");
            Xml("styles.xml", "<office:document-styles " + Namespaces + ">" + styles + "</office:document-styles>");
            Xml("content.xml", "<office:document-content " + Namespaces + "><office:body><office:" + type + ">" + body + "</office:" + type + "></office:body>" + extra + "</office:document-content>"); Add("Pictures/image.png", Png);
        }
        return memory.ToArray();
    }
    private static string Frame(string inner, string name = "Image") => "<draw:frame draw:name='" + name + "' svg:x='1in' svg:y='1in' svg:width='2in' svg:height='1in'>" + inner + "</draw:frame>";
    [Fact]
    public async Task NativeOdtKeepsEditableFormattingListsLinksTablesPicturesAndPageSize()
    {
        var body = """
            <text:h text:outline-level="2">Nawa 日本語 العربية</text:h><text:p text:style-name="Base">Bold <text:span text:style-name="Emphasis">italic</text:span><text:s text:c="2"/><text:a xlink:href="https://example.test/">link</text:a><text:tab/>end<text:line-break/>next</text:p><text:list text:style-name="Bullet"><text:list-item><text:p>First item</text:p><text:list><text:list-item><text:p>Nested item</text:p></text:list-item></text:list></text:list-item></text:list><table:table><table:table-column table:number-columns-repeated="3"/><table:table-row><table:table-cell table:number-columns-spanned="2" table:number-rows-spanned="2" table:style-name="Filled"><text:p>Merged</text:p></table:table-cell><table:covered-table-cell/><table:table-cell><text:p>Right</text:p></table:table-cell></table:table-row><table:table-row><table:covered-table-cell/><table:covered-table-cell/><table:table-cell><text:p>Bottom right</text:p></table:table-cell></table:table-row></table:table>
            """;
        var input = Odf(body + Frame("<draw:image xlink:href='Pictures/image.png'/>")); var original = (byte[])input.Clone(); var result = OpenDocumentImporter.Convert(input, "source.odt"); Assert.Equal(original, input); Assert.Equal(".docx", result.TargetExtension);
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Bytes), false); var text = document.MainDocumentPart!.Document!.InnerText; Assert.Contains("Nawa 日本語 العربية", text); Assert.Contains("Nested item", text); Assert.Contains("Merged", text); Assert.Single(document.MainDocumentPart.ImageParts);
        var xml = XDocument.Parse(document.MainDocumentPart.Document.OuterXml); XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        Assert.NotEmpty(xml.Descendants(w + "b")); Assert.NotEmpty(xml.Descendants(w + "i")); Assert.NotEmpty(xml.Descendants(w + "gridSpan")); Assert.Equal(2, xml.Descendants(w + "vMerge").Count()); Assert.Equal("14400", (string?)xml.Descendants(w + "pgSz").Single().Attribute(w + "w"));
        Assert.Single(document.MainDocumentPart.HyperlinkRelationships); Assert.NotNull(document.MainDocumentPart.NumberingDefinitionsPart);
        var errors = new OpenXmlValidator().Validate(document).Take(10).Select(x => x.Description).ToArray(); Assert.Empty(errors);
        var output = Path.Combine(folder, "copy.docx"); await File.WriteAllBytesAsync(output, result.Bytes); await using var session = await new DocumentEngine().OpenAsync(output); await session.ExecuteAsync("replace_text", new() { ["find"] = "Nawa", ["replace"] = "Edited" }); Assert.Contains("Edited", (await session.ReadAsync())["text"]!.GetValue<string>());
    }
    [Fact]
    public async Task NativeOdpKeepsEditableTextBoxesStylesPicturesAndSlideGeometry()
    {
        var first = Frame("<draw:text-box><text:p text:style-name='Base'>Slide 日本語 <text:span text:style-name='Emphasis'>العربية</text:span></text:p><text:list><text:list-item><text:p>Point</text:p></text:list-item></text:list></draw:text-box>", "Title");
        var source = Odf("<draw:page draw:name='First'>" + first + Frame("<draw:image xlink:href='Pictures/image.png'/>") + "<presentation:notes><text:p>Private note</text:p></presentation:notes></draw:page><draw:page draw:name='Second'>" + Frame("<draw:text-box><text:p>Second slide</text:p></draw:text-box>") + "</draw:page>", true);
        var result = OpenDocumentImporter.Convert(source, "deck.odp"); Assert.Equal(".pptx", result.TargetExtension); Assert.Contains(result.Warnings, x => x.Contains("presentation notes", StringComparison.Ordinal));
        using var document = PresentationDocument.Open(new MemoryStream(result.Bytes), false); Assert.Equal(2, document.PresentationPart!.SlideParts.Count()); Assert.Equal(9144000, document.PresentationPart.Presentation!.SlideSize!.Cx!.Value); Assert.Single(document.PresentationPart.SlideParts.SelectMany(x => x.ImageParts));
        var errors = new OpenXmlValidator().Validate(document).Take(10).Select(x => x.Description).ToArray(); Assert.Empty(errors);
        var output = Path.Combine(folder, "copy.pptx"); await File.WriteAllBytesAsync(output, result.Bytes); await using var session = await new DocumentEngine().OpenAsync(output); Assert.Contains("Slide 日本語 العربية", (await session.ReadAsync())["text"]!.GetValue<string>());
        await session.ExecuteAsync("replace_text", new() { ["find"] = "Second", ["replace"] = "Updated" }); Assert.Contains("Updated slide", (await session.ReadAsync())["text"]!.GetValue<string>());
    }
    [Fact]
    public void NativeOdfRejectsEncryptionUnsafeLinksAndExpansionAbuse()
    {
        Assert.Equal("ENCRYPTED_DOCUMENT", Assert.Throws<DocumentOperationException>(() => OpenDocumentImporter.Convert(Odf("<text:p>Encrypted</text:p>", encrypted: true), "file.odt")).Code);
        Assert.Throws<DocumentOperationException>(() => OpenDocumentImporter.Convert(Odf("<text:p><text:s text:c='1000000000'/></text:p>"), "bad.odt"));
        var result = OpenDocumentImporter.Convert(Odf("<text:p>Safe <text:a xlink:href='file:///etc/passwd'>unsafe link</text:a></text:p>" + Frame("<draw:image xlink:href='https://example.invalid/image.png'/>")), "safe.odt");
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Bytes), false); Assert.Empty(document.MainDocumentPart!.HyperlinkRelationships); Assert.Empty(document.MainDocumentPart.ImageParts); Assert.Contains(result.Warnings, x => x.Contains("external images", StringComparison.Ordinal));
        Assert.Throws<OperationCanceledException>(() => OpenDocumentImporter.Convert(Odf("<text:p>Text</text:p>"), "cancel.odt", new CancellationToken(true)));
    }
    [Fact]
    public async Task OpeningOdtUsesNativeImportAndKeepsTheOriginalThroughEditAndSaveAs()
    {
        var original = Odf("<text:p>Original text</text:p>"); var source = Path.Combine(folder, "source.odt"); await File.WriteAllBytesAsync(source, original);
        await using var session = await new DocumentEngine().OpenAsync(source); Assert.True(session.Descriptor()["requiresSaveAs"]!.GetValue<bool>());
        await session.ExecuteAsync("replace_text", new() { ["find"] = "Original", ["replace"] = "Edited" });
        Assert.Equal("IMPORT_SOURCE_READ_ONLY", (await Assert.ThrowsAsync<DocumentOperationException>(() => session.SaveAsync())).Code);
        var destination = Path.Combine(folder, "copy.docx"); await session.SaveAsync(destination); Assert.Equal(original, await File.ReadAllBytesAsync(source)); Assert.False(session.Descriptor()["requiresSaveAs"]!.GetValue<bool>());
        await using var copy = await new DocumentEngine().OpenAsync(destination); Assert.Contains("Edited text", (await copy.ReadAsync())["text"]!.GetValue<string>());
    }
}
