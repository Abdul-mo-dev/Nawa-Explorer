using System.Text;

namespace Nawa.Documents;

public sealed partial class DocumentEngine
{
    public const int MaximumSourceDraftBytes = 16 * 1024 * 1024;

    /// <summary>Create editable source in memory. No source path or disk file exists until an explicit Save As.</summary>
    public async Task<DocumentSession> CreateDraftAsync(string kind, string content = "", string? name = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); kind = DocumentCapabilities.NormalizeKind(kind);
        if (kind is not ("text" or "markdown" or "html")) throw new DocumentOperationException("UNSUPPORTED_FORMAT", "Unsaved source drafts support text, Markdown, and HTML.");
        ArgumentNullException.ThrowIfNull(content);
        var suggestedName = DraftName(name, kind);
        if (content.Length > MaximumSourceDraftBytes) throw new InvalidDataException("Source drafts are limited to 16 MiB of UTF-8 text.");
        var format = formats[kind];
        var bytes = await Task.Run(() =>
        {
            var utf8 = new UTF8Encoding(false, true);
            if (utf8.GetByteCount(content) > MaximumSourceDraftBytes) throw new InvalidDataException("Source drafts are limited to 16 MiB of UTF-8 text.");
            return utf8.GetBytes(content);
        }, ct);
        var parsed = await Task.Run(() => format.Read(bytes), ct);
        return new DocumentSession("", format, bytes, parsed, requiresSaveAs: true, suggestedName: suggestedName);
    }

    internal static string DraftName(string? name, string kind)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Untitled" : name.Trim();
        if (name.Length > 200 || name.Any(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character)) || name is "." or "..")
            throw new ArgumentException("The draft name must be a filename of at most 200 characters, without a path or reserved filename characters.");
        var stem = Path.GetFileNameWithoutExtension(name).TrimEnd(' ', '.');
        if (stem.Length == 0) stem = "Untitled";
        var result = stem + DocumentCapabilities.Extension(kind);
        if (result.Length > 200) throw new ArgumentException("The suggested filename, including its extension, must not exceed 200 characters.");
        return result;
    }
}
