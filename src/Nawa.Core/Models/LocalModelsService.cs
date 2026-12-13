using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Core.Models;

/// <summary>Desktop administration for local model profiles, binaries and verified downloads.</summary>
public sealed class LocalModelsService : INawaModule, IAsyncDisposable
{
    private readonly ServicePersistence storage;
    private readonly ModelService models;
    private readonly SettingsService settings;
    private readonly NawaEventBus events;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> states = new();
    private readonly ConcurrentDictionary<string, string> errors = new();
    private sealed record PendingStart(CancellationTokenSource Cancellation, TaskCompletionSource Completion);
    private readonly ConcurrentDictionary<string, PendingStart> starts = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly object lifecycleGate = new();
    private Task automaticStartup = Task.CompletedTask;
    private bool automaticStartupRequested;
    private readonly HttpClient health = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };
    public LocalModelDownloads Downloads { get; }
    private bool disposed;

    public LocalModelsService(NawaEnvironment environment, ModelService models, SettingsService settings, NawaEventBus events, HttpMessageHandler? downloadHandler = null)
    {
        storage = new(environment.DataDirectory); this.models = models; this.settings = settings; this.events = events;
        Downloads = new(environment, events, downloadHandler);
    }
    public bool CanHandle(string method) => method.StartsWith("localModels.", StringComparison.Ordinal);
    public async Task<JsonNode?> InvokeAsync(string method, JsonObject args, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return method switch
        {
            "localModels.inspect" => await InspectAsync(ct),
            "localModels.save" => await SaveAsync(args, ct),
            "localModels.delete" => await DeleteAsync(args.RequireText("id"), args["revision"]?.Deserialize<long>() ?? -1, ct),
            "localModels.start" => await StartAsync(args.RequireText("id"), ct),
            "localModels.stop" => await StopAsync(args.RequireText("id"), ct),
            "localModels.restart" => await RestartAsync(args.RequireText("id"), ct),
            "localModels.default" => await SetDefaultAsync(args.RequireText("id"), ct),
            "localModels.recommended" => RecommendedLocalModel.Describe(),
            "localModels.releases" => JsonValues.Node(await Downloads.ReleasesAsync(ct)),
            "localModels.installBinary" => JsonValues.Node(Downloads.InstallBinary(args["assetId"]?.Deserialize<long>() ?? 0)),
            "localModels.search" => JsonValues.Node(await Downloads.SearchAsync(args.RequireText("query", 160), ct)),
            "localModels.files" => JsonValues.Node(await Downloads.FilesAsync(args.RequireText("repository", 200), ct)),
            "localModels.download" => JsonValues.Node(Downloads.DownloadModel(args.RequireText("repository"), args.RequireText("revision"), args.RequireText("name"))),
            "localModels.cancelDownload" => CancelDownload(),
            "localModels.removeModel" => await RemoveModelAsync(args.RequireText("path"), ct),
            "localModels.removeBinary" => await RemoveBinaryAsync(args.RequireText("path"), ct),
            _ => throw new NotSupportedException(method)
        };
    }
    private Task<LocalModelsConfiguration> ReadAsync(CancellationToken ct) => storage.ReadAsync("local-models", () => new LocalModelsConfiguration(), ct);
    public async Task<JsonObject> InspectAsync(CancellationToken ct = default)
    {
        var configuration = await ReadAsync(ct); var profiles = new JsonArray();
        var nativeModels = await models.ListAsync(ct);
        foreach (var profile in configuration.Profiles)
        {
            var row = (JsonObject)JsonValues.Node(profile)!;
            var running = nativeModels.OfType<JsonObject>().Any(x => x.ReadText("id") == profile.Id && x.ReadFlag("running"));
            var state = states.GetValueOrDefault(profile.Id, running ? "running" : "stopped");
            if (!running && state == "running") state = "stopped";
            row["state"] = state; row["error"] = errors.GetValueOrDefault(profile.Id, ""); row["logs"] = models.Logs(profile.Id);
            row["baseUrl"] = $"http://127.0.0.1:{profile.Port}/v1";
            profiles.Add(row);
        }
        var preferences = await settings.InvokeAsync("settings.get", new(), ct);
        return new JsonObject
        {
            ["revision"] = configuration.Revision, ["profiles"] = profiles,
            ["models"] = JsonValues.Node(Downloads.InstalledModels()), ["binaries"] = JsonValues.Node(Downloads.InstalledBinaries()),
            ["directory"] = Downloads.DirectoryPath, ["download"] = JsonValues.Node(Downloads.Progress),
            ["recommended"] = RecommendedLocalModel.Describe(), ["defaultModelId"] = preferences?["defaultModelId"]?.DeepClone(),
            ["embeddingModelId"] = preferences?["embeddingModelId"]?.DeepClone()
        };
    }
    public static LocalModelProfile Validate(LocalModelProfile value)
    {
        if (value.Id.Length is < 1 or > 80 || value.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) throw new ArgumentException("Invalid local model identity.");
        if (string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 200) throw new ArgumentException("Enter a local model name.");
        if (value.Kind is not ("chat" or "embedding")) throw new ArgumentException("Choose chat or embedding.");
        if (!Path.IsPathFullyQualified(value.ModelPath) || !value.ModelPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose an absolute GGUF model path.");
        if (!Path.IsPathFullyQualified(value.ExecutablePath)) throw new ArgumentException("Choose an absolute llama-server executable path.");
        if (value.Port is < 1024 or > 65535 || value.ContextSize is < 512 or > 1048576 || value.Threads is < 0 or > 1024) throw new ArgumentException("Check the port, context size and thread count.");
        if (value.GpuLayers != "auto" && (!int.TryParse(value.GpuLayers, out var layers) || layers is < 0 or > 1000)) throw new ArgumentException("GPU layers must be auto or a number from 0 to 1000.");
        if (value.Pooling is not ("model" or "mean" or "cls" or "last")) throw new ArgumentException("Choose a supported embedding pooling mode.");
        if (value.Alias.Length > 200 || value.Alias.Any(char.IsControl)) throw new ArgumentException("Invalid model alias.");
        if (value.ExtraArguments.Length > 100 || value.ExtraArguments.Any(x => x.Length > 8192 || x.Contains('\0') || x.Contains('\n') || x.Contains('\r'))) throw new ArgumentException("Use at most 100 extra arguments, one per line.");
        var reserved = new HashSet<string>(["-m", "--model", "--host", "--port", "--alias", "-c", "--ctx-size", "-ngl", "--gpu-layers", "--n-gpu-layers", "-t", "--threads", "--embedding", "--embeddings", "--pooling", "-np", "--parallel"], StringComparer.Ordinal);
        if (value.ExtraArguments.Any(x => reserved.Contains(x.Split('=', 2)[0]))) throw new ArgumentException("Use the model fields to change managed launch options.");
        return value with { Name = value.Name.Trim(), Alias = string.IsNullOrWhiteSpace(value.Alias) ? value.Id : value.Alias.Trim(), ModelPath = Path.GetFullPath(value.ModelPath), ExecutablePath = Path.GetFullPath(value.ExecutablePath) };
    }
    public static string[] Arguments(LocalModelProfile profile)
    {
        profile = Validate(profile);
        var result = new List<string> { "--model", profile.ModelPath, "--host", "127.0.0.1", "--port", profile.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--ctx-size", profile.ContextSize.ToString(System.Globalization.CultureInfo.InvariantCulture), "--alias", profile.Alias, "--parallel", "1" };
        if (profile.GpuLayers != "auto") result.AddRange(["--n-gpu-layers", profile.GpuLayers]);
        if (profile.Threads > 0) result.AddRange(["--threads", profile.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (profile.Kind == "embedding") { result.Add("--embedding"); if (profile.Pooling != "model") result.AddRange(["--pooling", profile.Pooling]); }
        else result.Add("--jinja");
        result.AddRange(profile.ExtraArguments); return result.ToArray();
    }
    private async Task<JsonObject> SaveAsync(JsonObject args, CancellationToken ct)
    {
        var profile = Validate((args["profile"] as JsonObject ?? throw new ArgumentException("A local model profile is required.")).Deserialize<LocalModelProfile>(JsonValues.Options) ?? throw new ArgumentException("Invalid local profile."));
        var revision = args["revision"]?.Deserialize<long>() ?? -1;
        await gate.WaitAsync(ct);
        try
        {
            var config = await ReadAsync(ct);
            if (revision != config.Revision) throw new InvalidOperationException("Local model settings changed. Refresh before saving.");
            if (starts.ContainsKey(profile.Id) || states.GetValueOrDefault(profile.Id) is "starting" or "running" or "stopping" || (await models.ListAsync(ct)).OfType<JsonObject>().Any(x => x.ReadText("id") == profile.Id && x.ReadFlag("running"))) throw new InvalidOperationException("Stop this model before editing its launch settings.");
            if (config.Profiles.Any(x => x.Id != profile.Id && x.Port == profile.Port)) throw new ArgumentException("Another local profile already uses this port.");
            var previous = (await models.ReadAsync(ct)).FirstOrDefault(x => x.Id == profile.Id);
            if (previous is not null && config.Profiles.All(x => x.Id != profile.Id)) throw new InvalidOperationException("This ID belongs to a different model profile.");
            var native = new ModelProfile { Id = profile.Id, Name = profile.Name, Model = profile.Alias, BaseUrl = $"http://127.0.0.1:{profile.Port}/v1", Protocol = "openai", LocalExecutable = profile.ExecutablePath, LocalArguments = Arguments(profile), ContextWindow = profile.ContextSize, MaxOutputTokens = Math.Min(4096, profile.ContextSize / 2), Capabilities = profile.Kind == "embedding" ? ["embedding"] : ["chat", "tools"], EmbeddingModel = profile.Kind == "embedding" ? profile.Alias : "" };
            await models.SaveAsync((JsonObject)JsonValues.Node(native)!, ct);
            var updated = config.Profiles.Where(x => x.Id != profile.Id).Append(profile).ToList();
            try { await storage.WriteAsync("local-models", config with { Revision = config.Revision + 1, Profiles = updated }, ct); }
            catch
            {
                if (previous is null) await models.DeleteAsync(profile.Id, CancellationToken.None);
                else await models.SaveAsync((JsonObject)JsonValues.Node(previous)!, CancellationToken.None);
                throw;
            }
            var preferences = await settings.InvokeAsync("settings.get", new(), ct);
            var preference = profile.Kind == "embedding" ? "embeddingModelId" : "defaultModelId";
            if (string.IsNullOrWhiteSpace(preferences?[preference]?.GetValue<string>()))
                await settings.InvokeAsync("settings.update", new JsonObject { [preference] = profile.Id }, ct);
            Changed(profile.Id);
        }
        finally { gate.Release(); }
        return await InspectAsync(ct);
    }
    private async Task<JsonObject> DeleteAsync(string id, long revision, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var config = await ReadAsync(ct);
            if (config.Revision != revision) throw new InvalidOperationException("Local model settings changed. Refresh before deleting.");
            var profile = config.Profiles.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Local model not found.");
            await StopAsync(profile.Id, ct);
            var preferences = (await settings.InvokeAsync("settings.get", new(), ct))!.AsObject();
            var patch = new JsonObject();
            if (preferences.ReadText("defaultModelId") == id) patch["defaultModelId"] = "";
            if (preferences.ReadText("embeddingModelId") == id) patch["embeddingModelId"] = "";
            if (patch.Count > 0) await settings.InvokeAsync("settings.update", patch, ct);
            await storage.WriteAsync("local-models", config with { Revision = config.Revision + 1, Profiles = config.Profiles.Where(x => x.Id != id).ToList() }, ct);
            await models.DeleteAsync(id, ct); states.TryRemove(id, out _); errors.TryRemove(id, out _); Changed(id);
        }
        finally { gate.Release(); }
        return await InspectAsync(ct);
    }
    private async Task<JsonObject> StartAsync(string id, CancellationToken ct)
    {
        LocalModelProfile profile;
        CancellationTokenSource cancellation;
        PendingStart pending;
        await gate.WaitAsync(ct);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            var config = await ReadAsync(ct);
            profile = config.Profiles.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Local model not found.");
            if ((await models.ListAsync(ct)).OfType<JsonObject>().Any(x => x.ReadText("id") == id && x.ReadFlag("running")) && states.GetValueOrDefault(id) == "running") return await InspectAsync(ct);
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            pending = new PendingStart(cancellation, new(TaskCreationOptions.RunContinuationsAsynchronously));
            if (!starts.TryAdd(id, pending)) { cancellation.Dispose(); throw new InvalidOperationException("This model is already starting."); }
            states[id] = "starting"; errors.TryRemove(id, out _); Changed(id);
        }
        finally { gate.Release(); }
        try
        {
            var token = cancellation.Token;
            await ValidateGgufAsync(profile.ModelPath, true, token);
            if (!File.Exists(profile.ExecutablePath)) throw new FileNotFoundException("Install or select a llama-server binary first.", profile.ExecutablePath);
            var probe = new TcpListener(IPAddress.Loopback, profile.Port);
            try { probe.Start(); } catch (SocketException ex) { throw new IOException($"Port {profile.Port} is already in use. Select another port.", ex); } finally { probe.Stop(); }
            await models.StartAsync(id, token);
            var deadline = DateTimeOffset.UtcNow.AddMinutes(3);
            while (DateTimeOffset.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (!(await models.ListAsync(token)).OfType<JsonObject>().Any(x => x.ReadText("id") == id && x.ReadFlag("running"))) throw new InvalidOperationException("The model process exited before becoming ready. Inspect its logs.");
                try
                {
                    using var response = await health.GetAsync($"http://127.0.0.1:{profile.Port}/health", token);
                    if (response.IsSuccessStatusCode) { states[id] = "running"; Changed(id); return await InspectAsync(token); }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !token.IsCancellationRequested) { }
                await Task.Delay(350, token);
            }
            throw new TimeoutException("The local server did not become ready within three minutes. Inspect its logs and model/binary compatibility.");
        }
        catch (Exception ex)
        {
            await models.StopAsync(id); states[id] = ex is OperationCanceledException ? "stopped" : "failed";
            if (ex is not OperationCanceledException) errors[id] = JsonValues.Truncate(ex.Message, 1200);
            Changed(id); throw;
        }
        finally { starts.TryRemove(id, out _); pending.Completion.TrySetResult(); cancellation.Dispose(); }
    }
    private async Task<JsonObject> StopAsync(string id, CancellationToken ct)
    {
        if (starts.TryGetValue(id, out var pending)) { pending.Cancellation.Cancel(); await pending.Completion.Task.WaitAsync(ct); }
        states[id] = "stopping"; Changed(id); await models.StopAsync(id);
        states[id] = "stopped"; Changed(id); return await InspectAsync(ct);
    }
    private async Task<JsonObject> RestartAsync(string id, CancellationToken ct)
    {
        await StopAsync(id, ct);
        for (var i = 0; starts.ContainsKey(id) && i < 100; i++) await Task.Delay(50, ct);
        return await StartAsync(id, ct);
    }
    private async Task<JsonObject> SetDefaultAsync(string id, CancellationToken ct)
    {
        var profile = (await ReadAsync(ct)).Profiles.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Local model not found.");
        await settings.InvokeAsync("settings.update", new JsonObject { [profile.Kind == "embedding" ? "embeddingModelId" : "defaultModelId"] = id }, ct);
        Changed(id); return await InspectAsync(ct);
    }
    public async Task StartAutomaticAsync(CancellationToken ct = default)
    {
        foreach (var profile in (await ReadAsync(ct)).Profiles.Where(x => x.AutoStart))
        {
            try { await StartAsync(profile.Id, ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors[profile.Id] = JsonValues.Truncate(ex.Message, 1200); states[profile.Id] = "failed"; Changed(profile.Id); }
        }
    }
    /// <summary>Starts opted-in desktop servers without delaying the application window.</summary>
    public void BeginAutomaticStartup()
    {
        lock (lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (automaticStartupRequested) return;
            automaticStartupRequested = true;
            automaticStartup = RunAutomaticAsync();
        }
    }
    private async Task RunAutomaticAsync()
    {
        try { await StartAutomaticAsync(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Corrupt configuration is still surfaced by InspectAsync; startup has no
            // unobserved task exception and never prevents opening Settings to repair it.
            events.Publish("localModels.changed", new JsonObject { ["id"] = "", ["error"] = JsonValues.Truncate(ex.Message, 1200) });
        }
    }
    public static async Task ValidateGgufAsync(string path, bool requireExtension = true, CancellationToken ct = default)
    {
        if (!Path.IsPathFullyQualified(path) || requireExtension && !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose an absolute GGUF model path.");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8, true);
        var header = new byte[8]; var count = await file.ReadAsync(header, ct);
        if (count != 8 || !header.AsSpan(0, 4).SequenceEqual("GGUF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) is not (2 or 3)) throw new InvalidDataException("The selected file is not a supported GGUF model.");
    }
    private JsonNode? CancelDownload() { Downloads.Cancel(); return JsonValues.Node(Downloads.Progress); }
    private async Task<JsonObject> RemoveModelAsync(string path, CancellationToken ct)
    {
        if ((await ReadAsync(ct)).Profiles.Any(x => SamePath(x.ModelPath, path))) throw new InvalidOperationException("Remove or change profiles using this model before deleting its file.");
        Downloads.RemoveModel(path); Changed(""); return await InspectAsync(ct);
    }
    private async Task<JsonObject> RemoveBinaryAsync(string path, CancellationToken ct)
    {
        if ((await ReadAsync(ct)).Profiles.Any(x => SamePath(x.ExecutablePath, path))) throw new InvalidOperationException("Remove or change profiles using this binary before deleting its package.");
        Downloads.RemoveBinary(path); Changed(""); return await InspectAsync(ct);
    }
    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private void Changed(string id) => events.Publish("localModels.changed", new JsonObject { ["id"] = id });
    public async ValueTask DisposeAsync()
    {
        Task startup;
        lock (lifecycleGate) { if (disposed) return; disposed = true; lifetime.Cancel(); startup = automaticStartup; }
        await startup;
        await Task.WhenAll(starts.Values.Select(x => x.Completion.Task));
        await Downloads.DisposeAsync();
        foreach (var id in (await ReadAsync(CancellationToken.None)).Profiles.Select(x => x.Id)) await models.StopAsync(id);
        health.Dispose(); lifetime.Dispose(); gate.Dispose();
    }
}
