using System.Text.Json.Nodes;
using Nawa.Core.Agents;
using Nawa.Core.Analytics;
using Nawa.Core.Contracts;
using Nawa.Core.Guide;
using Nawa.Core.Knowledge;
using Nawa.Core.Media;
using Nawa.Core.Models;
using Nawa.Core.Skills;
using Nawa.Core.Storage;
using Nawa.Core.Workspace;

namespace Nawa.Core;

/// <summary>Services supplied to an independent document module without a reverse project reference.</summary>
public sealed record NawaModuleContext(
    NawaEnvironment Environment,
    INativeHost NativeHost,
    ISecretStore Secrets,
    NawaEventBus Events,
    SettingsService Settings,
    WorkspaceService Workspace,
    IConversationStore Conversations,
    Func<string,JsonObject,CancellationToken,Task<JsonNode?>> InvokeAsync);

/// <summary>
/// Platform-neutral application composition. The executable performs its release-license check
/// before creating this object and supplies its own native UI and protected credential store.
/// No browser server, script runtime, document subprocess or repository layout is required.
/// </summary>
public sealed class NawaApplication : INawaApi, IAsyncDisposable
{
    private NawaApi? api;
    private int disposalStarted;
    public NawaEnvironment Environment { get; }
    public NawaEventBus Events { get; } = new();
    public INawaApi Api => api ?? throw new InvalidOperationException("The application is still being initialized.");
    public ConversationStore Conversations { get; }
    public SettingsService Settings { get; }
    public WorkspaceService Workspace { get; }
    public AgentModule Agents { get; }
    public KnowledgeService Knowledge { get; }
    public AnalyticsService Analytics { get; }
    public SkillsService Skills { get; }
    public MediaService Media { get; }
    public GuideService Guide { get; }
    public LegacyMigrationService Migration { get; }
    public ChatDraftStore Drafts { get; }
    public LocalModelsService LocalModels { get; }
    public INawaModule Documents { get; private set; } = null!;

    private NawaApplication(NawaEnvironment environment,INativeHost native,ISecretStore secrets,INawaAccessPolicy? accessPolicy)
    {
        Environment = environment;
        Conversations = new(environment); Settings = new(environment,Events); Workspace = new(environment,Events);
        Agents = new(environment,secrets,Conversations,Events,accessPolicy); Knowledge = new(environment,Workspace,Settings,Events,secrets);
        Drafts = new(environment); LocalModels = new(environment, Agents.Models, Settings, Events);
        Analytics = new(environment,Events);
        Skills = new(environment); Media = new(Agents,Settings); Guide = new(environment); Migration = new(environment,Settings,Events);
        Agents.HostInvoke = InvokeModuleAsync; Knowledge.HostInvoke = InvokeModuleAsync;
    }

    public static async Task<NawaApplication> CreateAsync(
        NawaEnvironment environment,
        INativeHost native,
        ISecretStore secrets,
        Func<NawaModuleContext,INawaModule> documentFactory,
        CancellationToken ct = default,
        INawaAccessPolicy? accessPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(environment); ArgumentNullException.ThrowIfNull(native);
        ArgumentNullException.ThrowIfNull(secrets); ArgumentNullException.ThrowIfNull(documentFactory);
        ct.ThrowIfCancellationRequested();
        foreach (var path in new[] { environment.DataDirectory,environment.ApplicationDirectory,environment.AssetsDirectory })
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Application and profile directories must be absolute paths.",nameof(environment));
        Directory.CreateDirectory(environment.DataDirectory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(environment.DataDirectory,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var application = new NawaApplication(environment,native,secrets,accessPolicy);
        try
        {
            var context = new NawaModuleContext(environment,native,secrets,application.Events,application.Settings,application.Workspace,application.Conversations,application.InvokeModuleAsync);
            application.Documents = documentFactory(context) ?? throw new InvalidOperationException("The document module factory returned no document module.");
            if (!application.Documents.CanHandle("documents.extract")) throw new InvalidOperationException("The document module must provide document extraction.");
            application.api = new NawaApi([application.Settings,application.Workspace,application.Documents,application.Knowledge,application.Analytics,application.Guide,application.Agents,application.Skills,application.Media,application.Migration,application.Drafts,application.LocalModels],application.Conversations,native,application.Events,environment,accessPolicy);
            // Surface an unreadable or corrupt profile before opening UI, rather than resetting it.
            await application.Settings.InvokeAsync("settings.get",new JsonObject(),ct);
            if (native.IsDesktop) application.LocalModels.BeginAutomaticStartup();
            return application;
        }
        catch
        {
            try { await application.DisposeAsync(); } catch { /* Preserve the initialization error. */ }
            throw;
        }
    }

    public event Action<NawaEvent>? Event { add => Events.Published += value; remove => Events.Published -= value; }
    public Task<JsonNode?> InvokeAsync(string method,JsonObject? args = null,CancellationToken ct = default) => Api.InvokeAsync(method,args,ct);
    private Task<JsonNode?> InvokeModuleAsync(string method,JsonObject args,CancellationToken ct) => InvokeAsync(method,args,ct);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposalStarted,1) != 0) return;
        api?.BeginShutdown(); var failures = new List<Exception>();
        // Stop jobs before releasing document sessions that may still be in use by those jobs.
        await Finish(LocalModels.DisposeAsync); await Finish(Agents.DisposeAsync); await Finish(Knowledge.DisposeAsync); await Finish(Analytics.DisposeAsync);
        if (Documents is IAsyncDisposable asyncDocuments) await Finish(asyncDocuments.DisposeAsync);
        else if (Documents is IDisposable documents) { try { documents.Dispose(); } catch (Exception ex) { failures.Add(ex); } }
        try { Media.Dispose(); } catch (Exception ex) { failures.Add(ex); }
        if (failures.Count > 0) throw new AggregateException("One or more application services could not close cleanly.",failures);
        async Task Finish(Func<ValueTask> dispose) { try { await dispose(); } catch (Exception ex) { failures.Add(ex); } }
    }
}
