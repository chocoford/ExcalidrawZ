namespace ExcalidrawZ.Domain.Documents;

public static class ScreenAnnotationRegionGeometry
{
    public static ScreenAnnotationViewportArea Initial(double width, double height) => Clamp(new((width - Math.Max(320, width * .56)) / 2,
        (height - Math.Max(220, height * .56)) / 2, Math.Max(320, width * .56), Math.Max(220, height * .56)), width, height);

    public static ScreenAnnotationViewportArea Clamp(ScreenAnnotationViewportArea area, double width, double height)
    {
        double w = Math.Clamp(area.Width, 0, width);
        double h = Math.Clamp(area.Height, 0, height);
        return new(Math.Clamp(area.X, 0, width - w), Math.Clamp(area.Y, 0, height - h), w, h);
    }

    /// <param name="handle">nw/n/ne/e/se/s/sw/w, or move for any border.</param>
    public static ScreenAnnotationViewportArea Drag(ScreenAnnotationViewportArea start, string handle, double dx, double dy, double width, double height)
    {
        if (handle == "move") return Clamp(start with { X = start.X + dx, Y = start.Y + dy }, width, height);
        // The Windows region picker accepts smaller areas. Keep them intact until resized.
        double minimumWidth = Math.Min(start.Width, 120);
        double minimumHeight = Math.Min(start.Height, 80);
        double left = start.X, top = start.Y, right = start.X + start.Width, bottom = start.Y + start.Height;
        if (handle.Contains('w')) left = Math.Clamp(left + dx, 0, right - minimumWidth);
        if (handle.Contains('e')) right = Math.Clamp(right + dx, left + minimumWidth, width);
        if (handle.Contains('n')) top = Math.Clamp(top + dy, 0, bottom - minimumHeight);
        if (handle.Contains('s')) bottom = Math.Clamp(bottom + dy, top + minimumHeight, height);
        return new(left, top, right - left, bottom - top);
    }
}
