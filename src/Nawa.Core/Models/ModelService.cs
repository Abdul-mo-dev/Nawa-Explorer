using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;

namespace Nawa.Core.Models;

public sealed record ModelProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "Local model";
    public string BaseUrl { get; init; } = "http://127.0.0.1:8080/v1";
    public string Model { get; init; } = "";
    public string Protocol { get; init; } = "openai";
    // Copilot's Google provider uses Gemini Interactions, whereas older Nawa
    // profiles used GenerateContent. Never silently reinterpret an old profile.
    public bool CopilotGeminiInteractionsConfirmed { get; init; }
    public bool OmitTemperature { get; init; }
    public string ReasoningEffort { get; init; } = "";
    public int ThinkingBudgetTokens { get; init; }
    public double Temperature { get; init; } = 0.2;
    public int MaxOutputTokens { get; init; } = 4096;
    public int ContextWindow { get; init; } = 32768;
    public string EmbeddingModel { get; init; } = "";
    public string EmbeddingRevision { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public string LocalExecutable { get; init; } = "";
    public string[] LocalArguments { get; init; } = [];
    public string[] Capabilities { get; init; } = ["chat", "tools"];
}

public sealed class ModelService : IAsyncDisposable
{
    private int disposalStarted;
    private readonly ServicePersistence storage;
    private readonly ISecretStore secrets;
    private readonly NawaEventBus events;
    private readonly HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    private readonly ConcurrentDictionary<string, Process> processes = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> logs = new();
    private readonly SemaphoreSlim runtimeGate = new(1, 1);
    private readonly SemaphoreSlim gate = new(1, 1);

    public ModelService(NawaEnvironment environment, ISecretStore secrets, NawaEventBus events)
    {
        storage = new(environment.DataDirectory);
        this.secrets = secrets;
        this.events = events;
    }

    public Task<List<ModelProfile>> ReadAsync(CancellationToken ct = default) => storage.ReadAsync("models", () => new List<ModelProfile>(), ct);
    public async Task<ModelProfile> ResolveAsync(string? id, CancellationToken ct = default)
    {
        var models = await ReadAsync(ct);
        var result = string.IsNullOrWhiteSpace(id) ? models.FirstOrDefault(x => x.Enabled) : models.FirstOrDefault(x => x.Id == id && x.Enabled);
        return result ?? throw new InvalidOperationException("Configure and enable a model in Settings → Models before sending a message.");
    }
    public Task<string?> ApiKeyAsync(string id, CancellationToken ct = default) => secrets.GetAsync("model:" + id, ct);

    private async Task<JsonObject> PublicAsync(ModelProfile model, CancellationToken ct)
    {
        var value = (JsonObject)JsonValues.Node(model)!;
        value["hasApiKey"] = !string.IsNullOrEmpty(await ApiKeyAsync(model.Id, ct));
        value["running"] = processes.TryGetValue(model.Id, out var process) && !process.HasExited;
        return value;
    }

    public async Task<JsonArray> ListAsync(CancellationToken ct = default)
    {
        var result = new JsonArray();
        foreach (var model in await ReadAsync(ct)) result.Add(await PublicAsync(model, ct));
        return result;
    }

