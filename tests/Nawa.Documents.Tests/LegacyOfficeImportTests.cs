using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using OpenMcdf;

namespace Nawa.Documents.Tests;

public sealed class LegacyOfficeImportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nawa-legacy-test-" + Guid.NewGuid().ToString("N"));
    public LegacyOfficeImportTests() => Directory.CreateDirectory(folder);
    public void Dispose() => Directory.Delete(folder, true);
    [Fact]
    public async Task RealLegacyWordAndPowerPointConvertToEditableModernCopies()
    {
        foreach (var extension in new[] { "doc", "ppt" })
        {
            var original = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyOffice", "legacy-sample." + extension)); var before = SHA256.HashData(original);
            var imported = await LegacyOfficeImporter.ConvertAsync(original, "--not-an-option with spaces." + extension);
            Assert.Equal(before, SHA256.HashData(original)); Assert.Equal(Convert.ToHexStringLower(before), imported.SourceHash); Assert.NotEmpty(imported.Warnings); Assert.Equal(extension == "doc" ? ".docx" : ".pptx", imported.TargetExtension);
            var output = Path.Combine(folder, "converted" + imported.TargetExtension); await File.WriteAllBytesAsync(output, imported.Bytes); await using var session = await new DocumentEngine().OpenAsync(output);
            var text = (await session.ReadAsync())["text"]!.GetValue<string>(); Assert.False(string.IsNullOrWhiteSpace(text)); Assert.True(session.Descriptor()["canSave"]!.GetValue<bool>());
        }
    }
    [Fact]
    public async Task RtfImportPreservesUnicodeAndNeverCreatesBesideOriginal()
    {
        var input = Path.Combine(folder, "source.rtf"); var bytes = Encoding.ASCII.GetBytes(@"{\rtf1\ansi Native Nawa \u26085?\u26412?\u35486?}"); await File.WriteAllBytesAsync(input, bytes);
        var imported = await LegacyOfficeImporter.ConvertAsync(bytes, input); Assert.False(File.Exists(Path.Combine(folder, "source.docx"))); Assert.Equal(bytes, await File.ReadAllBytesAsync(input));
        var output = Path.Combine(folder, "copy.docx"); await File.WriteAllBytesAsync(output, imported.Bytes); await using var session = await new DocumentEngine().OpenAsync(output); Assert.Contains("Native Nawa 日本語", (await session.ReadAsync())["text"]!.GetValue<string>());
    }
    [Fact]
    public async Task InvalidEncryptedAndCanceledSourcesFailBeforeImport()
    {
        var invalid = await Assert.ThrowsAsync<DocumentOperationException>(() => LegacyOfficeImporter.ConvertAsync("not an office document"u8.ToArray(), "bad.doc")); Assert.Equal("INVALID_LEGACY_DOC", invalid.Code);
        await Assert.ThrowsAsync<OperationCanceledException>(() => LegacyOfficeImporter.ConvertAsync("{\\rtf1 body}"u8.ToArray(), "canceled.rtf", new CancellationToken(true)));
        using var memory = new MemoryStream(); using (var root = RootStorage.Create(memory, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen)) { using var stream = root.CreateStream("EncryptedPackage"); stream.WriteByte(1); root.Flush(true); }
        var failure = await Assert.ThrowsAsync<DocumentOperationException>(() => LegacyOfficeImporter.ConvertAsync(memory.ToArray(), "encrypted.doc")); Assert.Equal("ENCRYPTED_DOCUMENT", failure.Code);
    }

    [Theory]
    [InlineData("docs", ".dotx", ".docx")]
    [InlineData("slides", ".ppsx", ".pptx")]
    public async Task DirectPackageVariantImportNormalizesEditableTypeWithoutExternalConversion(string kind, string extension, string target)
    {
        await using var source = await new DocumentEngine().CreateAsync(Path.Combine(folder, "source" + extension), kind, "Title", "Native copy 日本語 العربية");
        var original = await source.BytesAsync(); var before = SHA256.HashData(original);
        var imported = await LegacyOfficeImporter.ConvertAsync(original, "source" + extension);
        Assert.True(LegacyOfficeImporter.Availability().Available); Assert.Equal(target, imported.TargetExtension);
        Assert.Equal(before, SHA256.HashData(original)); Assert.NotSame(original, imported.Bytes);
        using OpenXmlPackage package = kind == "docs" ? WordprocessingDocument.Open(new MemoryStream(imported.Bytes), false) : PresentationDocument.Open(new MemoryStream(imported.Bytes), false);
        Assert.Empty(new OpenXmlValidator().Validate(package));
        if (package is WordprocessingDocument word) Assert.Equal(DocumentFormat.OpenXml.WordprocessingDocumentType.Document, word.DocumentType);
        if (package is PresentationDocument slides) Assert.Equal(DocumentFormat.OpenXml.PresentationDocumentType.Presentation, slides.DocumentType);
    }

    [Theory]
    [InlineData("docs", ".dotm", ".docm", "word")]
    [InlineData("slides", ".potm", ".pptm", "ppt")]
    public async Task DirectPackageVariantImportPreservesMacrosAndRefusesSignedPackages(string kind, string extension, string target, string prefix)
    {
        await using var source = await new DocumentEngine().CreateAsync(Path.Combine(folder, "macro" + extension), kind, "Macro template", "Editable content");
        var parts = ReadParts(await source.BytesAsync()); var macroName = prefix + "/vbaProject.bin"; byte[] macro = [0xd0, 0xcf, 1, 7, 9, 0, 0xff];
        parts[macroName] = macro;
        var types = XDocument.Load(new MemoryStream(parts["[Content_Types].xml"])); types.Root!.Add(new XElement(types.Root.Name.Namespace + "Override", new XAttribute("PartName", "/" + macroName), new XAttribute("ContentType", "application/vnd.ms-office.vbaProject"))); parts["[Content_Types].xml"] = Encoding.UTF8.GetBytes(types.ToString());
        var original = WriteParts(parts); var imported = await LegacyOfficeImporter.ConvertAsync(original, "macro" + extension);
        Assert.Equal(target, imported.TargetExtension); Assert.Equal(macro, ReadParts(imported.Bytes)[macroName]);
        Assert.Equal("MACRO_PRESERVATION", Assert.Throws<DocumentOperationException>(() => { _ = OfficePackageVariants.PrepareSave(imported.Bytes, kind, "copy." + (kind == "docs" ? "docx" : "pptx")); }).Code);
        parts["_xmlsignatures/sig1.xml"] = "<Signature/>"u8.ToArray(); var signed = WriteParts(parts);
        Assert.Equal("SIGNED_DOCUMENT", (await Assert.ThrowsAsync<DocumentOperationException>(() => LegacyOfficeImporter.ConvertAsync(signed, "signed" + extension))).Code);
        Assert.Equal(macro, ReadParts(original)[macroName]);
    }

    private static Dictionary<string, byte[]> ReadParts(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes));
        return zip.Entries.ToDictionary(entry => entry.FullName, entry => { using var input = entry.Open(); using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
    }

    private static byte[] WriteParts(IReadOnlyDictionary<string, byte[]> parts)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var (name, bytes) in parts) { using var entry = zip.CreateEntry(name).Open(); entry.Write(bytes); }
        return output.ToArray();
    }
}
