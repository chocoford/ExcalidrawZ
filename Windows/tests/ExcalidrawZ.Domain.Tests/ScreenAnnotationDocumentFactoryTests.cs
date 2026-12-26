using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class ScreenAnnotationDocumentFactoryTests
{
    [TestMethod]
    [DataRow(1d, 0d, 0d, 1d)]
    [DataRow(0.5d, -120d, 64d, 2d)]
    [DataRow(2d, 99d, -11d, 1.5d)]
    public void ExportAlignsBackgroundAndMarksAtTheCurrentCameraAndDpi(double zoom, double scrollX, double scrollY, double dpi)
    {
        const double width = 1200, height = 800;
        JsonObject snapshot = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject();
        snapshot["appState"] = new JsonObject { ["zoom"] = new JsonObject { ["value"] = zoom }, ["scrollX"] = scrollX, ["scrollY"] = scrollY };
        snapshot["elements"]!.AsArray().Add(new JsonObject { ["id"] = "mark", ["type"] = "rectangle", ["x"] = 100d, ["y"] = 70d, ["index"] = "a0" });
        string original = snapshot.ToJsonString();
        var result = ScreenAnnotationDocumentFactory.Create(snapshot, [1, 2, 3], (uint)(width * dpi), (uint)(height * dpi), width, height);
        JsonObject image = result["elements"]![0]!.AsObject();
        double exportZoom = result["appState"]!["zoom"]!["value"]!.GetValue<double>();
        Assert.AreEqual(0, (image["x"]!.GetValue<double>() + scrollX) * exportZoom, 0.0001);
        Assert.AreEqual(0, (image["y"]!.GetValue<double>() + scrollY) * exportZoom, 0.0001);
        Assert.AreEqual(width * dpi, image["width"]!.GetValue<double>() * exportZoom, 0.0001);
        Assert.AreEqual(height * dpi, image["height"]!.GetValue<double>() * exportZoom, 0.0001);
        Assert.AreEqual((100 + scrollX) * zoom * dpi, (result["elements"]![1]!["x"]!.GetValue<double>() + scrollX) * exportZoom, 0.0001);
        Assert.IsTrue(image["locked"]!.GetValue<bool>());
        Assert.IsNotNull(result["files"]![image["fileId"]!.ToString()]);
        Assert.AreEqual(original, snapshot.ToJsonString(), "Export must leave the live scene and its undo history untouched.");
    }

    [TestMethod]
    [DataRow(1d, 1d)]
    [DataRow(1.5d, 0.5d)]
    [DataRow(2d, 2d)]
    public void SmallRegionExportsOnlyItsOwnPixelsWithCorrectMarkOffsets(double dpi, double zoom)
    {
        const int physicalWidth = 2400, physicalHeight = 1600;
        var area = ScreenAnnotationViewportArea.FromPixels(900, 700, 100, 20, physicalWidth, physicalHeight,
            physicalWidth / dpi, physicalHeight / dpi);
        JsonObject snapshot = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject();
        snapshot["appState"] = new JsonObject { ["zoom"] = new JsonObject { ["value"] = zoom }, ["scrollX"] = 17d, ["scrollY"] = -9d };
        // This annotation is 8 physical pixels right and 6 down from the region's top-left.
        snapshot["elements"]!.AsArray().Add(new JsonObject { ["id"] = "inside", ["type"] = "rectangle",
            ["x"] = (area.X + 8 / dpi) / zoom - 17, ["y"] = (area.Y + 6 / dpi) / zoom + 9 });
        string original = snapshot.ToJsonString();
        var document = ScreenAnnotationDocumentFactory.Create(snapshot, [4, 5, 6], 100, 20, physicalWidth / dpi, physicalHeight / dpi, area);
        var state = document["appState"]!;
        double exportZoom = state["zoom"]!["value"]!.GetValue<double>(), scrollX = state["scrollX"]!.GetValue<double>(), scrollY = state["scrollY"]!.GetValue<double>();
        var background = document["elements"]![0]!;
        var mark = document["elements"]![1]!;
        Assert.AreEqual(0, (background["x"]!.GetValue<double>() + scrollX) * exportZoom, 0.00001);
        Assert.AreEqual(0, (background["y"]!.GetValue<double>() + scrollY) * exportZoom, 0.00001);
        Assert.AreEqual(100, background["width"]!.GetValue<double>() * exportZoom, 0.00001);
        Assert.AreEqual(20, background["height"]!.GetValue<double>() * exportZoom, 0.00001);
        Assert.AreEqual(8, (mark["x"]!.GetValue<double>() + scrollX) * exportZoom, 0.00001);
        Assert.AreEqual(6, (mark["y"]!.GetValue<double>() + scrollY) * exportZoom, 0.00001);
        Assert.AreEqual(original, snapshot.ToJsonString());
    }
}
