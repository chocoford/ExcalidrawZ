using ExcalidrawZ.Canvas.Synchronization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class DocumentSyncSessionTests
{
    [TestMethod]
    public void AppStateOnlySaveCannotMarkPendingDrawingContentAsSaved()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("new-drawing", "open");
        session.TryConfirmLoad("open", "new-drawing");

        // Drawing content awaits a throttled snapshot; panning then schedules an earlier app-state save.
        session.MarkChanged("new-drawing", 1, contentDirty: true);
        session.MarkChanged("new-drawing", 2, contentDirty: false);
        DocumentSaveTarget viewportSave = session.CaptureSaveTarget("new-drawing")!;

        Assert.IsFalse(session.MarkCommitted(viewportSave, snapshotRevision: null, includesContent: false));
        Assert.IsTrue(session.IsDirty, "Switching files must still flush the drawing's elements.");
        Assert.IsTrue(session.IsContentDirty);

        DocumentSaveTarget fullSnapshot = session.CaptureSaveTarget("new-drawing")!;
        Assert.IsTrue(session.MarkCommitted(fullSnapshot, 2));
        Assert.IsFalse(session.IsDirty);
        Assert.IsFalse(session.IsContentDirty);
    }

    [TestMethod]
    public void AppStateOnlyChangesCanBeCommittedWithoutAFullSnapshot()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("drawing", "open");
        session.TryConfirmLoad("open", "drawing");
        session.MarkChanged("drawing", 1, contentDirty: false);
        DocumentSaveTarget viewportSave = session.CaptureSaveTarget("drawing")!;

        Assert.IsTrue(session.IsDirty);
        Assert.IsFalse(session.IsContentDirty);
        Assert.IsTrue(session.MarkCommitted(viewportSave, snapshotRevision: null, includesContent: false));
        Assert.IsFalse(session.IsDirty);
    }

    [TestMethod]
    public void DrawingChangesArrivingDuringAnAppStateSaveStillRequireAFullSnapshot()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("drawing", "open");
        session.TryConfirmLoad("open", "drawing");
        session.MarkChanged("drawing", 1, contentDirty: false);
        DocumentSaveTarget viewportSave = session.CaptureSaveTarget("drawing")!;
        session.MarkChanged("drawing", 2, contentDirty: true);

        Assert.IsFalse(session.MarkCommitted(viewportSave, snapshotRevision: null, includesContent: false));
        Assert.IsTrue(session.IsDirty);
        Assert.IsTrue(session.IsContentDirty);
    }

    [TestMethod]
    public void ConfirmedFileSwitchAndResetClearThePreviousFilesContentDirtyState()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "first-open");
        session.TryConfirmLoad("first-open", "first");
        session.MarkChanged("first", 1);
        session.BeginLoad("second", "second-open");
        session.TryConfirmLoad("second-open", "second");
        Assert.IsFalse(session.IsDirty);
        Assert.IsFalse(session.IsContentDirty);

        session.MarkChanged("second", 1);
        session.Reset();
        Assert.IsFalse(session.IsDirty);
        Assert.IsFalse(session.IsContentDirty);
    }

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
