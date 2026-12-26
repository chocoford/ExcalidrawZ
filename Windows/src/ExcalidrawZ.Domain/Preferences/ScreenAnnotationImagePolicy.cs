namespace ExcalidrawZ.Domain.Preferences;

public static class ScreenAnnotationImagePolicy
{
    public static double Scale(uint width, uint height, double logicalWidth, double logicalHeight, string quality)
    {
        if (width == 0 || height == 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (quality == "original") return 1;
        double density = Math.Max(width / Math.Max(1, logicalWidth), height / Math.Max(1, logicalHeight));
        double pixelsPerPoint = quality == "compact" ? 1 : 1.5;
        double longEdge = quality == "compact" ? 1920 : 3072;
        return Math.Min(1, Math.Min(pixelsPerPoint / Math.Max(1, density), longEdge / Math.Max(width, height)));
    }

    public static double JpegCompression(string quality) => quality switch { "original" => 0.92, "compact" => 0.78, _ => 0.86 };
}