    public async Task<JsonObject> SaveAsync(JsonObject args, CancellationToken ct = default)
    {
        var model = args.Deserialize<ModelProfile>(JsonValues.Options) ?? throw new ArgumentException("Invalid model configuration.");
        if (string.IsNullOrWhiteSpace(model.Id)) model = model with { Id = Guid.NewGuid().ToString("N") };
        if (model.Id.Length > 80 || !model.Id.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_')) throw new ArgumentException("Invalid model ID.");
        if (!Uri.TryCreate(model.BaseUrl.TrimEnd('/'), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) throw new ArgumentException("Use an HTTP(S) model API base URL without credentials, query, or fragment.");
        if (string.IsNullOrWhiteSpace(model.Name) || model.Name.Length > 200 || model.Model.Length > 300) throw new ArgumentException("Enter a model name and a valid model identifier.");
        if (model.Temperature is < 0 or > 2 || !double.IsFinite(model.Temperature) || model.MaxOutputTokens is < 1 or > 131072 || model.ContextWindow is < 1024 or > 4_194_304) throw new ArgumentException("Invalid model generation limits.");
        if (model.Protocol is not ("openai" or "responses" or "anthropic" or "gemini")) throw new ArgumentException("Choose openai, responses, anthropic, or gemini protocol.");
        if (model.ReasoningEffort is not ("" or "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max") || model.ThinkingBudgetTokens < 0 || model.ThinkingBudgetTokens >= model.MaxOutputTokens) throw new ArgumentException("Invalid reasoning effort or thinking-token budget.");
        if (model.Protocol == "anthropic" && model.ThinkingBudgetTokens is > 0 and < 1024) throw new ArgumentException("An explicit Anthropic thinking budget must be at least 1024 tokens and less than the maximum output tokens.");
        if (model.LocalArguments.Length > 100 || model.LocalArguments.Any(x => x.Contains('\0') || x.Length > 8192)) throw new ArgumentException("Invalid local model arguments.");
        model = model with { BaseUrl = uri.ToString().TrimEnd('/'), Name = model.Name.Trim(), Model = model.Model.Trim() };
        await gate.WaitAsync(ct);
        try
        {
            var models = await ReadAsync(ct);
            models.RemoveAll(x => x.Id == model.Id);
            models.Add(model);
            if (args.ReadFlag("clearApiKey")) await secrets.RemoveAsync("model:" + model.Id, ct);
            else if (args.TryGetPropertyValue("apiKey", out var key) && !string.IsNullOrWhiteSpace(key?.GetValue<string>())) await secrets.SetAsync("model:" + model.Id, key!.GetValue<string>(), ct);
            await storage.WriteAsync("models", models, ct);
        }
        finally { gate.Release(); }
        events.Publish("models.changed", new JsonObject { ["id"] = model.Id });
        return await PublicAsync(model, ct);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await StopAsync(id);
        await gate.WaitAsync(ct);
        try
        {
            var models = await ReadAsync(ct);
            models.RemoveAll(x => x.Id == id);
            await storage.WriteAsync("models", models, ct);
            await secrets.RemoveAsync("model:" + id, ct);
        }
        finally { gate.Release(); }
        events.Publish("models.changed", new JsonObject { ["id"] = id });
    }

    public async Task<JsonObject> TestAsync(JsonObject args, CancellationToken ct = default)
    {
        var model = args.ContainsKey("baseUrl") ? args.Deserialize<ModelProfile>(JsonValues.Options)! : await ResolveAsync(args.ReadText("id"), ct);
        var root = model.BaseUrl.TrimEnd('/'); if (model.Protocol == "anthropic" && !root.EndsWith("/v1",StringComparison.Ordinal)) root += "/v1";
        if (!Uri.TryCreate(root + "/models", UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)) throw new ArgumentException("Invalid model URL.");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var key = args.ReadText("apiKey", await ApiKeyAsync(model.Id, ct) ?? "");
        if (model.Protocol == "anthropic") { request.Headers.TryAddWithoutValidation("x-api-key",key); request.Headers.TryAddWithoutValidation("anthropic-version","2023-06-01"); }
        else if (model.Protocol == "gemini") request.Headers.TryAddWithoutValidation("x-goog-api-key",key);
        else if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return new JsonObject { ["ok"] = false, ["error"] = $"Model endpoint returned HTTP {(int)response.StatusCode}." };
            var json = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var modelIds = new JsonArray((json?[model.Protocol == "gemini" ? "models" : "data"] as JsonArray ?? []).Select(x => (JsonNode?)JsonValue.Create((x?[model.Protocol == "gemini" ? "name" : "id"]?.GetValue<string>() ?? "").Replace("models/","",StringComparison.Ordinal))).ToArray());
            return new JsonObject { ["ok"] = true, ["models"] = modelIds };
        }
        catch (HttpRequestException ex) { return new JsonObject { ["ok"] = false, ["error"] = $"Could not reach the model endpoint: {ex.HttpRequestError}." }; }
    }

    public async Task<JsonObject> StartAsync(string id, CancellationToken ct = default)
    {
        await runtimeGate.WaitAsync(ct);
        try
        {
        var model = await ResolveAsync(id, ct);
        if (string.IsNullOrWhiteSpace(model.LocalExecutable) || !File.Exists(model.LocalExecutable)) throw new FileNotFoundException("Choose an installed model-server executable in this model's settings.");
        if (processes.TryGetValue(id, out var running) && !running.HasExited) return new JsonObject { ["running"] = true, ["processId"] = running.Id };
        if (processes.TryRemove(id,out var previous)) previous.Dispose();
        var start = new ProcessStartInfo(Path.GetFullPath(model.LocalExecutable)) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(model.LocalExecutable))! };
        foreach (var argument in model.LocalArguments) start.ArgumentList.Add(argument);
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var queue = logs.GetOrAdd(id, _ => new());
        void Capture(string? line)
        {
            if (line is null) return;
            queue.Enqueue(JsonValues.Truncate(line, 2000));
            while (queue.Count > 300) queue.TryDequeue(out _);
            events.Publish("models.log", new JsonObject { ["id"] = id, ["text"] = JsonValues.Truncate(line, 2000) });
        }
        process.OutputDataReceived += (_, e) => Capture(e.Data);
        process.ErrorDataReceived += (_, e) => Capture(e.Data);
        process.Exited += (_, _) => events.Publish("models.changed", new JsonObject { ["id"] = id, ["running"] = false });
        if (!process.Start()) throw new InvalidOperationException("The model server did not start.");
        processes[id] = process;
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        events.Publish("models.changed", new JsonObject { ["id"] = id, ["running"] = true });
        return new JsonObject { ["running"] = true, ["processId"] = process.Id };
        }
        finally { runtimeGate.Release(); }
    }

    public async Task<JsonObject> EmbedAsync(JsonObject args, CancellationToken ct = default)
    {
        var model = await ResolveAsync(args.ReadText("id"), ct);
        if (model.Protocol == "anthropic") throw new InvalidOperationException("Configure a separate OpenAI-compatible or Gemini embedding model profile; the Anthropic Messages API does not provide embeddings.");
        var name = string.IsNullOrWhiteSpace(model.EmbeddingModel) && model.Capabilities.Contains("embedding") ? model.Model : model.EmbeddingModel;
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Configure an embedding model identifier in Settings → Models.");
        var inputs = args.Strings("input");
        if (inputs.Length is < 1 or > 128 || inputs.Any(x => x.Length > 131_072)) throw new ArgumentException("Embedding batches must contain 1–128 texts, each at most 131072 characters.");
        using var request = new HttpRequestMessage(HttpMethod.Post, model.Protocol == "gemini" ? model.BaseUrl.TrimEnd('/') + "/models/" + Uri.EscapeDataString(name.Replace("models/","",StringComparison.Ordinal)) + ":batchEmbedContents" : model.BaseUrl.TrimEnd('/') + "/embeddings");
        var key = await ApiKeyAsync(model.Id, ct);
        if (model.Protocol == "gemini") request.Headers.TryAddWithoutValidation("x-goog-api-key",key);
        else if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new StringContent(model.Protocol == "gemini" ? JsonSerializer.Serialize(new { requests = inputs.Select(x => new { model = "models/" + name.Replace("models/","",StringComparison.Ordinal), content = new { parts = new[] { new { text = x } } } }) }) : JsonSerializer.Serialize(new { model = name, input = inputs, encoding_format = "float" }), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Embedding endpoint returned HTTP {(int)response.StatusCode}.");
        var json = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var rows = model.Protocol == "gemini" ? (json?["embeddings"] as JsonArray ?? throw new InvalidDataException("Embedding response has no data.")).Select((x,i) => new JsonObject { ["index"] = i,["embedding"] = x?["values"]?.DeepClone() }).ToArray() : (json?["data"] as JsonArray ?? throw new InvalidDataException("Embedding response has no data.")).OfType<JsonObject>().OrderBy(x => x.Number("index")).ToArray();
        if (rows.Length != inputs.Length) throw new InvalidDataException("Embedding response count did not match the requested texts.");
        var vectors = new JsonArray(); var dimensions = -1;
        for (var i = 0; i < rows.Length; i++)
        {
            if (rows[i].Number("index", -1) != i || rows[i]["embedding"] is not JsonArray vector || vector.Count is < 1 or > 65_536) throw new InvalidDataException("Invalid embedding response.");
            if (dimensions == -1) dimensions = vector.Count;
            if (vector.Count != dimensions || vector.Any(x => x is not JsonValue v || !v.TryGetValue<double>(out var d) || !double.IsFinite(d))) throw new InvalidDataException("Inconsistent or non-finite embedding vectors.");
            vectors.Add(vector.DeepClone());
        }
        var profile = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"nawa-dotnet-embedding-v1|{model.Protocol}|{model.BaseUrl}|{name}|{model.EmbeddingRevision}|{dimensions}"))).ToLowerInvariant();
        return new JsonObject { ["vectors"] = vectors, ["profile"] = profile, ["dimensions"] = dimensions, ["model"] = name };
    }

    public async Task StopAsync(string id)
    {
        await runtimeGate.WaitAsync();
        try
        {
            if (processes.TryRemove(id, out var process)) { try { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } } finally { process.Dispose(); } }
            events.Publish("models.changed", new JsonObject { ["id"] = id, ["running"] = false });
        }
        finally { runtimeGate.Release(); }
    }
    public JsonArray Logs(string id) => new((logs.TryGetValue(id, out var queue) ? queue.ToArray() : []).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    public async ValueTask DisposeAsync() { if (Interlocked.Exchange(ref disposalStarted,1) != 0) return; foreach (var id in processes.Keys) await StopAsync(id); client.Dispose(); gate.Dispose(); runtimeGate.Dispose(); }
}
