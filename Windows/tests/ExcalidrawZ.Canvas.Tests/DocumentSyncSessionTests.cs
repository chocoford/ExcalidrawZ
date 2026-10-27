using ExcalidrawZ.Canvas.Synchronization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class DocumentSyncSessionTests
{
    [TestMethod]
    public void ResetAfterAnUnconfirmedSwitchRejectsBothOldSaveTargetsAndLateLoadReplies()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "first-open");
        session.TryConfirmLoad("first-open", "first");
        var previousSave = session.CaptureSaveTarget("first")!;
        session.BeginLoad("target", "target-open");
        session.Reset();

        Assert.IsNull(session.LoadedFileId);
        Assert.IsFalse(session.CanPersist(previousSave));
        Assert.IsNull(session.CaptureSaveTarget("first"));
        Assert.IsFalse(session.TryConfirmLoad("target-open", "target"));
        Assert.IsFalse(session.MarkChanged("first", 1));
        Assert.IsFalse(session.MarkChanged("target", 2));
    }

    [TestMethod]
    public void ConfirmLoadRejectsAStaleRequest()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "11111111-1111-1111-1111-111111111111");
        session.BeginLoad("second", "22222222-2222-2222-2222-222222222222");

        bool confirmed = session.TryConfirmLoad(
            "11111111-1111-1111-1111-111111111111",
            "first");

        Assert.IsFalse(confirmed);
        Assert.IsNull(session.LoadedFileId);
    }

    [TestMethod]
    public void DirtyChangeMustMatchConfirmedFile()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "11111111-1111-1111-1111-111111111111");
        session.TryConfirmLoad("11111111-1111-1111-1111-111111111111", "first");

        Assert.IsFalse(session.MarkChanged("second", 4));
        Assert.IsTrue(session.MarkChanged("first", 5));
        Assert.IsTrue(session.IsDirty);
    }

    [TestMethod]
    public void OlderSnapshotDoesNotClearNewerDirtyRevision()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "11111111-1111-1111-1111-111111111111");
        session.TryConfirmLoad("11111111-1111-1111-1111-111111111111", "first");
        session.MarkChanged("first", 10);
        DocumentSaveTarget target = session.CaptureSaveTarget("first")!;
        session.MarkChanged("first", 11);

        Assert.IsFalse(session.MarkCommitted(target, 10));
        Assert.IsTrue(session.IsDirty);
    }

    [TestMethod]
    public void CheckpointActionsCannotUseTheOldGenerationAfterReloadingTheSameFile()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("drawing", "first-open");
        session.TryConfirmLoad("first-open", "drawing");
        var oldTarget = session.CaptureSaveTarget("drawing")!;
        session.BeginLoad("drawing", "restored-open");
        Assert.IsFalse(session.CanPersist(oldTarget));
        session.TryConfirmLoad("restored-open", "drawing");
        Assert.IsFalse(session.CanPersist(oldTarget));
        Assert.IsTrue(session.CanPersist(session.CaptureSaveTarget("drawing")!));
    }
}
