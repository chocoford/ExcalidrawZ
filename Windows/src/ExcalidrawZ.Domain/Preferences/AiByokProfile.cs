namespace ExcalidrawZ.Domain.Preferences;

public sealed record AiByokProfile(string Id, string Name, string Provider, string BaseUrl, string Model,
    bool WebSearchEnabled = false, string? WebSearchAdapter = null);
