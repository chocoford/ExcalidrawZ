using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class SidebarFileReorderSessionTests
{
    private static readonly string[] OriginalOrder = ["a", "b", "c"];
    private static readonly string[] SwappedOrder = ["c", "b", "a", "d"];
    private static readonly string[] InsertBeforeOrder = ["b", "c", "a", "d"];
    private static readonly string[] InsertAfterOrder = ["a", "d", "b", "c"];
    private static readonly string[] AdjacentSwapOrder = ["b", "a", "c"];
    private static readonly string[] SuccessiveSwapOrder = ["b", "c", "a"];
    private static readonly string[] CaseInsensitiveOrder = ["B", "A"];
    private static readonly string[] EdgeThenCenterOrder = ["b", "c", "d", "a"];

    [TestMethod]
    [DataRow(0, SidebarFileDropPlacement.Before)]
    [DataRow(9, SidebarFileDropPlacement.Before)]
    [DataRow(10, SidebarFileDropPlacement.Swap)]
    [DataRow(20, SidebarFileDropPlacement.Swap)]
    [DataRow(30, SidebarFileDropPlacement.Swap)]
    [DataRow(31, SidebarFileDropPlacement.After)]
    [DataRow(40, SidebarFileDropPlacement.After)]
    [DataRow(-2, SidebarFileDropPlacement.Before)]
    [DataRow(42, SidebarFileDropPlacement.After)]
    public void RowCenterSwapsAndEdgesIncludingGapsInsert(int y, SidebarFileDropPlacement expected)
    {
        Assert.AreEqual(expected, SidebarFileReorderSession.GetPlacement(y, 40));
    }

    [TestMethod]
    public void CenterSwapsBothRowsWithoutMovingInterveningFiles()
    {
        SidebarFileReorderSession session = new(["a", "b", "c", "d"], "a");
        Assert.IsTrue(session.Preview("c", SidebarFileDropPlacement.Swap, 100, 80, 40));
        CollectionAssert.AreEqual(SwappedOrder, session.Order.ToArray());
        Assert.IsTrue(session.HasChanges);
    }

    [TestMethod]
    public void BeforeInsertsAboveTargetWhenMovingDown()
    {
        SidebarFileReorderSession session = new(["a", "b", "c", "d"], "a");
        Assert.IsTrue(session.Preview("d", SidebarFileDropPlacement.Before, 122, 120, 40));
        CollectionAssert.AreEqual(InsertBeforeOrder, session.Order.ToArray());
    }

    [TestMethod]
    public void AfterInsertsBelowTargetWhenMovingUp()
    {
        SidebarFileReorderSession session = new(["a", "b", "c", "d"], "d");
        Assert.IsTrue(session.Preview("a", SidebarFileDropPlacement.After, 38, 0, 40));
        CollectionAssert.AreEqual(InsertAfterOrder, session.Order.ToArray());
    }

    [TestMethod]
    public void AdjacentGapDoesNotChangeAnAlreadyCorrectOrder()
    {
        SidebarFileReorderSession session = new(["a", "b", "c"], "b");
        Assert.IsFalse(session.Preview("a", SidebarFileDropPlacement.After, 38, 0, 40));
        Assert.IsFalse(session.Preview("c", SidebarFileDropPlacement.Before, 82, 80, 40));
        Assert.IsFalse(session.HasChanges);
    }

    [TestMethod]
    public void StationaryPointerCannotSwapBackAfterLayoutOrAnimationMovesRows()
    {
        SidebarFileReorderSession session = new(["a", "b", "c"], "a");
        Assert.IsTrue(session.Preview("b", SidebarFileDropPlacement.Swap, 60, 40, 40));
        Assert.IsFalse(session.Preview("b", SidebarFileDropPlacement.Swap, 60, 0, 40));
        Assert.IsFalse(session.Preview("a", SidebarFileDropPlacement.Before, 62, 40, 40));
        CollectionAssert.AreEqual(AdjacentSwapOrder, session.Order.ToArray());
    }

    [TestMethod]
    public void MovingIntoAnotherRowPreviewsTheNextSwap()
    {
        SidebarFileReorderSession session = new(["a", "b", "c"], "a");
        session.Preview("b", SidebarFileDropPlacement.Swap, 60, 40, 40);
        Assert.IsTrue(session.Preview("c", SidebarFileDropPlacement.Swap, 100, 80, 40));
        CollectionAssert.AreEqual(SuccessiveSwapOrder, session.Order.ToArray());
    }

    [TestMethod]
    public void MovingFromAnInsertionEdgeIntoTheRowBodyCanStillSwap()
    {
        SidebarFileReorderSession session = new(["a", "b", "c", "d"], "a");
        Assert.IsTrue(session.Preview("d", SidebarFileDropPlacement.Before, 122, 120, 40));
        Assert.IsFalse(session.Preview("d", SidebarFileDropPlacement.Before, 122, 120, 40));
        Assert.IsTrue(session.Preview("d", SidebarFileDropPlacement.Swap, 140, 120, 40));
        CollectionAssert.AreEqual(EdgeThenCenterOrder, session.Order.ToArray());
    }

    [TestMethod]
    public void ReversingDirectionCanRestoreTheOriginalOrder()
    {
        SidebarFileReorderSession session = new(["a", "b", "c"], "a");
        session.Preview("b", SidebarFileDropPlacement.Swap, 60, 40, 40);
        Assert.IsTrue(session.Preview("b", SidebarFileDropPlacement.Swap, 20, 0, 40));
        Assert.IsFalse(session.HasChanges);
    }

    [TestMethod]
    public void CancellationCanRestoreTheSnapshotWithoutMutatingTheInputOrder()
    {
        string[] input = ["a", "b", "c"];
        SidebarFileReorderSession session = new(input, "a");
        session.Preview("c", SidebarFileDropPlacement.Swap, 100, 80, 40);
        CollectionAssert.AreEqual(OriginalOrder, session.OriginalOrder.ToArray());
        CollectionAssert.AreEqual(input, session.OriginalOrder.ToArray());
    }

    [TestMethod]
    public void PathsAreComparedCaseInsensitively()
    {
        SidebarFileReorderSession session = new(["A", "B"], "a");
        Assert.IsTrue(session.Preview("b", SidebarFileDropPlacement.Swap, 60, 40, 40));
        CollectionAssert.AreEqual(CaseInsensitiveOrder, session.Order.ToArray());
    }

    [TestMethod]
    public void MissingOrSelfTargetsDoNotModifyThePreview()
    {
        SidebarFileReorderSession session = new(["a", "b"], "a");
        Assert.IsFalse(session.Preview("a", SidebarFileDropPlacement.Swap, 20, 0, 40));
        Assert.IsFalse(session.Preview("deleted", SidebarFileDropPlacement.Swap, 60, 40, 40));
        Assert.IsFalse(new SidebarFileReorderSession(["a"], "missing")
            .Preview("a", SidebarFileDropPlacement.Swap, 20, 0, 40));
        Assert.IsFalse(session.HasChanges);
    }

    [TestMethod]
    public void InvalidRowGeometryDoesNotModifyThePreview()
    {
        SidebarFileReorderSession session = new(["a", "b"], "a");
        Assert.IsFalse(session.Preview("b", SidebarFileDropPlacement.Swap, double.NaN, 40, 40));
        Assert.IsFalse(session.Preview("b", SidebarFileDropPlacement.Swap, 60, double.PositiveInfinity, 40));
        Assert.IsFalse(session.Preview("b", SidebarFileDropPlacement.Swap, 60, 40, 0));
        Assert.IsFalse(session.HasChanges);
    }
}
