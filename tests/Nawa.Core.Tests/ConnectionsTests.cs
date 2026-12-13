using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Connections;
using Nawa.Core.Contracts;

namespace Nawa.Tests;

public sealed class ConnectionsTests
{
    [Fact]
    public void PartialConsentNeverPromotesReadAccessToWrite()
    {
        var result = ConnectionCatalog.GrantedAccess([new("gmail","read-write"),new("google-drive","read-write")],["https://www.googleapis.com/auth/gmail.readonly","https://www.googleapis.com/auth/drive.readonly"]);
        Assert.Equal(2,result.Length); Assert.All(result,x => Assert.Equal("read",x.Access));
        Assert.Empty(ConnectionCatalog.GrantedAccess([new("outlook","read-write")],["Mail.Send"]));
        Assert.Equal("read",Assert.Single(ConnectionCatalog.GrantedAccess([new("outlook","read-write")],["Mail.ReadWrite"])).Access);
        Assert.Equal("read-write",Assert.Single(ConnectionCatalog.GrantedAccess([new("outlook","read-write")],["Mail.ReadWrite","Mail.Send"])).Access);
    }
    [Fact]
    public void ServicesAndOperationsMustBelongToTheSelectedProvider()
    {
        Assert.Throws<ArgumentException>(() => ConnectionCatalog.ParseAccess("google",new JsonArray(new JsonObject { ["service"] = "outlook",["access"] = "read" })));
        Assert.Throws<ArgumentException>(() => ConnectionCatalog.AssertOperation("gmail","drive.upload"));
        Assert.Throws<ArgumentException>(() => ConnectionCatalog.AssertOperation("teams","arbitrary.url"));
    }
    [Fact]
    public async Task OAuthUsesPkceRejectsWrongStateAndKeepsTokensOutOfMetadata()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus(); var secrets = new AgentTestSecrets(); var transport = new OAuthFixtureHandler();
        await using var connections = new ConnectionsService(scope.Environment,secrets,events,transport);
        await connections.ConfigureAsync(new JsonObject { ["provider"] = "google",["clientId"] = "fixture.apps.googleusercontent.com",["clientSecret"] = "fixture-client-secret" });
        var completed = AgentsTests.WaitFor(events,"connections.changed",x => x["status"]?.GetValue<string>() == "connected");
        var started = await connections.BeginConnectAsync(new JsonObject { ["provider"] = "google",["services"] = new JsonArray(new JsonObject { ["service"] = "gmail",["access"] = "read-write" }) });
        var authorization = new Uri(started["authorizationUrl"]!.GetValue<string>()); var values = ParseQuery(authorization.Query);
        Assert.Equal("S256",values["code_challenge_method"]); Assert.Contains("gmail.compose",values["scope"]);
        using var browser = new HttpClient();
        using var wrongState = await browser.GetAsync(values["redirect_uri"] + "?code=fixture&state=wrong"); Assert.Equal(HttpStatusCode.BadRequest,wrongState.StatusCode);
        using var response = await browser.GetAsync(values["redirect_uri"] + "?code=fixture&state=" + Uri.EscapeDataString(values["state"])); Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        await completed;
        var verifier = transport.TokenFields!["code_verifier"];
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+','-').Replace('/','_'); Assert.Equal(values["code_challenge"],challenge);
        var account = Assert.Single(await connections.AccountsAsync()); Assert.Equal("person@example.com",account.Email); Assert.Equal("read",Assert.Single(account.Services).Access);
        var metadata = await File.ReadAllTextAsync(Path.Combine(scope.Directory,"services","connected-accounts.json")); Assert.DoesNotContain("fixture-access-token",metadata); Assert.DoesNotContain("fixture-refresh-token",metadata);
        Assert.DoesNotContain("fixture-client-secret",(await connections.ProvidersAsync()).ToJsonString());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => connections.ExecuteAsync(account.Id,"gmail","mail.send",new JsonObject(),true));
    }
    [Fact]
    public async Task RefreshScopeReductionPreventsMutationBeforeTheProviderCall()
    {
        using var scope = new AgentTestScope(); var events = new NawaEventBus(); var transport = new OAuthFixtureHandler { ReduceScopesOnRefresh = true };
        await using var connections = new ConnectionsService(scope.Environment,new AgentTestSecrets(),events,transport);
        await connections.ConfigureAsync(new JsonObject { ["provider"] = "google",["clientId"] = "fixture.apps.googleusercontent.com" });
        var completed = AgentsTests.WaitFor(events,"connections.changed",x => x["status"]?.GetValue<string>() == "connected");
        var started = await connections.BeginConnectAsync(new JsonObject { ["provider"] = "google",["services"] = new JsonArray(new JsonObject { ["service"] = "gmail",["access"] = "read-write" }) });
        var values = ParseQuery(new Uri(started["authorizationUrl"]!.GetValue<string>()).Query);
        using var browser = new HttpClient(); using var callback = await browser.GetAsync(values["redirect_uri"] + "?code=fixture&state=" + Uri.EscapeDataString(values["state"])); await completed;
        var account = Assert.Single(await connections.AccountsAsync()); Assert.Equal("read-write",Assert.Single(account.Services).Access);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => connections.ExecuteAsync(account.Id,"gmail","mail.send",new JsonObject(),true));
        Assert.Equal("refresh_token",transport.TokenFields!["grant_type"]);
        Assert.Equal("read",Assert.Single(Assert.Single(await connections.AccountsAsync()).Services).Access);
    }
    [Fact]
    public async Task MicrosoftConfigurationRejectsArbitraryTenantPathsAndSecrets()
    {
        using var scope = new AgentTestScope(); await using var connections = new ConnectionsService(scope.Environment,new AgentTestSecrets(),new NawaEventBus(),new OAuthFixtureHandler());
        await Assert.ThrowsAsync<ArgumentException>(() => connections.ConfigureAsync(new JsonObject { ["provider"] = "microsoft",["clientId"] = Guid.NewGuid().ToString(),["tenant"] = "../malicious" }));
        await Assert.ThrowsAsync<ArgumentException>(() => connections.ConfigureAsync(new JsonObject { ["provider"] = "microsoft",["clientId"] = Guid.NewGuid().ToString(),["tenant"] = "common",["clientSecret"] = "should-not-be-used-by-public-client" }));
    }
    internal static Dictionary<string,string> ParseQuery(string query) => query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=',2)).ToDictionary(x => Uri.UnescapeDataString(x[0]),x => Uri.UnescapeDataString((x.Length > 1 ? x[1] : "").Replace('+',' ')));
    private sealed class OAuthFixtureHandler : HttpMessageHandler
    {
        public Dictionary<string,string>? TokenFields { get; private set; }
        public bool ReduceScopesOnRefresh { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            string result;
            if(request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                TokenFields = ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                result = """{"access_token":"fixture-access-token","refresh_token":"fixture-refresh-token","expires_in":3600,"scope":"openid email profile https://www.googleapis.com/auth/gmail.readonly"}""";
                if (ReduceScopesOnRefresh && TokenFields["grant_type"] == "authorization_code") result = """{"access_token":"fixture-access-token","refresh_token":"fixture-refresh-token","expires_in":60,"scope":"openid email profile https://www.googleapis.com/auth/gmail.readonly https://www.googleapis.com/auth/gmail.compose"}""";
            }
            else if(request.RequestUri.Host == "openidconnect.googleapis.com")
            {
                Assert.Equal("fixture-access-token",request.Headers.Authorization!.Parameter);
                result = """{"sub":"fixture-subject","email":"person@example.com","name":"Fixture user"}""";
            }
            else throw new InvalidOperationException("Unexpected outgoing request: " + request.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result,Encoding.UTF8,"application/json") };
        }
    }
}
