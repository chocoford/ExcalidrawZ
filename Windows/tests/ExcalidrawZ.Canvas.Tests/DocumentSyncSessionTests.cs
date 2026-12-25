using ExcalidrawZ.Canvas.Synchronization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class DocumentSyncSessionTests
{
    [TestMethod]
    public void ReadOnlySceneUsesNormalLoadIdentityWithoutAcceptingChangesOrSaves()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "open-first", "first.excalidraw");
        Assert.IsTrue(session.TryConfirmLoad("open-first", "first"));
        DocumentSaveTarget previousTarget = session.CaptureSaveTarget("first.excalidraw")!;

        session.BeginLoad("deleted", "open-deleted", "retained.excalidraw", readOnly: true);
        Assert.IsTrue(session.TryConfirmLoad("open-deleted", "deleted"));

        Assert.AreEqual("retained.excalidraw", session.LoadedPath);
        Assert.AreEqual("deleted", session.LoadedFileId);
        Assert.IsFalse(session.MarkChanged("deleted", 1));
        Assert.IsFalse(session.MarkChanged("deleted", 2, contentDirty: false));
        Assert.IsFalse(session.IsDirty);
        Assert.IsNull(session.CaptureSaveTarget("retained.excalidraw"));
        Assert.IsFalse(session.CanPersist(previousTarget));
        Assert.IsFalse(session.TryRelocate("retained.excalidraw", "restored.excalidraw"));

        session.BeginLoad("restored", "open-restored", "restored.excalidraw");
        Assert.IsTrue(session.TryConfirmLoad("open-restored", "restored"));
        Assert.IsFalse(session.MarkChanged("deleted", 3));
        Assert.IsTrue(session.MarkChanged("restored", 1));
        DocumentSaveTarget restoredTarget = session.CaptureSaveTarget("restored.excalidraw")!;
        Assert.IsTrue(session.MarkCommitted(restoredTarget, snapshotRevision: 1));
    }

    [TestMethod]
    public void RenameKeepsTheLoadedSceneIdentityAndDirtyRevisionWhileChangingItsSavePath()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("scene-a", "open", "original.excalidraw");
        session.TryConfirmLoad("open", "scene-a");
        session.MarkChanged("scene-a", 7);
        DocumentSaveTarget oldSave = session.CaptureSaveTarget("original.excalidraw")!;

        Assert.IsTrue(session.TryRelocate("original.excalidraw", "renamed.excalidraw"));
        Assert.AreEqual("scene-a", session.LoadedFileId, "The live editor must not reload to change a file name.");
        Assert.AreEqual("renamed.excalidraw", session.LoadedPath);
        Assert.IsTrue(session.IsDirty);
        Assert.IsTrue(session.IsContentDirty);
        Assert.IsNull(session.CaptureSaveTarget("original.excalidraw"));
        Assert.IsFalse(session.CanPersist(oldSave), "An old save must not recreate the renamed file.");
        Assert.IsFalse(session.MarkCommitted(oldSave, 7));

        DocumentSaveTarget renamedSave = session.CaptureSaveTarget("renamed.excalidraw")!;
        Assert.AreEqual("scene-a", renamedSave.FileId);
        Assert.AreEqual("renamed.excalidraw", renamedSave.Path);
        Assert.AreEqual(7L, renamedSave.ExpectedRevision);
        Assert.IsTrue(session.MarkCommitted(renamedSave, 7));
        Assert.IsFalse(session.IsDirty);
    }

    [TestMethod]
    public void EditorChangesAfterRepeatedRenamesStillSaveToTheLatestLocation()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("original", "open");
        session.TryConfirmLoad("open", "original");
        session.TryRelocate("original", "second");
        DocumentSaveTarget secondSave = session.CaptureSaveTarget("second")!;
        session.TryRelocate("second", "third");

        Assert.IsTrue(session.MarkChanged("original", 10));
        Assert.IsFalse(session.MarkChanged("third", 11), "A disk path does not replace the editor's live identity.");
        Assert.IsFalse(session.CanPersist(secondSave));
        DocumentSaveTarget current = session.CaptureSaveTarget("third")!;
        Assert.AreEqual("original", current.FileId);
        Assert.AreEqual(10L, current.ExpectedRevision);
        Assert.IsTrue(session.MarkCommitted(current, 10));
    }

    [TestMethod]
    public void RenameRejectsStalePathsAndPendingDocumentLoads()
    {
        DocumentSyncSession session = new();
        Assert.IsFalse(session.TryRelocate("original", "renamed"));
        session.BeginLoad("original", "open");
        session.TryConfirmLoad("open", "original");
        Assert.IsFalse(session.TryRelocate("another", "renamed"));
        session.BeginLoad("next", "next-open");
        Assert.IsFalse(session.TryRelocate("original", "renamed"));
        session.TryConfirmLoad("next-open", "next");
        Assert.AreEqual("next", session.LoadedPath);
        session.Reset();
        Assert.IsNull(session.LoadedPath);
    }

    [TestMethod]
    public void ReusingARenamedFilesOldPathCannotAcceptChangesFromItsPreviousScene()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("scene-a", "open", "original.excalidraw");
        session.TryConfirmLoad("open", "scene-a");
        session.TryRelocate("original.excalidraw", "renamed.excalidraw");
        DocumentSaveTarget renamedSave = session.CaptureSaveTarget("renamed.excalidraw")!;

        session.BeginLoad("scene-b", "new-file", "original.excalidraw");
        session.TryConfirmLoad("new-file", "scene-b");

        Assert.IsFalse(session.MarkChanged("scene-a", 100));
        Assert.IsFalse(session.CanPersist(renamedSave));
        Assert.AreEqual("original.excalidraw", session.LoadedPath);
        Assert.IsTrue(session.MarkChanged("scene-b", 1));
        Assert.AreEqual("scene-b", session.CaptureSaveTarget("original.excalidraw")!.FileId);
    }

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
        Assert.IsTrue(session.CanPersistAppState(viewportSave));
        Assert.IsTrue(session.MarkCommitted(viewportSave, snapshotRevision: null, includesContent: false));
        Assert.IsFalse(session.IsDirty);
        Assert.IsFalse(session.CanPersistAppState(viewportSave));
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

        Assert.IsFalse(session.CanPersistAppState(viewportSave));
        Assert.IsFalse(session.MarkCommitted(viewportSave, snapshotRevision: null, includesContent: false));
        Assert.IsTrue(session.IsDirty);
        Assert.IsTrue(session.IsContentDirty);
    }

    [TestMethod]
    public void DelayedViewportSaveCannotWriteAfterANewerChangeOrFileSwitch()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "first-open", "first.excalidraw");
        session.TryConfirmLoad("first-open", "first");
        session.MarkChanged("first", 1, contentDirty: false);
        DocumentSaveTarget oldViewport = session.CaptureSaveTarget("first.excalidraw")!;

        session.MarkChanged("first", 2, contentDirty: false);
        DocumentSaveTarget newViewport = session.CaptureSaveTarget("first.excalidraw")!;
        Assert.IsFalse(session.CanPersistAppState(oldViewport));
        Assert.IsTrue(session.CanPersistAppState(newViewport));

        session.BeginLoad("second", "second-open", "second.excalidraw");
        Assert.IsFalse(session.CanPersistAppState(newViewport));
        session.TryConfirmLoad("second-open", "second");
        session.MarkChanged("second", 1, contentDirty: false);
        Assert.IsFalse(session.CanPersistAppState(newViewport));
        Assert.IsTrue(session.CanPersistAppState(session.CaptureSaveTarget("second.excalidraw")!));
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
    public void FailedLoadRequiresReopeningThePreviousDrawingBeforeItCanBeSavedAgain()
    {
        DocumentSyncSession session = new();
        session.BeginLoad("first", "first-open", "A.excalidraw");
        Assert.IsTrue(session.TryConfirmLoad("first-open", "first"));
        session.BeginLoad("target", "target-open", "B.excalidraw");

        session.FailLoad("target-open");

        Assert.IsNull(session.LoadedPath);
        Assert.IsNull(session.CaptureSaveTarget("A.excalidraw"));
        Assert.IsFalse(session.MarkChanged("first", 1));
        session.BeginLoad("retry", "retry-open", "A.excalidraw");
        session.FailLoad("target-open");
        Assert.IsTrue(session.TryConfirmLoad("retry-open", "retry"));
        Assert.AreEqual("retry", session.CaptureSaveTarget("A.excalidraw")?.FileId);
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
