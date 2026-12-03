using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace ExcalidrawZ.Domain.Tests;
[TestClass]
public sealed class ScreenAnnotationRegionGeometryTests
{
    [TestMethod]
    public void CaptureRegionMovesAndResizesAllEightHandlesInsideViewport()
    {
        ScreenAnnotationViewportArea start = new(200, 150, 400, 300);
        foreach (string handle in new[] { "n", "s", "e", "w", "nw", "ne", "sw", "se", "move" })
        {
            var small = ScreenAnnotationRegionGeometry.Drag(start, handle, 10000, 10000, 1200, 800);
            var large = ScreenAnnotationRegionGeometry.Drag(start, handle, -10000, -10000, 1200, 800);
            Assert.IsTrue(small.IsInside(1200, 800) && large.IsInside(1200, 800));
            Assert.IsTrue(small.Width >= 120 && small.Height >= 80 && large.Width >= 120 && large.Height >= 80);
        }
        Assert.AreEqual(new ScreenAnnotationViewportArea(220, 180, 400, 300), ScreenAnnotationRegionGeometry.Drag(start, "move", 20, 30, 1200, 800));
        var tiny = ScreenAnnotationRegionGeometry.Initial(90, 60); Assert.IsTrue(tiny.IsInside(90, 60));
    }
}
