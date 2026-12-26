namespace ExcalidrawZ.Canvas.Hosting;

/// <summary>Identifies a new canvas document load, including reconnecting a disconnected room.</summary>
public sealed class CanvasDocumentNavigation
{
    private ulong? navigationId;

    public CanvasDocumentNavigation(Uri page, string? roomId = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        UriBuilder target = new(page);
        // Changing only #room performs same-document navigation and does not rerun the bridge bootstrap.
        string query = target.Query.TrimStart('?');
        target.Query = (query.Length == 0 ? "" : query + "&") + $"canvasSession={Guid.NewGuid():N}";
        target.Fragment = roomId is null ? string.Empty :
            "room=" + Uri.EscapeDataString(roomId).Replace("%2C", ",", StringComparison.OrdinalIgnoreCase);
        DocumentUri = target.Uri;
    }

    public Uri DocumentUri { get; }

    public bool MatchesSource(string source) => Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
        string.Equals(uri.GetLeftPart(UriPartial.Query), DocumentUri.GetLeftPart(UriPartial.Query), StringComparison.Ordinal);

    public bool IsTrustedOrigin(string source) => Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
        string.Equals(uri.GetLeftPart(UriPartial.Authority), DocumentUri.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal);

    public bool TryStart(string source, ulong id)
    {
        if (!MatchesSource(source)) return false;
        navigationId = id;
        return true;
    }

    public bool IsCurrent(ulong id) => navigationId == id;
}
