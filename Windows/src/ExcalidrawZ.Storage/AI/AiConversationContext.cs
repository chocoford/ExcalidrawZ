using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

public sealed class AiContextOverflowException() : IOException("The AI model's context window is full.")
{
    internal static bool Matches(JsonObject error)
    {
        string message = (error["message"]?.ToString() + " " + error["code"]?.ToString()).ToLowerInvariant();
        return message.Contains("context_length", StringComparison.Ordinal) || message.Contains("context length", StringComparison.Ordinal) ||
            message.Contains("maximum context", StringComparison.Ordinal) || message.Contains("context window", StringComparison.Ordinal) ||
            message.Contains("too many tokens", StringComparison.Ordinal) ||
            (message.Contains("exceed", StringComparison.Ordinal) && (message.Contains("token", StringComparison.Ordinal) || message.Contains("context", StringComparison.Ordinal)));
    }

    internal static async Task<bool> MatchesAsync(HttpResponseMessage response, CancellationToken token)
    {
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
        char[] buffer = new char[64 * 1024];
        int length = await reader.ReadBlockAsync(buffer, token).ConfigureAwait(false);
        try { return JsonNode.Parse(new string(buffer, 0, length)) is JsonObject body && body["error"] is JsonObject error && Matches(error); }
        catch (JsonException) { return false; }
    }
}

public static class AiConversationContext
{
    private const string SummaryPrompt = """
        You are summarizing a conversation between a user and an assistant for context compression.
        Output a concise summary in 3-8 bullet points covering:
        - Key user goals and requests
        - Major decisions / approaches taken
        - Files / entities / state that were discussed or modified
        - Open questions or pending items

        Do NOT include filler, preamble, or follow-up suggestions. Output only the bulleted summary.
        """;

    public static bool IsActive(JsonObject message) => message["isCompactedOut"]?.GetValue<bool>() != true;
    public static bool ContainsImages(JsonArray messages) =>
        messages.OfType<JsonObject>().Any(message => IsActive(message) && message["files"] is JsonArray { Count: > 0 });

    public static bool ShouldCompact(JsonArray messages, int? contextWindow)
    {
        if (contextWindow is not > 0) return false;
        long estimate = 0;
        foreach (var message in messages.OfType<JsonObject>().Where(IsActive))
        {
            estimate += EstimateTokens(message["content"]?.GetValue<string>());
            if (message["toolCalls"] is not JsonArray calls) continue;
            foreach (var call in calls.OfType<JsonObject>())
                estimate += EstimateTokens(call["name"]?.GetValue<string>()) + EstimateTokens(call["arguments"]?.GetValue<string>());
        }
        return estimate >= contextWindow * 0.8;
    }

    private static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int cjk = text.Count(c => c is >= '\u4E00' and <= '\u9FFF' or >= '\u3040' and <= '\u309F' or
            >= '\u30A0' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF');
        if (cjk > text.Length / 2) return text.Length;
        return text.Contains('{') || text.Contains("function", StringComparison.Ordinal) || text.Contains("return ", StringComparison.Ordinal) ||
            text.Contains("import ", StringComparison.Ordinal) || text.Contains("=>", StringComparison.Ordinal) ||
            text.Contains("];", StringComparison.Ordinal) ? text.Length / 2 : text.Length / 4;
    }

    internal static JsonArray ForInference(JsonArray messages)
    {
        JsonArray active = [];
        List<string> unanswered = [];
        foreach (var item in messages.OfType<JsonObject>().Where(IsActive))
        {
            string? role = item["role"]?.GetValue<string>();
            if (role == "tool")
                unanswered.Remove(item["toolCallId"]?.GetValue<string>() ?? "");
            else
                CompleteToolBatch();

            JsonObject message = new();
            foreach (var (key, value) in item)
                if (key != "proposal") message[key] = value?.DeepClone();
            active.Add(message);
            if (role == "assistant" && item["toolCalls"] is JsonArray calls)
            {
                foreach (var call in calls.OfType<JsonObject>())
                    if (call["id"]?.GetValue<string>() is { Length: > 0 } id) unanswered.Add(id);
            }
        }
        CompleteToolBatch();
        return active;

        void CompleteToolBatch()
        {
            // Stopping a turn can leave a partial batch in saved history. Providers still require
            // a response per call. Preserve actual results without replaying any tools.
            foreach (string id in unanswered)
                active.Add(new JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "tool", ["toolCallId"] = id,
                    ["content"] = "No result was recorded for this tool call.",
                });
            unanswered.Clear();
        }
    }

    public static async Task<bool> CompactAsync(JsonArray messages, Func<JsonArray, CancellationToken, Task<JsonObject>> summarize, CancellationToken token)
    {
        var previous = messages.OfType<JsonObject>().Where(message => IsActive(message) && message["role"]?.GetValue<string>() != "system").ToArray();
        if (previous.Length == 0) return false;
        string transcript = string.Join("\n\n", previous.Select(message =>
        {
            string text = message["content"]?.GetValue<string>() ?? "";
            if (message["toolCalls"] is JsonArray calls)
                text += " " + string.Join(", ", calls.OfType<JsonObject>().Select(call =>
                {
                    string arguments = call["arguments"]?.GetValue<string>() ?? "";
                    return $"tool_call {call["name"]}({arguments[..Math.Min(200, arguments.Length)]})";
                }));
            return $"[{message["role"]}] {text}";
        }));
        JsonArray request =
        [
            new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "system", ["content"] = SummaryPrompt },
            new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "user", ["content"] = "Conversation to summarize:\n\n" + transcript },
        ];
        var result = await summarize(request, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        string? summary = result["content"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(summary)) throw new IOException("The AI model returned an empty summary.");

        JsonObject replacement = new()
        {
            ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "user", ["content"] = "[Summary of earlier conversation]\n\n" + summary,
            ["isCompactSummary"] = true,
        };
        foreach (string key in new[] { "inferenceUsage", "citations", "usage" })
            if (result[key] is { } value) replacement[key] = value.DeepClone();
        foreach (var message in previous) message["isCompactedOut"] = true;
        messages.Add(replacement);
        return true;
    }
}
