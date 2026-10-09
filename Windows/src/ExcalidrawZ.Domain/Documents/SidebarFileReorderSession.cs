namespace ExcalidrawZ.Domain.Documents;

public enum SidebarFileDropPlacement
{
    Before,
    Swap,
    After,
}

public sealed class SidebarFileReorderSession
{
    private readonly string[] originalOrder;
    private readonly List<string> order;
    private (double Top, double Bottom)? previewSlot;

    public SidebarFileReorderSession(IReadOnlyList<string> paths, string sourcePath)
    {
        originalOrder = paths.ToArray();
        order = paths.ToList();
        SourcePath = sourcePath;
    }

    public string SourcePath { get; }
    public IReadOnlyList<string> OriginalOrder => originalOrder;
    public IReadOnlyList<string> Order => order;
    public bool HasChanges => !order.SequenceEqual(originalOrder, StringComparer.OrdinalIgnoreCase);

    public static SidebarFileDropPlacement GetPlacement(double rowY, double rowHeight) =>
        rowY < rowHeight * 0.25 ? SidebarFileDropPlacement.Before :
        rowY > rowHeight * 0.75 ? SidebarFileDropPlacement.After : SidebarFileDropPlacement.Swap;

    public bool Preview(string targetPath, SidebarFileDropPlacement placement,
        double pointerY, double rowTop, double rowHeight)
    {
        if (!double.IsFinite(pointerY) || !double.IsFinite(rowTop) ||
            !double.IsFinite(rowHeight) || rowHeight <= 0)
        {
            return false;
        }

        // Moving rows must not swap back underneath a stationary drag pointer.
        if (previewSlot is { } slot && pointerY >= slot.Top && pointerY <= slot.Bottom) return false;

        int sourceIndex = order.FindIndex(path => string.Equals(path, SourcePath, StringComparison.OrdinalIgnoreCase));
        int targetIndex = order.FindIndex(path => string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase));
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return false;

        if (placement == SidebarFileDropPlacement.Swap)
        {
            (order[sourceIndex], order[targetIndex]) = (order[targetIndex], order[sourceIndex]);
        }
        else
        {
            int insertionIndex = targetIndex + (placement == SidebarFileDropPlacement.After ? 1 : 0);
            if (sourceIndex < insertionIndex) insertionIndex--;
            if (sourceIndex == insertionIndex) return false;
            string source = order[sourceIndex];
            order.RemoveAt(sourceIndex);
            order.Insert(insertionIndex, source);
        }

        previewSlot = placement switch
        {
            SidebarFileDropPlacement.Before => (Math.Min(rowTop, pointerY), rowTop + rowHeight * 0.25),
            SidebarFileDropPlacement.After => (rowTop + rowHeight * 0.75, Math.Max(rowTop + rowHeight, pointerY)),
            _ => (rowTop, rowTop + rowHeight),
        };
        return true;
    }
}
