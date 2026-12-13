using System.Text.Json.Nodes;

namespace Nawa.Documents;

internal sealed class EmailDocumentFormat : IDocumentFormat
{
    public string Kind => "email";
    public byte[] Create(string title, string content) => throw new DocumentOperationException("READ_ONLY", "EML and MSG files are read-only message documents.");
    public DocumentContent Read(byte[] bytes) => EmailReader.Read(bytes).ToDocumentContent();
    public DocumentEdit Apply(byte[] bytes, string operation, JsonObject arguments) => throw new DocumentOperationException("READ_ONLY", "EML and MSG files are read-only message documents.");
}

public static class EmailCapabilities
{
    public static JsonObject Get() => new()
    {
        ["kind"] = "email", ["implementation"] = "managed-dotnet", ["create"] = false, ["read"] = true,
        ["save"] = false, ["undo"] = false, ["redo"] = false, ["operations"] = new JsonArray(),
        ["limitations"] = Input.Strings([
            "Read-only EML/MSG headers, safe text body and attachment inventory. HTML scripts, tracking pixels and remote resources are never loaded.",
            "EML attachments, by-value MSG attachments and embedded messages can be saved explicitly. MSG LZFu/MELA compressed RTF is decoded as safe text. Encrypted bodies, external attachment references and OLE execution are not supported.",
            "Message files are limited to 64 MB, 100 attachment entries, 32 MIME levels and 2 million body characters. Mail signatures and sender authenticity are not verified."
        ])
    };
}

public sealed record EmailAttachment(string Id, string FileName, string ContentType, long Size, bool Inline, bool CanSave)
{
    public JsonObject ToJson() => new() { ["id"] = Id, ["name"] = FileName, ["contentType"] = ContentType, ["size"] = Size, ["inline"] = Inline, ["canSave"] = CanSave };
}

public sealed record EmailAttachmentContent(EmailAttachment Attachment, byte[] Bytes);

public sealed record EmailMessageContent(string Format, string Subject, string From, IReadOnlyList<string> To,
    IReadOnlyList<string> Cc, string Date, string MessageId, string Body, IReadOnlyList<EmailAttachment> Attachments,
    IReadOnlyDictionary<string, string> Headers, IReadOnlyList<string> Warnings)
{
    public DocumentContent ToDocumentContent()
    {
        var headers = new JsonObject(); foreach (var pair in Headers) headers[pair.Key] = pair.Value;
        var text = string.Join("\n", new[] { "Subject: " + Subject, "From: " + From, "To: " + string.Join(", ", To), "Cc: " + string.Join(", ", Cc), "Date: " + Date }) + "\n\n" + Body;
        if (Attachments.Count > 0) text += "\n\nAttachments:\n" + string.Join("\n", Attachments.Select(x => $"{x.FileName} ({x.ContentType}, {x.Size} bytes)"));
        return new(text, new() { ["format"] = Format, ["subject"] = Subject, ["from"] = From, ["to"] = Input.Strings(To), ["cc"] = Input.Strings(Cc), ["date"] = Date, ["messageId"] = MessageId, ["body"] = Body, ["headers"] = headers, ["attachments"] = new JsonArray(Attachments.Select(x => (JsonNode)x.ToJson()).ToArray()) }, Warnings, true);
    }
}
