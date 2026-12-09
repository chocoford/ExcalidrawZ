using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

/// <summary>LLMKit direct Chat Completions transport, with no platform credential or fallback.</summary>
public sealed class AiByokClient(HttpClient http, AiByokConfiguration configuration)
{
    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken token = default)
    {
        List<string> models = [];
        HashSet<string> seen = new(StringComparer.Ordinal), cursors = new(StringComparer.Ordinal);
        string? cursor = null;
        bool anthropic = configuration.Preset?.Id == "anthropic";
        for (int page = 0; page < 20; page++)
        {
            string query = !anthropic ? "" : cursor is null ? "?limit=1000" : "?limit=1000&after_id=" + Uri.EscapeDataString(cursor);
            using var request = Request(HttpMethod.Get, "models" + query, apiKey, anthropic);
            using var response = await SendAsync(request, token).ConfigureAwait(false);
            var result = await ReadObjectAsync(response, 4 * 1024 * 1024, token).ConfigureAwait(false);
            if (result["data"] is not JsonArray data || data.Count > 10_000) throw InvalidResponse();
            foreach (JsonNode? item in data)
            {
                string id = item?["id"]?.GetValue<string>() ?? throw InvalidResponse();
                AiByokConfiguration.ValidateModel(id);
                if (seen.Add(id)) models.Add(id);
                if (models.Count > 10_000) throw InvalidResponse();
            }
            if (result["has_more"]?.GetValue<bool>() != true) return models;
            cursor = result["last_id"]?.GetValue<string>();
            if (!anthropic || data.Count == 0 || string.IsNullOrEmpty(cursor) || !cursors.Add(cursor)) throw InvalidResponse();
            AiByokConfiguration.ValidateModel(cursor);
        }
        throw InvalidResponse();
    }

    public async IAsyncEnumerable<JsonObject> StreamAsync(string apiKey, string model, JsonArray messages, JsonArray? tools,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        using var request = InferenceRequest(apiKey, model, messages, tools, stream: true);
        using var response = await SendAsync(request, token).ConfigureAwait(false);
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            throw InvalidResponse();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using StreamReader reader = new(stream, Encoding.UTF8);
        StringBuilder frame = new(), content = new();
        SortedDictionary<int, JsonObject> calls = [];
        string id = Guid.NewGuid().ToString("N");
        string? finish = null;
        int argumentLength = 0;
        JsonNode? usage = null;
        bool done = false;
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.Length > 8 * 1024 * 1024) throw InvalidResponse();
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (frame.Length > 0) frame.Append('\n');
                frame.Append(line.AsSpan(5).TrimStart());
                if (frame.Length > 8 * 1024 * 1024) throw InvalidResponse();
                continue;
            }
            if (line.Length != 0 || frame.Length == 0) continue;
            string data = frame.ToString();
            frame.Clear();
            if (data == "[DONE]") { done = true; break; }
            var chunk = JsonNode.Parse(data)?.AsObject() ?? throw InvalidResponse();
            if (chunk["error"] is JsonObject error)
                throw AiContextOverflowException.Matches(error) ? new AiContextOverflowException() : InvalidResponse();
            if (chunk["usage"] is { } nextUsage) usage = nextUsage.DeepClone();
            if (chunk["choices"] is not JsonArray choices || choices.Count > 1) throw InvalidResponse();
            if (choices.Count == 0) continue;
            var choice = choices[0] ?? throw InvalidResponse();
            var delta = choice["delta"] as JsonObject ?? throw InvalidResponse();
            if (delta["role"] is { } role && role.GetValue<string>() != "assistant") throw InvalidResponse();
            if (finish is not null && (delta["content"] is not null || delta["tool_calls"] is not null)) throw InvalidResponse();
            content.Append(delta["content"]?.GetValue<string>() ?? delta["refusal"]?.GetValue<string>());
            if (content.Length > 8 * 1024 * 1024) throw InvalidResponse();
            if (delta["tool_calls"] is JsonArray parts)
            {
                foreach (JsonNode? part in parts)
                {
                    int index = part?["index"]?.GetValue<int>() ?? throw InvalidResponse();
                    if (index is < 0 or >= 128) throw InvalidResponse();
                    if (!calls.TryGetValue(index, out var call)) calls[index] = call = new();
                    if (part?["id"] is { } callId) call["id"] = callId.DeepClone();
                    if (part?["function"] is JsonObject function)
                    {
                        if (function["name"] is { } name) call["name"] = (call["name"]?.GetValue<string>() ?? "") + name.GetValue<string>();
                        if (function["arguments"] is { } args)
                        {
                            string fragment = args.GetValue<string>();
                            argumentLength += fragment.Length;
                            if (argumentLength > 8 * 1024 * 1024) throw InvalidResponse();
                            call["arguments"] = (call["arguments"]?.GetValue<string>() ?? "") + fragment;
                        }
                    }
                    CopyProviderMetadata(part, call);
                }
            }
            if (choice["finish_reason"] is { } reason) finish = reason.GetValue<string>();
            yield return new JsonObject { ["id"] = id, ["role"] = "assistant", ["content"] = content.ToString() };
        }
        HashSet<string> ids = new(StringComparer.Ordinal);
        if (!done || !Finished(finish, calls.Count) || calls.Values.Any(call =>
            call["id"]?.GetValue<string>() is not { Length: > 0 } callId || !ids.Add(callId) || string.IsNullOrEmpty(call["name"]?.GetValue<string>())))
            throw new IOException("The model stream ended without a complete response.");
        yield return new JsonObject
        {
            ["id"] = id, ["role"] = "assistant", ["content"] = content.ToString(),
            ["toolCalls"] = new JsonArray(calls.Values.Select(call => call.DeepClone()).ToArray()), ["usage"] = usage,
        };
    }

    public async Task<JsonObject> ChatAsync(string apiKey, string model, JsonArray messages, CancellationToken token = default)
    {
        using var request = InferenceRequest(apiKey, model, messages, null, stream: false);
        using var response = await SendAsync(request, token).ConfigureAwait(false);
        var result = await ReadObjectAsync(response, 16 * 1024 * 1024, token).ConfigureAwait(false);
        if (result["choices"] is not JsonArray { Count: 1 } choices ||
            choices[0]?["finish_reason"]?.GetValue<string>() != "stop" || choices[0]?["message"] is not JsonObject message)
            throw InvalidResponse();
        return new() { ["content"] = (message["content"] ?? message["refusal"])?.DeepClone() };
    }

    private static bool Finished(string? reason, int calls) => reason == (calls == 0 ? "stop" : "tool_calls");

    private HttpRequestMessage InferenceRequest(string key, string model, JsonArray messages, JsonArray? tools, bool stream)
    {
        var request = Request(HttpMethod.Post, "chat/completions", key);
        string? provider = configuration.Preset?.Id;
        bool google = provider == "gemini";
        JsonObject body = new()
        {
            ["model"] = configuration.ResolveModel(model), ["messages"] = ConvertMessages(messages, google), ["stream"] = stream,
        };
        if (provider == "openai") body["store"] = false;
        if (provider == "anthropic") body["max_tokens"] = 8192;
        if (stream && provider != "mistral") body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (tools is { Count: > 0 })
            body["tools"] = new JsonArray(tools.Select(tool => (JsonNode)new JsonObject { ["type"] = "function", ["function"] = tool?.DeepClone() }).ToArray());
        // LLMKit excludes hosted search from auxiliary requests, including summaries and formulas.
        if (stream) configuration.ApplyWebSearch(body);
        request.Content = JsonContent.Create(body);
        if (stream) request.Headers.Accept.ParseAdd("text/event-stream");
        return request;
    }

    private static JsonArray ConvertMessages(JsonArray messages, bool google)
    {
        JsonArray wire = [], toolImages = [];
        void FlushImages()
        {
            if (toolImages.Count == 0) return;
            toolImages.Insert(0, new JsonObject { ["type"] = "text", ["text"] = "Images returned by the preceding tool calls:" });
            wire.Add(new JsonObject { ["role"] = "user", ["content"] = toolImages.DeepClone() });
            toolImages.Clear();
        }

        foreach (JsonNode? source in messages)
        {
            string role = source?["role"]?.GetValue<string>() ?? throw InvalidResponse();
            if (role != "tool") FlushImages();
            string? text = source?["content"]?.GetValue<string>();
            var item = new JsonObject { ["role"] = role, ["content"] = text };
            JsonArray images = [];
            if (source?["files"] is JsonArray files)
                foreach (JsonNode? file in files)
                {
                    string? value = file?["data"]?.GetValue<string>();
                    if (file?["type"]?.GetValue<string>() != "base64EncodedImage" || value is null ||
                        !value.StartsWith("data:image/", StringComparison.Ordinal))
                        throw new IOException("The direct provider route requires embedded image attachments.");
                    images.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = value } });
                }
            if (role == "tool")
            {
                item["tool_call_id"] = source?["toolCallId"]?.DeepClone() ?? throw InvalidResponse();
                item["content"] = text ?? "";
                foreach (var image in images) toolImages.Add(image?.DeepClone());
            }
            else if (role == "user" && images.Count > 0)
            {
                if (!string.IsNullOrEmpty(text)) images.Insert(0, new JsonObject { ["type"] = "text", ["text"] = text });
                item["content"] = images;
            }
            if (role == "assistant" && source?["toolCalls"] is JsonArray calls && calls.Count > 0)
                item["tool_calls"] = new JsonArray(calls.Select(call =>
                {
                    var encoded = new JsonObject { ["id"] = call?["id"]?.DeepClone(), ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = call?["name"]?.DeepClone(), ["arguments"] = call?["arguments"]?.DeepClone() ?? JsonValue.Create("{}") } };
                    if (google && call?["providerMetadata"]?["google.thought_signature"] is { } signature)
                        encoded["extra_content"] = new JsonObject { ["google"] = new JsonObject { ["thought_signature"] = signature.DeepClone() } };
                    return (JsonNode)encoded;
                }).ToArray());
            wire.Add(item);
        }
        FlushImages();
        return wire;
    }

    private static void CopyProviderMetadata(JsonNode? part, JsonObject call)
    {
        if (part?["extra_content"]?["google"]?["thought_signature"] is { } signature)
            call["providerMetadata"] = new JsonObject { ["google.thought_signature"] = signature.DeepClone() };
    }

    private HttpRequestMessage Request(HttpMethod method, string path, string key, bool anthropicCatalog = false)
    {
        key = AiByokConfiguration.ValidateKey(key);
        var request = new HttpRequestMessage(method, new Uri(configuration.Endpoint, path));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (anthropicCatalog)
        {
            request.Headers.Add("x-api-key", key);
            request.Headers.Add("anthropic-version", "2023-06-01");
        }
        else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false); }
        catch (HttpRequestException) { throw new IOException("Could not connect to the selected model service."); }
        if (response.IsSuccessStatusCode) return response;
        int status = (int)response.StatusCode;
        using (response)
        {
            if (status is 400 or 413 or 422 && await AiContextOverflowException.MatchesAsync(response, token).ConfigureAwait(false))
                throw new AiContextOverflowException();
        }
        throw new IOException($"The selected model service returned HTTP {status}.");
    }

    private static async Task<JsonObject> ReadObjectAsync(HttpResponseMessage response, int limit, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using MemoryStream bytes = new();
        var buffer = new byte[16_384];
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > limit) throw InvalidResponse();
            bytes.Write(buffer, 0, read);
        }
        return JsonNode.Parse(bytes.GetBuffer().AsSpan(0, (int)bytes.Length))?.AsObject() ?? throw InvalidResponse();
    }

    private static IOException InvalidResponse() => new("The selected model service returned an invalid response.");
}
