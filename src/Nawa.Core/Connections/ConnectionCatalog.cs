using System.Text.Json.Nodes;
using Nawa.Core.Models;

namespace Nawa.Core.Connections;

public sealed record ConnectionAccess(string Service, string Access);
public sealed record ConnectionProviderConfiguration(string Provider, string ClientId, string Tenant = "common");
public sealed record ConnectedAccount
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Provider { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Email { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public ConnectionAccess[] Services { get; init; } = [];
    public string Status { get; init; } = "connected";
    public DateTimeOffset ConnectedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public string? LastError { get; init; }
}
internal sealed record OAuthTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string[] Scopes);

public static class ConnectionCatalog
{
    public static readonly IReadOnlyDictionary<string, string> Providers = new Dictionary<string, string>
    {
        ["gmail"] = "google", ["google-drive"] = "google", ["outlook"] = "microsoft", ["onedrive"] = "microsoft", ["teams"] = "microsoft"
    };
    private static readonly Dictionary<string, (string[] Read, string[] Write)> Scopes = new()
    {
        ["gmail"] = (["https://www.googleapis.com/auth/gmail.readonly"], ["https://www.googleapis.com/auth/gmail.readonly", "https://www.googleapis.com/auth/gmail.compose"]),
        ["google-drive"] = (["https://www.googleapis.com/auth/drive.readonly"], ["https://www.googleapis.com/auth/drive"]),
        ["outlook"] = (["Mail.Read"], ["Mail.ReadWrite", "Mail.Send"]),
        ["onedrive"] = (["Files.Read"], ["Files.ReadWrite"]),
        ["teams"] = (["Chat.Read", "Team.ReadBasic.All", "Channel.ReadBasic.All", "ChannelMessage.Read.All"], ["Chat.Read", "Team.ReadBasic.All", "Channel.ReadBasic.All", "ChannelMessage.Read.All", "ChatMessage.Send", "ChannelMessage.Send"])
    };
    public static bool IsMutation(string operation) => operation is "mail.draft" or "mail.send" or "drive.upload" or "teams.send";
    public static string Provider(string value) => value is "google" or "microsoft" ? value : throw new ArgumentException("Choose Google or Microsoft.");
    public static ConnectionAccess[] ParseAccess(string provider, JsonArray? values)
    {
        if (values is null || values.Count is < 1 or > 3) throw new ArgumentException("Choose at least one service to connect.");
        var result = values.Select(x => x as JsonObject ?? throw new ArgumentException("Invalid service access.")).Select(x => new ConnectionAccess(x.ReadText("service"), x.ReadText("access"))).ToArray();
        if (result.Select(x => x.Service).Distinct().Count() != result.Length || result.Any(x => !Providers.TryGetValue(x.Service, out var owner) || owner != provider || x.Access is not ("read" or "read-write"))) throw new ArgumentException("Choose distinct services belonging to this provider, with read or read-write access.");
        return result;
    }
    public static string[] RequestedScopes(string provider, ConnectionAccess[] services) => (provider == "google" ? new[] { "openid", "email", "profile" } : ["openid", "profile", "offline_access", "User.Read"]).Concat(services.SelectMany(x => x.Access == "read-write" ? Scopes[x.Service].Write : Scopes[x.Service].Read)).Distinct().ToArray();
    private static string Normalize(string scope) => scope.Replace("https://graph.microsoft.com/", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
    public static ConnectionAccess[] GrantedAccess(ConnectionAccess[] requested, string[] granted)
    {
        var set = granted.Select(Normalize).ToHashSet();
        bool Has(string[] scopes) => scopes.All(x => set.Contains(Normalize(x)));
        return requested.Select(x =>
        {
            var scopes = Scopes[x.Service];
            if (x.Access == "read-write" && Has(scopes.Write)) return x;
            if (Has(scopes.Read) || x.Service == "google-drive" && Has(["https://www.googleapis.com/auth/drive"]) || x.Service == "outlook" && Has(["Mail.ReadWrite"]) || x.Service == "onedrive" && Has(["Files.ReadWrite"])) return x with { Access = "read" };
            return null;
        }).OfType<ConnectionAccess>().ToArray();
    }
    public static void AssertOperation(string service, string operation)
    {
        if (!Providers.ContainsKey(service)) throw new ArgumentException("Unknown connected service.");
        var allowed = service switch
        {
            "gmail" or "outlook" => new[] { "mail.search", "mail.read", "mail.attachment", "mail.draft", "mail.send" },
            "google-drive" or "onedrive" => ["drive.search", "drive.read", "drive.upload"],
            "teams" => ["teams.chats", "teams.teams", "teams.channels", "teams.messages", "teams.send"],
            _ => []
        };
        if (!allowed.Contains(operation)) throw new ArgumentException("This operation does not belong to the selected service.");
    }
}
