using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nawa.Remote;

namespace Nawa.Remote.Tests;

public sealed class RemoteHttpTests
{
    [Fact] public async Task LoginRequiresCsrfAndOriginThenRevocationBlocksDownloads()
    {
        var directory=Path.Combine(Path.GetTempPath(),"nawa-http-"+Guid.NewGuid().ToString("N"));
        var options=new ServerOptions { DataDirectory=directory,PublicOrigin="http://localhost:7443" };
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName="Development",ApplicationName=typeof(Nawa.Remote.Program).Assembly.GetName().Name }); builder.WebHost.UseTestServer();
        Nawa.Remote.Program.Configure(builder,options); await using var app=builder.Build(); Nawa.Remote.Program.ConfigurePipeline(app,options); await app.StartAsync();
        try
        {
            var users=app.Services.GetRequiredService<RemoteUsers>(); var user=await users.CreateAsync("alice","private-password-a",false);
            using var client=app.GetTestClient(); client.BaseAddress=new Uri(options.PublicOrigin);
            using var denied=await client.PostAsync("/login",new FormUrlEncodedContent(new Dictionary<string,string>{{"name","alice"},{"password","private-password-a"}})); Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
            using var loginPage=await client.GetAsync("/login"); Assert.Equal("text/html",loginPage.Content.Headers.ContentType?.MediaType);
            var html=await loginPage.Content.ReadAsStringAsync(); var match=Regex.Match(html,"name=\"(__RequestVerificationToken)\" value=\"([^\"]+)\""); Assert.True(match.Success);
            var csrfCookie=loginPage.Headers.GetValues("Set-Cookie").Single(x=>x.Contains("Antiforgery")).Split(';')[0];
            var form=new Dictionary<string,string>{{"name","alice"},{"password","private-password-a"},{match.Groups[1].Value,WebUtility.HtmlDecode(match.Groups[2].Value)}};
            using var foreign=new HttpRequestMessage(HttpMethod.Post,"/login") { Content=new FormUrlEncodedContent(form) }; foreign.Headers.Add("Cookie",csrfCookie);foreign.Headers.Add("Origin","https://untrusted.example");
            using var foreignResult=await client.SendAsync(foreign);Assert.Equal(HttpStatusCode.Forbidden,foreignResult.StatusCode);
            using var request=new HttpRequestMessage(HttpMethod.Post,"/login") { Content=new FormUrlEncodedContent(form) };request.Headers.Add("Cookie",csrfCookie);
            using var loggedIn=await client.SendAsync(request); Assert.Equal(HttpStatusCode.Redirect,loggedIn.StatusCode);
            var cookie=loggedIn.Headers.GetValues("Set-Cookie").Single(x=>x.StartsWith("Nawa.Remote.Session=")).Split(';')[0];
            using var lease=await app.Services.GetRequiredService<HostedProfiles>().AcquireAsync(user);var profile=lease.Profile;await File.WriteAllTextAsync(Path.Combine(profile.Policy.Root,"hello.txt"),"private file");
            client.DefaultRequestHeaders.Add("Cookie",cookie);using var download=await client.GetAsync("/download?path=hello.txt");Assert.Equal(HttpStatusCode.OK,download.StatusCode);Assert.Equal("private file",await download.Content.ReadAsStringAsync());
            await users.SetEnabledAsync(user.Id,false,"admin");using var revoked=await client.GetAsync("/download?path=hello.txt");Assert.Equal(HttpStatusCode.Redirect,revoked.StatusCode);
            using var badHost=new HttpRequestMessage(HttpMethod.Get,"/login");badHost.Headers.Host="wrong.example";using var rejected=await client.SendAsync(badHost);Assert.Equal(HttpStatusCode.BadRequest,rejected.StatusCode);
        }
        finally { await app.StopAsync(); }
    }
}
