namespace ExcalidrawZ.Canvas.Input;

public enum PdfInsertMode { Viewer, Tiles }
public enum PdfInsertDirection { Vertical, Horizontal }
public readonly record struct PdfInsertPageSize(double Width, double Height);
public readonly record struct PdfInsertPageRect(double X, double Y, double Width, double Height);
public sealed record PdfInsertPreviewLayout(IReadOnlyList<PdfInsertPageRect> Pages, double Width, double Height);

public static class PdfInsertLayout
{
    public const int MaximumInputBytes = 20 * 1024 * 1024;
    public const int MaximumViewerPages = 10_000;
    public const int MaximumTilePages = 100;
    public const int MaximumTileBytes = 32 * 1024 * 1024;
    public const double TileWidth = 400;
    private const double Padding = 16;
    private const double Gap = 32;

    public static string? ValidateTiles(IReadOnlyList<PdfInsertPageSize> pages, double itemsPerLine)
    {
        if (!double.IsFinite(itemsPerLine) || itemsPerLine != Math.Truncate(itemsPerLine) || itemsPerLine is < 1 or > 10)
            return "Enter a whole number from 1 to 10 for pages per row or column.";
        if (pages.Count > MaximumTilePages) return "Page images supports up to 100 pages. Choose PDF viewer for this document.";
        if (pages.Any(page => !IsValid(page) || TileWidth * page.Height / page.Width > 10_000))
            return "A page has unsupported image dimensions. Choose PDF viewer for this document.";
        return pages.Count == 0 ? "Choose a PDF file first." : null;
    }

    public static PdfInsertPreviewLayout Arrange(IReadOnlyList<PdfInsertPageSize> pages, PdfInsertMode mode,
        PdfInsertDirection direction, int itemsPerLine, double viewportWidth, double viewportHeight)
    {
        if (!Enum.IsDefined(mode) || !Enum.IsDefined(direction) || itemsPerLine is < 1 or > 10 ||
            pages.Any(page => !IsValid(page))) throw new ArgumentOutOfRangeException(nameof(pages));
        double availableWidth = double.IsFinite(viewportWidth) && viewportWidth > 0 ? viewportWidth : 400;
        double availableHeight = double.IsFinite(viewportHeight) && viewportHeight > 0 ? viewportHeight : 400;
        if (pages.Count == 0) return new([], availableWidth, availableHeight);
        double width = Math.Clamp(availableWidth - Padding * 2, 48, 400);
        if (mode == PdfInsertMode.Tiles)
        {
            int count = Math.Min(itemsPerLine, pages.Count);
            double span = direction == PdfInsertDirection.Horizontal ? availableWidth : availableHeight;
            double units = count;
            if (direction == PdfInsertDirection.Vertical)
                units = pages.Chunk(itemsPerLine).Max(group => group.Sum(page => page.Height / page.Width));
            width = Math.Clamp((span - Padding * 2 - Gap * (count - 1)) / units, 48, 240);
        }
        List<PdfInsertPageRect> result = new(pages.Count);
        double x = Padding, y = Padding, groupHeight = 0;
        for (int index = 0; index < pages.Count; index++)
        {
            double height = width * pages[index].Height / pages[index].Width;
            result.Add(new(x, y, width, height));
            groupHeight = Math.Max(groupHeight, height);
            bool wrap = (index + 1) % itemsPerLine == 0;
            if (mode == PdfInsertMode.Viewer) y += height + Gap;
            else if (direction == PdfInsertDirection.Vertical)
            {
                if (wrap) { x += width + Gap; y = Padding; }
                else y += height + Gap;
            }
            else if (wrap) { x = Padding; y += groupHeight + Gap; groupHeight = 0; }
            else x += width + Gap;
        }
        double extentWidth = result.Max(page => page.X + page.Width) + Padding;
        double extentHeight = result.Max(page => page.Y + page.Height) + Gap;
        double centerOffset = Math.Max(0, (availableWidth - extentWidth) / 2);
        if (centerOffset > 0)
            for (int index = 0; index < result.Count; index++) result[index] = result[index] with { X = result[index].X + centerOffset };
        return new(result, Math.Max(availableWidth, extentWidth), Math.Max(availableHeight, extentHeight));
    }

    private static bool IsValid(PdfInsertPageSize page) => double.IsFinite(page.Width) && double.IsFinite(page.Height) && page.Width > 0 && page.Height > 0;
}
