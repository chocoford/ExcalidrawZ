namespace ExcalidrawZ.Canvas.Synchronization;

public sealed class DocumentCoverCache<TImage> where TImage : class
{
    public TImage? Image { get; private set; }
    public string? Theme { get; private set; }
    public long Revision { get; private set; }

    public void Invalidate()
    {
        Revision++;
        Theme = null;
        // Retain the last complete image until a current render replaces it.
    }

    public void Clear()
    {
        Revision++; Theme = null; Image = null;
    }

    public bool TryUpdate(TImage image, string theme, long revision, bool supersedePendingRenders = false)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(theme);
        if (revision != Revision) return false;
        if (supersedePendingRenders) Revision++;

        Image = image;
        Theme = theme;
        return true;
    }
}
