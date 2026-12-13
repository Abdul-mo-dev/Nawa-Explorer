using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Models;
using Nawa.Core.Infrastructure;

namespace Nawa.Core.Agents;

internal sealed record ModelTurn(string Content, JsonArray ToolCalls, string FinishReason, JsonNode? Usage, JsonObject? ProviderState = null);
internal sealed partial class OpenAiChatClient : IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    public async Task<ModelTurn> CompleteAsync(ModelProfile model, string? apiKey, JsonArray messages, JsonArray tools, Action<string> delta, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model.Model)) throw new InvalidOperationException("Choose the endpoint's model identifier in Settings → Models.");
        if (model.Protocol != "openai") return await CompleteNativeAsync(model,apiKey,messages,tools,delta,ct);
        var wireMessages = (JsonArray)messages.DeepClone(); foreach (var message in wireMessages.OfType<JsonObject>()) message.Remove("_nawaProviderState");
        var body = new JsonObject { ["model"] = model.Model, ["messages"] = wireMessages, ["max_tokens"] = model.MaxOutputTokens, ["stream"] = true };
        if (!model.OmitTemperature) body["temperature"] = model.Temperature;
        if (model.ReasoningEffort.Length > 0) body["reasoning_effort"] = model.ReasoningEffort;
        if (tools.Count > 0) { body["tools"] = tools.DeepClone(); body["tool_choice"] = "auto"; }
        using var request = new HttpRequestMessage(HttpMethod.Post, model.BaseUrl.TrimEnd('/') + "/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (!string.IsNullOrEmpty(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"The model endpoint returned HTTP {(int)response.StatusCode}. Check the model identifier, API base URL, credentials, and tool support.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            var json = await ReadBoundedJsonAsync(stream, timeout.Token);
            var choice = json?["choices"] is JsonArray { Count: > 0 } choices ? choices[0] : null; var message = choice?["message"];
            if (message is null) throw new InvalidDataException("The model endpoint returned no assistant message.");
            var content = message["content"]?.GetValue<string>() ?? ""; if (content.Length > 0) delta(content);
            return new(content, message["tool_calls"]?.DeepClone() as JsonArray ?? [], choice?["finish_reason"]?.GetValue<string>() ?? "stop", json?["usage"]?.DeepClone());
        }
        using var text = new StreamReader(stream); var output = new StringBuilder(); var pendingEvent = new StringBuilder();
        var lines = new BoundedLineReader(text,2_097_152);
        var toolCalls = new SortedDictionary<int, (string Id, StringBuilder Name, StringBuilder Arguments)>(); var finish = ""; JsonNode? usage = null;
        var done = false; var received = false;
        while (!done && await lines.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var payload = line[5..].TrimStart();
                if (pendingEvent.Length + payload.Length + Environment.NewLine.Length > 2_097_152) throw new InvalidDataException("The model stream exceeded the event limit.");
                pendingEvent.AppendLine(payload);
            }
            if (line.Length != 0 || pendingEvent.Length == 0) continue;
            Consume(pendingEvent.ToString().Trim()); pendingEvent.Clear();
        }
        if (!done && pendingEvent.Length > 0) Consume(pendingEvent.ToString().Trim());
        if (!received) throw new InvalidDataException("The model endpoint returned an empty or unsupported stream.");
        if (finish.Length == 0 && !done) throw new EndOfStreamException("The model stream ended before completion. The partial response has been retained.");
        var calls = new JsonArray();
        foreach (var item in toolCalls.Values)
        {
            if (item.Name.Length == 0) throw new InvalidDataException("The model returned an unnamed tool call.");
            calls.Add(new JsonObject { ["id"] = item.Id.Length == 0 ? "call_" + Guid.NewGuid().ToString("N") : item.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = item.Name.ToString(), ["arguments"] = item.Arguments.ToString() } });
        }
        return new(output.ToString(), calls, finish, usage);

        void Consume(string data)
        {
            if (data == "[DONE]") { done = true; return; }
            var json = JsonNode.Parse(data) as JsonObject ?? throw new InvalidDataException("Invalid model stream event.");
            if (json["error"] is not null) throw new InvalidOperationException("The model reported an error during generation.");
            if (json["usage"] is not null) usage = json["usage"]!.DeepClone();
            var choice = json["choices"] is JsonArray { Count: > 0 } choices ? choices[0] : null; if (choice is null) return; received = true;
            var item = choice["delta"] as JsonObject ?? new();
            if (item["content"] is JsonValue contentValue && contentValue.TryGetValue<string>(out var content) && !string.IsNullOrEmpty(content))
            {
                if (output.Length + content.Length > 2_097_152) throw new InvalidDataException("The generated response exceeds the output limit."); output.Append(content); delta(content);
            }
            if (choice["finish_reason"] is JsonValue reason && reason.TryGetValue<string>(out var value) && value is not null) finish = value;
            foreach (var node in item["tool_calls"] as JsonArray ?? [])
            {
                if (node is not JsonObject call) continue; var index = call.Number("index");
                if (index is < 0 or > 63) throw new InvalidDataException("Too many tool calls in one model response.");
                if (!toolCalls.TryGetValue(index, out var acc)) acc = ("", new(), new());
                var id = call.ReadText("id"); if (id.Length > 0) acc.Id = id;
                if (call["function"] is JsonObject function)
                {
                    acc.Name.Append(function.ReadText("name")); acc.Arguments.Append(function.ReadText("arguments"));
                    if (acc.Name.Length > 500 || acc.Arguments.Length > 1_048_576) throw new InvalidDataException("The tool request exceeds the size limit.");
                }
                toolCalls[index] = acc;
            }
        }
    }
    private static async Task<JsonNode?> ReadBoundedJsonAsync(Stream stream, CancellationToken ct)
    {
        using var memory = new MemoryStream(); var buffer = new byte[32_768]; int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0) { if (memory.Length + read > 4_194_304) throw new InvalidDataException("Model response exceeds the size limit."); await memory.WriteAsync(buffer.AsMemory(0, read), ct); }
        return JsonNode.Parse(memory.ToArray());
    }
    public void Dispose() => http.Dispose();
}
