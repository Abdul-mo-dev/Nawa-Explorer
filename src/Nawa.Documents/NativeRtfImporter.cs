using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ProEdit.Documents;
using ProEdit.OpenXml;

namespace Nawa.Documents;

/// <summary>Bounded managed RTF import. Source bytes stay unchanged and never execute fields or OLE objects.</summary>
public static class NativeRtfImporter
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    public static bool IsRtf(ReadOnlySpan<byte> bytes) => bytes.StartsWith("{\\rtf"u8);

    public static LegacyOfficeImport Convert(byte[] source, string sourceName, CancellationToken cancellationToken = default)
    {
        var parsed = Parse(source, cancellationToken);
        var bytes = NativeWordDocumentCodec.Save(parsed.Document); cancellationToken.ThrowIfCancellationRequested();
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The converted RTF exceeds 64 MB.");
        _ = new WordDocumentFormat().Read(bytes);
        var safeName = EmailReader.SafeFileName(sourceName, 0);
        return new(bytes, sourceName, Path.GetExtension(sourceName).ToLowerInvariant(), "docs", ".docx",
            Path.GetFileNameWithoutExtension(safeName) + ".docx", System.Convert.ToHexStringLower(SHA256.HashData(source)),
            ["Imported RTF as an editable DOCX using the native C# engine. The original is unchanged; save the copy as DOCX.", .. parsed.Warnings]);
    }

    internal static string ReadText(byte[] source, CancellationToken cancellationToken)
    {
        var parsed = Parse(source, cancellationToken); using var output = new MemoryStream();
        new DocxExporter().Save(parsed.Document, output); cancellationToken.ThrowIfCancellationRequested();
        return new WordDocumentFormat().Read(output.ToArray()).Text;
    }

    private static (Document Document, IReadOnlyList<string> Warnings) Parse(byte[] source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (source.Length > MaximumBytes) throw new InvalidDataException("RTF import is limited to 16 MB.");
        if (!IsRtf(source)) throw new InvalidDataException("The file does not have an RTF document header.");
        // Latin-1 maps bytes one-to-one. The RTF parser applies ansicpg, hex escapes,
        // signed Unicode controls and uc fallback counts itself.
        var rtf = Encoding.Latin1.GetString(source); var warnings = Validate(rtf, ct);
        if (!DocumentRtfParser.TryParse(rtf, out var document)) throw new InvalidDataException("The RTF structure could not be imported.");
        document.Macros.IsTrusted = false; document.Macros.Items.Clear();
        ct.ThrowIfCancellationRequested(); return (document, warnings);
    }

    private static IReadOnlyList<string> Validate(string rtf, CancellationToken ct)
    {
        var depth = 0; var tokens = 0; var closed = false; var unsupportedObjects = false;
        for (var i = 0; i < rtf.Length; i++)
        {
            if ((i & 16383) == 0) ct.ThrowIfCancellationRequested();
            var c = rtf[i];
            if (closed) { if (!char.IsWhiteSpace(c) && c != '\0') throw new InvalidDataException("Unexpected data follows the RTF document."); continue; }
            if (c == '{') { if (++depth > 128) throw new InvalidDataException("RTF groups exceed 128 nesting levels."); continue; }
            if (c == '}') { if (--depth < 0) throw new InvalidDataException("The RTF group structure is invalid."); if (depth == 0) closed = true; continue; }
            if (c != '\\') continue;
            if (++tokens > 1_000_000 || ++i >= rtf.Length) throw new InvalidDataException("The RTF control stream is invalid or too large.");
            if (rtf[i] == '\'')
            {
                if (i + 2 >= rtf.Length || !Uri.IsHexDigit(rtf[i + 1]) || !Uri.IsHexDigit(rtf[i + 2])) throw new InvalidDataException("An RTF byte escape is incomplete.");
                i += 2; continue;
            }
            if (!char.IsAsciiLetter(rtf[i])) continue;
            var start = i; while (i < rtf.Length && char.IsAsciiLetter(rtf[i])) i++;
            if (i - start > 64) throw new InvalidDataException("An RTF control word is too long.");
            var word = rtf.AsSpan(start, i - start); var parameterStart = i;
            if (i < rtf.Length && rtf[i] == '-') i++;
            while (i < rtf.Length && char.IsAsciiDigit(rtf[i])) i++;
            var parameter = rtf.AsSpan(parameterStart, i - parameterStart);
            if (parameter.Length > 12) throw new InvalidDataException("An RTF control parameter is outside its permitted range.");
            if (i < rtf.Length && rtf[i] == ' ') i++;
            if (word.SequenceEqual("bin"))
            {
                if (!int.TryParse(parameter, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var length) || length < 0 || length > rtf.Length - i)
                    throw new InvalidDataException("An RTF binary block has an invalid length.");
                i += length;
            }
            if (word.SequenceEqual("object") || word.SequenceEqual("objdata") || word.SequenceEqual("datafield")) unsupportedObjects = true;
            i--;
        }
        if (depth != 0 || !closed) throw new InvalidDataException("The RTF document has an unclosed group.");
        return unsupportedObjects
            ? ["Embedded OLE objects and application-specific binary fields are not executed or imported. Review their visible placeholder/result text in the copy.", "Review imported pagination, uncommon drawing objects and document-specific fields before saving."]
            : ["Review imported pagination, uncommon drawing objects and document-specific fields before saving."];
    }
}
