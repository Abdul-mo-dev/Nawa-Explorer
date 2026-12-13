using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Agents;
using Nawa.Core.Contracts;
using Nawa.Core.Models;
using Nawa.Core.Storage;

namespace Nawa.Core.Media;

public sealed class MediaService(AgentModule agent, SettingsService settings, HttpClient? apiClient = null, HttpClient? publicClient = null) : INawaModule, IDisposable
{
    private readonly HttpClient api = apiClient ?? new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(10) };
    private readonly HttpClient web = publicClient ?? CreatePublicClient();
    public bool CanHandle(string method) => method.StartsWith("media.", StringComparison.Ordinal);
    private static HttpClient CreatePublicClient()
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            if (addresses.Length == 0 || addresses.Any(AgentTools.IsPrivateAddress)) throw new HttpRequestException("Media downloads require a public Internet address.");
            Exception? last = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(address, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); } catch (Exception ex) { socket.Dispose(); last = ex; }
            }
            throw new HttpRequestException("The public media source could not be reached.", last);
        } };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
    }
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        switch (method)
        {
            case "media.search":
            {
                var query = args.Required("query"); var type = args.Text("type") == "audio" ? "audio" : "images"; var page = Math.Clamp(args["page"]?.GetValue<int>() ?? 1, 1, 100);
                using var response = await web.GetAsync($"https://api.openverse.org/v1/{type}/?q={Uri.EscapeDataString(query)}&page={page}&page_size=20", HttpCompletionOption.ResponseHeadersRead, ct); response.EnsureSuccessStatusCode();
                var result = JsonNode.Parse(await ReadBoundedAsync(response, 4 * 1024 * 1024, ct))!.AsObject(); var results = new JsonArray();
                foreach (var entry in (result["results"] as JsonArray ?? []).OfType<JsonObject>()) results.Add(new JsonObject
                {
                    ["title"] = entry["title"]?.DeepClone(), ["url"] = entry["url"]?.DeepClone(), ["thumbnail"] = entry["thumbnail"]?.DeepClone(), ["source"] = entry["foreign_landing_url"]?.DeepClone(),
                    ["license"] = entry["license"]?.DeepClone(), ["licenseUrl"] = entry["license_url"]?.DeepClone(), ["attribution"] = entry["attribution"]?.DeepClone(), ["creator"] = entry["creator"]?.DeepClone(), ["width"] = entry["width"]?.DeepClone(), ["height"] = entry["height"]?.DeepClone()
                });
                return new JsonObject { ["results"] = results, ["nextPage"] = result["next"] is null ? null : page + 1, ["provider"] = "Openverse" };
            }
            case "media.webSearch":
            {
                var uri = new Uri("https://www.bing.com/search?q=" + Uri.EscapeDataString(args.Required("query")));
                var (bytes, _) = await DownloadAsync(uri, ct); var html = Encoding.UTF8.GetString(bytes); var results = new JsonArray();
                foreach (Match item in Regex.Matches(html, "<li[^>]*class=\"[^\"]*b_algo[^\"]*\"[^>]*>(.*?)</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)))
                {
                    var link = Regex.Match(item.Groups[1].Value, "<h2[^>]*>.*?<a[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)); if (!link.Success) continue;
                    var target = WebUtility.HtmlDecode(link.Groups[1].Value); if (!Uri.TryCreate(target, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) continue;
                    var snippet = Regex.Match(item.Groups[1].Value, "<p[^>]*>(.*?)</p>", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
                    results.Add(new JsonObject { ["title"] = Text(link.Groups[2].Value), ["url"] = target, ["snippet"] = Text(snippet.Groups[1].Value) }); if (results.Count == 8) break;
                }
                if (results.Count == 0) throw new IOException("The search provider returned no readable results. It may require a challenge; use the agent's web tools or retry later.");
                return new JsonObject { ["results"] = results, ["method"] = "bing" };
            }
            case "media.generate":
            {
                var preferences = (JsonObject)(await settings.InvokeAsync("settings.get", new(), ct))!;
                var model = await agent.Models.ResolveAsync(args.Text("modelId") ?? preferences.Text("imageModelId"), ct);
                if (!model.Capabilities.Contains("images")) throw new InvalidOperationException("Choose a model profile with the images capability in Settings → Models.");
                var prompt = args.Required("prompt"); if (prompt.Length > 32000) throw new ArgumentException("The image prompt is too long.");
                var size = args.Text("size") ?? (args.Text("aspectRatio") switch { "16:9" or "3:2" or "4:3" => "1536x1024", "9:16" or "2:3" or "3:4" => "1024x1536", _ => "1024x1024" });
                var references = (args["referenceImageUrls"] as JsonArray ?? []).Select(value => value?.GetValue<string>() ?? "").ToArray(); if (references.Length > 4) throw new ArgumentException("Use at most four reference images.");
                HttpContent content;
                if (references.Length > 0)
                {
                    var form = new MultipartFormDataContent(); content = form;
                    try
                    {
                        form.Add(new StringContent(model.Model), "model"); form.Add(new StringContent(prompt), "prompt"); form.Add(new StringContent(size), "size"); form.Add(new StringContent("1"), "n");
                        if (args.Flag("transparentBackground")) form.Add(new StringContent("transparent"), "background");
                        for (var i = 0; i < references.Length; i++)
                        {
                            var (bytes, mime) = await ReadImageAsync(references[i], ct); var image = new ByteArrayContent(bytes); image.Headers.ContentType = new MediaTypeHeaderValue(mime);
                            form.Add(image, "image[]", "reference-" + i + (mime == "image/jpeg" ? ".jpg" : mime == "image/webp" ? ".webp" : ".png"));
                        }
                    }
                    catch { form.Dispose(); throw; }
                }
                else
                {
                    var body = new JsonObject { ["model"] = model.Model, ["prompt"] = prompt, ["n"] = 1, ["size"] = size };
                    if (args.Flag("transparentBackground")) body["background"] = "transparent";
                    content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                }
                using var request = new HttpRequestMessage(HttpMethod.Post, model.BaseUrl.TrimEnd('/') + (references.Length == 0 ? "/images/generations" : "/images/edits")) { Content = content };
                var key = await agent.Models.ApiKeyAsync(model.Id, ct); if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await api.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Image generation returned HTTP {(int)response.StatusCode}. Check the endpoint, image model, size, and account permissions.");
                var json = JsonNode.Parse(await ReadBoundedAsync(response, 64 * 1024 * 1024, ct)); var images = new JsonArray();
                foreach (var item in (json?["data"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (item["b64_json"] is null && item["url"] is null) continue;
                    images.Add(new JsonObject { ["base64"] = item["b64_json"]?.DeepClone(), ["url"] = item["url"]?.DeepClone(), ["mime"] = "image/png", ["revisedPrompt"] = item["revised_prompt"]?.DeepClone() });
                }
                if (images.Count == 0) throw new InvalidDataException("The image provider returned no image.");
                return new JsonObject { ["images"] = images };
            }
            case "media.fetch":
            {
                var (bytes, mime) = await ReadImageAsync(args.Required("url"), ct);
                return new JsonObject { ["base64"] = Convert.ToBase64String(bytes), ["mime"] = mime };
            }
            case "media.download":
            {
                byte[] bytes;
                if (args.Text("base64") is { Length: > 0 } base64) { if (base64.Length > 90 * 1024 * 1024) throw new IOException("Image exceeds the save limit."); bytes = Convert.FromBase64String(base64); }
                else (bytes, _) = await DownloadAsync(new Uri(args.Required("url")), ct);
                var path = Path.GetFullPath(args.Required("path")); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && !args.Flag("overwrite")) throw new IOException("The destination already exists. Choose another filename.");
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { await File.WriteAllBytesAsync(temp, bytes, ct); File.Move(temp, path, args.Flag("overwrite")); } finally { if (File.Exists(temp)) File.Delete(temp); }
                return new JsonObject { ["path"] = path, ["bytes"] = bytes.Length };
            }
            default: throw new NotSupportedException(method);
        }
    }
    private async Task<(byte[], string)> ReadImageAsync(string source, CancellationToken ct)
    {
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var separator = source.IndexOf(','); if (separator < 0 || separator > 100 || source.Length > 90 * 1024 * 1024) throw new ArgumentException("Invalid image data URL.");
            var header = source[5..separator]; if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Use a base64 image data URL.");
            var mime = header[..^7].ToLowerInvariant(); if (mime is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif")) throw new ArgumentException("Use a PNG, JPEG, WebP, or GIF reference image.");
            var bytes = Convert.FromBase64String(source[(separator + 1)..]); if (bytes.Length > 64 * 1024 * 1024) throw new IOException("The image exceeds the size limit."); return (bytes, mime);
        }
        var result = await DownloadAsync(new Uri(source), ct); if (!result.Item2.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The URL did not return an image."); return result;
    }
    private async Task<(byte[], string)> DownloadAsync(Uri uri, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Port is not (80 or 443)) throw new ArgumentException("Use a public HTTP(S) media URL on its standard port.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri); request.Headers.UserAgent.ParseAdd("Nawa/1.0");
            using var response = await web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is { } next) { uri = next.IsAbsoluteUri ? next : new Uri(uri, next); continue; }
            response.EnsureSuccessStatusCode(); return (await ReadBoundedAsync(response, 64 * 1024 * 1024, ct), response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
        }
        throw new IOException("Too many redirects from the media source.");
    }
    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int limit, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > limit) throw new IOException("Media response exceeds the size limit.");
        await using var input = await response.Content.ReadAsStreamAsync(ct); using var output = new MemoryStream(); var buffer = new byte[65536]; int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0) { if (output.Length + read > limit) throw new IOException("Media response exceeds the size limit."); await output.WriteAsync(buffer.AsMemory(0, read), ct); }
        return output.ToArray();
    }
    private static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).Trim();
    public void Dispose() { api.Dispose(); web.Dispose(); }
}
