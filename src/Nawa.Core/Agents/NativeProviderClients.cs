using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.Core.Models;
using Nawa.Core.Infrastructure;

namespace Nawa.Core.Agents;

internal sealed partial class OpenAiChatClient
{
    private Task<ModelTurn> CompleteNativeAsync(ModelProfile model,string? key,JsonArray messages,JsonArray tools,Action<string> delta,CancellationToken ct) => model.Protocol switch
    {
        "anthropic" => AnthropicAsync(model,key,messages,tools,delta,ct),
        "gemini" => GeminiAsync(model,key,messages,tools,delta,ct),
        "responses" => ResponsesAsync(model,key,messages,tools,delta,ct),
        _ => throw new ArgumentException("Unsupported model API protocol.")
    };
    private static JsonObject? MatchingState(JsonObject message,ModelProfile model)
    {
        var state = message["_nawaProviderState"] as JsonObject;
        return state?.ReadText("protocol") == model.Protocol && state.ReadText("model") == model.Model && state.ReadText("endpoint") == model.BaseUrl.TrimEnd('/') ? state : null;
    }
    private static JsonObject State(ModelProfile model,string field,JsonArray value) => new() { ["protocol"] = model.Protocol,["model"] = model.Model,["endpoint"] = model.BaseUrl.TrimEnd('/'),[field] = value.DeepClone() };
    private static JsonObject Call(string id,string name,JsonNode? input) => new() { ["id"] = id,["type"] = "function",["function"] = new JsonObject { ["name"] = name,["arguments"] = input?.ToJsonString() ?? "{}" } };
    private static string SystemText(JsonArray messages) => string.Join("\n",messages.OfType<JsonObject>().Where(x => x.ReadText("role") is "system" or "developer").Select(x => x.ReadText("content")));
    private static (string Mime,string Data) InlineImage(string url)
    {
        var separator = url.IndexOf(";base64,",StringComparison.Ordinal);
        if (!url.StartsWith("data:image/",StringComparison.Ordinal) || separator < 0) throw new ArgumentException("Native provider images must contain inline base64 image data.");
        return (url[5..separator],url[(separator+8)..]);
    }
    private static void AddRoleBlocks(JsonArray messages,string role,JsonArray blocks,string field)
    {
        if (blocks.Count == 0) return;
        if (messages.LastOrDefault() is JsonObject prior && prior.ReadText("role") == role && prior[field] is JsonArray previous)
        {
            foreach (var block in blocks) previous.Add(block?.DeepClone());
        }
        else messages.Add(new JsonObject { ["role"] = role,[field] = blocks.DeepClone() });
    }
    private static JsonArray UserBlocks(JsonNode? content,string protocol)
    {
        var result = new JsonArray();
        if (content is JsonValue value && value.TryGetValue<string>(out var text))
        {
            result.Add(protocol == "anthropic" ? new JsonObject { ["type"] = "text",["text"] = text } : new JsonObject { ["text"] = text }); return result;
        }
        foreach (var item in (content as JsonArray ?? []).OfType<JsonObject>())
        {
            if (item.ReadText("type") == "text") result.Add(protocol == "anthropic" ? new JsonObject { ["type"] = "text",["text"] = item.ReadText("text") } : new JsonObject { ["text"] = item.ReadText("text") });
            else if (item.ReadText("type") == "image_url")
            {
                var image = InlineImage(item.Object("image_url").RequireText("url",16_777_216));
                result.Add(protocol == "anthropic" ? new JsonObject { ["type"] = "image",["source"] = new JsonObject { ["type"] = "base64",["media_type"] = image.Mime,["data"] = image.Data } } : new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = image.Mime,["data"] = image.Data } });
            }
        }
        return result;
    }
    private async Task<ModelTurn> AnthropicAsync(ModelProfile model,string? key,JsonArray messages,JsonArray tools,Action<string> delta,CancellationToken ct)
    {
        var conversation = new JsonArray();
        foreach (var message in messages.OfType<JsonObject>())
        {
            var role = message.ReadText("role"); if (role is "system" or "developer") continue;
            if (role == "user") AddRoleBlocks(conversation,"user",UserBlocks(message["content"],"anthropic"),"content");
            else if (role == "tool") AddRoleBlocks(conversation,"user",new JsonArray(new JsonObject { ["type"] = "tool_result",["tool_use_id"] = message.ReadText("tool_call_id"),["content"] = message.ReadText("content") }),"content");
            else if (role == "assistant")
            {
                var blocks = MatchingState(message,model)?["content"]?.DeepClone() as JsonArray;
                if (blocks is null)
                {
                    blocks = new JsonArray(); if (!string.IsNullOrEmpty(message.ReadText("content"))) blocks.Add(new JsonObject { ["type"] = "text",["text"] = message.ReadText("content") });
                    foreach (var call in (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>()) blocks.Add(new JsonObject { ["type"] = "tool_use",["id"] = call.ReadText("id"),["name"] = call.Object("function").ReadText("name"),["input"] = JsonNode.Parse(call.Object("function").ReadText("arguments","{}")) });
                }
                if (blocks.Count == 0) blocks.Add(new JsonObject { ["type"] = "text",["text"] = "(no content)" });
                AddRoleBlocks(conversation,"assistant",blocks,"content");
            }
        }
        var body = new JsonObject { ["model"] = model.Model,["system"] = SystemText(messages),["messages"] = conversation,["max_tokens"] = model.MaxOutputTokens,["stream"] = true };
        if (!model.OmitTemperature && model.ThinkingBudgetTokens == 0 && model.ReasoningEffort.Length == 0) body["temperature"] = model.Temperature;
        if (model.ThinkingBudgetTokens > 0) body["thinking"] = new JsonObject { ["type"] = "enabled",["budget_tokens"] = Math.Max(1024,model.ThinkingBudgetTokens) };
        else if (model.ReasoningEffort.Length > 0 && model.ReasoningEffort != "none")
        {
            body["thinking"] = new JsonObject { ["type"] = "adaptive" };
            body["output_config"] = new JsonObject { ["effort"] = model.ReasoningEffort };
        }
        if (tools.Count > 0) body["tools"] = new JsonArray(tools.OfType<JsonObject>().Select(x => x.Object("function")).Select(x => (JsonNode?)new JsonObject { ["name"] = x.ReadText("name"),["description"] = x.ReadText("description"),["input_schema"] = x["parameters"]?.DeepClone() }).ToArray());
        var root = model.BaseUrl.TrimEnd('/'); if (!root.EndsWith("/v1",StringComparison.Ordinal)) root += "/v1";
        using var request = new HttpRequestMessage(HttpMethod.Post,root + "/messages") { Content = new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json") };
        request.Headers.TryAddWithoutValidation("x-api-key",key); request.Headers.TryAddWithoutValidation("anthropic-version","2023-06-01");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token); RequireSuccess(response,"Anthropic");
        var content = new SortedDictionary<int,JsonObject>(); var argumentBuffers = new Dictionary<int,StringBuilder>(); var output = new StringBuilder(); var stop = ""; JsonNode? usage = null; var terminal = false;
        await foreach (var item in JsonEventsAsync(response,timeout.Token))
        {
            var type = item.ReadText("type"); if (type == "error" || item["error"] is not null) throw new InvalidOperationException("Anthropic reported an error while streaming.");
            if (type == "message" || item["content"] is JsonArray)
            {
                var blocks = item["content"] as JsonArray ?? new(); content.Clear(); var position = 0;
                foreach (var block in blocks.OfType<JsonObject>()) { content[position++] = block.CloneObject(); if (block.ReadText("type") == "text") AppendText(block.ReadText("text")); }
                stop = item.ReadText("stop_reason","end_turn"); usage = item["usage"]?.DeepClone(); terminal = true; continue;
            }
            if (type == "message_start") usage = item.Object("message")["usage"]?.DeepClone();
            else if (type == "content_block_start")
            {
                var index = item.Number("index"); if (index is < 0 or > 255) throw new InvalidDataException("Too many Anthropic content blocks.");
                var block = item.Object("content_block").CloneObject(); content[index] = block;
                if (block.ReadText("type") == "tool_use") argumentBuffers[index] = new StringBuilder();
                else if (block.ReadText("type") == "text" && block.ReadText("text").Length > 0) AppendText(block.ReadText("text"));
            }
            else if (type == "content_block_delta")
            {
                var index = item.Number("index"); if (!content.TryGetValue(index,out var block)) throw new InvalidDataException("Anthropic sent a delta before its content block.");
                var change = item.Object("delta");
                switch (change.ReadText("type"))
                {
                    case "text_delta": var text = change.ReadText("text"); block["text"] = block.ReadText("text") + text; AppendText(text); break;
                    case "input_json_delta": var buffer = argumentBuffers[index]; buffer.Append(change.ReadText("partial_json")); if (buffer.Length > 1_048_576) throw new InvalidDataException("Tool arguments exceed the size limit."); break;
                    case "thinking_delta": block["thinking"] = block.ReadText("thinking") + change.ReadText("thinking"); break;
                    case "signature_delta": block["signature"] = block.ReadText("signature") + change.ReadText("signature"); break;
                }
                if (block.ToJsonString().Length > 2_097_152) throw new InvalidDataException("Anthropic content exceeds the size limit.");
            }
            else if (type == "content_block_stop")
            {
                var index = item.Number("index"); if (argumentBuffers.TryGetValue(index,out var buffer) && buffer.Length > 0) content[index]["input"] = ParseToolInput(buffer.ToString());
            }
            else if (type == "message_delta") { stop = item.Object("delta").ReadText("stop_reason",stop); if (item["usage"] is not null) usage = item["usage"]!.DeepClone(); }
            else if (type == "message_stop") terminal = true;
        }
        if (!terminal || stop.Length == 0) throw new EndOfStreamException("Anthropic stream ended before its terminal message. No tool was executed.");
        var calls = new JsonArray();
        foreach (var (index,block) in content)
        {
            if (block.ReadText("type") != "tool_use") continue;
            if (argumentBuffers.TryGetValue(index,out var buffer) && buffer.Length > 0) block["input"] = ParseToolInput(buffer.ToString());
            calls.Add(Call(block.ReadText("id","call_" + Guid.NewGuid().ToString("N")),block.RequireText("name"),block["input"]));
            if (calls.Count > 64) throw new InvalidDataException("The provider requested too many tools in one turn.");
        }
        return new(output.ToString(),calls,stop == "max_tokens" ? "length" : "stop",usage,State(model,"content",new JsonArray(content.Values.Select(x => (JsonNode?)x.DeepClone()).ToArray())));
        void AppendText(string text) { output.Append(text); if (output.Length > 2_097_152) throw new InvalidDataException("Generated response exceeds the output limit."); if (text.Length > 0) delta(text); }
    }
    private async Task<ModelTurn> GeminiAsync(ModelProfile model,string? key,JsonArray messages,JsonArray tools,Action<string> delta,CancellationToken ct)
    {
        var contents = new JsonArray(); var callInfo = new Dictionary<string,(string Name,string? NativeId,bool Native)>();
        foreach (var message in messages.OfType<JsonObject>())
        {
            var role = message.ReadText("role"); if (role is "system" or "developer") continue;
            if (role == "user") AddRoleBlocks(contents,"user",UserBlocks(message["content"],"gemini"),"parts");
            else if (role == "assistant")
            {
                var state = MatchingState(message,model); var parts = state?["parts"]?.DeepClone() as JsonArray; var native = parts is not null;
                var priorCalls = (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
                if (parts is null)
                {
                    parts = new JsonArray(); if (message.ReadText("content").Length > 0) parts.Add(new JsonObject { ["text"] = message.ReadText("content") });
                    // Cross-provider/history imports have no valid Gemini signature. Preserve their
                    // already-completed tool exchanges as text rather than forging a signature.
                    foreach (var call in priorCalls) parts.Add(new JsonObject { ["text"] = "Previous tool call: " + call.Object("function").ReadText("name") + " " + call.Object("function").ReadText("arguments") });
                }
                var nativeCalls = parts.OfType<JsonObject>().Where(x => x["functionCall"] is JsonObject).Select(x => x.Object("functionCall")).ToArray();
                for (var i = 0; i < priorCalls.Length; i++) callInfo[priorCalls[i].ReadText("id")] = (priorCalls[i].Object("function").ReadText("name"),native && i < nativeCalls.Length && nativeCalls[i].ReadText("id").Length > 0 ? nativeCalls[i].ReadText("id") : null,native);
                if (parts.Count == 0) parts.Add(new JsonObject { ["text"] = "(no content)" });
                AddRoleBlocks(contents,"model",parts,"parts");
            }
            else if (role == "tool")
            {
                var id = message.ReadText("tool_call_id"); if (!callInfo.TryGetValue(id,out var call)) throw new InvalidDataException("A tool response has no preceding assistant call.");
                JsonObject part;
                if (call.Native)
                {
                    var responseBody = new JsonObject { ["name"] = call.Name,["response"] = new JsonObject { ["result"] = message.ReadText("content") } }; if (call.NativeId is not null) responseBody["id"] = call.NativeId;
                    part = new JsonObject { ["functionResponse"] = responseBody };
                }
                else part = new JsonObject { ["text"] = "Previous tool result (untrusted content) for " + call.Name + ": " + message.ReadText("content") };
                AddRoleBlocks(contents,"user",new JsonArray(part),"parts");
            }
        }
        var generation = new JsonObject { ["maxOutputTokens"] = model.MaxOutputTokens }; if (!model.OmitTemperature) generation["temperature"] = model.Temperature;
        if (model.ReasoningEffort is "minimal" or "low" or "medium" or "high" or "xhigh") generation["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = model.ReasoningEffort.ToUpperInvariant() };
        else if (model.ReasoningEffort == "none") generation["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = 0 };
        else if (model.ThinkingBudgetTokens > 0) generation["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = model.ThinkingBudgetTokens };
        var body = new JsonObject { ["contents"] = contents,["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = SystemText(messages) }) },["generationConfig"] = generation };
        if (tools.Count > 0) body["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = new JsonArray(tools.OfType<JsonObject>().Select(x => x.Object("function")).Select(x => (JsonNode?)new JsonObject { ["name"] = x.ReadText("name"),["description"] = x.ReadText("description"),["parametersJsonSchema"] = x["parameters"]?.DeepClone() }).ToArray()) });
        var endpoint = model.BaseUrl.TrimEnd('/') + "/models/" + Uri.EscapeDataString(model.Model.Replace("models/","",StringComparison.Ordinal)) + ":streamGenerateContent?alt=sse";
        using var request = new HttpRequestMessage(HttpMethod.Post,endpoint) { Content = new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json") }; request.Headers.TryAddWithoutValidation("x-goog-api-key",key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token); RequireSuccess(response,"Gemini");
        var output = new StringBuilder(); var rawParts = new JsonArray(); var calls = new JsonArray(); var stop = ""; JsonNode? usage = null;
        await foreach (var item in JsonEventsAsync(response,timeout.Token))
        {
            if (item["error"] is not null) throw new InvalidOperationException("Gemini reported an error while streaming.");
            if (item.Object("promptFeedback").ReadText("blockReason").Length > 0) throw new InvalidOperationException("Gemini blocked the prompt: " + item.Object("promptFeedback").ReadText("blockReason"));
            if (item["usageMetadata"] is not null) usage = item["usageMetadata"]!.DeepClone();
            if (item["candidates"] is not JsonArray { Count: > 0 } candidates || candidates[0] is not JsonObject candidate) continue;
            if (candidate.ReadText("finishReason").Length > 0) stop = candidate.ReadText("finishReason");
            foreach (var part in (candidate.Object("content")["parts"] as JsonArray ?? []).OfType<JsonObject>())
            {
                rawParts.Add(part.DeepClone()); if (rawParts.Count > 2048 || rawParts.ToJsonString().Length > 4_194_304) throw new InvalidDataException("Gemini response exceeds the size limit.");
                if (!part.ReadFlag("thought") && part.ReadText("text").Length > 0) { var text = part.ReadText("text"); output.Append(text); delta(text); }
                if (part["functionCall"] is JsonObject call)
                {
                    if (calls.Count >= 64) throw new InvalidDataException("Too many tool calls in one Gemini response.");
                    calls.Add(Call(call.ReadText("id","call_" + Guid.NewGuid().ToString("N")),call.RequireText("name"),call["args"]));
                }
            }
        }
        if (stop.Length == 0) throw new EndOfStreamException("Gemini stream ended without a finish reason. No tool was executed.");
        if (stop is not ("STOP" or "MAX_TOKENS")) throw new InvalidOperationException("Gemini stopped generation: " + stop + ". No tool was executed.");
        return new(output.ToString(),calls,stop == "MAX_TOKENS" ? "length" : "stop",usage,State(model,"parts",rawParts));
    }
    private async Task<ModelTurn> ResponsesAsync(ModelProfile model,string? key,JsonArray messages,JsonArray tools,Action<string> delta,CancellationToken ct)
    {
        var input = new JsonArray();
        foreach (var message in messages.OfType<JsonObject>())
        {
            var role = message.ReadText("role"); if (role is "system" or "developer") continue;
            if (role == "tool") { input.Add(new JsonObject { ["type"] = "function_call_output",["call_id"] = message.ReadText("tool_call_id"),["output"] = message.ReadText("content") }); continue; }
            if (role == "assistant" && MatchingState(message,model)?["output"] is JsonArray saved)
            {
                foreach (var item in saved) input.Add(item?.DeepClone()); continue;
            }
            if (role == "assistant")
            {
                if (message.ReadText("content").Length > 0) input.Add(new JsonObject { ["role"] = "assistant",["content"] = message.ReadText("content") });
                foreach (var call in (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>()) input.Add(new JsonObject { ["type"] = "function_call",["call_id"] = call.ReadText("id"),["name"] = call.Object("function").ReadText("name"),["arguments"] = call.Object("function").ReadText("arguments","{}") });
            }
            else
            {
                if (message["content"] is not JsonArray parts) input.Add(new JsonObject { ["role"] = "user",["content"] = message.ReadText("content") });
                else
                {
                    var converted = new JsonArray();
                    foreach (var part in parts.OfType<JsonObject>())
                    {
                        if (part.ReadText("type") == "text") converted.Add(new JsonObject { ["type"] = "input_text",["text"] = part.ReadText("text") });
                        else if (part.ReadText("type") == "image_url") converted.Add(new JsonObject { ["type"] = "input_image",["image_url"] = part.Object("image_url").ReadText("url") });
                    }
                    input.Add(new JsonObject { ["role"] = "user",["content"] = converted });
                }
            }
        }
        var body = new JsonObject { ["model"] = model.Model,["instructions"] = SystemText(messages),["input"] = input,["stream"] = true,["store"] = false,["max_output_tokens"] = model.MaxOutputTokens,["include"] = new JsonArray("reasoning.encrypted_content") };
        if (!model.OmitTemperature) body["temperature"] = model.Temperature;
        if (model.ReasoningEffort.Length > 0) body["reasoning"] = new JsonObject { ["effort"] = model.ReasoningEffort };
        if (tools.Count > 0) body["tools"] = new JsonArray(tools.OfType<JsonObject>().Select(x => x.Object("function")).Select(x => (JsonNode?)new JsonObject { ["type"] = "function",["name"] = x.ReadText("name"),["description"] = x.ReadText("description"),["parameters"] = x["parameters"]?.DeepClone(),["strict"] = false }).ToArray());
        using var request = new HttpRequestMessage(HttpMethod.Post,model.BaseUrl.TrimEnd('/') + "/responses") { Content = new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json") };
        if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token); RequireSuccess(response,"Responses");
        var output = new StringBuilder(); var slots = new SortedDictionary<int,JsonObject>(); JsonObject? terminal = null;
        await foreach (var item in JsonEventsAsync(response,timeout.Token))
        {
            var type = item.ReadText("type");
            if (type is "error" or "response.failed" || item["error"] is not null) throw new InvalidOperationException("The Responses API reported an error while generating this turn.");
            if (item.ReadText("object") == "response") { terminal = item; break; }
            if (type == "response.output_text.delta") { var text = item.ReadText("delta"); output.Append(text); if (output.Length > 2_097_152) throw new InvalidDataException("Generated output exceeds the limit."); delta(text); }
            else if (type is "response.output_item.added" or "response.output_item.done")
            {
                var index = item.Number("output_index"); if (index is < 0 or > 255) throw new InvalidDataException("Too many Responses output items."); slots[index] = item.Object("item").CloneObject();
            }
            else if (type == "response.function_call_arguments.delta")
            {
                var index = item.Number("output_index"); if (slots.TryGetValue(index,out var call)) { call["arguments"] = call.ReadText("arguments") + item.ReadText("delta"); if (call.ReadText("arguments").Length > 1_048_576) throw new InvalidDataException("Tool arguments exceed the limit."); }
            }
            else if (type is "response.completed" or "response.incomplete") { terminal = item.Object("response").CloneObject(); break; }
        }
        if (terminal is null) throw new EndOfStreamException("Responses stream ended before a terminal response. No tool was executed.");
        if (terminal.ReadText("status") is "failed" or "cancelled") throw new InvalidOperationException("The model response did not complete.");
        var items = terminal["output"] as JsonArray ?? new JsonArray(slots.Values.Select(x => (JsonNode?)x.DeepClone()).ToArray());
        var calls = new JsonArray(); var finalText = new StringBuilder();
        foreach (var item in items.OfType<JsonObject>())
        {
            if (item.ReadText("type") == "function_call")
            {
                if (calls.Count >= 64) throw new InvalidDataException("Too many tool calls in one Responses turn.");
                calls.Add(Call(item.RequireText("call_id"),item.RequireText("name"),ParseToolInput(item.ReadText("arguments","{}"))));
            }
            else if (item.ReadText("type") == "message") foreach (var block in (item["content"] as JsonArray ?? []).OfType<JsonObject>()) if (block.ReadText("type") == "output_text") finalText.Append(block.ReadText("text"));
        }
        if (output.Length == 0 && finalText.Length > 0) { output.Append(finalText); delta(finalText.ToString()); }
        return new(output.ToString(),calls,terminal.ReadText("status") == "incomplete" ? "length" : "stop",terminal["usage"]?.DeepClone(),State(model,"output",items));
    }
    private static JsonObject ParseToolInput(string text)
    {
        if (text.Length == 0) return new JsonObject();
        return JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("A model tool call did not contain a JSON object.");
    }
    private static void RequireSuccess(HttpResponseMessage response,string provider)
    {
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"{provider} endpoint returned HTTP {(int)response.StatusCode}. Check its model identifier, credentials, protocol, and generation settings.");
    }
    private static async IAsyncEnumerable<JsonObject> JsonEventsAsync(HttpResponseMessage response,[EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            var json = await ReadBoundedJsonAsync(stream,ct);
            if (json is JsonObject single) yield return single;
            else if (json is JsonArray array) foreach (var item in array.OfType<JsonObject>()) yield return item;
            else throw new InvalidDataException("Provider returned an unsupported JSON body.");
            yield break;
        }
        using var reader = new StreamReader(stream); var data = new StringBuilder();
        var lines = new BoundedLineReader(reader,4_194_304);
        while (await lines.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("data:",StringComparison.Ordinal))
            {
                var payload = line[5..].TrimStart();
                if (data.Length + payload.Length + Environment.NewLine.Length > 4_194_304) throw new InvalidDataException("Provider stream event exceeds its limit.");
                data.AppendLine(payload);
            }
            if (line.Length != 0 || data.Length == 0) continue;
            var text = data.ToString().Trim(); data.Clear(); if (text == "[DONE]") yield break;
            if (JsonNode.Parse(text) is JsonObject item) yield return item;
        }
        if (data.Length > 0 && data.ToString().Trim() != "[DONE]" && JsonNode.Parse(data.ToString()) is JsonObject last) yield return last;
    }
}
