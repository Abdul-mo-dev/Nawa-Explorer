using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Core.Models;
using Nawa.Core.Storage;
using Nawa.Documents;

namespace Nawa.Remote;

public sealed class ServerSecretStore(string directory, IDataProtectionProvider provider, string owner) : ISecretStore
{
    private readonly AtomicJsonStore store = new(Path.Combine(directory, "remote-credentials.json"));
    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        var saved = (await store.ReadAsync(ct))[key]?.GetValue<string>();
        return saved is null ? null : provider.CreateProtector("Nawa.Remote.Secrets.v1", owner, key).Unprotect(saved);
    }
    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        var protectedValue = provider.CreateProtector("Nawa.Remote.Secrets.v1", owner, key).Protect(value);
        await store.UpdateAsync(data => { data[key] = protectedValue; return data; }, ct);
    }
    public async Task RemoveAsync(string key, CancellationToken ct = default) => _ = await store.UpdateAsync(data => { data.Remove(key); return data; }, ct);
}

public sealed class SharedModels : IAsyncDisposable
{
    private readonly ModelService models;
    public SharedModels(ServerOptions options, IDataProtectionProvider protection)
    {
        var directory = Path.Combine(options.DataDirectory, "shared-models"); Directory.CreateDirectory(directory);
        var environment = new NawaEnvironment(directory, AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
        models = new(environment, new ServerSecretStore(directory, protection, "server-models"), new NawaEventBus());
    }
    public Task<JsonArray> ListAsync(CancellationToken ct = default) => models.ListAsync(ct);
    public Task<JsonObject> SaveAsync(JsonObject args, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(args.Text("localExecutable")) || args["localArguments"] is JsonArray { Count: > 0 }) throw new ArgumentException("Run local model servers separately; configure their HTTP endpoint here.");
        return models.SaveAsync(args, ct);
    }
    public Task DeleteAsync(string id, CancellationToken ct = default) => models.DeleteAsync(id, ct);
    public Task<JsonObject> TestAsync(string id, CancellationToken ct = default) => models.TestAsync(new JsonObject { ["id"] = id }, ct);
    public async Task SynchronizeAsync(NawaApplication application, CancellationToken ct = default)
    {
        var available = await models.ReadAsync(ct); var existing = await application.Agents.Models.ReadAsync(ct);
        foreach (var previous in existing.Where(x => available.All(y => y.Id != x.Id))) await application.Agents.Models.DeleteAsync(previous.Id, ct);
        foreach (var model in available)
        {
            var data = (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(model, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase })!;
            data["apiKey"] = await models.ApiKeyAsync(model.Id, ct); data["clearApiKey"] = string.IsNullOrEmpty(data.Text("apiKey"));
            await application.Agents.Models.SaveAsync(data, ct);
        }
    }
    public ValueTask DisposeAsync() => models.DisposeAsync();
}

public sealed class HostedProfile : IAsyncDisposable
{
    private readonly FileStream profileLock;
    public NawaApplication Application { get; }
    public RemoteAccessPolicy Policy { get; }
    private long lastUsedTicks = DateTimeOffset.UtcNow.UtcTicks;
    internal int ActiveLeases;
    public DateTimeOffset LastUsed => new(Interlocked.Read(ref lastUsedTicks), TimeSpan.Zero);
    public SemaphoreSlim ModelSync { get; } = new(1, 1);
    public DateTimeOffset LastModelSync { get; set; } = DateTimeOffset.MinValue;
    public HostedProfile(NawaApplication application, RemoteAccessPolicy policy, FileStream profileLock) { Application = application; Policy = policy; this.profileLock = profileLock; }
    public void Touch() => Interlocked.Exchange(ref lastUsedTicks, DateTimeOffset.UtcNow.UtcTicks);
    public async Task CheckpointAsync(CancellationToken ct = default)
    {
        var documents = await Application.Documents.InvokeAsync("documents.list", new(), ct) as JsonArray ?? [];
        foreach (var item in documents.OfType<JsonObject>().Where(x => x.Flag("dirty") && x.Flag("canSave")))
            await Application.Documents.InvokeAsync("documents.recovery.checkpoint", new JsonObject { ["id"] = item["id"]!.DeepClone(), ["expectedRevision"] = item["revision"]!.DeepClone() }, ct);
    }
    public async ValueTask DisposeAsync()
    {
        try { await CheckpointAsync(); } finally { try { await Application.DisposeAsync(); } finally { profileLock.Dispose(); ModelSync.Dispose(); } }
    }
}

