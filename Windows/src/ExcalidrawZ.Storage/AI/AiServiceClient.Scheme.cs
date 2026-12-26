using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

public sealed record AiSchemeProfile(string Id, string Name, int Rank, bool Visible, bool Allowed,
    bool SupportsImageInput = true, string? ModelId = null, int? MaxContextTokens = null);

public sealed record AiScheme(string Id, string Kind, string DefaultProfileId, IReadOnlyList<AiSchemeProfile> Profiles);

public sealed partial class AiServiceClient
{
    public async Task<AiScheme> GetSchemeAsync(string id, CancellationToken token = default)
    {
        ValidateSchemeId(id);
        var value = await GetAsync("schemes/" + id, token).ConfigureAwait(false);
        if (value["id"]?.GetValue<string>() != id || value["kind"]?.GetValue<string>() is not ("conversation" or "image") ||
            value["defaultProfileID"]?.GetValue<string>() is not { } defaultId || value["profiles"] is not JsonArray profiles)
            throw new IOException("The AI service returned an invalid scheme.");
        var options = profiles.OfType<JsonObject>().Select(profile => new AiSchemeProfile(
            profile["id"]?.GetValue<string>() ?? "", profile["name"]?.GetValue<string>() ?? "",
            profile["rank"]?.GetValue<int>() ?? 0, profile["isVisible"]?.GetValue<bool>() == true,
            profile["access"]?["allowed"]?.GetValue<bool>() != false,
            profile["capabilities"]?["supportsImageInput"]?.GetValue<bool>() ?? AiModelCapabilities.SupportsImages(profile["modelID"]?.GetValue<string>()),
            profile["modelID"]?.GetValue<string>(),
            profile["capabilities"]?["maxContextTokens"]?.GetValue<int>() ??
                AiModelCapabilities.ContextWindow(profile["modelID"]?.GetValue<string>()))).OrderBy(profile => profile.Rank).ToArray();
        foreach (var profile in options) ValidateSchemeId(profile.Id);
        return new(id, value["kind"]!.GetValue<string>(), defaultId, options);
    }

    // LLMKit checks both resources before starting any inference or preparing attachments.
    // There is no host subscription policy for managed AI on Windows. The server decision is required.
    private async Task<string?> PrepareSchemeAsync(string schemeId, string? profileId, bool byok, CancellationToken token)
    {
        var scheme = await GetSchemeAsync(schemeId, token).ConfigureAwait(false);
        if (!byok)
        {
            profileId ??= scheme.DefaultProfileId;
            ValidateSchemeId(profileId);
            if (!scheme.Profiles.Any(profile => profile.Id == profileId)) throw new IOException("The selected AI model profile is unavailable.");
        }

        string billingSource = byok ? "byok" : "platform";
        await EvaluateSchemeAccessAsync("inference", "chat", null, billingSource, token).ConfigureAwait(false);
        await EvaluateSchemeAccessAsync(scheme.Kind == "conversation" ? "agent" : "image-scene", scheme.Id, profileId, billingSource, token).ConfigureAwait(false);
        return profileId;
    }

    public async Task CheckSchemeAccessAsync(string schemeId, string? profileId, bool byok, CancellationToken token = default) =>
        _ = await PrepareSchemeAsync(schemeId, profileId, byok, token).ConfigureAwait(false);

