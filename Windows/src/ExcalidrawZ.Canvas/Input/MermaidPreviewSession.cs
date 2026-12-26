namespace ExcalidrawZ.Canvas.Input;

public enum MermaidPreviewStatus { Empty, Pending, Ready, Failed }
public sealed record MermaidPreviewRequest(long Revision, string Source);

public sealed class MermaidPreviewSession
{
    public string Source { get; private set; } = string.Empty;
    public long Revision { get; private set; }
    public MermaidPreviewStatus Status { get; private set; }
    public bool CanInsert => Status == MermaidPreviewStatus.Ready && Source.Length > 0;

    public bool UpdateSource(string text)
    {
        string source = text.Trim();
        if (source == Source) return false;
        Source = source;
        Invalidate();
        return true;
    }

    public void Invalidate()
    {
        Revision++;
        Status = Source.Length == 0 ? MermaidPreviewStatus.Empty : MermaidPreviewStatus.Pending;
    }

    public MermaidPreviewRequest CreateRequest() => new(Revision, Source);

    public bool Complete(MermaidPreviewRequest request, bool succeeded)
    {
        if (request.Revision != Revision || request.Source != Source || Source.Length == 0) return false;
        Status = succeeded ? MermaidPreviewStatus.Ready : MermaidPreviewStatus.Failed;
        return true;
    }
}
