namespace ExcalidrawZ.Canvas.Input;

public readonly record struct TitleBarRegion(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public TitleBarRegion Intersect(TitleBarRegion other)
    {
        int x = Math.Max(X, other.X), y = Math.Max(Y, other.Y);
        return new(x, y, Math.Max(0, Math.Min(Right, other.Right) - x), Math.Max(0, Math.Min(Bottom, other.Bottom) - y));
    }
}

/// <summary>Partitions the title bar into disjoint physical-pixel caption and control regions.</summary>
public sealed record TitleBarDragRegions(TitleBarRegion[] Caption, TitleBarRegion[] Passthrough)
{
    public static TitleBarDragRegions Create(TitleBarRegion titleBar, IEnumerable<TitleBarRegion> controls)
    {
        if (titleBar.Width <= 0 || titleBar.Height <= 0) return new([], []);
        TitleBarRegion[] passthrough = controls.Select(rect => rect.Intersect(titleBar))
            .Where(rect => rect.Width > 0 && rect.Height > 0).Distinct().ToArray();
        List<TitleBarRegion> caption = [titleBar];
        foreach (TitleBarRegion control in passthrough)
        {
            List<TitleBarRegion> remaining = [];
            foreach (TitleBarRegion rect in caption)
            {
                TitleBarRegion overlap = rect.Intersect(control);
                if (overlap.Width <= 0 || overlap.Height <= 0) { remaining.Add(rect); continue; }
                Add(new(rect.X, rect.Y, rect.Width, overlap.Y - rect.Y));
                Add(new(rect.X, overlap.Bottom, rect.Width, rect.Bottom - overlap.Bottom));
                Add(new(rect.X, overlap.Y, overlap.X - rect.X, overlap.Height));
                Add(new(overlap.Right, overlap.Y, rect.Right - overlap.Right, overlap.Height));
            }
            caption = remaining;

            void Add(TitleBarRegion rect) { if (rect.Width > 0 && rect.Height > 0) remaining.Add(rect); }
        }
        return new(caption.ToArray(), passthrough);
    }
}
