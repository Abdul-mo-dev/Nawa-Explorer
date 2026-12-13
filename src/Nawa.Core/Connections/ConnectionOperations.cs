using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Models;

namespace Nawa.Core.Connections;

public sealed partial class ConnectionsService
{
    private const int DownloadLimit = 25 * 1024 * 1024;
    private static string Segment(string value) => Uri.EscapeDataString(value);
    private static string Query(string endpoint, params (string Key, string? Value)[] values) => endpoint + (endpoint.Contains('?') ? "&" : "?") + string.Join('&', values.Where(x => x.Value is not null).Select(x => Segment(x.Key) + "=" + Segment(x.Value!)));
    private static int Limit(JsonObject args) => Math.Clamp(args.Number("limit", 25), 1, 100);
    private static void Only(JsonObject args, params string[] allowed)
    {
        if (args.Any(x => !allowed.Contains(x.Key))) throw new ArgumentException("Unexpected operation arguments: " + string.Join(", ", args.Select(x => x.Key).Except(allowed)));
    }

    public async Task<JsonNode?> ExecuteAsync(string accountId, string service, string operation, JsonObject args, bool mutationApproved, CancellationToken ct = default)
    {
        ConnectionCatalog.AssertOperation(service, operation);
        if (ConnectionCatalog.IsMutation(operation) && !mutationApproved) throw new UnauthorizedAccessException("This operation requires review and approval in Nawa.");
        var account = (await AccountsAsync(ct)).FirstOrDefault(x => x.Id == accountId) ?? throw new ArgumentException("The connected account was not found.");
        if (account.Provider != ConnectionCatalog.Providers[service] || account.Status != "connected") throw new InvalidOperationException("Reconnect the selected service account before continuing.");
        var access = account.Services.FirstOrDefault(x => x.Service == service) ?? throw new UnauthorizedAccessException("This service was not granted access on the selected account.");
        if (ConnectionCatalog.IsMutation(operation) && access.Access != "read-write") throw new UnauthorizedAccessException("Reconnect this service with read-write permission before using this operation.");
        var tokens = await AccessTokenAsync(account, ct);
        var granted = ConnectionCatalog.GrantedAccess(account.Services, tokens.Scopes).FirstOrDefault(x => x.Service == service);
        if (granted is null || ConnectionCatalog.IsMutation(operation) && granted.Access != "read-write") throw new UnauthorizedAccessException("This service permission changed. Reconnect the account with the required access before continuing.");
        var token = tokens.AccessToken;
        JsonNode? result = service switch
        {
            "gmail" => await GmailAsync(account, token, operation, args, ct),
            "google-drive" => await GoogleDriveAsync(token, operation, args, ct),
            "outlook" => await OutlookAsync(token, operation, args, ct),
            "onedrive" => await OneDriveAsync(token, operation, args, ct),
            "teams" => await TeamsAsync(token, operation, args, ct),
            _ => throw new ArgumentException("Unsupported connected service.")
        };
        return new JsonObject { ["service"] = service, ["accountId"] = accountId, ["operation"] = operation, ["untrustedContent"] = true, ["result"] = result };
    }
    private async Task<JsonObject> AuthJsonAsync(string url, string token, HttpMethod method, JsonNode? body, CancellationToken ct, Dictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (headers is not null) foreach (var item in headers) request.Headers.TryAddWithoutValidation(item.Key, item.Value);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var bytes = await BoundedBytesAsync(response.Content, DownloadLimit, ct);
        if (!response.IsSuccessStatusCode) throw ProviderError(response.StatusCode);
        return bytes.Length == 0 ? new JsonObject() : JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("The provider returned an invalid response.");
    }
    private static Exception ProviderError(HttpStatusCode status) => new HttpRequestException(status switch
    {
        HttpStatusCode.Unauthorized => "The provider rejected account authorization. Reconnect the account in Settings → Connections.",
        HttpStatusCode.Forbidden => "The provider denied this operation. Check granted scopes, administrator consent, and access to this resource.",
        HttpStatusCode.NotFound => "The requested message or file was not found, or this account cannot access it.",
        HttpStatusCode.TooManyRequests => "The provider is rate limiting requests. Wait before retrying. Nawa has not automatically repeated this operation.",
        _ => $"The provider returned HTTP {(int)status}. Nawa has not automatically repeated this operation."
    }, null, status);
    private async Task<byte[]> AuthBytesAsync(string url, string token, CancellationToken ct, bool allowDriveRedirect = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (allowDriveRedirect && response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect or HttpStatusCode.SeeOther)
        {
            var target = response.Headers.Location;
            if (target is null || !target.IsAbsoluteUri || target.Scheme != "https" || !string.IsNullOrEmpty(target.UserInfo) || !AllowedDownloadHost(target.Host)) throw new InvalidDataException("The drive returned an unexpected download location.");
            // Pre-authorized URLs receive no account bearer token. Redirects remain disabled.
            using var download = await http.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!download.IsSuccessStatusCode) throw ProviderError(download.StatusCode);
            return await BoundedBytesAsync(download.Content, DownloadLimit, ct);
        }
        if (!response.IsSuccessStatusCode) throw ProviderError(response.StatusCode);
        return await BoundedBytesAsync(response.Content, DownloadLimit, ct);
    }
    private static bool AllowedDownloadHost(string host) => host.Equals("onedrive.live.com", StringComparison.OrdinalIgnoreCase) || new[] { ".sharepoint.com", ".sharepoint-df.com", ".1drv.com", ".files.1drv.com", ".onedrive.com", ".storage.live.com" }.Any(x => host.EndsWith(x, StringComparison.OrdinalIgnoreCase));
    private async Task<JsonObject> SaveDownloadAsync(string name, string mimeType, byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length > DownloadLimit) throw new InvalidDataException("The download exceeds 25 MiB.");
        var safe = Path.GetFileName(name.Replace('\\', '/'));
        safe = string.Concat(safe.Select(x => char.IsControl(x) || "<>:\"/\\|?*".Contains(x) ? '_' : x)).TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..") safe = "download.bin";
        if (safe.Length > 180) safe = safe[^180..];
        if (Regex.IsMatch(Path.GetFileNameWithoutExtension(safe), @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) safe = "_" + safe;
        var directory = Path.Combine(environment.DataDirectory, "artifacts", "connections", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, safe); await File.WriteAllBytesAsync(path, bytes, ct);
        var result = new JsonObject { ["kind"] = "file", ["path"] = path, ["name"] = safe, ["mimeType"] = mimeType, ["size"] = bytes.Length, ["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() };
        if (mimeType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mimeType is "application/json" or "application/xml") result["text"] = JsonValues.Truncate(Encoding.UTF8.GetString(bytes));
        return result;
    }
    private static string PlainHtml(string value) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(value, @"<(script|style)\b[^>]*>[\s\S]*?</\1>", "", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "<[^>]+>", " ", RegexOptions.None, TimeSpan.FromSeconds(1)));

    private const string GmailRoot = "https://gmail.googleapis.com/gmail/v1/users/me";
    private async Task<JsonNode?> GmailAsync(ConnectedAccount account, string token, string operation, JsonObject args, CancellationToken ct)
    {
        if (operation == "mail.search")
        {
            Only(args, "query", "limit", "pageToken");
            var page = await AuthJsonAsync(Query(GmailRoot + "/messages", ("q", args.ReadText("query")), ("maxResults", Limit(args).ToString()), ("pageToken", args.ReadText("pageToken") is { Length: > 0 } pageToken ? pageToken : null)), token, HttpMethod.Get, null, ct);
            var messages = new JsonArray();
            foreach (var item in page["messages"] as JsonArray ?? [])
            {
                var id = item?["id"]?.GetValue<string>(); if (id is null) continue;
                var message = await AuthJsonAsync(GmailRoot + "/messages/" + Segment(id) + "?format=metadata", token, HttpMethod.Get, null, ct);
                messages.Add(GmailSummary(message));
            }
            return new JsonObject { ["messages"] = messages, ["nextPageToken"] = page["nextPageToken"]?.DeepClone(), ["resultSizeEstimate"] = page["resultSizeEstimate"]?.DeepClone() };
        }
        if (operation is "mail.read" or "mail.attachment")
        {
            Only(args, operation == "mail.read" ? ["messageId"] : ["messageId", "attachmentId"]);
            var id = args.RequireText("messageId", 2048);
            var message = await AuthJsonAsync(GmailRoot + "/messages/" + Segment(id) + "?format=full", token, HttpMethod.Get, null, ct);
            var parts = GmailParts(message["payload"] as JsonObject ?? new());
            if (operation == "mail.attachment")
            {
                var attachmentId = args.RequireText("attachmentId", 2048);
                var part = parts.FirstOrDefault(x => x.Object("body").ReadText("attachmentId") == attachmentId || "inline:" + x.ReadText("partId") == attachmentId) ?? throw new ArgumentException("This attachment was not found in the selected message.");
                var body = part.Object("body");
                if (body.Number("size") > DownloadLimit) throw new InvalidDataException("The attachment exceeds 25 MiB.");
                if (body.ReadText("data").Length == 0) body = await AuthJsonAsync(GmailRoot + "/messages/" + Segment(id) + "/attachments/" + Segment(attachmentId), token, HttpMethod.Get, null, ct);
                return await SaveDownloadAsync(part.ReadText("filename", "attachment.bin"), part.ReadText("mimeType", "application/octet-stream"), DecodeBase64Url(body.ReadText("data")), ct);
            }
            var summary = GmailSummary(message); var bodyParts = parts.Where(x => x.ReadText("filename").Length == 0 && x.ReadText("mimeType") is "text/plain" or "text/html").ToArray();
            if (bodyParts.Any(x => x.ReadText("mimeType") == "text/plain")) bodyParts = bodyParts.Where(x => x.ReadText("mimeType") == "text/plain").ToArray();
            var text = new StringBuilder();
            foreach (var part in bodyParts.Take(20))
            {
                var body = part.Object("body");
                if (body.ReadText("data").Length == 0 && body.ReadText("attachmentId").Length > 0) body = await AuthJsonAsync(GmailRoot + "/messages/" + Segment(id) + "/attachments/" + Segment(body.ReadText("attachmentId")), token, HttpMethod.Get, null, ct);
                var decoded = Encoding.UTF8.GetString(DecodeBase64Url(body.ReadText("data"))); text.AppendLine(part.ReadText("mimeType") == "text/html" ? PlainHtml(decoded) : decoded); if (text.Length > 64_000) break;
            }
            summary["body"] = JsonValues.Truncate(text.ToString());
            summary["attachments"] = new JsonArray(parts.Where(x => x.ReadText("filename").Length > 0).Select(x => (JsonNode?)new JsonObject { ["id"] = x.Object("body").ReadText("attachmentId", "inline:" + x.ReadText("partId")), ["name"] = x.ReadText("filename"), ["mimeType"] = x.ReadText("mimeType"), ["size"] = x.Object("body")["size"]?.DeepClone() }).ToArray());
            return summary;
        }
        var mail = await ParseMailAsync(args, ct);
        var mime = BuildMime(mail, account.Email);
        var messageBody = new JsonObject { ["raw"] = Base64Url(Encoding.UTF8.GetBytes(mime)) };
        if (args.ReadText("threadId").Length > 0) messageBody["threadId"] = args.ReadText("threadId");
        var draft = operation == "mail.draft";
        var result = await AuthJsonAsync(GmailRoot + (draft ? "/drafts" : "/messages/send"), token, HttpMethod.Post, draft ? new JsonObject { ["message"] = messageBody } : messageBody, ct);
        result["status"] = draft ? "draft-created" : "accepted";
        if (!draft) result["note"] = "The provider accepted the send request; this does not confirm recipient delivery.";
        return result;
    }
    private static JsonObject GmailSummary(JsonObject message)
    {
        var payload = message.Object("payload");
        string Header(string name) => (payload["headers"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => x.ReadText("name").Equals(name, StringComparison.OrdinalIgnoreCase))?.ReadText("value") ?? "";
        return new JsonObject { ["id"] = message["id"]?.DeepClone(), ["threadId"] = message["threadId"]?.DeepClone(), ["subject"] = Header("Subject"), ["from"] = Header("From"), ["to"] = Header("To"), ["date"] = Header("Date"), ["snippet"] = PlainHtml(message.ReadText("snippet")), ["labels"] = message["labelIds"]?.DeepClone() };
    }
    private static List<JsonObject> GmailParts(JsonObject payload)
    {
        var result = new List<JsonObject>(); var pending = new Stack<(JsonObject Part, int Depth)>(); pending.Push((payload, 0));
        while (pending.TryPop(out var value) && result.Count < 256) { result.Add(value.Part); if (value.Depth < 20) foreach (var child in (value.Part["parts"] as JsonArray ?? []).OfType<JsonObject>().Reverse()) pending.Push((child, value.Depth + 1)); }
        return result;
    }
    private async Task<JsonNode?> GoogleDriveAsync(string token, string operation, JsonObject args, CancellationToken ct)
    {
        const string root = "https://www.googleapis.com/drive/v3/files";
        if (operation == "drive.search")
        {
            Only(args, "query", "parentId", "limit", "pageToken");
            static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");
            var query = "trashed = false"; if (args.ReadText("query").Length > 0) query += " and name contains '" + Escape(args.ReadText("query")) + "'"; if (args.ReadText("parentId").Length > 0) query += " and '" + Escape(args.ReadText("parentId")) + "' in parents";
            return await AuthJsonAsync(Query(root, ("q", query), ("pageSize", Limit(args).ToString()), ("fields", "nextPageToken,files(id,name,mimeType,size,modifiedTime,webViewLink,description)"), ("pageToken", args.ReadText("pageToken") is { Length: > 0 } page ? page : null)), token, HttpMethod.Get, null, ct);
        }
        if (operation == "drive.read")
        {
            Only(args, "fileId", "exportMimeType"); var id = args.RequireText("fileId", 2048);
            var metadata = await AuthJsonAsync(Query(root + "/" + Segment(id), ("fields", "id,name,mimeType,size,webViewLink")), token, HttpMethod.Get, null, ct);
            var mime = metadata.ReadText("mimeType"); var name = metadata.ReadText("name", "download");
            if (mime == "application/vnd.google-apps.folder") throw new ArgumentException("Choose a file inside this folder to read.");
            var url = root + "/" + Segment(id) + "?alt=media";
            if (mime.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal))
            {
                var export = args.ReadText("exportMimeType", mime switch { "application/vnd.google-apps.document" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.google-apps.spreadsheet" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/vnd.google-apps.presentation" => "application/vnd.openxmlformats-officedocument.presentationml.presentation", _ => "application/pdf" });
                var extension = export switch { "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx", "application/vnd.openxmlformats-officedocument.presentationml.presentation" => ".pptx", "application/pdf" => ".pdf", "text/plain" => ".txt", "text/csv" => ".csv", "text/html" => ".html", _ => throw new ArgumentException("Unsupported Google document export format.") };
                url = Query(root + "/" + Segment(id) + "/export", ("mimeType", export)); mime = export; name += extension;
            }
            return await SaveDownloadAsync(name, mime, await AuthBytesAsync(url, token, ct), ct);
        }
        Only(args, "path", "name", "mimeType", "parentId", "fileId", "content");
        var upload = await UploadContentAsync(args, ct); var metadataBody = new JsonObject { ["name"] = upload.Name };
        if (args.ReadText("parentId").Length > 0) metadataBody["parents"] = new JsonArray(args.ReadText("parentId"));
        var updateId = args.ReadText("fileId");
        using var request = new HttpRequestMessage(updateId.Length == 0 ? HttpMethod.Post : HttpMethod.Patch, "https://www.googleapis.com/upload/drive/v3/files" + (updateId.Length == 0 ? "" : "/" + Segment(updateId)) + "?uploadType=multipart&fields=id,name,mimeType,size,webViewLink");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var multipart = new MultipartContent("related"); multipart.Add(new StringContent(metadataBody.ToJsonString(), Encoding.UTF8, "application/json")); var content = new ByteArrayContent(upload.Bytes); content.Headers.ContentType = MediaTypeHeaderValue.Parse(upload.Mime); multipart.Add(content); request.Content = multipart;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); if (!response.IsSuccessStatusCode) throw ProviderError(response.StatusCode);
        return JsonNode.Parse(await BoundedBytesAsync(response.Content, 1_048_576, ct));
    }
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private async Task<JsonNode?> OutlookAsync(string token, string operation, JsonObject args, CancellationToken ct)
    {
        var headers = new Dictionary<string, string> { ["Prefer"] = "outlook.body-content-type=\"text\"" };
        if (operation == "mail.search")
        {
            Only(args, "query", "folderId", "limit", "pageToken");
            var root = args.ReadText("folderId").Length > 0 ? "/me/mailFolders/" + Segment(args.ReadText("folderId")) + "/messages" : "/me/messages";
            var url = Query(Graph + root, ("$top", Limit(args).ToString()), ("$select", "id,subject,from,toRecipients,receivedDateTime,hasAttachments,isDraft,bodyPreview,webLink"), ("$search", args.ReadText("query").Length > 0 ? "\"" + args.ReadText("query").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : null));
            return await GraphPageAsync(url, Graph + root, token, args, headers, ct);
        }
        if (operation == "mail.read")
        {
            Only(args, "messageId"); var endpoint = Graph + "/me/messages/" + Segment(args.RequireText("messageId", 2048));
            var message = await AuthJsonAsync(endpoint, token, HttpMethod.Get, null, ct, headers);
            var attachments = await AuthJsonAsync(endpoint + "/attachments?$select=id,name,contentType,size,isInline&$top=100", token, HttpMethod.Get, null, ct);
            message["attachments"] = attachments["value"]?.DeepClone();
            message["attachmentsTruncated"] = attachments.ContainsKey("@odata.nextLink");
            if (message["body"] is JsonObject body) { var value = body.ReadText("content"); body["content"] = JsonValues.Truncate(body.ReadText("contentType").Equals("html", StringComparison.OrdinalIgnoreCase) ? PlainHtml(value) : value); body["contentType"] = "text"; }
            return message;
        }
        if (operation == "mail.attachment")
        {
            Only(args, "messageId", "attachmentId"); var endpoint = Graph + "/me/messages/" + Segment(args.RequireText("messageId", 2048)) + "/attachments/" + Segment(args.RequireText("attachmentId", 2048));
            var meta = await AuthJsonAsync(endpoint + "?$select=id,name,contentType,size,isInline", token, HttpMethod.Get, null, ct);
            if (meta.ReadText("@odata.type") == "#microsoft.graph.referenceAttachment") throw new InvalidOperationException("This attachment is a cloud link. Read its file through the connected drive.");
            return await SaveDownloadAsync(meta.ReadText("name", "attachment.bin"), meta.ReadText("contentType", "application/octet-stream"), await AuthBytesAsync(endpoint + "/$value", token, ct), ct);
        }
        var mail = await ParseMailAsync(args, ct);
        static JsonArray Recipients(string[] values) => new(values.Select(x => (JsonNode?)new JsonObject { ["emailAddress"] = new JsonObject { ["address"] = x } }).ToArray());
        if (mail.Attachments.Sum(x => (long)x.Bytes.Length) > 3 * 1024 * 1024) throw new ArgumentException("Outlook direct message attachments must total at most 3 MiB. Upload larger files to the connected drive and include their sharing link in the message.");
        var messageBody = new JsonObject { ["subject"] = mail.Subject, ["body"] = new JsonObject { ["contentType"] = "Text", ["content"] = mail.Body }, ["toRecipients"] = Recipients(mail.To), ["ccRecipients"] = Recipients(mail.Cc), ["bccRecipients"] = Recipients(mail.Bcc), ["attachments"] = new JsonArray(mail.Attachments.Select(x => (JsonNode?)new JsonObject { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = x.Name, ["contentType"] = x.Mime, ["contentBytes"] = Convert.ToBase64String(x.Bytes) }).ToArray()) };
        var draft = operation == "mail.draft";
        var result = await AuthJsonAsync(Graph + (draft ? "/me/messages" : "/me/sendMail"), token, HttpMethod.Post, draft ? messageBody : new JsonObject { ["message"] = messageBody, ["saveToSentItems"] = true }, ct);
        result["status"] = draft ? "draft-created" : "accepted"; if (!draft) result["note"] = "Outlook accepted the send request; this does not confirm recipient delivery.";
        return result;
    }
    private async Task<JsonNode?> OneDriveAsync(string token, string operation, JsonObject args, CancellationToken ct)
    {
        if (operation == "drive.search")
        {
            Only(args, "query", "parentId", "limit", "pageToken"); var parent = args.ReadText("parentId").Length > 0 ? "/me/drive/items/" + Segment(args.ReadText("parentId")) : "/me/drive/root";
            var endpoint = Graph + parent + (args.ReadText("query").Length == 0 ? "/children" : "/search(q='" + Segment(args.ReadText("query").Replace("'", "''")) + "')");
            return await GraphPageAsync(Query(endpoint, ("$top", Limit(args).ToString()), ("$select", "id,name,size,lastModifiedDateTime,webUrl,file,folder,parentReference")), endpoint, token, args, null, ct);
        }
        if (operation == "drive.read")
        {
            Only(args, "fileId"); var endpoint = Graph + "/me/drive/items/" + Segment(args.RequireText("fileId", 2048));
            var meta = await AuthJsonAsync(endpoint + "?$select=id,name,size,file,folder", token, HttpMethod.Get, null, ct); if (meta.ContainsKey("folder")) throw new ArgumentException("Choose a file inside this folder to read.");
            return await SaveDownloadAsync(meta.ReadText("name", "download"), meta.Object("file").ReadText("mimeType", "application/octet-stream"), await AuthBytesAsync(endpoint + "/content", token, ct, true), ct);
        }
        Only(args, "path", "name", "mimeType", "parentId", "fileId", "content"); var upload = await UploadContentAsync(args, ct);
        var url = args.ReadText("fileId").Length > 0 ? Graph + "/me/drive/items/" + Segment(args.ReadText("fileId")) + "/content" : Graph + (args.ReadText("parentId").Length > 0 ? "/me/drive/items/" + Segment(args.ReadText("parentId")) : "/me/drive/root") + ":/" + Segment(upload.Name) + ":/content";
        if (args.ReadText("fileId").Length == 0) url = Query(url,("@microsoft.graph.conflictBehavior","fail"));
        using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = new ByteArrayContent(upload.Bytes) }; request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(upload.Mime);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); if (!response.IsSuccessStatusCode) throw ProviderError(response.StatusCode);
        return JsonNode.Parse(await BoundedBytesAsync(response.Content, 1_048_576, ct));
    }
    private async Task<JsonNode?> TeamsAsync(string token, string operation, JsonObject args, CancellationToken ct)
    {
        string endpoint;
        if (operation == "teams.chats") { Only(args, "limit", "pageToken"); endpoint = Graph + "/me/chats"; }
        else if (operation == "teams.teams") { Only(args, "limit", "pageToken"); endpoint = Graph + "/me/joinedTeams"; }
        else if (operation == "teams.channels") { Only(args, "teamId", "limit", "pageToken"); endpoint = Graph + "/teams/" + Segment(args.RequireText("teamId", 2048)) + "/channels"; }
        else
        {
            Only(args, operation == "teams.send" ? ["chatId", "teamId", "channelId", "replyToId", "body"] : ["chatId", "teamId", "channelId", "replyToId", "limit", "pageToken"]);
            if (args.ReadText("chatId").Length > 0)
            {
                if (args.ReadText("teamId").Length > 0 || args.ReadText("channelId").Length > 0 || args.ReadText("replyToId").Length > 0) throw new ArgumentException("Choose a chat or a team channel. Thread replies apply only to channels.");
                endpoint = Graph + "/chats/" + Segment(args.ReadText("chatId")) + "/messages";
            }
            else
            {
                endpoint = Graph + "/teams/" + Segment(args.RequireText("teamId", 2048)) + "/channels/" + Segment(args.RequireText("channelId", 2048)) + "/messages";
                if (args.ReadText("replyToId").Length > 0) endpoint += "/" + Segment(args.RequireText("replyToId", 2048)) + "/replies";
            }
            if (operation == "teams.send") return await AuthJsonAsync(endpoint, token, HttpMethod.Post, new JsonObject { ["body"] = new JsonObject { ["contentType"] = "text", ["content"] = args.RequireText("body", 28_000) } }, ct);
        }
        return await GraphPageAsync(Query(endpoint, ("$top", Limit(args).ToString())), endpoint, token, args, null, ct);
    }
    private async Task<JsonObject> GraphPageAsync(string initialUrl, string endpoint, string token, JsonObject args, Dictionary<string, string>? headers, CancellationToken ct)
    {
        var page = args.ReadText("pageToken"); var url = initialUrl;
        if (page.Length > 0)
        {
            try { url = Encoding.UTF8.GetString(DecodeBase64Url(page)); } catch (FormatException) { throw new ArgumentException("Invalid page token."); }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var next) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var expected) || next.Scheme != "https" || next.Host != "graph.microsoft.com" || next.Port != 443 || next.AbsolutePath != expected.AbsolutePath || next.UserInfo.Length > 0 || next.Fragment.Length > 0) throw new ArgumentException("The page token does not belong to this operation.");
        }
        var result = await AuthJsonAsync(url, token, HttpMethod.Get, null, ct, headers);
        var nextLink = result.ReadText("@odata.nextLink"); result.Remove("@odata.nextLink");
        if (nextLink.Length > 0) result["nextPageToken"] = Base64Url(Encoding.UTF8.GetBytes(nextLink));
        return result;
    }
    private sealed record Upload(string Name, string Mime, byte[] Bytes);
    private sealed record OutgoingMail(string[] To, string[] Cc, string[] Bcc, string Subject, string Body, Upload[] Attachments);
    private static async Task<Upload> UploadContentAsync(JsonObject args, CancellationToken ct)
    {
        byte[] bytes; var path = args.ReadText("path"); var name = args.ReadText("name", path.Length > 0 ? Path.GetFileName(path) : "document.txt");
        if (name.Length is < 1 or > 255 || name.IndexOfAny(['/', '\\', '\0', '\r', '\n']) >= 0 || name is "." or "..") throw new ArgumentException("Use a file name without directory separators.");
        if (path.Length > 0)
        {
            if (args.ContainsKey("content")) throw new ArgumentException("Supply a local path or content, not both.");
            var info = new FileInfo(path); if (!info.Exists || info.Length > DownloadLimit) throw new ArgumentException("The upload file must exist and be at most 25 MiB."); bytes = await File.ReadAllBytesAsync(path, ct);
        }
        else { var content = args.ReadText("content"); if (content.Length > DownloadLimit) throw new ArgumentException("Upload content is too large."); bytes = Encoding.UTF8.GetBytes(content); }
        if (bytes.Length > DownloadLimit) throw new ArgumentException("Upload exceeds 25 MiB.");
        var mime = args.ReadText("mimeType", path.Length == 0 ? "text/plain" : "application/octet-stream");
        if (!MediaTypeHeaderValue.TryParse(mime, out var parsed) || parsed.MediaType is null || mime.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException("Invalid MIME type.");
        return new(name, parsed.MediaType, bytes);
    }
    private static async Task<OutgoingMail> ParseMailAsync(JsonObject args, CancellationToken ct)
    {
        Only(args, "to", "cc", "bcc", "subject", "body", "attachments", "threadId");
        static string[] Addresses(JsonObject input, string key)
        {
            var values = input.Strings(key); if (values.Length > 50) throw new ArgumentException("At most 50 recipients are allowed per field.");
            foreach (var value in values) { if (value.Length > 320 || value.IndexOfAny(['\r', '\n', '\0']) >= 0 || !MailAddress.TryCreate(value, out var address) || address.Address != value) throw new ArgumentException("Supply plain, valid email addresses."); }
            return values;
        }
        var to = Addresses(args, "to"); var cc = Addresses(args, "cc"); var bcc = Addresses(args, "bcc");
        if (to.Length + cc.Length + bcc.Length is < 1 or > 50) throw new ArgumentException("Supply 1–50 total recipients.");
        var subject = args.ReadText("subject"); var body = args.ReadText("body"); if (subject.Length > 1000 || subject.IndexOfAny(['\r', '\n', '\0']) >= 0 || body.Length > 100_000) throw new ArgumentException("Mail subject or body is too large or invalid.");
        var attachments = new List<Upload>(); var total = 0;
        foreach (var node in args["attachments"] as JsonArray ?? [])
        {
            if (attachments.Count >= 10) throw new ArgumentException("At most ten attachments are supported.");
            var item = node as JsonObject ?? throw new ArgumentException("Invalid attachment."); Only(item, "path", "name", "mimeType", "content");
            var attachment = await UploadContentAsync(item, ct); total += attachment.Bytes.Length; if (total > 20 * 1024 * 1024) throw new ArgumentException("Mail attachments must total at most 20 MiB."); attachments.Add(attachment);
        }
        return new(to, cc, bcc, subject, body, attachments.ToArray());
    }
    private static string BuildMime(OutgoingMail mail, string from)
    {
        if (from.IndexOfAny(['\r', '\n']) >= 0 || !MailAddress.TryCreate(from, out _)) throw new InvalidDataException("The connected account has no valid sender address.");
        static string Fold(byte[] bytes) => string.Join("\r\n", Convert.ToBase64String(bytes).Chunk(76).Select(x => new string(x)));
        static string EncodedHeader(string value)
        {
            var words = new List<string>(); var part = new StringBuilder();
            foreach (var rune in value.EnumerateRunes())
            {
                if (Encoding.UTF8.GetByteCount(part.ToString()) + rune.Utf8SequenceLength > 42) { words.Add("=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(part.ToString())) + "?="); part.Clear(); }
                part.Append(rune.ToString());
            }
            if (part.Length > 0) words.Add("=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(part.ToString())) + "?=");
            return string.Join("\r\n ",words);
        }
        var headers = new List<string> { "From: " + from, "To: " + string.Join(", ", mail.To), "Subject: " + EncodedHeader(mail.Subject), "MIME-Version: 1.0" };
        if (mail.Cc.Length > 0) headers.Add("Cc: " + string.Join(", ", mail.Cc)); if (mail.Bcc.Length > 0) headers.Add("Bcc: " + string.Join(", ", mail.Bcc));
        var body = "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n" + Fold(Encoding.UTF8.GetBytes(mail.Body));
        if (mail.Attachments.Length == 0) return string.Join("\r\n", headers) + "\r\n" + body;
        var boundary = "nawa_" + Guid.NewGuid().ToString("N"); headers.Add("Content-Type: multipart/mixed; boundary=\"" + boundary + "\"");
        var result = new StringBuilder(string.Join("\r\n", headers)).Append("\r\n\r\n--").Append(boundary).Append("\r\n").Append(body);
        foreach (var attachment in mail.Attachments)
        {
            var fallback = Regex.Replace(attachment.Name, "[^a-zA-Z0-9._-]", "_");
            result.Append("\r\n--").Append(boundary).Append("\r\nContent-Type: ").Append(attachment.Mime).Append("\r\nContent-Transfer-Encoding: base64\r\nContent-Disposition: attachment; filename=\"").Append(fallback).Append("\"; filename*=UTF-8''").Append(Uri.EscapeDataString(attachment.Name)).Append("\r\n\r\n").Append(Fold(attachment.Bytes));
        }
        return result.Append("\r\n--").Append(boundary).Append("--\r\n").ToString();
    }
}
