using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using OpenMcdf;

namespace Nawa.Documents;

public sealed record LegacyOfficeImport(byte[] Bytes, string SourceName, string SourceExtension, string Kind,
    string TargetExtension, string SuggestedName, string SourceHash, IReadOnlyList<string> Warnings);
public sealed record LegacyOfficeAvailability(bool Available, string Message);

/// <summary>Imports a private editable copy with native managed format engines. Never executes an external office converter or writes the source.</summary>
public static class LegacyOfficeImporter
{
    private static readonly HashSet<string> WordExtensions = new(StringComparer.OrdinalIgnoreCase) { ".doc", ".dot", ".hwp", ".hwpx", ".rtf", ".docm", ".dotm", ".dotx", ".odt", ".ott" };
    private static readonly HashSet<string> PresentationExtensions = new(StringComparer.OrdinalIgnoreCase) { ".ppt", ".pps", ".pot", ".pptm", ".ppsm", ".potm", ".ppsx", ".potx", ".odp", ".otp" };
    private static readonly byte[] CompoundMagic = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
    public static bool Supports(string sourceName) => WordExtensions.Contains(Path.GetExtension(sourceName)) || PresentationExtensions.Contains(Path.GetExtension(sourceName));
    public static string KindForPath(string sourceName) => WordExtensions.Contains(Path.GetExtension(sourceName)) ? "docs" : PresentationExtensions.Contains(Path.GetExtension(sourceName)) ? "slides" : throw new DocumentOperationException("UNSUPPORTED_FORMAT", "This legacy import accepts Word and PowerPoint source formats.");
    public static LegacyOfficeAvailability Availability() => new(true,
        "Native C# document import is available for supported binary Word/PowerPoint, RTF, OpenDocument and HWPX sources. No external office converter is required.");

