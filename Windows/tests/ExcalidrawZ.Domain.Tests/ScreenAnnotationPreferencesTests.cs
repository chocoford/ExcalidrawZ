using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class ScreenAnnotationPreferencesTests
{
    [TestMethod]
    public void SaveDestinationsRememberIndependentFormatsAndCopiesAreIsolated()
    {
        ScreenAnnotationPreferences preferences = new();
        preferences.SelectDestination("clipboard"); Assert.AreEqual("png", preferences.Format);
        preferences.Format = "jpeg";
        preferences.Quality = "compact";
        preferences.SelectDestination("my-files"); Assert.AreEqual("raw", preferences.Format);
        Assert.AreEqual("balanced", preferences.Quality);
        preferences.SelectDestination("clipboard"); Assert.AreEqual("jpeg", preferences.Format);
        Assert.AreEqual("compact", preferences.Quality);
        var copy = preferences.Copy(); copy.SelectDestination("location"); copy.Format = "raw";
        Assert.AreEqual("clipboard", preferences.Destination);
        Assert.IsFalse(preferences.FormatsByDestination.ContainsKey("location"));
    }

    [TestMethod]
    public void InvalidSaveOptionsAndOffscreenPlacementsAreNormalized()
    {
        AppPreferences preferences = new()
        {
            AnnotationSave = new() { Destination = "unknown", Format = "pdf", Quality = "invalid" },
            AnnotationToolbarPlacements = new()
            {
                ["valid"] = new(0.5, 0.75), ["invalid"] = new(double.NaN, 1), ["offscreen"] = new(3, -2),
            },
        };
        preferences.Normalize();
        Assert.AreEqual("my-files", preferences.AnnotationSave.Destination);
        Assert.AreEqual("raw", preferences.AnnotationSave.Format);
        Assert.AreEqual("balanced", preferences.AnnotationSave.Quality);
        Assert.HasCount(1, preferences.AnnotationToolbarPlacements);
        Assert.IsTrue(preferences.AnnotationToolbarPlacements.ContainsKey("valid"));
    }

    [TestMethod]
    [DataRow(3840, 2160, 1920d, 1080d, "original", 1d)]
    [DataRow(3840, 2160, 1920d, 1080d, "balanced", 0.75d)]
    [DataRow(3840, 2160, 1920d, 1080d, "compact", 0.5d)]
    [DataRow(7680, 4320, 3840d, 2160d, "balanced", 0.4d)]
    [DataRow(1280, 720, 1920d, 1080d, "balanced", 1d)]
    public void RasterQualityMatchesMacDensityAndLongEdgeLimitsWithoutUpscaling(int width, int height,
        double logicalWidth, double logicalHeight, string quality, double expected)
    {
        double scale = ScreenAnnotationImagePolicy.Scale((uint)width, (uint)height, logicalWidth, logicalHeight, quality);
        Assert.AreEqual(expected, scale, 0.000001);
    }

    [TestMethod]
    public void FlattenedJpegDrawingsKeepTheCorrectEmbeddedMimeType()
    {
        byte[] image = [255, 216, 255, 217];
        var document = ImageDrawingFactory.Create(image, 1280, 720, mimeType: "image/jpeg");
        var file = document.Root.GetProperty("files").EnumerateObject().Single().Value;
        Assert.AreEqual("image/jpeg", file.GetProperty("mimeType").GetString());
        StringAssert.StartsWith(file.GetProperty("dataURL").GetString(), "data:image/jpeg;base64,");
    }
}
