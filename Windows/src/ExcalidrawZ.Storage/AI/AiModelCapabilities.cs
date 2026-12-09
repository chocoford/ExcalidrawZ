namespace ExcalidrawZ.Storage.AI;

public static class AiModelCapabilities
{
    // macOS-pinned LLMCore SupportedModel catalog. Unknown models have no advertised capabilities.
    private static readonly Dictionary<string, (bool Images, int Context)> Models = new(StringComparer.Ordinal)
    {
        ["openai/gpt-5.5"] = (true, 1_050_000), ["openai/gpt-5.4"] = (true, 1_050_000),
        ["openai/gpt-4o"] = (true, 128_000), ["openai/gpt-4o-mini"] = (true, 128_000), ["openai/gpt-4o-latest"] = (true, 128_000),
        ["openai/gpt-3.5-turbo"] = (false, 16_385),
        ["anthropic/claude-opus-4.7"] = (true, 1_000_000), ["anthropic/claude-opus-4.6"] = (true, 1_000_000),
        ["anthropic/claude-sonnet-4.6"] = (true, 1_000_000), ["anthropic/claude-haiku-4.5"] = (true, 200_000),
        ["deepseek/deepseek-chat"] = (false, 163_840), ["deepseek/deepseek-v4.1-flash-1017"] = (true, 1_048_576),
        ["mistral-7b-instruct"] = (false, 2824), ["mixtral-8x7b-instruct"] = (false, 2824),
        ["google/gemini-3.1-pro-preview"] = (true, 1_048_576), ["google/gemini-3-flash-preview"] = (true, 1_048_576),
        ["google/gemini-2.5-flash-image-preview:free"] = (true, 32_768), ["google/gemini-2.5-flash-image-preview"] = (true, 32_768),
        ["google/gemini-3.1-flash-image-preview"] = (true, 32_768), ["minimax/minimax-m3"] = (true, 1_048_576),
        ["minimax/minimax-m2.7"] = (true, 196_608), ["minimax/minimax-m2.5"] = (true, 196_608), ["minimax/minimax-m2"] = (true, 196_608),
        ["moonshotai/kimi-k2.6"] = (true, 32_768), ["qwen/qwen3.6-plus"] = (true, 1_000_000),
        ["tencent/hy3-preview"] = (false, 262_144), ["xiaomi/mimo-v2.5-pro"] = (false, 1_048_576), ["xiaomi/mimo-v2.5"] = (true, 1_048_576),
    };

    public static bool SupportsImages(string? model, AiByokConfiguration? configuration = null) =>
        Resolve(model, configuration)?.Images == true;

    public static int? ContextWindow(string? model, AiByokConfiguration? configuration = null) =>
        Resolve(model, configuration)?.Context;

    private static (bool Images, int Context)? Resolve(string? model, AiByokConfiguration? configuration)
    {
        if (model is null) return null;
        if (Models.TryGetValue(model, out var capabilities)) return capabilities;
        if (configuration?.Preset is not { } preset) return null;
        if (preset.Id == "openai" && model is "chatgpt-4o-latest" or "gpt-4o-latest") return Models["openai/gpt-4o-latest"];
        if (preset.Prefix is { } prefix)
            foreach (var (known, value) in Models)
                if (known.StartsWith(prefix, StringComparison.Ordinal) && configuration.ResolveModel(known) == model) return value;
        return null;
    }
}
