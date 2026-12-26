using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

public sealed class AiServiceException(HttpStatusCode status, string message) : IOException(message)
{ public HttpStatusCode Status { get; } = status; }

/// <summary>Uses the same LLMServer routes and wire messages as LLMKit.</summary>
public sealed partial class AiServiceClient(HttpClient client, Uri baseUri, Func<CancellationToken, Task<string>> accessToken)
{
    public Task<JsonObject> UserInfoAsync(CancellationToken token = default) => GetAsync("auth", token);
    public Task<JsonObject> CreditsAsync(CancellationToken token = default) => GetAsync("credits", token);
    public Task<JsonObject> ActivityAsync(int page = 1, CancellationToken token = default) => ActivityAsync(page, 20, token);
    public Task<JsonObject> ActivityAsync(int page, int pageSize, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, 100);
        return GetAsync($"credits/transactions?page={page}&pageSize={pageSize}", token);
    }
    public Task<JsonObject> AgentConfigurationAsync(string id, CancellationToken token = default) => GetAsync("domain-agents/config/" + Uri.EscapeDataString(id), token, anonymous: true);

    // LLMKit WebSearchTool: POST /tools/web-search, { arguments: <query> }, direct { result } response.
    public async Task<string> WebSearchAsync(string query, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        using var request = await RequestAsync(HttpMethod.Post, "tools/web-search", token).ConfigureAwait(false);
        request.Content = JsonContent.Create(new { arguments = query });
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var result = JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        return result?["result"]?.GetValue<string>() ?? throw new IOException("The search service returned no result.");
    }

    private async Task<JsonObject> GetAsync(string path, CancellationToken token, bool anonymous = false)
    {
        using var request = await RequestAsync(HttpMethod.Get, path, token, anonymous).ConfigureAwait(false);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false); await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false))?.AsObject() ?? throw new IOException("The AI service returned an empty response.");
    }

    public async IAsyncEnumerable<JsonObject> StreamAsync(JsonObject body, [EnumeratorCancellation] CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Post, "chat/stream", token).ConfigureAwait(false);
        request.Content = JsonContent.Create(body); request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using StreamReader reader = new(stream, Encoding.UTF8); StringBuilder pending = new();
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.Length > 8 * 1024 * 1024) throw new IOException("The AI response chunk is too large.");
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                string data = line[5..].TrimStart(' ');
                if (data == "[DONE]") yield break;
                if (pending.Length > 0) pending.Append('\n'); pending.Append(data);
                if (pending.Length > 8 * 1024 * 1024) throw new IOException("The AI response chunk is too large.");
                JsonObject? value = TryObject(pending.ToString());
                if (value is not null)
                {
                    if (value["error"] is JsonObject error && AiContextOverflowException.Matches(error)) throw new AiContextOverflowException();
                    pending.Clear(); yield return value;
                }
            }
            else if (line.Length == 0 && pending.Length > 0) throw new IOException("The AI service returned an invalid streaming event.");
        }
        if (pending.Length > 0) throw new IOException("The AI response ended before the last event was complete.");
    }

    public async Task<JsonObject> ChatAsync(JsonObject body, CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Post, "chat", token).ConfigureAwait(false);
        return await ChatResponseAsync(request, body, token).ConfigureAwait(false);
    }

    private async Task<JsonObject> ChatResponseAsync(HttpRequestMessage request, JsonObject body, CancellationToken token, bool byok = false)
    {
        request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false); await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false))?.AsObject() ?? throw new IOException("The AI service returned an empty response.");
        if (json["error"] is JsonObject error) throw new IOException((byok ? null : error["message"]?.GetValue<string>()) ?? "The AI request failed.");
        return json["data"]?.DeepClone().AsObject() ?? throw new IOException("The AI service returned no message.");
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string path, CancellationToken token, bool anonymous = false)
    {
        if (baseUri.Scheme != "https" && !(baseUri.Scheme == "http" && baseUri.IsLoopback)) throw new ArgumentException("The AI service address must use HTTPS.");
        var uri = new Uri(new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/"), path);
        var request = new HttpRequestMessage(method, uri);
        if (!anonymous) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await accessToken(token).ConfigureAwait(false));
        return request;
    }
    private static JsonObject? TryObject(string text)
    { try { return JsonNode.Parse(text) as JsonObject; } catch (System.Text.Json.JsonException) { return null; } }
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); if (response.IsSuccessStatusCode) return;
        if ((int)response.StatusCode is 400 or 413 or 422 &&
            await AiContextOverflowException.MatchesAsync(response, token).ConfigureAwait(false)) throw new AiContextOverflowException();
        throw InferenceError(response.StatusCode);
    }

    private static AiServiceException InferenceError(HttpStatusCode status)
    {
        string message = status switch
        {
            HttpStatusCode.Unauthorized => "Sign in to your AI account again.",
            HttpStatusCode.PaymentRequired => "There are not enough AI credits for this request.",
            HttpStatusCode.Forbidden => "Your account does not have access to this AI feature or model.",
            HttpStatusCode.TooManyRequests => "The AI service is busy. Try again in a moment.",
            _ => $"The AI service returned {(int)status}.",
        };
        return new AiServiceException(status, message);
    }
}
