namespace ExcalidrawZ.Domain.Documents;

/// <summary>An annotation export area in viewport DIPs, independent of its toolbar's screen-sized host.</summary>
public readonly record struct ScreenAnnotationViewportArea(double X, double Y, double Width, double Height)
{
    public static ScreenAnnotationViewportArea FromPixels(int x, int y, int width, int height, int screenWidth, int screenHeight,
        double viewportWidth, double viewportHeight)
    {
        if (screenWidth <= 0 || screenHeight <= 0 || x < 0 || y < 0 || width <= 0 || height <= 0 ||
            (long)x + width > screenWidth || (long)y + height > screenHeight)
            throw new ArgumentOutOfRangeException(nameof(width));
        return new(x * viewportWidth / screenWidth, y * viewportHeight / screenHeight,
            width * viewportWidth / screenWidth, height * viewportHeight / screenHeight);
    }

    public bool IsInside(double width, double height) =>
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height) &&
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= width + 0.001 && Y + Height <= height + 0.001;
}