public sealed class HostedProfileLease : IDisposable
{
    private HostedProfile? active;
    private readonly bool userActivity;
    public HostedProfile Profile { get; }
    internal HostedProfileLease(HostedProfile profile, bool userActivity = true)
    {
        Profile = active = profile; this.userActivity = userActivity;
        Interlocked.Increment(ref profile.ActiveLeases); if (userActivity) profile.Touch();
    }
    public void Dispose()
    {
        var profile = Interlocked.Exchange(ref active, null); if (profile is null) return;
        if (userActivity) profile.Touch(); Interlocked.Decrement(ref profile.ActiveLeases);
    }
}

public sealed class HostedProfiles(ServerOptions options, IDataProtectionProvider protection, SharedModels shared) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<HostedProfile>>> profiles = new();
    private readonly SemaphoreSlim admission = new(1, 1);
    private bool disposed;
    public async Task<HostedProfileLease> AcquireAsync(RemoteUser user, CancellationToken ct = default)
    {
        if (!user.Enabled || !Guid.TryParseExact(user.Id, "N", out _)) throw new UnauthorizedAccessException("Invalid or disabled account identity.");
        HostedProfileLease lease;
        await admission.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!profiles.TryGetValue(user.Id, out var entry))
            {
                if (profiles.Count >= options.MaximumActiveUsers) throw new InvalidOperationException("The service has reached its active workspace limit. Try again later.");
                entry = new(() => OpenAsync(user.Id)); profiles[user.Id] = entry;
            }
            HostedProfile profile;
            try { profile = await entry.Value.WaitAsync(ct); }
            catch { if (entry.IsValueCreated && entry.Value.IsFaulted) profiles.TryRemove(new KeyValuePair<string, Lazy<Task<HostedProfile>>>(user.Id, entry)); throw; }
            lease = new(profile);
        }
        finally { admission.Release(); }
        try
        {
            var profile = lease.Profile;
            await profile.ModelSync.WaitAsync(ct);
            try
            {
                if (DateTimeOffset.UtcNow - profile.LastModelSync > TimeSpan.FromMinutes(1)) { await shared.SynchronizeAsync(profile.Application, ct); profile.LastModelSync = DateTimeOffset.UtcNow; }
            }
            finally { profile.ModelSync.Release(); }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
    private async Task<HostedProfile> OpenAsync(string id)
    {
        var directory = Path.Combine(options.DataDirectory, "profiles", id); Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var profileLock = new FileStream(Path.Combine(directory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var files = Path.Combine(directory, "files"); var artifacts = Path.Combine(directory, "artifacts");
            var policy = new RemoteAccessPolicy(files, artifacts);
            var environment = new NawaEnvironment(directory, AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            var application = await NawaApplication.CreateAsync(environment, new RemoteNativeHost(), new ServerSecretStore(directory, protection, id),
                context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync, Path.Combine(directory, "recovery")), accessPolicy: policy);
            await application.InvokeAsync("workspaces.add", new JsonObject { ["path"] = files });
            await application.InvokeAsync("settings.update", new JsonObject { ["patch"] = new JsonObject { ["defaultSaveDirectory"] = files } });
            return new(application, policy, profileLock);
        }
        catch { profileLock.Dispose(); throw; }
    }
    public async Task SetAvailabilityAsync(string id, bool enabled, CancellationToken ct = default)
    {
        HostedProfileLease? lease = null;
        await admission.WaitAsync(ct);
        try
        {
            if (!disposed && profiles.TryGetValue(id, out var entry) && entry.IsValueCreated)
                lease = new(await entry.Value.WaitAsync(ct), userActivity: false);
        }
        finally { admission.Release(); }
        if (lease is null) return;
        using (lease)
        {
            var profile = lease.Profile; profile.Policy.SetSuspended(!enabled);
            if (enabled) return;
            var runs = await profile.Application.Agents.InvokeAsync("chat.status", new(), ct) as JsonArray ?? [];
            foreach (var run in runs.OfType<JsonObject>().Where(r => r.Text("status") is "running" or "awaiting-approval" or "saving"))
                await profile.Application.Agents.InvokeAsync("chat.cancel", new() { ["runId"] = run["id"]?.DeepClone() ?? run["runId"]?.DeepClone() }, ct);
            var jobs = await profile.Application.Knowledge.InvokeAsync("knowledge.jobs", new(), ct) as JsonArray ?? [];
            foreach (var job in jobs.OfType<JsonObject>())
                await profile.Application.Knowledge.InvokeAsync("knowledge.cancel", new() { ["jobId"] = job["id"]?.DeepClone() ?? job["jobId"]?.DeepClone() }, ct);
            await profile.CheckpointAsync(ct);
        }
    }
    public async Task MaintainAsync(ILogger logger, CancellationToken ct)
    {
        foreach (var (id, value) in profiles.ToArray())
        {
            HostedProfileLease? lease = null;
            await admission.WaitAsync(ct);
            try
            {
                if (!disposed && profiles.TryGetValue(id, out var current) && ReferenceEquals(value, current) && value.IsValueCreated && value.Value.IsCompletedSuccessfully)
                    lease = new(value.Value.Result, userActivity: false);
            }
            finally { admission.Release(); }
            if (lease is null) continue;
            var profile = lease.Profile; var idleBeforeMaintenance = profile.LastUsed;
            try
            {
                await profile.CheckpointAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException) { logger.LogWarning("Workspace recovery failed for account {AccountId}: {ErrorType}", id, error.GetType().Name); }
            finally { lease.Dispose(); }
            // Maintenance leases deliberately do not count as user activity. An HTTP request or
            // live UI circuit pins the profile until its own lease is disposed.
            if (DateTimeOffset.UtcNow - idleBeforeMaintenance <= TimeSpan.FromMinutes(30)) continue;
            await admission.WaitAsync(ct);
            try
            {
                if (profile.ActiveLeases != 0 || profile.LastUsed > idleBeforeMaintenance || !profiles.TryGetValue(id, out var current) || !ReferenceEquals(current, value)) continue;
                var runs = await profile.Application.Agents.InvokeAsync("chat.status", new(), ct) as JsonArray ?? [];
                if (runs.OfType<JsonObject>().Any(x => x.Text("status") is "running" or "awaiting-approval" or "saving")) continue;
                if (profiles.TryRemove(new KeyValuePair<string, Lazy<Task<HostedProfile>>>(id, value))) await profile.DisposeAsync();
            }
            catch (Exception error) when (error is not OperationCanceledException) { logger.LogWarning("Workspace cleanup failed for account {AccountId}: {ErrorType}", id, error.GetType().Name); }
            finally { admission.Release(); }
        }
    }
    public async ValueTask DisposeAsync()
    {
        await admission.WaitAsync();
        try
        {
            if (disposed) return; disposed = true;
            foreach (var value in profiles.Values) if (value.IsValueCreated) { try { await (await value.Value).DisposeAsync(); } catch { /* Host shutdown must release every profile. */ } }
            profiles.Clear();
        }
        finally { admission.Release(); }
    }
    private sealed class RemoteNativeHost : INativeHost
    {
        public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default) => throw new NotSupportedException("Use browser upload/download controls for this remote workspace. Desktop system dialogs are unavailable here.");
    }
}

public sealed class ProfileMaintenance(HostedProfiles profiles, ILogger<ProfileMaintenance> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken)) await profiles.MaintainAsync(logger, stoppingToken);
    }
}

public sealed class RemoteSession(AuthenticationStateProvider authentication, RemoteUsers users, HostedProfiles profiles)
{
    public async Task<RemoteUser> UserAsync(CancellationToken ct = default) => await users.ValidateAsync((await authentication.GetAuthenticationStateAsync()).User, ct) ?? throw new UnauthorizedAccessException("Your session has expired. Sign in again.");
    public async Task<RemoteUser> AdministratorAsync(CancellationToken ct = default)
    {
        var user = await UserAsync(ct); return user.Administrator ? user : throw new UnauthorizedAccessException("Administrator access is required.");
    }
    public async Task<HostedProfileLease> AcquireProfileAsync(CancellationToken ct = default) => await profiles.AcquireAsync(await UserAsync(ct), ct);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject? args = null, CancellationToken ct = default)
    {
        using var lease = await AcquireProfileAsync(ct); return await lease.Profile.Application.InvokeAsync(method, args, ct);
    }
}
