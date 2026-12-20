import XCTest
@testable import ExcalidrawZ

final class ExcalidrawDocumentContentSnapshotSchedulerTests: XCTestCase {
    func testResetKeepsInFlightWriteSerializedWithNextDocument() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 3), currentFileID: "old")
        let first = try XCTUnwrap(scheduler.takeScheduledCommitState())
        XCTAssertEqual(first.expectedFileID, "old")

        scheduler.reset()
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 1), currentFileID: "new")
        XCTAssertNil(scheduler.takeScheduledCommitState())

        scheduler.completeScheduledCommit(deferredForCanvasInput: false)
        let next = try XCTUnwrap(scheduler.takeScheduledCommitState())
        XCTAssertEqual(next.expectedFileID, "new")
    }

    func testNewerAppStateRevisionDoesNotRequireAnotherContentSnapshot() {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 1), currentFileID: "drawing")
        scheduler.recordLatestRevision(2)

        scheduler.markCommitted(snapshotRevision: 1, fallbackRevision: nil, fileID: "drawing")

        XCTAssertFalse(scheduler.hasPendingDirtySnapshot())
    }

    func testOlderSnapshotKeepsLatestEditPendingForForcedSave() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 2), currentFileID: "drawing")
        scheduler.beginFlush()
        defer { scheduler.endFlush() }

        scheduler.markCommitted(snapshotRevision: 1, fallbackRevision: nil, fileID: "drawing")

        let pending = try XCTUnwrap(scheduler.takeFlushState())
        XCTAssertEqual(pending.expectedFileID, "drawing")
        XCTAssertEqual(pending.expectedRevision, 2)

        scheduler.markCommitted(snapshotRevision: 2, fallbackRevision: nil, fileID: "drawing")
        XCTAssertFalse(scheduler.hasPendingDirtySnapshot())
    }

    func testOutOfOrderContentEventsKeepNewerEditPending() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 3), currentFileID: "drawing")
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 2), currentFileID: "drawing")

        scheduler.markCommitted(snapshotRevision: 2, fallbackRevision: nil, fileID: "drawing")

        let pending = try XCTUnwrap(scheduler.takeFlushState())
        XCTAssertEqual(pending.expectedRevision, 3)
    }

    func testCompletionFromPreviousFileKeepsCurrentFilePending() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 1), currentFileID: "current")

        scheduler.markCommitted(snapshotRevision: 10, fallbackRevision: nil, fileID: "previous")

        let pending = try XCTUnwrap(scheduler.takeFlushState())
        XCTAssertEqual(pending.expectedFileID, "current")
        XCTAssertEqual(pending.expectedRevision, 1)
    }

    func testForcedSaveIncludesProgrammaticEditBeforeWebMetadataArrives() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordProgrammaticMutation(fileID: "drawing")

        scheduler.beginFlush()
        defer { scheduler.endFlush() }
        let pending = try XCTUnwrap(scheduler.takeFlushState())
        XCTAssertEqual(pending.expectedFileID, "drawing")
        XCTAssertNotNil(pending.programmaticMutationID)

        scheduler.markCommitted(
            snapshotRevision: 1,
            fallbackRevision: nil,
            fileID: "drawing",
            programmaticMutationID: pending.programmaticMutationID
        )
        XCTAssertFalse(scheduler.hasPendingDirtySnapshot())
    }

    func testNewProgrammaticEditStaysPendingWhenOlderSnapshotFinishes() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 1), currentFileID: "drawing")
        scheduler.recordProgrammaticMutation(fileID: "drawing")
        let first = try XCTUnwrap(scheduler.takeScheduledCommitState())

        scheduler.recordProgrammaticMutation(fileID: "drawing")
        scheduler.markCommitted(
            snapshotRevision: 1,
            fallbackRevision: nil,
            fileID: "drawing",
            programmaticMutationID: first.programmaticMutationID
        )
        scheduler.completeScheduledCommit(deferredForCanvasInput: false)

        let pending = try XCTUnwrap(scheduler.takeFlushState())
        XCTAssertNotNil(pending.programmaticMutationID)
        XCTAssertNotEqual(pending.programmaticMutationID, first.programmaticMutationID)
    }

    func testDeferredAutosaveKeepsWebAndProgrammaticChangesForForcedSave() throws {
        let scheduler = ExcalidrawDocumentContentSnapshotScheduler {}
        defer { scheduler.reset() }
        scheduler.recordPendingContentDirtyMetadata(.init(revision: 1), currentFileID: "drawing")
        scheduler.recordProgrammaticMutation(fileID: "drawing")
        let first = try XCTUnwrap(scheduler.takeScheduledCommitState())

        scheduler.completeScheduledCommit(deferredForCanvasInput: true)
        scheduler.beginFlush()
        defer { scheduler.endFlush() }

        let pending = try XCTUnwrap(scheduler.takeFlushState())
        XCTAssertEqual(pending.expectedRevision, 1)
        XCTAssertEqual(pending.programmaticMutationID, first.programmaticMutationID)
    }
}
