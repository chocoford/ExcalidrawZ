using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.AI;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<string> GenerateLatexAsync(string prompt, CancellationToken token)
    {
        if (SelectedByokProfile is { } byok)
        {
            var provider = new AiByokConfiguration(byok);
            string modelId = provider.AuxiliaryModel ?? byok.Model;
            if (preferencesService.Preferences.AiOptimizedByok)
            {
                await RequireOptimizedByokAsync();
                var body = new JsonObject { ["messages"] = LatexMessages(prompt), ["metadata"] = new JsonObject { ["source"] = "math_input" } };
                return ParseGeneratedLatex(await aiClient!.ChatByokAsync(modelId, provider, ByokKey(byok.Id), body, token));
            }
            var client = new AiByokClient(byokHttp, provider);
            return ParseGeneratedLatex(await client.ChatAsync(ByokKey(byok.Id), modelId, LatexMessages(prompt), token));
        }
        await StartAiServiceOnlyAsync();
        var configuration = await aiClient!.AgentConfigurationAsync(AiAgentId, token);
        var config = configuration["data"] as JsonObject ?? configuration;
        string model = PrivateServiceConfiguration.Read("AI_GENERATION_MODEL", config["defaultModel"]?.GetValue<string>() ?? "");
        if (model.Length == 0) throw new IOException(AppText.Get("NoGenerationModelIsAvailable_a6c83ee"));
        if (config["modelProfiles"] is JsonArray profiles && !profiles.OfType<JsonObject>().Any(profile => profile["model"]?.GetValue<string>() == model && AiModelAllowed(profile)))
            throw new IOException(AppText.Get("TheGenerationModelIsNot_fa72260"));
        var result = await aiClient.ChatAsync(new JsonObject { ["model"] = model, ["messages"] = LatexMessages(prompt), ["metadata"] = new JsonObject { ["source"] = "math_input" } }, token);
        return ParseGeneratedLatex(result);
    }

    private static JsonArray LatexMessages(string prompt) =>
        [new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "system", ["content"] = "You convert user requests into LaTeX math expressions for MathJax SVG rendering. Return only raw LaTeX. Do not use Markdown fences, explanations, or surrounding delimiters. Prefer concise, valid MathJax-compatible LaTeX." },
            new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "user", ["content"] = prompt }];

    private static string ParseGeneratedLatex(JsonObject result)
    {
        string text = result["content"]?.GetValue<string>()?.Trim() ?? "";
        if (text.StartsWith("```", StringComparison.Ordinal)) { int line = text.IndexOf('\n'); if (line >= 0) text = text[(line + 1)..]; if (text.TrimEnd().EndsWith("```", StringComparison.Ordinal)) text = text.TrimEnd()[..^3].Trim(); }
        foreach (var (start, end) in new[] { ("\\[", "\\]"), ("\\(", "\\)"), ("$$", "$$"), ("$", "$") })
            if (text.StartsWith(start, StringComparison.Ordinal) && text.EndsWith(end, StringComparison.Ordinal) && text.Length >= start.Length + end.Length) { text = text[start.Length..^end.Length].Trim(); break; }
        return text.Length is > 0 and <= 100000 ? text : throw new IOException(AppText.Get("TheAIServiceReturnedNo_31dcc3e"));
    }
}
