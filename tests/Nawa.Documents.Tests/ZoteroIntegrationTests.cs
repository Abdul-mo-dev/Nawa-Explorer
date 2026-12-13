using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Nawa.Documents;
using ProEdit.Controls.Skia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace Nawa.Tests;

public sealed class ZoteroIntegrationTests
{
    [Fact]
    public async Task RealFramedPeerEditsRichFieldsAndPersistentPreferencesWithOneUndoableCommit()
    {
        using var host = Host("Before  after"); host.EditorSession.SetSelection(new(new(0, 7), new(0, 7)));
        host.Document.Properties.SetCustomProperty("OtherProperty", "retained");
        using var transaction = new NativeWordZotero(host);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var data = "<data>" + new string('x', 248) + "🙂日本語 العربية</data>";
        var peer = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token); var stream = connection.GetStream();
            var command = await ZoteroWireClient.ReadFrameAsync(stream, timeout.Token);
            Assert.Equal((uint)0, command!.Value.Id); Assert.Equal("addEditBibliography", JsonNode.Parse(command.Value.Payload)!["command"]!.GetValue<string>());
            Assert.Equal(1, JsonNode.Parse(command.Value.Payload)!["templateVersion"]!.GetValue<int>());
            var application = await Call(stream, 1, "Application_getActiveDocument", new(3), timeout.Token, fragmented: true); Assert.Equal("[3,1]", application!.ToJsonString());
            await Call(stream, 2, "Document_setDocumentData", new(1, data), timeout.Token);
            Assert.Equal(data, (await Call(stream, 3, "Document_getDocumentData", new(1), timeout.Token))!.GetValue<string>());
            await Call(stream, 4, "Document_setBibliographyStyle", new(1, -720, 720, 240, 120, new JsonArray(720), 1), timeout.Token);
            var inserted = (await Call(stream, 5, "Document_insertField", new(1, "ReferenceMark", 0), timeout.Token))!.AsArray(); var id = inserted[0]!.GetValue<int>();
            await Call(stream, 6, "Field_setCode", new(1, id, "BIBL CSL_BIBLIOGRAPHY {\"uncited\":[]}"), timeout.Token);
            await Call(stream, 7, "Field_setText", new(1, id, "{\\rtf1\\ansi First {\\b Bold} 日本語\\par Second {\\i Italic} العربية}", true), timeout.Token, fragmented: true);
            var text = (await Call(stream, 8, "Field_getText", new(1, id), timeout.Token))!.GetValue<string>();
            Assert.Contains("First Bold 日本語", text); Assert.Contains("Second Italic العربية", text); Assert.Contains('\n', text);
            var fields = (await Call(stream, 9, "Document_getFields", new(1, "ReferenceMark"), timeout.Token))!.AsArray();
            Assert.Equal(id, Assert.Single(fields[0]!.AsArray())!.GetValue<int>());
            Assert.Contains("CSL_BIBLIOGRAPHY", fields[1]![0]!.GetValue<string>());
            await Call(stream, 10, "Document_complete", new(1), timeout.Token);
        }, timeout.Token);
        await new ZoteroWireClient(((IPEndPoint)listener.LocalEndpoint).Port).RunAsync("addEditBibliography", (request, ct) => transaction.HandleAsync(request, NoAlert, ct), timeout.Token);
        await peer;
        Assert.Empty(FieldStarts(host.Document)); Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document));
        Assert.True(transaction.Commit()); Assert.Single(FieldStarts(host.Document)); Assert.Equal(data, NativeWordZotero.GetDocumentData(host.Document));
        var visible = string.Join('\n', host.Document.Blocks.OfType<ParagraphBlock>().Select(DocumentEditHelpers.GetParagraphText));
        Assert.StartsWith("Before First Bold", visible); Assert.EndsWith("العربية after", visible);
        var bytes = NativeWordDocumentCodec.Save(host.Document);
        using (var stream = new MemoryStream(bytes)) using (var docx = WordprocessingDocument.Open(stream, false))
            Assert.Empty(new OpenXmlValidator().Validate(docx));
        var restored = NativeWordDocumentCodec.Load(bytes);
        Assert.Equal(data, NativeWordZotero.GetDocumentData(restored)); Assert.Equal("retained", restored.Properties.CustomProperties["OtherProperty"]);
        Assert.Single(FieldStarts(restored)); Assert.Contains(FieldStarts(restored)[0].Instruction, FieldStarts(host.Document).Select(field => field.Instruction));
        Assert.Contains(NativeWordEditingActions.Paragraphs(restored).SelectMany(paragraph => paragraph.Inlines).OfType<RunInline>(), run => run.GetText().Contains("Bold") && run.Style?.FontWeight == DocFontWeight.Bold);
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo)); Assert.Empty(FieldStarts(host.Document)); Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo)); Assert.Single(FieldStarts(host.Document)); Assert.Equal(data, NativeWordZotero.GetDocumentData(host.Document));
    }

    [Fact]
    public async Task PeerDisconnectBeforeCompleteDiscardsAllStagedEdits()
    {
        using var host = Host("original"); using var transaction = new NativeWordZotero(host);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peer = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token); var stream = connection.GetStream();
            _ = await ZoteroWireClient.ReadFrameAsync(stream, timeout.Token);
            await Call(stream, 1, "Document_setDocumentData", new(1, "uncommitted"), timeout.Token);
            await Call(stream, 2, "Document_insertField", new(1, "ReferenceMark", 0), timeout.Token);
        }, timeout.Token);
        await Assert.ThrowsAsync<EndOfStreamException>(() => new ZoteroWireClient(((IPEndPoint)listener.LocalEndpoint).Port).RunAsync("addEditCitation", (request, ct) => transaction.HandleAsync(request, NoAlert, ct), timeout.Token));
        await peer; Assert.Throws<InvalidOperationException>(() => transaction.Commit());
        Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document)); Assert.Empty(FieldStarts(host.Document)); Assert.Equal("original", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task ConcurrentNativeEditOrChangedRevisionRejectsACompletedTransaction()
    {
        using var host = Host("original");
        using (var transaction = new NativeWordZotero(host))
        {
            await Handle(transaction, "Document_setDocumentData", new(1, "staged")); await Handle(transaction, "Document_complete", new(1));
            host.InsertText("new ");
            var error = Assert.Throws<DocumentOperationException>(() => transaction.Commit()); Assert.Contains("changed", error.Message);
            Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document)); Assert.Contains("new", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
        }
        var current = true;
        using (var transaction = new NativeWordZotero(host, () => current))
        {
            await Handle(transaction, "Document_setDocumentData", new(1, "staged")); await Handle(transaction, "Document_complete", new(1)); current = false;
            Assert.Throws<DocumentOperationException>(() => transaction.Commit()); Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("prefix ")]
    public async Task ExistingFieldsRoundTripThenUnlinkAndDeleteWithoutTouchingSurroundingText(string prefix)
    {
        using var host = Host(prefix); host.EditorSession.MoveDocumentEnd(false);
        using (var transaction = new NativeWordZotero(host))
        {
            var field = (await Handle(transaction, "Document_insertField", new(1, "ReferenceMark", 0)))!.AsArray(); var id = field[0]!.GetValue<int>();
            await Handle(transaction, "Field_setCode", new(1, id, "ITEM CSL_CITATION {\"citationID\":\"a\"}"));
            await Handle(transaction, "Field_setText", new(1, id, "(Author, 2026)", false));
            await Handle(transaction, "Document_complete", new(1)); transaction.Commit();
        }
        var bytes = NativeWordDocumentCodec.Save(host.Document); host.LoadDocument(NativeWordDocumentCodec.Load(bytes));
        using (var transaction = new NativeWordZotero(host))
        {
            var fields = (await Handle(transaction, "Document_getFields", new(1, "ReferenceMark")))!; var id = fields[0]![0]!.GetValue<int>();
            await Handle(transaction, "Field_select", new(1, id)); Assert.NotNull(await Handle(transaction, "Document_cursorInField", new(1, "ReferenceMark")));
            await Handle(transaction, "Field_removeCode", new(1, id)); await Handle(transaction, "Document_complete", new(1)); transaction.Commit();
        }
        Assert.Empty(FieldStarts(host.Document)); Assert.Equal(prefix + "(Author, 2026)", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        using (var transaction = new NativeWordZotero(host))
        {
            var fields = (await Handle(transaction, "Document_getFields", new(1, "ReferenceMark")))!; var id = fields[0]![0]!.GetValue<int>();
            await Handle(transaction, "Field_delete", new(1, id)); await Handle(transaction, "Document_complete", new(1)); transaction.Commit();
        }
        Assert.Empty(FieldStarts(host.Document)); Assert.Equal(prefix, DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task UnsupportedCallbackReturnsProtocolErrorAndNoCommit()
    {
        using var host = Host("original"); using var transaction = new NativeWordZotero(host);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peer = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token); var stream = connection.GetStream();
            _ = await ZoteroWireClient.ReadFrameAsync(stream, timeout.Token);
            await ZoteroWireClient.WriteFrameAsync(stream, 91, new JsonArray("Document_insertField", new JsonArray(1, "ReferenceMark", 1)).ToJsonString(), timeout.Token);
            var response = await ZoteroWireClient.ReadFrameAsync(stream, timeout.Token); Assert.Equal((uint)91, response!.Value.Id); Assert.StartsWith("ERR:", response.Value.Payload);
        }, timeout.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ZoteroWireClient(((IPEndPoint)listener.LocalEndpoint).Port).RunAsync("addEditCitation", (request, ct) => transaction.HandleAsync(request, NoAlert, ct), timeout.Token));
        await peer; Assert.Empty(FieldStarts(host.Document)); Assert.Throws<InvalidOperationException>(() => transaction.Commit());
    }

    [Fact]
    public async Task FrameReaderRejectsOversizedTruncatedAndInvalidUtf8Payloads()
    {
        var header = new byte[8]; BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), ZoteroWireClient.MaximumPayloadBytes + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => ZoteroWireClient.ReadFrameAsync(new MemoryStream(header)));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 2);
        await Assert.ThrowsAsync<EndOfStreamException>(() => ZoteroWireClient.ReadFrameAsync(new MemoryStream(header.Concat(new byte[] { 0x22 }).ToArray())));
        await Assert.ThrowsAsync<DecoderFallbackException>(() => ZoteroWireClient.ReadFrameAsync(new MemoryStream(header.Concat(new byte[] { 0xc0, 0xaf }).ToArray())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAndActualWireTimeoutDiscardStagedChanges(bool timeout)
    {
        using var host = Host("original"); using var stop = new CancellationTokenSource(); using var transaction = new NativeWordZotero(host, operationToken: stop.Token);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Stage first for the timeout case: its deliberately short clock tests a missing peer response,
        // not how quickly the full test suite can schedule the setup callback and acknowledgement.
        if (timeout) await Handle(transaction, "Document_setDocumentData", new(1, "not committed"));
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peer = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token); var stream = connection.GetStream();
            _ = await ZoteroWireClient.ReadFrameAsync(stream, deadline.Token);
            if (!timeout) { await Call(stream, 1, "Document_setDocumentData", new(1, "not committed"), deadline.Token); staged.SetResult(); }
            Assert.Equal(0, await stream.ReadAsync(new byte[1], deadline.Token));
        }, deadline.Token);
        var running = new ZoteroWireClient(((IPEndPoint)listener.LocalEndpoint).Port, timeout ? TimeSpan.FromMilliseconds(150) : null)
            .RunAsync("refresh", (request, ct) => transaction.HandleAsync(request, NoAlert, ct), stop.Token);
        if (timeout) await Assert.ThrowsAsync<TimeoutException>(() => running);
        else
        {
            var ready = await Task.WhenAny(staged.Task, peer, running).WaitAsync(deadline.Token);
            if (ready != staged.Task) { await ready; Assert.Fail("The peer stopped before the staged-change acknowledgement."); }
            stop.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
        await peer; Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document)); Assert.Equal("original", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task CompletionCannotCommitAfterCancellationOrDisposal()
    {
        using var host = Host("original"); using var stop = new CancellationTokenSource();
        using var transaction = new NativeWordZotero(host, operationToken: stop.Token);
        await Handle(transaction, "Document_setDocumentData", new(1, "staged")); await Handle(transaction, "Document_complete", new(1)); stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => transaction.Commit());
        transaction.Dispose(); Assert.Throws<ObjectDisposedException>(() => transaction.Commit());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Handle(transaction, "Document_setDocumentData", new(1, "late callback")));
        Assert.Equal("", NativeWordZotero.GetDocumentData(host.Document));
    }

    [Fact]
    public async Task ZoteroPreferenceUpdatesPreserveUnrelatedTypedCustomPropertyXml()
    {
        using var source = Host("document"); source.Document.Properties.SetCustomProperty("ReviewedCount", "42");
        using var package = new MemoryStream(); package.Write(NativeWordDocumentCodec.Save(source.Document)); package.Position = 0;
        XNamespace custom = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
        XNamespace vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
        using (var docx = WordprocessingDocument.Open(package, true))
        {
            var part = docx.CustomFilePropertiesPart!; XDocument xml;
            using (var stream = part.GetStream()) xml = XDocument.Load(stream);
            xml.Root!.Element(custom + "property")!.ReplaceNodes(new XElement(vt + "i4", 42));
            using var replacement = new MemoryStream(); xml.Save(replacement); replacement.Position = 0; part.FeedData(replacement);
        }
        using var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(NativeWordDocumentCodec.Load(package.ToArray())); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400);
        using (var transaction = new NativeWordZotero(host))
        {
            await Handle(transaction, "Document_setDocumentData", new(1, "<data>日本語 العربية 🙂</data>")); await Handle(transaction, "Document_complete", new(1)); transaction.Commit();
        }
        var bytes = NativeWordDocumentCodec.Save(host.Document);
        using (var stream = new MemoryStream(bytes)) using (var docx = WordprocessingDocument.Open(stream, false))
        {
            using var part = docx.CustomFilePropertiesPart!.GetStream(); var xml = XDocument.Load(part);
            Assert.Equal("42", xml.Descendants(vt + "i4").Single().Value); Assert.Empty(new OpenXmlValidator().Validate(docx));
        }
        Assert.Equal("<data>日本語 العربية 🙂</data>", NativeWordZotero.GetDocumentData(NativeWordDocumentCodec.Load(bytes)));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.Equal("", NativeWordZotero.GetDocumentData(NativeWordDocumentCodec.Load(NativeWordDocumentCodec.Save(host.Document))));
    }

    [Fact]
    public async Task CachedFieldReplacementCannotDiscardUnrelatedEmbeddedObjects()
    {
        using var host = Host(""); var paragraph = host.Document.GetParagraph(0); paragraph.Inlines.Clear();
        using var bitmap = new SkiaSharp.SKBitmap(2, 2); bitmap.Erase(SkiaSharp.SKColors.Purple); using var image = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        paragraph.Inlines.Add(new FieldStartInline("ADDIN ZOTERO_ITEM CSL_CITATION {}")); paragraph.Inlines.Add(new FieldSeparatorInline());
        paragraph.Inlines.Add(new RunInline("original")); paragraph.Inlines.Add(new ImageInline(image.ToArray(), 10, 10, "image/png")); paragraph.Inlines.Add(new FieldEndInline());
        using var transaction = new NativeWordZotero(host);
        var fields = (await Handle(transaction, "Document_getFields", new(1, "ReferenceMark")))!; var id = fields[0]![0]!.GetValue<int>();
        await Assert.ThrowsAsync<NotSupportedException>(() => Handle(transaction, "Field_setText", new(1, id, "replacement", false)));
        Assert.Single(paragraph.Inlines.OfType<ImageInline>()); Assert.Contains("original", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    private static Task<int> NoAlert(string _, int __, CancellationToken ___) => Task.FromResult(1);
    private static Task<JsonNode?> Handle(NativeWordZotero transaction, string command, JsonArray args) => transaction.HandleAsync(new(command, args), NoAlert);
    private static FieldStartInline[] FieldStarts(Document document) => NativeWordEditingActions.Paragraphs(document).SelectMany(paragraph => paragraph.Inlines).OfType<FieldStartInline>().Where(field => field.Instruction.Contains("ZOTERO_", StringComparison.Ordinal)).ToArray();
    private static ProEditDocumentHost Host(string text)
    {
        var host = new ProEditDocumentHost { IsReadOnly = false }; var document = new Document(); document.Blocks.Clear();
        var paragraph = new ParagraphBlock(text); paragraph.Inlines.Add(new RunInline(text)); document.Blocks.Add(paragraph);
        host.LoadDocument(document); NativeDocumentFonts.Apply(host); host.SetViewport(1100, 1400); return host;
    }
    private static async Task<JsonNode?> Call(NetworkStream stream, uint id, string command, JsonArray args, CancellationToken ct, bool fragmented = false)
    {
        var payload = new JsonArray(command, args).ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        if (fragmented)
        {
            using var frame = new MemoryStream(); await ZoteroWireClient.WriteFrameAsync(frame, id, payload, ct); var bytes = frame.ToArray();
            for (var i = 0; i < bytes.Length; i += 3) await stream.WriteAsync(bytes.AsMemory(i, Math.Min(3, bytes.Length - i)), ct);
        }
        else await ZoteroWireClient.WriteFrameAsync(stream, id, payload, ct);
        var response = await ZoteroWireClient.ReadFrameAsync(stream, ct); Assert.NotNull(response); Assert.Equal(id, response.Value.Id); Assert.False(response.Value.Payload.StartsWith("ERR:", StringComparison.Ordinal), response.Value.Payload);
        return JsonNode.Parse(response.Value.Payload);
    }
}
