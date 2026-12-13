#pragma warning disable MCPSDK001
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Copilot;
using Nawa.Core.Models;

namespace Nawa.Core.Agents;

/// <summary>
/// The SDK owns all model orchestration and provider state. Its official HTTP
/// interception hook keeps credentials in the Nawa host, applies the user's
/// generation settings, and pins traffic to the configured provider endpoint.
/// </summary>
internal sealed class CopilotModelRequestHandler : CopilotRequestHandler, IDisposable
{
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<string, Binding> sessions = new(StringComparer.Ordinal);

    public CopilotModelRequestHandler() : this(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }) { }
    private CopilotModelRequestHandler(HttpClient http) : base(http) => this.http = http;
    public void Bind(string sessionId, ModelProfile model, string? key) => sessions[sessionId] = new(model, key);
    public void Unbind(string sessionId) => sessions.TryRemove(sessionId, out _);

    protected override async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, CopilotRequestContext context)
    {
        if (context.SessionId is null || !sessions.TryGetValue(context.SessionId, out var binding))
            throw new UnauthorizedAccessException("The model request does not belong to an active Nawa conversation.");
        ValidateEndpoint(binding.Model, request.RequestUri ?? throw new InvalidDataException("The model request has no URL."));
        request.Headers.Remove("Authorization"); request.Headers.Remove("x-api-key"); request.Headers.Remove("x-goog-api-key");
        if (!string.IsNullOrWhiteSpace(binding.Key))
        {
            if (binding.Model.Protocol == "anthropic") request.Headers.TryAddWithoutValidation("x-api-key", binding.Key);
            else if (binding.Model.Protocol == "gemini") request.Headers.TryAddWithoutValidation("x-goog-api-key", binding.Key);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", binding.Key);
        }
        if (request.Content is not null)
        {
            var serialized = await request.Content.ReadAsStringAsync(context.CancellationToken);
            if (serialized.Length > 24 * 1024 * 1024) throw new InvalidDataException("The model request exceeds Nawa's 24 MiB transport limit.");
            var body = JsonNode.Parse(serialized) as JsonObject ?? throw new InvalidDataException("The model request is not a JSON object.");
            ApplyGenerationSettings(binding.Model, body);
            var previous = request.Content;
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"); previous.Dispose();
        }
        return await base.SendRequestAsync(request, context);
    }

    protected override Task<CopilotWebSocketHandler> OpenWebSocketAsync(CopilotRequestContext context) =>
        throw new NotSupportedException("Nawa model profiles use HTTP/SSE. A model WebSocket request cannot bypass the configured endpoint and generation policy.");

    internal static void ValidateEndpoint(ModelProfile model, Uri target)
    {
        var configured = new Uri(model.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (target.Scheme != configured.Scheme || !string.Equals(target.Host, configured.Host, StringComparison.OrdinalIgnoreCase) ||
            target.Port != configured.Port || target.UserInfo.Length > 0 || target.Fragment.Length > 0 ||
            !target.AbsolutePath.StartsWith(configured.AbsolutePath, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The Copilot runtime attempted to use a model endpoint outside the explicitly configured API base URL.");
    }

    internal static void ApplyGenerationSettings(ModelProfile model, JsonObject body)
    {
        CopilotAgentRuntime.ValidateModel(model);
        if (model.Protocol == "gemini")
        {
            var generation = body["generation_config"] as JsonObject ?? new JsonObject(); body["generation_config"] = generation;
            generation["max_output_tokens"] = model.MaxOutputTokens;
            if (model.OmitTemperature) generation.Remove("temperature"); else generation["temperature"] = model.Temperature;
            if (model.ReasoningEffort.Length > 0) generation["thinking_level"] = model.ReasoningEffort;
            return;
        }
        if (model.Protocol == "anthropic")
        {
            body["max_tokens"] = model.MaxOutputTokens;
            if (model.ThinkingBudgetTokens > 0)
                body["thinking"] = new JsonObject { ["type"] = "enabled", ["budget_tokens"] = model.ThinkingBudgetTokens };
            else if (model.ReasoningEffort == "none")
            { body["thinking"] = new JsonObject { ["type"] = "disabled" }; if (body["output_config"] is JsonObject output) output.Remove("effort"); }
            else if (model.ReasoningEffort.Length > 0)
            {
                body["thinking"] = new JsonObject { ["type"] = "adaptive" };
                var output = body["output_config"] as JsonObject ?? new JsonObject(); body["output_config"] = output; output["effort"] = model.ReasoningEffort;
            }
            if (model.OmitTemperature || model.ThinkingBudgetTokens > 0 || model.ReasoningEffort is not ("" or "none")) body.Remove("temperature");
            else body["temperature"] = model.Temperature;
            return;
        }
        if (model.OmitTemperature) body.Remove("temperature"); else body["temperature"] = model.Temperature;
        if (model.Protocol == "responses")
        {
            body["max_output_tokens"] = model.MaxOutputTokens;
            if (model.ReasoningEffort.Length > 0)
            { var reasoning = body["reasoning"] as JsonObject ?? new JsonObject(); body["reasoning"] = reasoning; reasoning["effort"] = model.ReasoningEffort; }
        }
        else
        {
            // Preserve the SDK's selected OpenAI token-limit field; endpoints vary.
            body[body.ContainsKey("max_completion_tokens") ? "max_completion_tokens" : "max_tokens"] = model.MaxOutputTokens;
            if (model.ReasoningEffort.Length > 0) body["reasoning_effort"] = model.ReasoningEffort;
        }
    }

    public void Dispose() { sessions.Clear(); http.Dispose(); }
    private sealed record Binding(ModelProfile Model, string? Key);
}
