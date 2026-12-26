namespace ExcalidrawZ.Canvas.Input;

public enum PdfPreviewFit { Page, Width, Custom }

public static class PdfPreviewLayout
{
    public const double MinimumZoom = 0.01;
    public const double MaximumZoom = 4;
    public const uint MaximumRasterDimension = 4096;

    public static double Fit(double pageWidth, double pageHeight, double viewportWidth, double viewportHeight, PdfPreviewFit mode)
    {
        ValidatePage(pageWidth, pageHeight);
        if (!double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight) || viewportWidth <= 0 || viewportHeight <= 0) return 1;
        double zoom = mode == PdfPreviewFit.Width ? viewportWidth / pageWidth
            : Math.Min(viewportWidth / pageWidth, viewportHeight / pageHeight);
        return Math.Clamp(zoom, MinimumZoom, MaximumZoom);
    }

    public static (uint Width, uint Height) RasterSize(double pageWidth, double pageHeight, double zoom, double displayScale)
    {
        ValidatePage(pageWidth, pageHeight);
        if (!double.IsFinite(zoom) || zoom <= 0 || !double.IsFinite(displayScale) || displayScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(zoom));
        double scale = Math.Min(zoom * displayScale, MaximumRasterDimension / Math.Max(pageWidth, pageHeight));
        return ((uint)Math.Clamp(Math.Ceiling(pageWidth * scale), 1, MaximumRasterDimension),
            (uint)Math.Clamp(Math.Ceiling(pageHeight * scale), 1, MaximumRasterDimension));
    }

    public static double CenteredOffset(double pageLength, double viewportLength, double oldOffset, double oldZoom, double newZoom)
    {
        double center = pageLength * oldZoom <= viewportLength ? pageLength / 2 : (oldOffset + viewportLength / 2) / oldZoom;
        return Math.Clamp(center * newZoom - viewportLength / 2, 0, Math.Max(0, pageLength * newZoom - viewportLength));
    }

    private static void ValidatePage(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
    }
}
