using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Core.Contracts;
using Nawa.Core.Models;

namespace Nawa.Core.Connections;

public sealed partial class ConnectionsService : IAsyncDisposable
{
    private int disposalStarted;
    private readonly NawaEnvironment environment;
    private readonly ISecretStore secrets;
    private readonly NawaEventBus events;
    private readonly ServicePersistence storage;
    private readonly HttpClient http;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> connecting = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> accountLocks = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<string, Task> pendingConnections = new();
    public ConnectionsService(NawaEnvironment environment, ISecretStore secrets, NawaEventBus events, HttpMessageHandler? httpHandler = null)
    {
        this.environment = environment; this.secrets = secrets; this.events = events; storage = new(environment.DataDirectory);
        http = new HttpClient(httpHandler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(90) };
    }
    public Task<List<ConnectedAccount>> AccountsAsync(CancellationToken ct = default) => storage.ReadAsync("connected-accounts", () => new List<ConnectedAccount>(), ct);
    private Task<List<ConnectionProviderConfiguration>> ConfigurationsAsync(CancellationToken ct = default) => storage.ReadAsync("connection-providers", () => new List<ConnectionProviderConfiguration>(), ct);
    public async Task<JsonArray> ProvidersAsync(CancellationToken ct = default)
    {
        var configurations = await ConfigurationsAsync(ct); var result = new JsonArray();
        foreach (var provider in new[] { "google", "microsoft" })
        {
            var config = configurations.FirstOrDefault(x => x.Provider == provider) ?? new(provider, "");
            var value = (JsonObject)JsonValues.Node(config)!;
            value["configured"] = config.ClientId.Length > 0;
            value["hasClientSecret"] = !string.IsNullOrEmpty(await secrets.GetAsync("oauth-client:" + provider, ct));
            result.Add(value);
        }
        return result;
    }
    public async Task<JsonNode?> ConfigureAsync(JsonObject input, CancellationToken ct = default)
    {
        var provider = ConnectionCatalog.Provider(input.RequireText("provider"));
        var clientId = input.RequireText("clientId", 256);
        if (clientId.Any(char.IsWhiteSpace) || provider == "microsoft" && !Guid.TryParse(clientId, out _)) throw new ArgumentException("Enter a valid OAuth application/client ID.");
        var tenant = input.ReadText("tenant", "common").Trim();
        if (provider == "microsoft" && tenant is not ("common" or "organizations" or "consumers") && !Guid.TryParse(tenant, out _)) throw new ArgumentException("Microsoft tenant must be common, organizations, consumers, or a tenant UUID.");
        var clientSecret = input.ReadText("clientSecret");
        if (clientSecret.Length > 1024 || clientSecret.IndexOfAny(['\r', '\n', '\0']) >= 0 || provider != "google" && clientSecret.Length > 0) throw new ArgumentException("Invalid Google desktop client credential.");
        await gate.WaitAsync(ct);
        try
        {
            var configs = await ConfigurationsAsync(ct); configs.RemoveAll(x => x.Provider == provider); configs.Add(new(provider, clientId, tenant));
            if (input.ReadFlag("clearClientSecret")) await secrets.RemoveAsync("oauth-client:" + provider, ct);
            else if (clientSecret.Length > 0) await secrets.SetAsync("oauth-client:" + provider, clientSecret, ct);
            await storage.WriteAsync("connection-providers", configs, ct);
        }
        finally { gate.Release(); }
        events.Publish("connections.changed", new JsonObject { ["provider"] = provider });
        return await ProvidersAsync(ct);
    }
    public async Task<JsonObject> BeginConnectAsync(JsonObject input, CancellationToken ct = default)
    {
        var provider = ConnectionCatalog.Provider(input.RequireText("provider"));
        var config = (await ConfigurationsAsync(ct)).FirstOrDefault(x => x.Provider == provider && x.ClientId.Length > 0) ?? throw new InvalidOperationException("Configure the provider's OAuth application/client ID first.");
        var services = ConnectionCatalog.ParseAccess(provider, input["services"] as JsonArray);
        ConnectedAccount? existing = null;
        if (!string.IsNullOrEmpty(input.ReadText("accountId"))) existing = (await AccountsAsync(ct)).FirstOrDefault(x => x.Id == input.ReadText("accountId") && x.Provider == provider) ?? throw new ArgumentException("The reconnect account was not found.");
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(5);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var redirect = $"http://localhost:{port}/oauth/callback";
        var state = Base64Url(RandomNumberGenerator.GetBytes(32)); var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var scopes = ConnectionCatalog.RequestedScopes(provider, services);
        var id = Guid.NewGuid().ToString("N");
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); cancellation.CancelAfter(TimeSpan.FromMinutes(5)); connecting[id] = cancellation;
        var authorization = provider == "google" ? "https://accounts.google.com/o/oauth2/v2/auth" : $"https://login.microsoftonline.com/{Uri.EscapeDataString(config.Tenant)}/oauth2/v2.0/authorize";
        var query = new Dictionary<string, string> { ["client_id"] = config.ClientId, ["response_type"] = "code", ["redirect_uri"] = redirect, ["scope"] = string.Join(' ', scopes), ["state"] = state, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["prompt"] = provider == "google" ? "consent" : "select_account" };
        if (provider == "google") { query["access_type"] = "offline"; query["include_granted_scopes"] = "true"; }
        if (existing is not null && existing.Email.Length > 0) query["login_hint"] = existing.Email;
        var url = authorization + "?" + string.Join('&', query.Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value)));
        pendingConnections[id] = CompleteConnectionAsync(id, listener, config, services, existing, redirect, state, verifier, scopes, cancellation.Token);
        return new JsonObject { ["id"] = id, ["authorizationUrl"] = url, ["expiresAt"] = DateTimeOffset.UtcNow.AddMinutes(5), ["provider"] = provider };
    }
    private async Task CompleteConnectionAsync(string id, TcpListener listener, ConnectionProviderConfiguration config, ConnectionAccess[] requested, ConnectedAccount? existing, string redirect, string state, string verifier, string[] scopes, CancellationToken ct)
    {
        try
        {
            var code = await ReadAuthorizationCodeAsync(listener, state, ct);
            var fields = new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["client_id"] = config.ClientId, ["redirect_uri"] = redirect, ["code"] = code, ["code_verifier"] = verifier };
            if (config.Provider == "google" && await secrets.GetAsync("oauth-client:google", ct) is { Length: > 0 } secret) fields["client_secret"] = secret;
            var tokenJson = await ExchangeAsync(config, fields, ct);
            // RFC 6749 permits omission of scope only when the granted scope equals the requested scope.
            var grantedScopes = tokenJson.ReadText("scope", string.Join(' ', scopes)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var access = ConnectionCatalog.GrantedAccess(requested, grantedScopes);
            if (access.Length == 0) throw new InvalidOperationException("No requested service permissions were granted.");
            var token = tokenJson.RequireText("access_token", 65_536);
            var identity = await AuthJsonAsync(config.Provider == "google" ? "https://openidconnect.googleapis.com/v1/userinfo" : "https://graph.microsoft.com/v1.0/me?$select=id,displayName,mail,userPrincipalName", token, HttpMethod.Get, null, ct);
            var subject = identity.RequireText(config.Provider == "google" ? "sub" : "id", 2048);
            if (existing is not null && existing.Subject != subject) throw new InvalidOperationException("Reconnect must use the same account. Connect this account separately instead.");
            var email = config.Provider == "google" ? identity.ReadText("email") : identity.ReadText("mail", identity.ReadText("userPrincipalName"));
            var name = config.Provider == "google" ? identity.ReadText("name", email) : identity.ReadText("displayName", email);
            await gate.WaitAsync(ct);
            try
            {
                var accounts = await AccountsAsync(ct);
                var prior = existing ?? accounts.FirstOrDefault(x => x.Provider == config.Provider && x.Subject == subject);
                var account = new ConnectedAccount { Id = prior?.Id ?? Guid.NewGuid().ToString("N"), Provider = config.Provider, Subject = subject, Email = email, DisplayName = name, Services = access, ConnectedAt = prior?.ConnectedAt ?? DateTimeOffset.UtcNow };
                OAuthTokens? priorTokens = prior is null ? null : await TokensAsync(prior.Id, ct);
                var tokens = new OAuthTokens(token, tokenJson.ReadText("refresh_token", priorTokens?.RefreshToken ?? ""), DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(tokenJson.Number("expires_in", 3600), 60, 86400)), grantedScopes);
                await secrets.SetAsync("connection:" + account.Id, JsonSerializer.Serialize(tokens, JsonValues.Options), ct);
                accounts.RemoveAll(x => x.Id == account.Id); accounts.Add(account); await storage.WriteAsync("connected-accounts", accounts, ct);
                events.Publish("connections.changed", new JsonObject { ["connectionId"] = id, ["accountId"] = account.Id, ["status"] = "connected" });
            }
            finally { gate.Release(); }
        }
        catch (Exception ex)
        {
            events.Publish("connections.changed", new JsonObject { ["connectionId"] = id, ["status"] = ex is OperationCanceledException ? "cancelled" : "failed", ["error"] = ex is OperationCanceledException ? "Account connection was cancelled or timed out." : JsonValues.Truncate(ex.Message, 1000) });
        }
        finally
        {
            listener.Stop(); if (connecting.TryRemove(id, out var cancellation)) cancellation.Dispose(); pendingConnections.TryRemove(id, out _);
        }
    }
    public void CancelConnect(string? id = null) { foreach (var pair in connecting.Where(x => id is null || x.Key == id)) pair.Value.Cancel(); }
    public async Task DisconnectAsync(string id, CancellationToken ct = default)
    {
        // Coordinate with refresh so an in-flight token response cannot repopulate the vault
        // after the user disconnects. Lock order matches AccessTokenAsync: account, then metadata.
        var accountGate = accountLocks.GetOrAdd(id,_ => new(1,1)); await accountGate.WaitAsync(ct);
        try
        {
            await gate.WaitAsync(ct);
            try { var accounts = await AccountsAsync(ct); accounts.RemoveAll(x => x.Id == id); await storage.WriteAsync("connected-accounts", accounts, ct); await secrets.RemoveAsync("connection:" + id, ct); }
            finally { gate.Release(); }
        }
        finally { accountGate.Release(); }
        events.Publish("connections.changed", new JsonObject { ["accountId"] = id, ["status"] = "disconnected" });
    }
    private async Task<OAuthTokens?> TokensAsync(string id, CancellationToken ct)
    {
        var raw = await secrets.GetAsync("connection:" + id, ct); return raw is null ? null : JsonSerializer.Deserialize<OAuthTokens>(raw, JsonValues.Options);
    }
    private async Task<OAuthTokens> AccessTokenAsync(ConnectedAccount account, CancellationToken ct)
    {
        var accountGate = accountLocks.GetOrAdd(account.Id, _ => new(1, 1)); await accountGate.WaitAsync(ct);
        try
        {
            var tokens = await TokensAsync(account.Id, ct) ?? throw new InvalidOperationException("Reconnect this account in Settings → Connections.");
            if (tokens.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return tokens;
            if (string.IsNullOrEmpty(tokens.RefreshToken)) throw new InvalidOperationException("This account requires reconnection.");
            var config = (await ConfigurationsAsync(ct)).FirstOrDefault(x => x.Provider == account.Provider) ?? throw new InvalidOperationException("Provider configuration is missing.");
            var fields = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["client_id"] = config.ClientId, ["refresh_token"] = tokens.RefreshToken };
            if (account.Provider == "google" && await secrets.GetAsync("oauth-client:google", ct) is { Length: > 0 } secret) fields["client_secret"] = secret;
            JsonObject refreshed;
            try { refreshed = await ExchangeAsync(config, fields, ct); }
            catch (InvalidOperationException)
            {
                await gate.WaitAsync(ct);
                try { var accounts = await AccountsAsync(ct); var position = accounts.FindIndex(x => x.Id == account.Id); if (position >= 0) { accounts[position] = account with { Status = "reconnect-required", UpdatedAt = DateTimeOffset.UtcNow, LastError = "Account authorization needs renewal." }; await storage.WriteAsync("connected-accounts", accounts, ct); } }
                finally { gate.Release(); }
                events.Publish("connections.changed", new JsonObject { ["accountId"] = account.Id, ["status"] = "reconnect-required" }); throw;
            }
            var updated = new OAuthTokens(refreshed.RequireText("access_token", 65_536), refreshed.ReadText("refresh_token", tokens.RefreshToken), DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(refreshed.Number("expires_in", 3600), 60, 86400)), refreshed.ReadText("scope", string.Join(' ', tokens.Scopes)).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            await secrets.SetAsync("connection:" + account.Id, JsonSerializer.Serialize(updated, JsonValues.Options), ct);
            var access = ConnectionCatalog.GrantedAccess(account.Services, updated.Scopes);
            if (!access.SequenceEqual(account.Services))
            {
                var status = access.Length == 0 ? "reconnect-required" : "connected";
                await gate.WaitAsync(ct);
                try
                {
                    var accounts = await AccountsAsync(ct); var position = accounts.FindIndex(x => x.Id == account.Id);
                    if (position >= 0)
                    {
                        accounts[position] = accounts[position] with { Services = access, Status = status, UpdatedAt = DateTimeOffset.UtcNow, LastError = "Some account permissions changed. Reconnect to request additional access." };
                        await storage.WriteAsync("connected-accounts", accounts, ct);
                    }
                }
                finally { gate.Release(); }
                events.Publish("connections.changed", new JsonObject { ["accountId"] = account.Id, ["status"] = status });
            }
            return updated;
        }
        finally { accountGate.Release(); }
    }
    private async Task<JsonObject> ExchangeAsync(ConnectionProviderConfiguration config, Dictionary<string, string> fields, CancellationToken ct)
    {
        var endpoint = config.Provider == "google" ? "https://oauth2.googleapis.com/token" : $"https://login.microsoftonline.com/{Uri.EscapeDataString(config.Tenant)}/oauth2/v2.0/token";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(fields) };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var json = JsonNode.Parse(await BoundedBytesAsync(response.Content, 1_048_576, ct)) as JsonObject ?? throw new InvalidDataException("Invalid OAuth response.");
        if (!response.IsSuccessStatusCode || json.ContainsKey("error")) throw new InvalidOperationException($"Account authorization failed ({JsonValues.Truncate(json.ReadText("error", "HTTP " + (int)response.StatusCode), 80)}). Check application registration, consent, and account access, then reconnect.");
        return json;
    }
    private static async Task<string> ReadAuthorizationCodeAsync(TcpListener listener, string expectedState, CancellationToken ct)
    {
        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(ct);
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct); readTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            var stream = connection.GetStream(); var buffer = new byte[8192]; var used = 0;
            try
            {
                while (used < buffer.Length)
                {
                    var count = await stream.ReadAsync(buffer.AsMemory(used), readTimeout.Token); if (count == 0) break; used += count;
                    if (Encoding.ASCII.GetString(buffer, 0, used).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }
                var first = Encoding.ASCII.GetString(buffer, 0, used).Split("\r\n")[0].Split(' ');
                if (first.Length != 3 || first[0] != "GET" || !Uri.TryCreate("http://localhost" + first[1], UriKind.Absolute, out var uri) || uri.AbsolutePath != "/oauth/callback") { await CallbackResponseAsync(stream, 404, "Nawa authorization callback not found.", readTimeout.Token); continue; }
                var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', 2)).GroupBy(x => Uri.UnescapeDataString(x[0])).ToDictionary(x => x.Key, x => Uri.UnescapeDataString(x.First().ElementAtOrDefault(1) ?? ""));
                if (!query.TryGetValue("state", out var state) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(expectedState))) { await CallbackResponseAsync(stream, 400, "This sign-in request could not be verified. Return to Nawa and try again.", readTimeout.Token); continue; }
                if (query.ContainsKey("error")) { await CallbackResponseAsync(stream, 400, "Sign-in was not completed. You can return to Nawa.", readTimeout.Token); throw new InvalidOperationException("Account consent was denied or sign-in failed."); }
                if (!query.TryGetValue("code", out var code) || code.Length is < 1 or > 16_384) throw new InvalidDataException("The provider returned no authorization code.");
                await CallbackResponseAsync(stream, 200, "Sign-in received. Return to Nawa to complete the connection. You can close this window.", readTimeout.Token);
                return code;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException) when (!ct.IsCancellationRequested) { }
        }
    }
    private static async Task CallbackResponseAsync(Stream stream, int status, string message, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=\"utf-8\"><title>Nawa</title><h1>Nawa</h1><p>" + WebUtility.HtmlEncode(message) + "</p>");
        var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers, ct); await stream.WriteAsync(body, ct); await stream.FlushAsync(ct);
    }
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    internal static byte[] DecodeBase64Url(string text)
    {
        if (text.Length > 36_000_000) throw new InvalidDataException("Attachment exceeds the download limit.");
        var value = text.Replace('-', '+').Replace('_', '/'); value = value.PadRight(value.Length + (4 - value.Length % 4) % 4, '='); return Convert.FromBase64String(value);
    }
    internal static async Task<byte[]> BoundedBytesAsync(HttpContent content, int limit, CancellationToken ct)
    {
        if (content.Headers.ContentLength > limit) throw new InvalidDataException($"Response exceeds the {limit / 1_048_576} MiB limit.");
        await using var stream = await content.ReadAsStreamAsync(ct); using var result = new MemoryStream(); var buffer = new byte[32_768]; int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0) { if (result.Length + count > limit) throw new InvalidDataException("Response exceeds the configured size limit."); await result.WriteAsync(buffer.AsMemory(0, count), ct); }
        return result.ToArray();
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposalStarted,1) != 0) return;
        lifetime.Cancel(); foreach (var cancellation in connecting.Values) cancellation.Cancel();
        try { await Task.WhenAll(pendingConnections.Values).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        http.Dispose(); lifetime.Dispose(); gate.Dispose(); foreach (var accountGate in accountLocks.Values) accountGate.Dispose();
    }
}
