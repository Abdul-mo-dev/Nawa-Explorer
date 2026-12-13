using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Nawa.Remote;

namespace Nawa.Remote.Tests;

public sealed class RemoteIsolationTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nawa-remote-test-" + Guid.NewGuid().ToString("N"));
    private ServerOptions Options => new() { DataDirectory = directory, PublicOrigin = "http://localhost:7443" };
    public Task InitializeAsync() { Directory.CreateDirectory(directory); return Task.CompletedTask; }
    public Task DisposeAsync() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); return Task.CompletedTask; }

    [Fact] public async Task SessionsRequireUnrevokedMatchingAccountAndPasswordResetRevokesAll()
    {
        var users = new RemoteUsers(Options);
        var a = await users.CreateAsync("alice", "private-password-a", false); var b = await users.CreateAsync("bob", "private-password-b", false);
        Assert.Null(await users.LoginAsync("alice", "wrong-password"));
        var login = Assert.IsType<RemoteLogin>(await users.LoginAsync("ALICE", "private-password-a"));
        var principal = RemoteUsers.Principal(login); Assert.Equal(a.Id, (await users.ValidateAsync(principal))?.Id);
        var forged = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, b.Id), new Claim("nawa-session", login.SessionId)]));
        Assert.Null(await users.ValidateAsync(forged));
        await users.ResetPasswordAsync(a.Id, "replacement-password"); Assert.Null(await users.ValidateAsync(principal));
        Assert.Null(await users.LoginAsync("alice", "private-password-a")); Assert.NotNull(await users.LoginAsync("alice", "replacement-password"));
    }
    [Fact] public async Task DisabledAccountAndLogoutImmediatelyInvalidateSessions()
    {
        var users = new RemoteUsers(Options); var a = await users.CreateAsync("alice", "private-password-a", false);
        var first = RemoteUsers.Principal((await users.LoginAsync("alice", "private-password-a"))!); await users.RevokeAsync(first); Assert.Null(await users.ValidateAsync(first));
        var second = RemoteUsers.Principal((await users.LoginAsync("alice", "private-password-a"))!); await users.SetEnabledAsync(a.Id, false, "admin"); Assert.Null(await users.ValidateAsync(second)); Assert.Null(await users.LoginAsync("alice", "private-password-a"));
    }
    [Fact] public void FileAndAgentBoundariesRejectOtherProfilesTraversalLinksAndShell()
    {
        var a = Path.Combine(directory, "a"); var b = Path.Combine(directory, "b"); Directory.CreateDirectory(b);
        var policy = new RemoteAccessPolicy(a, Path.Combine(directory, "artifacts"));
        Assert.Equal(Path.Combine(a, "report.txt"), policy.Resolve("report.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Resolve("../b/private.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => policy.PrepareOperation("models.save", new()));
        Assert.Throws<UnauthorizedAccessException>(() => policy.PrepareAgentTool("run_command", new() { ["command"] = "ignored" }, a));
        Assert.Throws<UnauthorizedAccessException>(() => policy.PrepareOperation("documents.open", new() { ["path"] = Path.Combine(b, "secret.docx") }));
        var nested = new JsonObject { ["attachments"] = new JsonArray(new JsonObject { ["path"] = "../b/secret.txt" }) };
        Assert.Throws<UnauthorizedAccessException>(() => policy.PrepareAgentInput(nested));
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(Path.Combine(a, "linked"), b); Assert.Throws<UnauthorizedAccessException>(() => policy.Resolve("linked/private.txt")); }
    }
    [Fact] public async Task ProfilesHaveIndependentConversationsFilesAndCredentialProtection()
    {
        var users = new RemoteUsers(Options); var a = await users.CreateAsync("alice", "private-password-a", false); var b = await users.CreateAsync("bob", "private-password-b", false);
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(directory, "keys")));
        await using var shared = new SharedModels(Options, protection); await using var profiles = new HostedProfiles(Options, protection, shared);
        using var la = await profiles.AcquireAsync(a); using var lb = await profiles.AcquireAsync(b); var pa = la.Profile; var pb = lb.Profile;
        var created = await pa.Application.InvokeAsync("conversations.create", new() { ["title"] = "Alice private" });
        var id = created!["id"]!.GetValue<string>();
        Assert.Null(await pb.Application.InvokeAsync("conversations.get", new() { ["id"] = id }));
        Assert.NotEqual(pa.Policy.Root, pb.Policy.Root);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => pb.Application.InvokeAsync("files.read", new() { ["path"] = Path.Combine(pa.Policy.Root, "anything") }));
        var secrets = new ServerSecretStore(Path.Combine(directory,"secrets"),protection,a.Id); await secrets.SetAsync("model","credential-value");
        Assert.DoesNotContain("credential-value",await File.ReadAllTextAsync(Path.Combine(directory,"secrets","remote-credentials.json")));
        var wrongOwner = new ServerSecretStore(Path.Combine(directory,"secrets"),protection,b.Id); await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => wrongOwner.GetAsync("model"));
    }
    [Fact] public async Task DisablingAnAccountStopsExistingProfileAccessWithoutDisposingLiveLeases()
    {
        var users = new RemoteUsers(Options); var user = await users.CreateAsync("alice", "private-password-a", false);
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(directory, "keys")));
        await using var shared = new SharedModels(Options, protection); await using var profiles = new HostedProfiles(Options, protection, shared);
        using var first = await profiles.AcquireAsync(user); using var second = await profiles.AcquireAsync(user);
        Assert.Same(first.Profile, second.Profile);
        await profiles.SetAvailabilityAsync(user.Id, false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => first.Profile.Application.InvokeAsync("files.list", new() { ["path"] = first.Profile.Policy.Root }));
        Assert.False(first.Profile.Policy.AllowsAgentTool("write_file"));
        // Maintenance/recovery can still read managed document state while the UI lease remains alive.
        await first.Profile.CheckpointAsync();
        await profiles.SetAvailabilityAsync(user.Id, true);
        Assert.NotNull(await second.Profile.Application.InvokeAsync("files.list", new() { ["path"] = second.Profile.Policy.Root }));
    }
    [Fact] public void RecipientDataAndSvgPathsDoNotBypassRealFilesystemArgumentChecks()
    {
        var policy = new RemoteAccessPolicy(Path.Combine(directory, "files"), Path.Combine(directory, "artifacts"));
        var record = new JsonObject { ["path"] = "A customer supplied address, not a filesystem parameter", ["file"] = "../another-account/private.txt" };
        var request = policy.PrepareAgentTool("export_mail_merge", new() { ["documentId"] = "doc", ["path"] = "letters.docx", ["records"] = new JsonArray(record) }, policy.Root);
        Assert.Equal(Path.Combine(policy.Root, "letters.docx"), request["path"]!.ToString()); Assert.Equal("../another-account/private.txt", request["records"]![0]!["file"]!.ToString());
        Assert.Throws<UnauthorizedAccessException>(() => policy.PrepareAgentTool("export_mail_merge", new() { ["path"] = "../outside.docx", ["records"] = new JsonArray() }, policy.Root));
        var motion = policy.PrepareOperation("documents.execute", new() { ["operation"] = "set_shape_animation", ["args"] = new JsonObject { ["type"] = "motion", ["path"] = "M 0 0 L .2 .3 E" } }); Assert.Equal("M 0 0 L .2 .3 E", motion["args"]!["path"]!.ToString());
        Assert.Throws<UnauthorizedAccessException>(() => policy.PrepareOperation("documents.execute", new() { ["operation"] = "insert_image", ["args"] = new JsonObject { ["path"] = "../outside.png" } }));
    }
}
