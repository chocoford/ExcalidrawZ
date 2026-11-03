using System.Text.Json;

namespace ExcalidrawZ.Canvas.Hosting;

public sealed record CanvasEndpointConfiguration(Uri? CollaborationPage)
{
    public static CanvasEndpointConfiguration Load(string path)
    {
        if (!File.Exists(path)) return new(CollaborationPage: null);
        using JsonDocument configuration = JsonDocument.Parse(File.ReadAllText(path));
        if (!configuration.RootElement.TryGetProperty("COLLAB_URL", out JsonElement value) ||
            value.ValueKind is JsonValueKind.Null) return new(CollaborationPage: null);
        if (value.ValueKind is not JsonValueKind.String)
            throw new InvalidDataException("The collaboration page address must be a string.");
        string? address = value.GetString()?.Trim();
        if (string.IsNullOrEmpty(address)) return new(CollaborationPage: null);
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? page) || page.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(page.UserInfo) || !string.IsNullOrEmpty(page.Fragment))
            throw new InvalidDataException("The collaboration page address must be HTTPS, without credentials or a room fragment.");
        return new(page);
    }

    public Uri RequireCollaborationPage() => CollaborationPage ??
        throw new InvalidOperationException("The collaboration page address is missing from this build’s configuration.");
}
