using ExcalidrawZ.Domain.Preferences;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

// Protocol presets from LLMBYOKConfiguration in the macOS 3.0.1 LLMCore pin.
public sealed record AiByokPreset(string Id, string Name, string BaseUrl, string? Prefix = null)
{
    public static IReadOnlyList<AiByokPreset> All { get; } =
    [
        new("openai", "OpenAI", "https://api.openai.com/v1/", "openai/"),
        new("anthropic", "Anthropic", "https://api.anthropic.com/v1/", "anthropic/"),
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/", "google/"),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1/"),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/", "deepseek/"),
        new("xai", "xAI (Grok)", "https://api.x.ai/v1/", "x-ai/"),
        new("mistral", "Mistral AI", "https://api.mistral.ai/v1/", "mistralai/"),
        new("groq", "Groq", "https://api.groq.com/openai/v1/"),
        new("together", "Together AI", "https://api.together.ai/v1/"),
        new("moonshot", "Moonshot / Kimi (International)", "https://api.moonshot.ai/v1/", "moonshotai/"),
        new("moonshot-china", "Moonshot / Kimi (China)", "https://api.moonshot.cn/v1/", "moonshotai/"),
        new("dashscope", "Alibaba Cloud / Qwen (China)", "https://dashscope.aliyuncs.com/compatible-mode/v1/", "qwen/"),
        new("dashscope-international", "Alibaba Cloud / Qwen (Singapore)", "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/", "qwen/"),
        new("minimax", "MiniMax (International)", "https://api.minimax.io/v1/"),
        new("minimax-china", "MiniMax (China)", "https://api.minimax.cn/v1/"),
        new("siliconflow", "SiliconFlow", "https://api.siliconflow.cn/v1/"),
    ];
}

public sealed class AiByokConfiguration
{
    private readonly AiByokProfile profile;

    public AiByokConfiguration(AiByokProfile profile)
    {
        this.profile = profile;
        Preset = AiByokPreset.All.FirstOrDefault(item => item.Id == profile.Provider);
        if (Preset is null && profile.Provider != "custom") throw new ArgumentException("The BYOK provider is unknown.");
        if (!Uri.TryCreate(profile.BaseUrl, UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttps || parsed.Host.Length == 0 || parsed.UserInfo.Length != 0 ||
            parsed.Query.Length != 0 || parsed.Fragment.Length != 0 || profile.BaseUrl.Contains('%') ||
            profile.BaseUrl.Contains('\\'))
            throw new ArgumentException("BYOK requires an HTTPS API root without URL credentials, query or fragment.");
        Endpoint = new Uri(parsed.AbsoluteUri.TrimEnd('/') + "/");
        if (Preset is not null && Endpoint != new Uri(Preset.BaseUrl))
            throw new ArgumentException("Choose Custom to use a different API root.");
    }

    public Uri Endpoint { get; }
    public AiByokPreset? Preset { get; }
    public string? AuxiliaryModel => Preset?.Id == "openrouter" ? "deepseek/deepseek-v4.1-flash-1017" : null;
    public string? EnabledWebSearch => profile.WebSearchEnabled
        ? ResolveSearchAdapter(profile.Provider, profile.WebSearchAdapter) ?? throw new ArgumentException("This connection has no compatible search protocol.")
        : null;

    public static IReadOnlyList<(string Name, string Id)> SearchAdapters { get; } =
    [
        ("OpenRouter", "openrouter_server_tool"), ("OpenAI", "openai_search_options"),
        ("DashScope", "dashscope_enable_search"), ("Groq", "groq_browser_search"),
    ];

    public static string? ResolveSearchAdapter(string provider, string? customAdapter = null) => provider switch
    {
        "openrouter" => "openrouter_server_tool",
        "openai" => "openai_search_options",
        "dashscope" or "dashscope-international" => "dashscope_enable_search",
        "groq" => "groq_browser_search",
        "custom" when SearchAdapters.Any(adapter => adapter.Id == customAdapter) => customAdapter,
        _ => null,
    };

    public string? WebSearchPrompt => EnabledWebSearch switch
    {
        "openrouter_server_tool" => "OpenRouter's hosted web search tool is included in this request.",
        "openai_search_options" => "This request enables OpenAI's provider-hosted search through web_search_options.",
        "dashscope_enable_search" => "This request enables DashScope's provider-hosted search through enable_search.",
        "groq_browser_search" => "Groq's hosted browser_search tool is included in this request.",
        _ => null,
    };

    internal void ApplyWebSearch(JsonObject payload)
    {
        string? tool = EnabledWebSearch switch
        {
            "openrouter_server_tool" => "openrouter:web_search",
            "groq_browser_search" => "browser_search",
            _ => null,
        };
        if (tool is not null)
        {
            var tools = payload["tools"] as JsonArray;
            if (tools is null) payload["tools"] = tools = [];
            tools.Add(new JsonObject { ["type"] = tool });
        }
        else if (EnabledWebSearch == "openai_search_options") payload["web_search_options"] = new JsonObject();
        else if (EnabledWebSearch == "dashscope_enable_search") payload["enable_search"] = true;
    }

    public string ResolveModel(string model)
    {
        if (Preset?.Id == "openai" && model is "openai/gpt-4o-latest" or "gpt-4o-latest") model = "chatgpt-4o-latest";
        if (Preset?.Prefix is { } prefix && model.StartsWith(prefix, StringComparison.Ordinal)) model = model[prefix.Length..];
        if (Preset?.Id == "anthropic") model = model.Replace('.', '-');
        ValidateModel(model);
        return model;
    }

    internal static void ValidateModel(string model)
    {
        if (model.Length is < 1 or > 512 || model.Any(character => character is < '!' or > '~'))
            throw new ArgumentException("A BYOK model ID must contain 1–512 printable ASCII characters.");
    }

    public static string ValidateKey(string apiKey)
    {
        string key = apiKey.Trim();
        if (key.Length is < 1 or > 4096 || key.Any(character => character is < '!' or > '~'))
            throw new ArgumentException("The BYOK API key is missing or invalid.");
        return key;
    }

    internal JsonObject ServerConfiguration()
    {
        string? provider = Preset?.Id;
        JsonObject aliases = provider == "openai"
            ? new() { ["openai/gpt-4o-latest"] = "chatgpt-4o-latest", ["gpt-4o-latest"] = "chatgpt-4o-latest" }
            : new();
        JsonObject mapping = new() { ["aliases"] = aliases, ["replacePeriodsWithHyphens"] = provider == "anthropic" };
        if (Preset?.Prefix is { } prefix) mapping["stripPrefix"] = prefix;

        JsonObject options = new()
        {
            ["includeUsage"] = provider != "mistral", ["sendStoreFalse"] = provider == "openai",
            ["tokenLimitParameter"] = "max_tokens", ["preserveGoogleThoughtSignatures"] = provider == "gemini",
            ["openRouterExtensions"] = provider == "openrouter", ["supportsImageGeneration"] = provider == "openrouter",
            ["requiresDoneMarker"] = true,
        };
        if (provider == "anthropic") options["outputTokenLimit"] = 8192;
        if (AuxiliaryModel is { } auxiliary) options["auxiliaryModel"] = auxiliary;
        // Platform-enhanced calls use the service's own search tools.
        return new()
        {
            ["version"] = 1, ["baseURL"] = Endpoint.AbsoluteUri, ["apiFormat"] = "chat_completions",
            ["modelMapping"] = mapping, ["options"] = options,
            ["modelDiscovery"] = new JsonObject { ["path"] = "models", ["format"] = provider == "anthropic" ? "anthropic" : "openai" },
        };
    }
}
