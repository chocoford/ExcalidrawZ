using System.Text.Json;
using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class AnnotationSelectionTests
{
    private static void AssertControls(string kind, params string[] expected) =>
        CollectionAssert.AreEqual(expected, AnnotationSelection.Controls(kind).ToArray());
    [TestMethod]
    public void ContextsExposeTheSameOrderedPropertiesAsMac()
    {
        AssertControls("shape", "strokeColor", "backgroundColor", "fillStyle", "strokeWidthKey", "strokeStyle", "roughness", "roundness", "opacity");
        AssertControls("text", "strokeColor", "fontFamily", "fontSize", "textAlign", "opacity");
        AssertControls("freedraw", "strokeColor", "strokeWidthKey", "strokeVariability", "opacity");
        AssertControls("arrowWithText", "strokeColor", "strokeWidthKey", "strokeStyle", "roughness", "arrowType", "startArrowhead", "endArrowhead", "fontFamily", "fontSize", "textAlign", "opacity");
        AssertControls("media", "opacity");
        foreach (string context in new[] { "shapeWithText", "arrowWithText", "mixedWithText" })
            Assert.AreEqual("fontFamily,fontSize,textAlign,opacity", string.Join(",", AnnotationSelection.Controls(context).TakeLast(4)));
        Assert.IsFalse(AnnotationSelection.Controls("mixed").Contains("fontFamily"));
    }

    [TestMethod]
    public void HudCentersAboveSelectionWithFortyPointGapAndFallsBelowNearTop()
    {
        Assert.AreEqual((250d, 110d), new AnnotationSelectionBounds(300, 200, 200, 100).PanelOrigin(300, 50, 1200, 800));
        Assert.AreEqual((250d, 160d), new AnnotationSelectionBounds(300, 20, 200, 100).PanelOrigin(300, 50, 1200, 800));
        Assert.AreEqual((12d, 12d), new AnnotationSelectionBounds(-900, -200, 20, 20).PanelOrigin(300, 50, 1200, 800));
        Assert.AreEqual((888d, 738d), new AnnotationSelectionBounds(1300, 1000, 20, 20).PanelOrigin(300, 50, 1200, 800));
    }

    [TestMethod]
    public void EmptySelectionOrActiveInteractionCannotPresentHud()
    {
        var payload = JsonSerializer.SerializeToElement(new { contextId = "annotation", selectionKey = "annotation:1", kind = "shape",
            elementIds = (string[])["rect"], boundTextIds = (string[])["label"], settings = new { currentItemOpacity = 80 },
            bounds = new { x = 20, y = 30, width = 100, height = 60 }, isInteracting = false });
        var selection = AnnotationSelection.Parse(payload)!;
        Assert.IsTrue(selection.CanPresent);
        Assert.IsFalse((selection with { IsInteracting = true }).CanPresent);
        Assert.IsFalse((selection with { Bounds = null }).CanPresent);
        Assert.IsFalse((selection with { ElementIds = [] }).CanPresent);
        Assert.AreEqual("label", selection.BoundTextIds.Single());
        Assert.IsNull(AnnotationSelection.Parse(JsonSerializer.SerializeToElement(new { contextId = "annotation" })));
    }
}
