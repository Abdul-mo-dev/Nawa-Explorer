using System.Buffers.Binary;
using System.Text;
using MimeKit;
using OpenMcdf;

namespace Nawa.Documents.Tests;

public sealed class EmailParityTests
{
    private static byte[] Eml(bool html = false)
    {
        using var message = new MimeMessage(); message.From.Add(new MailboxAddress("Nawa User", "nawa@example.test")); message.To.Add(MailboxAddress.Parse("reader@example.test")); message.Cc.Add(MailboxAddress.Parse("copy@example.test")); message.Subject = "日本語 العربية Nawa"; message.Date = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero); message.MessageId = "nawa-test@example.test";
        var body = new TextPart(html ? "html" : "plain") { Text = html ? "<html><head><style>.secret{}</style></head><body><p>Hello 日本語 العربية</p><script>NEVER_EXECUTE</script><img src='https://example.invalid/tracking-pixel' /></body></html>" : "Hello 日本語 العربية\r\nSecond line." };
        var attachment = new MimePart("text", "plain") { Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes("Attachment text 日本語"))), ContentDisposition = new(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, FileName = "../../note.txt" };
        message.Body = new Multipart("mixed") { body, attachment }; using var output = new MemoryStream(); message.WriteTo(output); return output.ToArray();
    }
    [Fact]
    public void EmlDecodesMultilingualHeadersAndBodiesAndAttachmentsWithoutWriting()
    {
        var source = Eml(); var unchanged = (byte[])source.Clone(); var result = EmailReader.Read(source);
        Assert.Equal("eml", result.Format); Assert.Equal("日本語 العربية Nawa", result.Subject); Assert.Contains("nawa@example.test", result.From); Assert.Single(result.To); Assert.Single(result.Cc); Assert.Contains("日本語 العربية", result.Body);
        var attachment = Assert.Single(result.Attachments); Assert.Equal("note.txt", attachment.FileName); Assert.True(attachment.CanSave); Assert.Equal(Encoding.UTF8.GetByteCount("Attachment text 日本語"), attachment.Size);
        var content = EmailReader.ExtractAttachment(source, attachment.Id); Assert.Equal("Attachment text 日本語", Encoding.UTF8.GetString(content.Bytes)); Assert.True(result.ToDocumentContent().ReadOnly);
        Assert.Equal(unchanged, source);
    }
    [Fact]
    public void HtmlBodiesNeverExposeScriptsOrRemoteImageMarkup()
    {
        var result = EmailReader.Read(Eml(true)); Assert.Contains("Hello 日本語 العربية", result.Body); Assert.DoesNotContain("NEVER_EXECUTE", result.Body); Assert.DoesNotContain("<img", result.Body); Assert.DoesNotContain("tracking-pixel", result.Body); Assert.NotEmpty(result.Warnings);
    }
    [Fact]
    public async Task EmlExtractionIncludesActualAttachmentTextWithStableProvenance()
    {
        var result = await EmailReader.ExtractAsync(Eml()); var blocks = result["blocks"]!.AsArray().OfType<System.Text.Json.Nodes.JsonObject>().ToArray();
        Assert.Contains(blocks, block => block["type"]?.ToString() == "message-headers" && block["text"]!.ToString().Contains("nawa@example.test", StringComparison.Ordinal));
        var attachment = Assert.Single(blocks, block => block["type"]?.ToString() == "attachment-text");
        Assert.Equal("note.txt", attachment["attachment"]!.GetValue<string>()); Assert.Equal("message:attachment:0", attachment["locator"]!.GetValue<string>()); Assert.Equal("Attachment text 日本語", attachment["text"]!.GetValue<string>());
        Assert.False(result["metadata"]!["partial"]!.GetValue<bool>());
    }
    [Fact]
    public void MessageParsingBoundsHeadersAndSupportsCancellation()
    {
        Assert.Throws<InvalidDataException>(() => EmailReader.Read(Encoding.UTF8.GetBytes("Subject: " + new string('x', 1024 * 1024) + "\r\n\r\nBody")));
        Assert.Throws<InvalidDataException>(() => EmailReader.Read([1, 2, 3]));
        Assert.Throws<OperationCanceledException>(() => EmailReader.Read(Eml(), new CancellationToken(true)));
        Assert.Throws<ArgumentException>(() => EmailReader.ExtractAttachment(Eml(), "../../file"));
        Assert.Throws<DocumentOperationException>(() => EmailReader.ExtractAttachment(Eml(), "attachment:99"));
    }
    private static byte[] Msg(bool unicode, bool body = true)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); using var memory = new MemoryStream();
        using (var root = RootStorage.Create(memory, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            var properties = new byte[48]; BinaryPrimitives.WriteUInt32LittleEndian(properties.AsSpan(32), 0x3ffd0003); BinaryPrimitives.WriteUInt32LittleEndian(properties.AsSpan(40), 1252); Write(root, "__properties_version1.0", properties);
            void Text(Storage storage, string id, string value) => Write(storage, "__substg1.0_" + id + (unicode ? "001F" : "001E"), (unicode ? Encoding.Unicode : Encoding.GetEncoding(1252)).GetBytes(value + "\0"));
            Text(root, "0037", unicode ? "Nawa 日本語 العربية" : "Nawa café"); Text(root, "0C1A", "Sender"); Text(root, "5D01", "sender@example.test"); if (body) Text(root, "1000", unicode ? "Body 日本語 العربية" : "Body café");
            var recipient = root.CreateStorage("__recip_version1.0_#00000000"); Text(recipient, "3001", "Reader"); Text(recipient, "39FE", "reader@example.test");
            var attachment = root.CreateStorage("__attach_version1.0_#00000000"); Text(attachment, "3707", "path\\file.txt"); Text(attachment, "370E", "text/plain"); Write(attachment, "__substg1.0_37010102", "hello"u8.ToArray()); root.Flush(true);
        }
        return memory.ToArray();
    }
    private static void Write(Storage storage, string name, byte[] data) { using var stream = storage.CreateStream(name); stream.Write(data); }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MsgDecodesUnicodeOrDeclaredAnsiAndExtractsByValueAttachments(bool unicode)
    {
        var bytes = Msg(unicode); var result = EmailReader.Read(bytes);
        Assert.Equal("msg", result.Format); Assert.Contains(unicode ? "日本語 العربية" : "café", result.Subject); Assert.Contains(unicode ? "日本語 العربية" : "café", result.Body); Assert.Contains("sender@example.test", result.From); Assert.Contains("reader@example.test", Assert.Single(result.To));
        var attachment = Assert.Single(result.Attachments); Assert.Equal("file.txt", attachment.FileName); Assert.Equal(5, attachment.Size); Assert.True(attachment.CanSave);
        Assert.Equal("hello", Encoding.UTF8.GetString(EmailReader.ExtractAttachment(bytes, attachment.Id).Bytes));
    }
    [Fact]
    public void MsgWithoutReadableBodyReportsEncryptionBoundary()
    {
        var message = EmailReader.Read(Msg(true, false)); Assert.Empty(message.Body); Assert.Contains(message.Warnings, warning => warning.Contains("Encrypted message", StringComparison.Ordinal));
    }
}
