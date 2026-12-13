using System.Buffers.Binary;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using OpenMcdf;

namespace Nawa.Documents.Tests;

public sealed class NativeRtfAndMsgTests
{
    // Published independent MS-OXRTFCP sample, section 3.1.1.1:
    // https://learn.microsoft.com/openspecs/exchange_server_protocols/ms-oxrtfcp/8d71f00f-e213-4fe1-97c9-4fc65eb65765
    private static byte[] ProtocolExample() => Convert.FromHexString("2D0000002B0000004C5A4675F1C5C7A703000A007263706731323542320AF32068656C090020627705B06C647D0A800FA0");

    [Fact]
    public void CompressedRtfMatchesMicrosoftProtocolVectorAndRejectsCorruption()
    {
        Assert.Equal("{\\rtf1\\ansi\\ansicpg1252\\pard hello world}\r\n", Encoding.ASCII.GetString(MsgRtfCompression.Decode(ProtocolExample())));
        var corrupt = ProtocolExample(); corrupt[20] ^= 1;
        Assert.Contains("checksum", Assert.Throws<InvalidDataException>(() => MsgRtfCompression.Decode(corrupt)).Message);
        var huge = ProtocolExample(); BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(4), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => MsgRtfCompression.Decode(huge));
        Assert.Throws<InvalidDataException>(() => MsgRtfCompression.Decode(ProtocolExample()[..^1]));
        Assert.Throws<OperationCanceledException>(() => MsgRtfCompression.Decode(ProtocolExample(), cancellationToken: new(true)));
    }

    [Fact]
    public async Task RtfImportsNativelyAsEditableWordWithUnicodeStylesAndSourcePreservation()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nawa-native-rtf-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            var source = Encoding.ASCII.GetBytes("{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0 Arial;}}\\uc1\\pard Native {\\b bold} "
                + Escape("日本語 العربية") + "\\par\\trowd\\cellx3000\\cellx6000 Left\\cell Right\\cell\\row}");
            var path = Path.Combine(folder, "source.rtf"); await File.WriteAllBytesAsync(path, source);
            await using var session = await new DocumentEngine().OpenAsync(path);
            var read = await session.ReadAsync(); Assert.Contains("日本語 العربية", read["text"]!.ToString());
            Assert.Contains(read["warnings"]!.AsArray(), value => value!.ToString().Contains("native C#", StringComparison.Ordinal));
            using (var stream = new MemoryStream(await session.BytesAsync()))
            using (var doc = WordprocessingDocument.Open(stream, false))
            {
                Assert.Contains(doc.MainDocumentPart!.Document!.Descendants<DocumentFormat.OpenXml.Wordprocessing.Run>(), run => run.InnerText.Contains("bold", StringComparison.Ordinal)
                    && run.RunProperties?.Bold is not null);
                Assert.NotEmpty(doc.MainDocumentPart!.Document!.Descendants<DocumentFormat.OpenXml.Wordprocessing.Table>());
            }
            await session.ExecuteAsync("append_paragraph", new() { ["text"] = "Native editable copy" });
            var saved = Path.Combine(folder, "copy.docx"); await session.SaveAsync(saved);
            Assert.Equal(source, await File.ReadAllBytesAsync(path));
            await using var reopened = await new DocumentEngine().OpenAsync(saved);
            Assert.Contains("Native editable copy", (await reopened.ReadAsync())["text"]!.ToString());
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void RtfBoundsNestingBinaryBlocksAndExternalObjects()
    {
        Assert.Throws<InvalidDataException>(() => NativeRtfImporter.Convert(Encoding.ASCII.GetBytes("{\\rtf1" + new string('{', 129) + new string('}', 130)), "deep.rtf"));
        Assert.Throws<InvalidDataException>(() => NativeRtfImporter.Convert("{\\rtf1\\bin99999 X}"u8.ToArray(), "bad.rtf"));
        Assert.Throws<InvalidDataException>(() => NativeRtfImporter.Convert("{\\rtf1\\'ZZ}"u8.ToArray(), "bad.rtf"));
        Assert.Throws<InvalidDataException>(() => NativeRtfImporter.Convert("{\\rtf1 text"u8.ToArray(), "bad.rtf"));
        var imported = NativeRtfImporter.Convert("{\\rtf1 text {\\*\\object{\\*\\objdata 00}}}"u8.ToArray(), "object.rtf");
        Assert.Contains(imported.Warnings, warning => warning.Contains("OLE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MsgReadsRtfAndExtractsRealAttachmentsAndNestedMessages(bool compressed)
    {
        var rtf = compressed ? ProtocolExample() : UncompressedRtf("{\\rtf1\\ansi\\uc1 " + Escape("日本語 العربية") + "}");
        var bytes = Message(root =>
        {
            Write(root, "__substg1.0_10090102", rtf);
            var attachment = root.CreateStorage("__attach_version1.0_#00000000");
            Text(attachment, "3707", "..\\note.txt"); Text(attachment, "370E", "text/plain"); Properties(attachment, 8, (0x37050003, 1)); Write(attachment, "__substg1.0_37010102", Encoding.UTF8.GetBytes("Attachment 日本語 العربية"));
            var nested = root.CreateStorage("__attach_version1.0_#00000001"); Text(nested, "3707", "child.msg"); Properties(nested, 8, (0x37050003, 5));
            var child = nested.CreateStorage("__substg1.0_3701000D"); Properties(child, 24, (0x3ffd0003, 1252)); Text(child, "0037", "Nested subject"); Text(child, "1000", "Nested body 日本語");
            var childAttachment = child.CreateStorage("__attach_version1.0_#00000000"); Text(childAttachment, "3707", "child.txt"); Properties(childAttachment, 8, (0x37050003, 1)); Write(childAttachment, "__substg1.0_37010102", "Nested attachment text"u8.ToArray());
            var names = root.CreateStorage("__nameid_version1.0"); Write(names, "__substg1.0_00030102", [1, 2, 3, 4]);
        });
        var original = (byte[])bytes.Clone(); var message = EmailReader.Read(bytes);
        Assert.Contains(compressed ? "hello world" : "日本語 العربية", message.Body);
        Assert.All(message.Attachments, item => Assert.True(item.CanSave));
        var content = EmailReader.ExtractAttachment(bytes, "attachment:0"); Assert.Equal("note.txt", content.Attachment.FileName); Assert.Equal("Attachment 日本語 العربية", Encoding.UTF8.GetString(content.Bytes));
        var childBytes = EmailReader.ExtractAttachment(bytes, "attachment:1").Bytes; var childMessage = EmailReader.Read(childBytes);
        Assert.Equal("Nested subject", childMessage.Subject); Assert.Equal("Nested body 日本語", childMessage.Body);
        Assert.Equal("Nested attachment text", Encoding.UTF8.GetString(EmailReader.ExtractAttachment(childBytes, "attachment:0").Bytes));
        using (var childStream = new MemoryStream(childBytes)) using (var childStorage = RootStorage.Open(childStream)) Assert.True(childStorage.ContainsEntry("__nameid_version1.0"));
        var extracted = await EmailReader.ExtractAsync(bytes);
        Assert.Contains("Attachment 日本語 العربية", extracted["text"]!.ToString()); Assert.Contains("Nested attachment text", extracted["text"]!.ToString());
        Assert.Contains(extracted["blocks"]!.AsArray(), node => node!["locator"]?.ToString() == "message:attachment:1:attachment:0");
        Assert.False(extracted["metadata"]!["partial"]!.GetValue<bool>()); Assert.Equal(original, bytes);
    }

    [Fact]
    public async Task MsgDoesNotFetchReferencedAttachmentsAndReportsCorruptRtfWithoutLosingHeaders()
    {
        var rtf = ProtocolExample(); rtf[^1] ^= 1;
        var bytes = Message(root =>
        {
            Write(root, "__substg1.0_10090102", rtf);
            var attachment = root.CreateStorage("__attach_version1.0_#00000000"); Properties(attachment, 8, (0x37050003, 2));
            Text(attachment, "3707", "secret.txt"); Text(attachment, "3708", "https://example.invalid/private");
        });
        var message = EmailReader.Read(bytes); Assert.Equal("Outer message", message.Subject); Assert.Empty(message.Body);
        Assert.Contains(message.Warnings, warning => warning.Contains("checksum", StringComparison.Ordinal)); Assert.False(Assert.Single(message.Attachments).CanSave);
        Assert.Equal("MSG_ATTACHMENT_UNSUPPORTED", Assert.Throws<DocumentOperationException>(() => EmailReader.ExtractAttachment(bytes, "attachment:0")).Code);
        Assert.True((await EmailReader.ExtractAsync(bytes))["metadata"]!["partial"]!.GetValue<bool>());
    }

    private static byte[] Message(Action<Storage> fill)
    {
        using var output = new MemoryStream(); using (var root = RootStorage.Create(output, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        { Properties(root, 32, (0x3ffd0003, 1252)); Text(root, "0037", "Outer message"); fill(root); root.Flush(true); }
        return output.ToArray();
    }
    private static void Properties(Storage storage, int header, params (uint Tag, uint Value)[] values)
    {
        var bytes = new byte[header + values.Length * 16];
        for (var index = 0; index < values.Length; index++) { BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(header + index * 16), values[index].Tag); BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(header + index * 16 + 8), values[index].Value); }
        Write(storage, "__properties_version1.0", bytes);
    }
    private static void Text(Storage storage, string property, string text) => Write(storage, "__substg1.0_" + property + "001F", Encoding.Unicode.GetBytes(text + "\0"));
    private static void Write(Storage storage, string name, byte[] bytes) { using var stream = storage.CreateStream(name); stream.Write(bytes); }
    private static string Escape(string text) => string.Concat(text.Select(character => character < 128 ? character.ToString() : "\\u" + unchecked((short)character).ToString(System.Globalization.CultureInfo.InvariantCulture) + "?"));
    private static byte[] UncompressedRtf(string rtf)
    {
        var body = Encoding.ASCII.GetBytes(rtf); var data = new byte[16 + body.Length]; BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)(body.Length + 12));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)body.Length); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x414c454d); body.CopyTo(data, 16); return data;
    }
}