    public static async Task<LegacyOfficeImport> ConvertAsync(byte[] sourceBytes, string sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceBytes); cancellationToken.ThrowIfCancellationRequested();
        if (sourceBytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("Legacy Office imports are limited to 64 MB.");
        var extension = Path.GetExtension(sourceName).ToLowerInvariant(); var kind = KindForPath(sourceName);
        if (OpenDocumentImporter.Supports(sourceName)) return await Task.Run(() => OpenDocumentImporter.Convert(sourceBytes, sourceName, cancellationToken), cancellationToken);
        if (kind == "docs" && (extension == ".rtf" || NativeRtfImporter.IsRtf(sourceBytes))) return await Task.Run(() => NativeRtfImporter.Convert(sourceBytes, sourceName, cancellationToken), cancellationToken);
        if (NativeHwpxImporter.Supports(sourceName)) return await Task.Run(() => NativeHwpxImporter.Convert(sourceBytes, sourceName, cancellationToken), cancellationToken);
        if (NativePptImporter.Supports(sourceName)) return await Task.Run(() => NativePptImporter.Convert(sourceBytes, sourceName, cancellationToken), cancellationToken);
        if (NativeDocImporter.Supports(sourceName)) return await Task.Run(() => NativeDocImporter.Convert(sourceBytes, sourceName, cancellationToken), cancellationToken);
        ValidateSource(sourceBytes, extension, cancellationToken);
        if (!OfficePackageVariants.IsPackagePath(sourceName))
            throw new DocumentOperationException("UNSUPPORTED_LEGACY_FORMAT", "This source has no native import adapter. The original file is unchanged.");
        // Normal opens already use OfficePackageVariants directly. This route is for
        // explicit converter API callers and retains the established macro policy.
        var package = new ArchivePackage(sourceBytes); package.RequireEditable();
        var hasMacros = package.Names.Any(name => name.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase));
        var macroEnabled = hasMacros || extension.EndsWith('m');
        var destination = kind == "docs" ? (macroEnabled ? ".docm" : ".docx") : (macroEnabled ? ".pptm" : ".pptx");
        var converted = OfficePackageVariants.PrepareSave(sourceBytes, kind, "copy" + destination).ToArray(); cancellationToken.ThrowIfCancellationRequested();
        var name = EmailReader.SafeFileName(sourceName, 0);
        return new(converted, sourceName, extension, kind, destination, Path.GetFileNameWithoutExtension(name) + destination,
            Convert.ToHexStringLower(SHA256.HashData(sourceBytes)),
            ["Created an editable native Office package copy. The original file is unchanged.",
                hasMacros ? "The imported VBA project is preserved in a macro-enabled copy. Nawa never executes imported macros." : "The template/slideshow declaration is normalized to an editable document/presentation."]);
    }

    internal static void ValidateSource(byte[] source, string extension, CancellationToken ct)
    {
        if (source.AsSpan().StartsWith(CompoundMagic))
        {
            using var stream = new MemoryStream(source, false); using var root = RootStorage.Open(stream, StorageModeFlags.StrictValidation);
            if (root.ContainsEntry("EncryptedPackage") || root.ContainsEntry("EncryptionInfo")) throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Encrypted Office documents cannot be imported. Save an unencrypted copy in its original application.");
            if (!root.ContainsEntry("WordDocument") && !root.ContainsEntry("PowerPoint Document")) throw new InvalidDataException("The file is not a supported legacy Word or PowerPoint document.");
            return;
        }
        if (source.AsSpan().StartsWith("{\\rtf"u8)) { if (extension != ".rtf" && !WordExtensions.Contains(extension)) throw new InvalidDataException("An RTF stream cannot be imported as a presentation."); return; }
        if (!source.AsSpan().StartsWith("PK"u8)) throw new InvalidDataException("The source has no supported Office, OpenDocument or RTF signature.");
        var parts = ValidateZip(source, ct);
        if (parts.Any(x => x.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase) || x.Equals("META-INF/documentsignatures.xml", StringComparison.OrdinalIgnoreCase))) throw new DocumentOperationException("SIGNED_DOCUMENT", "Signed Office packages are kept read-only. Importing would discard their digital signatures.");
        if (extension is ".odt" or ".ott" or ".odp" or ".otp")
        {
            using var stream = new MemoryStream(source, false); using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var expected = extension is ".odt" or ".ott" ? "application/vnd.oasis.opendocument.text" : "application/vnd.oasis.opendocument.presentation"; if (extension is ".ott" or ".otp") expected += "-template";
            var mime = zip.GetEntry("mimetype") ?? throw new InvalidDataException("The OpenDocument MIME part is missing.");
            using var mimeReader = new StreamReader(mime.Open()); if (mime.Length > 256 || mimeReader.ReadToEnd().Trim() != expected) throw new InvalidDataException("The OpenDocument MIME type does not match its extension.");
            var manifest = zip.GetEntry("META-INF/manifest.xml") ?? throw new InvalidDataException("The OpenDocument manifest is missing.");
            using var manifestStream = manifest.Open(); using var reader = XmlReader.Create(manifestStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 });
            var xml = XDocument.Load(reader); if (xml.Descendants().Any(x => x.Name.LocalName == "encryption-data")) throw new DocumentOperationException("ENCRYPTED_DOCUMENT", "Encrypted OpenDocument files cannot be imported.");
            if (!parts.Contains("content.xml")) throw new InvalidDataException("The OpenDocument content part is missing.");
        }
        else
        {
            var package = new ArchivePackage(source); var kind = WordExtensions.Contains(extension) ? "word/" : "ppt/";
            if (!package.MainPart().StartsWith(kind, StringComparison.Ordinal)) throw new InvalidDataException("The Office package does not match the requested editor.");
        }
    }

    internal static HashSet<string> ValidateZip(byte[] bytes, CancellationToken ct)
    {
        using var input = new MemoryStream(bytes, false); using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        if (zip.Entries.Count > 10_000) throw new InvalidDataException("The import archive contains too many parts.");
        var names = new HashSet<string>(StringComparer.Ordinal); var buffer = new byte[65536]; long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.StartsWith('/') || entry.FullName.Contains('\\') || entry.FullName.Contains(':') || entry.FullName.Split('/').Any(x => x is "." or "..") || !names.Add(entry.FullName)) throw new InvalidDataException("The import archive contains an invalid or duplicate part path.");
            if (entry.Length > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("An import archive part exceeds 64 MB.");
            using var stream = entry.Open(); long length = 0; int read;
            while ((read = stream.Read(buffer)) > 0) { ct.ThrowIfCancellationRequested(); length += read; expanded += read; if (length > DocumentEngine.MaximumDocumentBytes || expanded > 128 * 1024 * 1024) throw new InvalidDataException("The import archive exceeds its expanded size limit."); }
        }
        return names;
    }

}
