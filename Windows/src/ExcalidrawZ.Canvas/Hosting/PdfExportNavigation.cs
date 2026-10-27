namespace ExcalidrawZ.Canvas.Hosting;

public sealed class PdfExportNavigation
{
    private ulong? navigationId;

    public Uri DocumentUri { get; } = new($"https://drawing-export.excalidrawz.invalid/{Guid.NewGuid():N}.html");

    public bool IsDocumentUri(string source) => string.Equals(source, DocumentUri.AbsoluteUri, StringComparison.Ordinal);

    public bool TryStart(string source, ulong id)
    {
        if (!IsDocumentUri(source)) return false;
        navigationId = id;
        return true;
    }

    public bool IsCurrent(ulong id) => navigationId == id;
}
