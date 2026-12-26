using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

/// <summary>LLMKit-compatible streamed tool loop. The client owns file permissions and tool execution.</summary>
public sealed class AiAgentSession(Func<JsonObject, CancellationToken, IAsyncEnumerable<JsonObject>> stream, int maxSteps = 16,
    Func<CancellationToken, Task<bool>>? compact = null)
{
    public AiAgentSession(AiServiceClient client) : this(client.StreamAsync) { }

    public async Task RunAsync(string model, string agentId, JsonArray messages, JsonArray tools,
        Func<string, JsonObject, CancellationToken, Task<JsonObject>> execute,
        Func<JsonObject, Task> updated, CancellationToken token)
    {
        var available = tools.Select(tool => tool?["name"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        bool recoveredOverflow = false;
        for (int step = 0; step < maxSteps; step++)
        {
            token.ThrowIfCancellationRequested(); JsonObject? accumulated = null;
            var request = new JsonObject { ["model"] = model, ["agentID"] = agentId, ["messages"] = AiConversationContext.ForInference(messages), ["tools"] = tools.DeepClone() };
            try
            {
                await foreach (var chunk in stream(request, token).ConfigureAwait(false))
                {
                    if (chunk.ContainsKey("consumed") && chunk.ContainsKey("remains"))
                    {
                        if (accumulated is not null) accumulated["usage"] = chunk.DeepClone();
                    }
                    else accumulated = Merge(accumulated, chunk);
                    if (accumulated is not null) await updated(accumulated).ConfigureAwait(false);
                }
            }
            catch (AiContextOverflowException) when (!recoveredOverflow && compact is not null)
            {
                if (!await compact(token).ConfigureAwait(false)) throw;
                recoveredOverflow = true;
                step--;
                continue;
            }
            if (accumulated is null) throw new IOException("The AI service returned no message.");
            messages.Add(accumulated.DeepClone());
            if (accumulated["toolCalls"] is not JsonArray calls || calls.Count == 0) return;
            foreach (JsonNode? node in calls)
            {
                token.ThrowIfCancellationRequested(); var call = node?.AsObject() ?? throw new IOException("The AI service returned an invalid tool call.");
                string name = call["name"]?.GetValue<string>() ?? ""; JsonObject result;
                try
                {
                    if (!available.Contains(name)) throw new UnauthorizedAccessException("This tool is not available in the current turn.");
                    var args = JsonNode.Parse(call["arguments"]?.GetValue<string>() ?? "{}")?.AsObject() ?? new JsonObject();
                    if (name == "final_answer")
                    {
                        var answer = new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "assistant", ["content"] = args["answer"]?.GetValue<string>() ?? args["text"]?.GetValue<string>() ?? "" };
                        messages.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "tool", ["toolCallId"] = call["id"]?.GetValue<string>(), ["content"] = "Answer delivered." });
                        messages.Add(answer); await updated(answer).ConfigureAwait(false); return;
                    }
                    result = await execute(name, args, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception) { result = new JsonObject { ["error"] = exception.Message }; }
                var summary = result.DeepClone().AsObject(); summary.Remove("files");
                var proposal = summary["proposal"]?.DeepClone(); summary.Remove("proposal");
                var observation = new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "tool", ["toolCallId"] = call["id"]?.GetValue<string>(), ["content"] = summary.ToJsonString() };
                if (result["files"] is JsonArray images) observation["files"] = images.DeepClone();
                if (proposal is not null) observation["proposal"] = proposal;
                messages.Add(observation); await updated(observation).ConfigureAwait(false);
            }
        }
        throw new IOException("The AI turn reached its tool-call limit. Send another message to continue.");
    }

    public static JsonObject Merge(JsonObject? existing, JsonObject chunk)
    {
        if (existing is null) { var first = chunk.DeepClone().AsObject(); first["id"] ??= Guid.NewGuid().ToString("N"); first["role"] ??= "assistant"; return first; }
        string before = existing["content"]?.GetValue<string>() ?? "", next = chunk["content"]?.GetValue<string>() ?? "";
        if (next.Length > 0) existing["content"] = next.StartsWith(before, StringComparison.Ordinal) ? next : before + next;
        foreach (string property in new[] { "id", "role", "toolCalls", "usage", "providerMetadata" }) if (chunk[property] is { } value) existing[property] = value.DeepClone();
        if (chunk["files"] is JsonArray files)
        {
            var current = existing["files"] as JsonArray ?? new JsonArray(); if (existing["files"] is null) existing["files"] = current;
            foreach (var file in files) current.Add(file?.DeepClone());
        }
        return existing;
    }
}
