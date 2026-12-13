using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Nawa.Documents;

public sealed record ZoteroRequest(string Command, JsonArray Arguments);

/// <summary>The local Zotero integration protocol: two big-endian uint32 values followed by UTF-8 JSON.</summary>
public sealed class ZoteroWireClient(int port = 23116, TimeSpan? callbackTimeout = null)
{
    public const int MaximumPayloadBytes = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private int active;
    public bool IsActive => Volatile.Read(ref active) != 0;

    public async Task RunAsync(string command, Func<ZoteroRequest, CancellationToken, Task<JsonNode?>> handleRequest, CancellationToken cancellationToken = default)
    {
        if (command is not ("addEditCitation" or "addEditBibliography" or "refresh" or "setDocPrefs" or "removeCodes")) throw new ArgumentException("Unsupported Zotero command.", nameof(command));
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var timeout = callbackTimeout ?? TimeSpan.FromMinutes(10);
        if (timeout < TimeSpan.FromMilliseconds(50) || timeout > TimeSpan.FromMinutes(10)) throw new ArgumentOutOfRangeException(nameof(callbackTimeout));
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0) throw new InvalidOperationException("A Zotero operation is already running.");
        try
        {
            // This connection is an explicit editor action. No agent tool or automatic discovery calls it.
            using var client = new TcpClient(AddressFamily.InterNetwork);
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            { connect.CancelAfter(TimeSpan.FromSeconds(5)); await client.ConnectAsync(IPAddress.Loopback, port, connect.Token); }
            await using var stream = client.GetStream();
            await WriteFrameAsync(stream, 0, new JsonObject { ["command"] = command, ["templateVersion"] = 1 }.ToJsonString(), cancellationToken);
            for (var requests = 0; requests < 100_000; requests++)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(timeout);
                var frame = await ReadFrameAsync(stream, deadline.Token) ?? throw new EndOfStreamException("Zotero disconnected before completing the operation. No document change was applied.");
                if (frame.Id == 0) continue;
                ZoteroRequest request;
                try
                {
                    var message = JsonNode.Parse(frame.Payload) as JsonArray;
                    if (message is not { Count: 2 } || message[0] is not JsonValue name || !name.TryGetValue<string>(out var method) || message[1] is not JsonArray args)
                        throw new InvalidDataException("Invalid Zotero request.");
                    request = new(method, args);
                    var result = await handleRequest(request, deadline.Token);
                    await WriteFrameAsync(stream, frame.Id, result?.ToJsonString() ?? "null", deadline.Token);
                }
                catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
                {
                    await WriteFrameAsync(stream, frame.Id, "ERR:" + error.Message, deadline.Token);
                    throw new InvalidOperationException("Zotero could not complete the document operation. No document change was applied. " + error.Message, error);
                }
                if (request.Command != "Document_complete") continue;
                client.Client.Shutdown(SocketShutdown.Send);
                using var close = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); close.CancelAfter(TimeSpan.FromSeconds(5));
                if (await stream.ReadAsync(new byte[1], close.Token) != 0) throw new InvalidDataException("Zotero sent data after completing the transaction.");
                return;
            }
            throw new InvalidDataException("The Zotero operation exceeded its request limit.");
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Zotero did not respond before the operation timed out. No document change was applied.", error); }
        finally { Volatile.Write(ref active, 0); }
    }

    public static async Task<(uint Id, string Payload)?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[8]; var first = await stream.ReadAsync(header.AsMemory(0, 1), cancellationToken);
        if (first == 0) return null;
        await stream.ReadExactlyAsync(header.AsMemory(1), cancellationToken);
        var size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if (size > MaximumPayloadBytes) throw new InvalidDataException("The Zotero integration payload exceeds 16 MiB.");
        var body = new byte[checked((int)size)]; await stream.ReadExactlyAsync(body, cancellationToken);
        return (BinaryPrimitives.ReadUInt32BigEndian(header), Utf8.GetString(body));
    }

    public static async Task WriteFrameAsync(Stream stream, uint transactionId, string payload, CancellationToken cancellationToken = default)
    {
        var body = Utf8.GetBytes(payload); if (body.Length > MaximumPayloadBytes) throw new InvalidDataException("The Zotero integration payload exceeds 16 MiB.");
        var header = new byte[8]; BinaryPrimitives.WriteUInt32BigEndian(header, transactionId); BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)body.Length);
        await stream.WriteAsync(header, cancellationToken); await stream.WriteAsync(body, cancellationToken); await stream.FlushAsync(cancellationToken);
    }
}
