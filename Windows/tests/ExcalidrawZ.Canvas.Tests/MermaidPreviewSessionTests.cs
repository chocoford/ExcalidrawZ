using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class MermaidPreviewSessionTests
{
    [TestMethod]
    public void InsertionRequiresSuccessfulPreviewOfTheCurrentDefinition()
    {
        MermaidPreviewSession session = new();
        Assert.IsFalse(session.CanInsert);
        session.UpdateSource("graph TD; A-->B");
        Assert.IsFalse(session.CanInsert);
        Assert.IsTrue(session.Complete(session.CreateRequest(), succeeded: true));
        Assert.IsTrue(session.CanInsert);
        session.UpdateSource("graph TD; B-->C");
        Assert.IsFalse(session.CanInsert);
    }

    [TestMethod]
    public void ClearingInputImmediatelyInvalidatesAnInFlightPreview()
    {
        MermaidPreviewSession session = new();
        session.UpdateSource("graph TD; A-->B");
        var request = session.CreateRequest();
        session.UpdateSource(" \n\t ");
        Assert.IsFalse(session.Complete(request, succeeded: true));
        Assert.AreEqual(MermaidPreviewStatus.Empty, session.Status);
        Assert.IsFalse(session.CanInsert);
    }

    [TestMethod]
    public void ReturningToAnEarlierDefinitionDoesNotAcceptItsOldResult()
    {
        MermaidPreviewSession session = new();
        session.UpdateSource("graph TD; A-->B");
        var old = session.CreateRequest();
        session.UpdateSource("graph TD; B-->C");
        session.UpdateSource("graph TD; A-->B");
        Assert.IsFalse(session.Complete(old, succeeded: true));
        Assert.IsFalse(session.CanInsert);
        Assert.IsTrue(session.Complete(session.CreateRequest(), succeeded: true));
        Assert.IsTrue(session.CanInsert);
    }

    [TestMethod]
    public void LateFailureDoesNotReplaceANewerSuccessfulPreview()
    {
        MermaidPreviewSession session = new();
        session.UpdateSource("graph TD; A-->B");
        var old = session.CreateRequest();
        session.UpdateSource("graph TD; B-->C");
        session.Complete(session.CreateRequest(), succeeded: true);
        Assert.IsFalse(session.Complete(old, succeeded: false));
        Assert.IsTrue(session.CanInsert);
    }

    [TestMethod]
    public void ParseFailureKeepsTheDefinitionAndAllowsACorrectedPreview()
    {
        MermaidPreviewSession session = new();
        session.UpdateSource("invalid");
        session.Complete(session.CreateRequest(), succeeded: false);
        Assert.AreEqual("invalid", session.Source);
        Assert.AreEqual(MermaidPreviewStatus.Failed, session.Status);
        Assert.IsFalse(session.CanInsert);
        session.UpdateSource("graph TD; A-->B");
        session.Complete(session.CreateRequest(), succeeded: true);
        Assert.IsTrue(session.CanInsert);
    }

    [TestMethod]
    public void SurroundingWhitespaceDoesNotDiscardAnOtherwiseCurrentPreview()
    {
        MermaidPreviewSession session = new();
        session.UpdateSource("graph TD; A-->B");
        session.Complete(session.CreateRequest(), succeeded: true);
        Assert.IsFalse(session.UpdateSource(" \ngraph TD; A-->B\n "));
        Assert.IsTrue(session.CanInsert);
    }

    [TestMethod]
    public void LayoutInvalidationRequiresAFreshPreview()
    {
        MermaidPreviewSession session = new();
        session.UpdateSource("graph TD; A-->B");
        var request = session.CreateRequest();
        session.Complete(request, succeeded: true);
        session.Invalidate();
        Assert.IsFalse(session.CanInsert);
        Assert.IsFalse(session.Complete(request, succeeded: true));
    }
}
