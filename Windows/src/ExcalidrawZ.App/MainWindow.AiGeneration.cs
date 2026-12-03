using System.Text.Json.Nodes;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<string> GenerateLatexAsync(string prompt, CancellationToken token)
    {
        await StartAiServiceOnlyAsync();
        var configuration = await aiClient!.AgentConfigurationAsync(AiAgentId, token);
        var config = configuration["data"] as JsonObject ?? configuration;
        string model = PrivateServiceConfiguration.Read("AI_GENERATION_MODEL", config["defaultModel"]?.GetValue<string>() ?? "");
        if (model.Length == 0) throw new IOException("No generation model is available.");
        if (config["modelProfiles"] is JsonArray profiles && !profiles.OfType<JsonObject>().Any(profile => profile["model"]?.GetValue<string>() == model && AiModelAllowed(profile)))
            throw new IOException("The generation model is not available for the current plan.");
        JsonArray messages = [new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "system", ["content"] = "You convert user requests into LaTeX math expressions for MathJax SVG rendering. Return only raw LaTeX. Do not use Markdown fences, explanations, or surrounding delimiters. Prefer concise, valid MathJax-compatible LaTeX." },
            new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "user", ["content"] = prompt }];
        var result = await aiClient.ChatAsync(new JsonObject { ["model"] = model, ["messages"] = messages, ["metadata"] = new JsonObject { ["source"] = "math_input" } }, token);
        string text = result["content"]?.GetValue<string>()?.Trim() ?? "";
        if (text.StartsWith("```", StringComparison.Ordinal)) { int line = text.IndexOf('\n'); if (line >= 0) text = text[(line + 1)..]; if (text.TrimEnd().EndsWith("```", StringComparison.Ordinal)) text = text.TrimEnd()[..^3].Trim(); }
        foreach (var (start, end) in new[] { ("\\[", "\\]"), ("\\(", "\\)"), ("$$", "$$"), ("$", "$") })
            if (text.StartsWith(start, StringComparison.Ordinal) && text.EndsWith(end, StringComparison.Ordinal) && text.Length >= start.Length + end.Length) { text = text[start.Length..^end.Length].Trim(); break; }
        return text.Length is > 0 and <= 100000 ? text : throw new IOException("The AI service returned no usable formula.");
    }
}
