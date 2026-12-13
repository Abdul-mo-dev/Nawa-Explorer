using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MimeKit;

namespace Nawa.Documents.Tests;

public sealed class HangulAttachmentTests
{
    [Theory]
    [InlineData("hangul-test-image.hwp", "form.hwp", "자리차지")]
    [InlineData("hangul-test-image.hwpx", "form.hwpx", "자리차지")]
    [InlineData("doc2docx-text-basic.doc", "letter.doc", "Legacy DOC text extraction")]
    [InlineData("legacy-sample.ppt", "slides.ppt", "Legacy PPT title")]
    public async Task ImportedOfficeAttachmentsExposeActualTextAndOriginalHashWithoutExternalConverters(string fixture, string name, string expected)
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyOffice", fixture)); var originalHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var message = new MimeMessage(); message.From.Add(MailboxAddress.Parse("author@example.test")); message.To.Add(MailboxAddress.Parse("reader@example.test")); message.Subject = "Managed Office attachment";
        var attachment = new MimePart("application", "octet-stream") { Content = new MimeContent(new MemoryStream(bytes, false)), ContentDisposition = new(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, FileName = name };
        message.Body = new Multipart("mixed") { new TextPart("plain") { Text = "The attached source is unchanged." }, attachment }; using var encoded = new MemoryStream(); message.WriteTo(encoded); var original = encoded.ToArray();
        var result = await EmailReader.ExtractAsync(original); var block = Assert.Single(result["blocks"]!.AsArray().OfType<JsonObject>(), b => b["type"]?.GetValue<string>() == "attachment-text");
        Assert.Equal(name, block["attachment"]!.GetValue<string>()); Assert.Equal("message:attachment:0", block["locator"]!.GetValue<string>()); Assert.Equal("native-import", block["extractionMode"]!.GetValue<string>()); Assert.Equal(originalHash, block["sourceSha256"]!.GetValue<string>()); Assert.Contains(expected, block["text"]!.GetValue<string>());
        Assert.Equal(bytes, EmailReader.ExtractAttachment(original, "attachment:0").Bytes); Assert.False(result["metadata"]!["partial"]!.GetValue<bool>()); Assert.NotEmpty(result["metadata"]!["warnings"]!.AsArray());
    }
}
