using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MimeKit;
using OpenMcdf;

namespace Nawa.Documents;

/// <summary>Bounded, offline message parsing. No HTML is rendered and no remote content is fetched.</summary>
public static partial class EmailReader
{
    public const int MaximumBodyCharacters = 2_000_000;
    public const int MaximumAttachments = 100;
    private const int MaximumHeaderBytes = 1024 * 1024;
    private const int MaximumBodyBytes = 8 * 1024 * 1024;
    private static readonly byte[] CompoundMagic = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
    static EmailReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static EmailMessageContent Read(byte[] bytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes); cancellationToken.ThrowIfCancellationRequested();
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("Message files are limited to 64 MB.");
        return bytes.AsSpan().StartsWith(CompoundMagic) ? ReadMsg(bytes, cancellationToken) : ReadEml(bytes, cancellationToken);
    }

    public static EmailAttachmentContent ExtractAttachment(byte[] bytes, string attachmentId, CancellationToken cancellationToken = default)
    {
        if (bytes.LongLength > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("Message files are limited to 64 MB.");
        if (!attachmentId.StartsWith("attachment:", StringComparison.Ordinal) || !int.TryParse(attachmentId.AsSpan(11), NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index is < 0 or >= MaximumAttachments) throw new ArgumentException("The attachment ID is invalid.");
        if (bytes.AsSpan().StartsWith(CompoundMagic))
        {
            var msg = ReadMsg(bytes, cancellationToken);
            var descriptor = msg.Attachments.ElementAtOrDefault(index) ?? throw new DocumentOperationException("ATTACHMENT_NOT_FOUND", "The selected attachment no longer exists.");
            using var msgInput = new MemoryStream(bytes, false); using var root = RootStorage.Open(msgInput, StorageModeFlags.StrictValidation);
            return ExtractMsgAttachment(root, descriptor, index, cancellationToken);
        }
        using var input = new MemoryStream(bytes, false); using var message = ParseEml(input, bytes, cancellationToken);
        var entity = AttachmentParts(message.Body, cancellationToken).Take(MaximumAttachments).ElementAtOrDefault(index) ?? throw new DocumentOperationException("ATTACHMENT_NOT_FOUND", "The selected attachment no longer exists.");
        using var output = new LimitedMemoryStream(DocumentEngine.MaximumDocumentBytes);
        Decode(entity, output, cancellationToken);
        return new(DescribeAttachment(entity, index, output.Length), output.ToArray());
    }

    private static EmailMessageContent ReadEml(byte[] bytes, CancellationToken ct)
    {
        using var input = new MemoryStream(bytes, false); using var message = ParseEml(input, bytes, ct);
        var warnings = new List<string>(); var body = "";
        var parts = BodyParts(message.Body, ct).OfType<TextPart>().Where(x => !x.IsAttachment).ToArray();
        var chosen = parts.FirstOrDefault(x => x.IsPlain) ?? parts.FirstOrDefault(x => x.IsHtml);
        if (chosen is not null)
        {
            try { body = TextContent(chosen, ct); if (chosen.IsHtml) { body = HtmlText(body); warnings.Add("The HTML body is shown as safe text. Remote images, scripts, styling and tracking pixels are not loaded."); } }
            catch (InvalidDataException error) { warnings.Add(error.Message); }
        }
        if (body.Length > MaximumBodyCharacters) { body = body[..MaximumBodyCharacters]; warnings.Add("The message body was truncated at 2 million characters."); }
        if (body.Length == 0 && message.Body is not null) warnings.Add("This message has no readable plain-text or HTML body. Encrypted or compressed bodies are not decrypted.");
        var entities = AttachmentParts(message.Body, ct).Take(MaximumAttachments + 1).ToArray();
        if (entities.Length > MaximumAttachments) warnings.Add("Only the first 100 attachment entries are shown.");
        var attachments = new List<EmailAttachment>();
        for (var i = 0; i < Math.Min(entities.Length, MaximumAttachments); i++)
        {
            ct.ThrowIfCancellationRequested(); using var counter = new CountingStream(DocumentEngine.MaximumDocumentBytes);
            Decode(entities[i], counter, ct); attachments.Add(DescribeAttachment(entities[i], i, counter.Length));
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in message.Headers.Take(500))
        {
            if (headers.TryGetValue(header.Field, out var previous)) headers[header.Field] = Limit(previous + "\n" + header.Value, 16_000);
            else headers[header.Field] = Limit(header.Value, 16_000);
        }
        if (message.Body?.ContentType.MimeType == "multipart/signed" || message.Body?.ContentType.MimeType.Contains("pkcs7", StringComparison.OrdinalIgnoreCase) == true) warnings.Add("Message cryptographic signatures and certificates have not been verified.");
        return new("eml", Limit(message.Subject ?? "", 16_000), AddressText(message.From), message.To.Select(x => Limit(x.ToString(), 4096)).Take(500).ToArray(), message.Cc.Select(x => Limit(x.ToString(), 4096)).Take(500).ToArray(), message.Headers.Contains(HeaderId.Date) ? message.Date.ToString("O", CultureInfo.InvariantCulture) : "", Limit(message.MessageId ?? "", 16_000), body, attachments, headers, warnings);
    }

    private static MimeMessage ParseEml(MemoryStream input, byte[] bytes, CancellationToken ct)
    {
        // Prevent a header or millions of tiny boundary parts from consuming unbounded parser objects.
        var headerEnd = -1; var boundaries = 0; var lineStart = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if ((i & 65535) == 0) ct.ThrowIfCancellationRequested();
            if (i == lineStart && i + 1 < bytes.Length && bytes[i] == '-' && bytes[i + 1] == '-' && ++boundaries > 10_000) throw new InvalidDataException("The message contains too many MIME boundaries.");
            if (bytes[i] != '\n') continue;
            if (headerEnd < 0 && (i == lineStart || i == lineStart + 1 && bytes[lineStart] == '\r')) headerEnd = i + 1;
            lineStart = i + 1;
        }
        if (headerEnd < 0) headerEnd = bytes.Length;
        if (headerEnd > MaximumHeaderBytes) throw new InvalidDataException("The message header exceeds the 1 MB limit.");
        if (!bytes.AsSpan(0, headerEnd).Contains((byte)':') || bytes.AsSpan(0, headerEnd).Contains((byte)0)) throw new InvalidDataException("The file is not a readable EML or MSG message.");
        var options = ParserOptions.Default.Clone(); options.MaxMimeDepth = 32; options.MaxAddressGroupDepth = 16;
        try
        {
            var message = MimeMessage.Load(options, input, MimeContentStorage.Source, ct);
            var nodes = BodyParts(message.Body, ct).Take(10_001).ToArray();
            if (nodes.Length > 10_000 || nodes.Any(x => x.Headers.Sum(h => (long)h.RawValue.Length) > MaximumHeaderBytes)) { message.Dispose(); throw new InvalidDataException("The message exceeds the MIME part or header limit."); }
            return message;
        }
        catch (FormatException error) { throw new InvalidDataException("The EML MIME structure is invalid.", error); }
    }

    private static IEnumerable<MimeEntity> BodyParts(MimeEntity? body, CancellationToken ct)
    {
        if (body is null) yield break; ct.ThrowIfCancellationRequested(); yield return body;
        if (body is Multipart multipart) foreach (var part in multipart) foreach (var descendant in BodyParts(part, ct)) yield return descendant;
        // An attached message is an attachment, not the outer message's body.
    }
    private static IEnumerable<MimeEntity> AttachmentParts(MimeEntity? body, CancellationToken ct) => BodyParts(body, ct).Where(x => x is MessagePart || x is MimePart part && (part.IsAttachment || !string.IsNullOrWhiteSpace(part.FileName) || part is not TextPart));
    private static string AddressText(InternetAddressList addresses) => Limit(addresses.ToString(), 16_000);
    private static string TextContent(TextPart part, CancellationToken ct)
    {
        using var output = new LimitedMemoryStream(MaximumBodyBytes); part.Content?.DecodeTo(output, ct); var data = output.ToArray();
        Encoding encoding;
        try { encoding = Encoding.GetEncoding(part.ContentType.Charset ?? "utf-8", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
        catch (ArgumentException) { throw new InvalidDataException("The message body declares an unsupported character encoding."); }
        try { return encoding.GetString(data).TrimStart('\ufeff'); }
        catch (DecoderFallbackException) { throw new InvalidDataException("The message body could not be decoded using its declared character encoding."); }
    }
    internal static string HtmlText(string html) => new MimeKit.Text.HtmlToText { OutputLinkUrls = false, MaxElementDepth = 128, MaxInputLength = MaximumBodyBytes, MaxOutputLength = MaximumBodyBytes }.Convert(html);
    internal static string Limit(string text, int maximum) => text.Length > maximum ? text[..maximum] : text;
    internal static string SafeFileName(string? value, int index)
    {
        value = (value ?? "").Replace('\\', '/').Split('/').Last();
        var result = new string(value.Where(c => !char.IsControl(c) && c is not ':' and not '*' and not '?' and not '"' and not '<' and not '>' and not '|').ToArray()).Trim().TrimEnd('.');
        if (result is "" or "." or "..") result = "attachment-" + (index + 1).ToString(CultureInfo.InvariantCulture);
        return Limit(result, 180);
    }
    private static EmailAttachment DescribeAttachment(MimeEntity entity, int index, long size)
    {
        var name = entity is MimePart part ? part.FileName : entity.ContentDisposition?.FileName ?? entity.ContentType.Name;
        if (entity is MessagePart && string.IsNullOrWhiteSpace(name)) name = "message-" + (index + 1) + ".eml";
        return new("attachment:" + index, SafeFileName(name, index), entity.ContentType.MimeType, size, entity.ContentDisposition?.Disposition == ContentDisposition.Inline, true);
    }
    private static void Decode(MimeEntity entity, Stream output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entity is MessagePart message) (message.Message ?? throw new InvalidDataException("The attached message is missing.")).WriteTo(output, ct);
        else if (entity is MimePart part) part.Content?.DecodeTo(output, ct);
        else throw new InvalidDataException("This MIME attachment cannot be decoded.");
    }

    private sealed class LimitedMemoryStream(long maximum) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) { Check(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Check(buffer.Length); base.Write(buffer); }
        public override void WriteByte(byte value) { Check(1); base.WriteByte(value); }
        public override void SetLength(long value) { if (value > maximum) throw new InvalidDataException("Decoded message content exceeds its size limit."); base.SetLength(value); }
        private void Check(int count) { if (Math.Max(Length, Position + count) > maximum) throw new InvalidDataException("Decoded message content exceeds its size limit."); }
    }
    private sealed class CountingStream(long maximum) : Stream
    {
        private long length;
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true; public override long Length => length;
        public override long Position { get => length; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { if ((length += count) > maximum) throw new InvalidDataException("The decoded attachment exceeds 64 MB."); }
        public override void Write(ReadOnlySpan<byte> buffer) { if ((length += buffer.Length) > maximum) throw new InvalidDataException("The decoded attachment exceeds 64 MB."); }
        public override void Flush() { } public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static EmailMessageContent ReadMsg(byte[] bytes, CancellationToken ct)
    {
        using var input = new MemoryStream(bytes, false); using var root = RootStorage.Open(input, StorageModeFlags.StrictValidation);
        if (!root.ContainsEntry("__properties_version1.0")) throw new InvalidDataException("The compound file is not an Outlook MSG message.");
        var count = 0; ValidateCompound(root, 0, ref count, ct); var warnings = new List<string>();
        var codepage = (int)(Property(root, 0x3ffd0003, 32) ?? Property(root, 0x3fde0003, 32) ?? 1252);
        Encoding ansi;
        try { ansi = Encoding.GetEncoding(codepage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
        catch (ArgumentException error) { throw new InvalidDataException($"The MSG character encoding ({codepage}) is unsupported.", error); }
        string Text(Storage storage, string property, int max = MaximumBodyCharacters)
        {
            var unicode = StreamBytes(storage, "__substg1.0_" + property + "001F", max * 2L + 2);
            try
            {
                if (unicode is not null) return Limit(new UnicodeEncoding(false, false, true).GetString(unicode).TrimEnd('\0'), max);
                var data = StreamBytes(storage, "__substg1.0_" + property + "001E", max * 4L + 4);
                return data is null ? "" : Limit(ansi.GetString(data).TrimEnd('\0'), max);
            }
            catch (DecoderFallbackException error) { throw new InvalidDataException("An MSG property is invalid for its declared character encoding.", error); }
        }
        var body = Text(root, "1000");
        if (string.IsNullOrEmpty(body))
        {
            var html = StreamBytes(root, "__substg1.0_10130102", MaximumBodyBytes);
            if (html is not null) { try { body = Limit(HtmlText(ansi.GetString(html).TrimEnd('\0')), MaximumBodyCharacters); } catch (DecoderFallbackException error) { throw new InvalidDataException("The MSG HTML body has an invalid character encoding.", error); } warnings.Add("The HTML body is shown as safe text. Remote resources and scripts are never loaded."); }
        }
        if (body.Length == 0)
        {
            var compressed = StreamBytes(root, "__substg1.0_10090102", MaximumBodyBytes);
            if (compressed is not null)
            {
                try
                {
                    var decoded = MsgRtfCompression.Decode(compressed, MaximumBodyBytes, ct);
                    var text = NativeRtfImporter.ReadText(decoded, ct); body = Limit(text, MaximumBodyCharacters);
                    if (body.Length < text.Length) warnings.Add("The RTF message body was truncated at 2 million characters.");
                }
                catch (InvalidDataException error) { warnings.Add("The RTF message body could not be read: " + error.Message); }
            }
        }
        if (body.Length == 0) warnings.Add("This MSG contains no readable plain-text, HTML or RTF body. Encrypted message bodies require decryption in a compatible mail application.");
        var entries = root.EnumerateEntries().Where(x => x.Type == EntryType.Storage).OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
        var to = new List<string>(); var cc = new List<string>(); var recipients = entries.Where(x => x.Name.StartsWith("__recip_version1.0_", StringComparison.OrdinalIgnoreCase)).Take(500);
        foreach (var entry in recipients)
        {
            ct.ThrowIfCancellationRequested(); var storage = root.OpenStorage(entry.Name); var address = Text(storage, "39FE", 4096); if (address.Length == 0) address = Text(storage, "3003", 4096);
            var name = Text(storage, "3001", 4096); var display = FormatAddress(name, address); if (display.Length == 0) continue;
            var type = Property(storage, 0x0c150003, 8) ?? 1; if (type == 2) cc.Add(display); else if (type == 1) to.Add(display);
        }
        var attachmentEntries = entries.Where(x => x.Name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase)).Take(MaximumAttachments + 1).ToArray();
        if (attachmentEntries.Length > MaximumAttachments) warnings.Add("Only the first 100 attachment entries are shown.");
        var attachments = new List<EmailAttachment>();
        foreach (var entry in attachmentEntries.Take(MaximumAttachments))
        {
            ct.ThrowIfCancellationRequested(); var storage = root.OpenStorage(entry.Name); var name = Text(storage, "3707", 4096); if (name.Length == 0) name = Text(storage, "3704", 4096);
            var mime = Text(storage, "370E", 256); var method = Property(storage, 0x37050003, 8);
            var binary = storage.TryGetEntryInfo("__substg1.0_37010102", out var payload) && payload.Type == EntryType.Stream;
            var embedded = storage.TryGetEntryInfo("__substg1.0_3701000D", out var messageStorage) && messageStorage.Type == EntryType.Storage && method is null or 5;
            var canSave = binary && method is null or 1 || embedded;
            var size = binary ? payload.Length : embedded ? StorageBytes(storage.OpenStorage(messageStorage.Name), ct) : 0;
            if (embedded) { mime = "application/vnd.ms-outlook"; if (!name.EndsWith(".msg", StringComparison.OrdinalIgnoreCase)) name += ".msg"; }
            var inline = Property(storage, 0x37140003, 8) is { } flags && (flags & 4) != 0;
            attachments.Add(new("attachment:" + attachments.Count, SafeFileName(name, attachments.Count), mime.Length > 0 ? mime : "application/octet-stream", size, inline, canSave));
            if (!canSave) warnings.Add("Attachment " + SafeFileName(name, attachments.Count - 1) + " is an external reference or OLE object; it is not downloaded or executed.");
        }
        var headers = ReadHeaderText(Text(root, "007D", 16_000)); var date = headers.GetValueOrDefault("Date", "");
        var fileTime = Property(root, 0x00390040, 32) ?? Property(root, 0x0e060040, 32);
        if (date.Length == 0 && fileTime.HasValue) { try { date = DateTime.FromFileTimeUtc(checked((long)fileTime.Value)).ToString("O", CultureInfo.InvariantCulture); } catch (Exception error) when (error is ArgumentOutOfRangeException or OverflowException) { warnings.Add("The MSG timestamp is invalid."); } }
        var senderEmail = Text(root, "5D01", 4096); if (senderEmail.Length == 0) senderEmail = Text(root, "0C1F", 4096);
        return new("msg", Text(root, "0037", 16_000), FormatAddress(Text(root, "0C1A", 4096), senderEmail), to, cc, date, Text(root, "1035", 16_000), body, attachments, headers, warnings);
    }
    private static void ValidateCompound(Storage storage, int depth, ref int count, CancellationToken ct)
    {
        if (depth > 32) throw new InvalidDataException("The MSG storage nesting exceeds 32 levels.");
        foreach (var entry in storage.EnumerateEntries())
        {
            ct.ThrowIfCancellationRequested(); if (++count > 10_000) throw new InvalidDataException("The MSG contains too many streams.");
            if (entry.Length < 0 || entry.Length > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("An MSG stream exceeds 64 MB.");
            if (entry.Type == EntryType.Storage) ValidateCompound(storage.OpenStorage(entry.Name), depth + 1, ref count, ct);
        }
    }
    private static byte[]? StreamBytes(Storage storage, string name, long maximum)
    {
        if (!storage.TryOpenStream(name, out var stream)) return null; using (stream)
        {
            if (stream.Length > maximum || stream.Length > int.MaxValue) throw new InvalidDataException("An MSG text property exceeds its size limit.");
            var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes); return bytes;
        }
    }
    private static ulong? Property(Storage storage, uint tag, int offset)
    {
        var data = StreamBytes(storage, "__properties_version1.0", MaximumHeaderBytes); if (data is null) return null;
        for (var index = offset; index + 16 <= data.Length; index += 16)
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(index, 4)) == tag) return (tag & 0xffff) == 0x0040 ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(index + 8, 8)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(index + 8, 4));
        return null;
    }
    private static Dictionary<string, string> ReadHeaderText(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); string? previous = null;
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length > 0 && char.IsWhiteSpace(line[0]) && previous is not null) { result[previous] += " " + line.Trim(); continue; }
            var colon = line.IndexOf(':'); if (colon <= 0) continue; previous = line[..colon].Trim(); result[previous] = line[(colon + 1)..].Trim();
        }
        return result;
    }
    private static string FormatAddress(string name, string address) => name.Length == 0 ? address : address.Length == 0 || name == address ? name : name + " <" + address + ">";
}
