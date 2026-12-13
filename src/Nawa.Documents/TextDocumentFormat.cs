using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

internal sealed class TextDocumentFormat(string kind) : IDocumentFormat
{
    public string Kind { get; } = kind;
    public byte[] Create(string title, string content) => new UTF8Encoding(false, true).GetBytes(Kind == "html" && content.Length == 0 ? $"<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(title)}</title></head><body>\n\n</body></html>\n" : content);
    private static (Encoding Encoding, int Prefix, string Text) Decode(byte[] bytes)
    {
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("The source editor accepts text files up to 16 MB.");
        Encoding encoding = new UTF8Encoding(false, true); var prefix = 0;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) { encoding = new UTF32Encoding(false, true, true); prefix = 4; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) { encoding = new UTF32Encoding(true, true, true); prefix = 4; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) { encoding = new UnicodeEncoding(false, true, true); prefix = 2; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) { encoding = new UnicodeEncoding(true, true, true); prefix = 2; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) { encoding = new UTF8Encoding(true, true); prefix = 3; }
        string text;
        try { text = encoding.GetString(bytes, prefix, bytes.Length - prefix); }
        catch (DecoderFallbackException error) { throw new InvalidDataException("This file is not valid UTF-8 or BOM-marked Unicode text. Convert its encoding before editing it here.", error); }
        if (text.Contains('\0')) throw new DocumentOperationException("BINARY_FILE", "This file contains binary data and cannot be opened in the source editor.");
        return (encoding, prefix, text);
    }
    public DocumentContent Read(byte[] bytes)
    {
        var (encoding, prefix, text) = Decode(bytes);
        return new(text, new JsonObject { ["content"] = text, ["encoding"] = encoding.WebName, ["byteOrderMark"] = prefix > 0 }, Kind == "html" ? ["HTML is edited as source. Scripts and external content are never executed by the document engine."] : []);
    }
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments)
    {
        var (encoding, prefix, text) = Decode(bytes); var changed = 1; string next;
        if (operation == "set_content") next = arguments.Required("content", 16 * 1024 * 1024);
        else if (operation == "replace_text")
        {
            var find = arguments.Required("find"); var replacement = arguments.Required("replace"); if (find.Length == 0) throw new ArgumentException("find must not be empty.");
            var comparison = arguments.Flag("matchCase", true) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; changed = 0;
            for (var offset = 0; offset <= text.Length - find.Length;) { var index = text.IndexOf(find, offset, comparison); if (index < 0) break; changed++; offset = index + find.Length; }
            next = text.Replace(find, replacement, comparison);
        }
        else { Input.Unsupported(Kind, operation); return null!; }
        if (next == text) return new(bytes, "The source is unchanged.", 0);
        if (next.Contains('\0')) throw new ArgumentException("Text documents cannot contain NUL characters.");
        var encoded = encoding.GetBytes(next); if (encoded.Length > 16 * 1024 * 1024) throw new ArgumentException("The source exceeds the 16 MB text limit.");
        return new(prefix > 0 ? [.. encoding.GetPreamble(), .. encoded] : encoded, $"Applied {operation}.", changed);
    }
}

internal sealed class ImageDocumentFormat : IDocumentFormat
{
    public string Kind => "image";
    public byte[] Create(string title, string content) => throw new DocumentOperationException("UNSUPPORTED_OPERATION", "Image creation is not a document-engine operation.");
    public DocumentContent Read(byte[] bytes)
    {
        using var data = SkiaSharp.SKData.CreateCopy(bytes);
        using var codec = SkiaSharp.SKCodec.Create(data) ?? throw new InvalidDataException("The image is not a supported encoded bitmap.");
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 40_000_000) throw new InvalidDataException("Images must have positive dimensions and at most 40 million pixels.");
        return new("", new JsonObject { ["byteLength"] = bytes.Length, ["width"] = codec.Info.Width, ["height"] = codec.Info.Height, ["format"] = codec.EncodedFormat.ToString().ToLowerInvariant() }, ["Image pixels are read-only. Windows system OCR uses installed recognition languages and requires the installed Nawa MSIX package."], true);
    }
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments) => throw new DocumentOperationException("READ_ONLY", "This image preview is read-only.");
}