    private async Task EvaluateSchemeAccessAsync(string kind, string id, string? profileId, string billingSource, CancellationToken token)
    {
        using var request = await RequestAsync(HttpMethod.Post, "access/evaluate", token).ConfigureAwait(false);
        JsonObject resource = new() { ["kind"] = kind, ["id"] = id, ["action"] = "invoke", ["billingSource"] = billingSource };
        if (profileId is not null) resource["modelProfileID"] = profileId;
        request.Content = JsonContent.Create(resource);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var decision = TryObject(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        if (decision?["allowed"]?.GetValue<bool>() != true) throw InferenceError(HttpStatusCode.Forbidden);
    }

    public IAsyncEnumerable<JsonObject> StreamSchemeAsync(string schemeId, string? profileId, JsonObject turn, CancellationToken token = default) =>
        StreamSchemeCoreAsync(schemeId, profileId, turn, null, null, null, token);

    public IAsyncEnumerable<JsonObject> StreamByokSchemeAsync(string schemeId, string model, AiByokConfiguration configuration, string apiKey,
        JsonObject turn, CancellationToken token = default) =>
        StreamSchemeCoreAsync(schemeId, null, turn, model, configuration, AiByokConfiguration.ValidateKey(apiKey), token);

    private async IAsyncEnumerable<JsonObject> StreamSchemeCoreAsync(string schemeId, string? profileId, JsonObject turn,
        string? byokModel, AiByokConfiguration? byokConfiguration, string? byokKey,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        if (byokModel is not null) _ = byokConfiguration!.ResolveModel(byokModel);
        profileId = await PrepareSchemeAsync(schemeId, profileId, byok: byokModel is not null, token).ConfigureAwait(false);
        using var request = await RequestAsync(HttpMethod.Post, byokModel is null ? "schemes/stream" : "schemes/byok/stream", token).ConfigureAwait(false);
        if (byokModel is not null) ApplyByokHeaders(request, byokConfiguration!, byokKey!);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Content = JsonContent.Create(SchemeBody(schemeId, profileId, turn, byokModel));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using StreamReader reader = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
        StringBuilder data = new();
        string? eventName = null;
        bool hasData = false;
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                if (eventName is not (null or "message" or "error") || (!hasData && eventName is not null)) throw InvalidSchemeEvent();
                if (!hasData) continue;
                string payload = data.ToString();
                if (payload == "[DONE]" && eventName != "error") yield break;
                var chunk = TryObject(payload) ?? throw InvalidSchemeEvent();
                if (chunk["error"] is JsonObject overflow && AiContextOverflowException.Matches(overflow)) throw new AiContextOverflowException();
                if (chunk["error"] is JsonObject error && error["code"] is JsonValue code && code.TryGetValue<int>(out int status))
                    throw InferenceError((HttpStatusCode)status);
                if (eventName == "error" || !IsSchemeChunk(chunk)) throw InvalidSchemeEvent();
                data.Clear(); hasData = false; eventName = null;
                yield return chunk;
                continue;
            }
            if (line[0] == ':') continue;
            int delimiter = line.IndexOf(':');
            string field = delimiter < 0 ? line : line[..delimiter];
            string value = delimiter < 0 ? "" : line[(delimiter + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            switch (field)
            {
                case "event": eventName = value; break;
                case "data":
                    if (hasData) data.Append('\n');
                    data.Append(value); hasData = true;
                    if (data.Length > 48 * 1024 * 1024) throw InvalidSchemeEvent();
                    break;
                case "id": case "retry": break;
                default: throw InvalidSchemeEvent();
            }
        }
        throw new IOException("The AI response was interrupted. Please try again.");
    }

    public async Task<JsonObject> ChatByokAsync(string model, AiByokConfiguration configuration, string apiKey, JsonObject body, CancellationToken token = default)
    {
        _ = configuration.ResolveModel(model);
        string key = AiByokConfiguration.ValidateKey(apiKey);
        await EvaluateSchemeAccessAsync("inference", "chat", null, "byok", token).ConfigureAwait(false);
        using var request = await RequestAsync(HttpMethod.Post, "chat/byok", token).ConfigureAwait(false);
        ApplyByokHeaders(request, configuration, key);
        var payload = body.DeepClone().AsObject();
        payload["model"] = model;
        return await ChatResponseAsync(request, payload, token, byok: true).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListByokModelsAsync(AiByokConfiguration configuration, string apiKey, CancellationToken token = default)
    {
        string key = AiByokConfiguration.ValidateKey(apiKey);
        // This LLMKit discovery route uses the named connection and does not run inference.
        using var request = await RequestAsync(HttpMethod.Post, "chat/byok/models", token).ConfigureAwait(false);
        ApplyByokHeaders(request, configuration, key);
        request.Content = JsonContent.Create(new JsonObject());
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var result = TryObject(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        if (result?["error"] is JsonObject error && error["code"] is JsonValue code && code.TryGetValue<int>(out int status))
            throw InferenceError((HttpStatusCode)status);
        if (result?["data"] is not JsonArray { Count: <= 10_000 } catalog)
            throw new IOException("The AI service returned an invalid model list.");
        HashSet<string> models = new(StringComparer.Ordinal);
        foreach (var node in catalog)
        {
            if (node is not JsonObject model || model["id"] is not JsonValue id || !id.TryGetValue<string>(out string? value) || value is null)
                throw new IOException("The AI service returned an invalid model ID.");
            AiByokConfiguration.ValidateModel(value);
            models.Add(value);
        }
        return models.ToArray();
    }

    private static void ApplyByokHeaders(HttpRequestMessage request, AiByokConfiguration configuration, string key)
    {
        request.Headers.Add("X-LLM-BYOK-Configuration", Convert.ToBase64String(Encoding.UTF8.GetBytes(configuration.ServerConfiguration().ToJsonString())));
        request.Headers.Add("X-LLM-BYOK-Key", key);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
    }

    private static JsonObject SchemeBody(string schemeId, string? profileId, JsonObject turn, string? byokModel = null)
    {
        JsonObject scheme = new() { ["schemeID"] = schemeId };
        if (profileId is not null) scheme["profileID"] = profileId;
        JsonObject result = new()
        {
            ["scheme"] = scheme,
            ["messages"] = turn["messages"]?.DeepClone() ?? new JsonArray(),
            ["parameters"] = turn["parameters"]?.DeepClone() ?? new JsonObject(),
        };
        if (byokModel is not null) result["byokModelID"] = byokModel;
        foreach (string key in new[] { "metadata", "tools" })
            if (turn[key] is { } value) result[key] = value.DeepClone();
        return result;
    }

    private static bool IsSchemeChunk(JsonObject value) =>
        (value.ContainsKey("consumed") && value.ContainsKey("remains")) ||
        value["role"]?.GetValue<string>() == "assistant";

    private static IOException InvalidSchemeEvent() => new("The AI response could not be read. Please try again.");

    private static void ValidateSchemeId(string id)
    {
        if (id is "." or ".." || id.Length is < 1 or > 128 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ':')))
            throw new ArgumentException("The AI scheme or profile ID is invalid.");
    }
}
