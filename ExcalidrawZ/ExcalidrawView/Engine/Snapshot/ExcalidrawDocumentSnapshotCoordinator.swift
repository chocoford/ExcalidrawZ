//
//  ExcalidrawDocumentSnapshotCoordinator.swift
//  ExcalidrawZ
//
//  Coordinates lightweight dirty notifications with full canvas snapshot saves.
//

import Foundation
import UniformTypeIdentifiers

protocol ExcalidrawDocumentSnapshotCoordinatorDelegate: AnyObject {
    var snapshotCoordinatorCore: ExcalidrawCore? { get }

    func snapshotCoordinatorCanApplyStateChanged(
        currentFileID: String?,
        webLoadedFileID: String?,
        isCollaboration: Bool
    ) -> Bool

    func snapshotCoordinatorApplyCanvasFileData(
        _ fileData: ExcalidrawCore.ExcalidrawFileData,
        currentFileID: String?,
        type: ExcalidrawCanvasView.ExcalidrawType?,
        savingType: UTType?,
        markProgrammaticCommit: Bool
    ) async throws -> Bool

    func snapshotCoordinatorMakeFileData(
        from snapshot: ExcalidrawCore.CurrentFileSnapshot
    ) throws -> ExcalidrawCore.ExcalidrawFileData
}

/// Owns save cadence for live Excalidraw state.
///
/// The WebView reports cheap metadata on hot edit paths. This coordinator
/// routes that metadata into smaller save components and only asks for a full
/// snapshot on a bounded cadence or at file/app boundaries.
final class ExcalidrawDocumentSnapshotCoordinator: @unchecked Sendable {
    private enum CommitResult {
        case finished
        case deferredForCanvasInput
    }

    private weak var delegate: ExcalidrawDocumentSnapshotCoordinatorDelegate?

    private lazy var contentScheduler = ExcalidrawDocumentContentSnapshotScheduler { [weak self] in
        await self?.commitScheduledDirtySnapshot()
    }
    private let appStateSaver = ExcalidrawDocumentAppStateSnapshotSaver()
    @MainActor private var capturedFlush: (id: UUID, task: Task<Bool, Never>)?

    init(delegate: ExcalidrawDocumentSnapshotCoordinatorDelegate? = nil) {
        if let delegate {
            attach(delegate: delegate)
        }
    }

    func attach(delegate: ExcalidrawDocumentSnapshotCoordinatorDelegate) {
        self.delegate = delegate
        appStateSaver.attach(delegate: delegate)
    }

    func reset() {
        contentScheduler.reset()
        appStateSaver.clear()
    }

    func handleStateChangedMetadata(
        _ metadata: ExcalidrawCore.StateChangedMetadata,
        currentFileID: String?,
        type _: ExcalidrawCanvasView.ExcalidrawType?,
        savingType: UTType?
    ) async {
        if let reportedFileID = metadata.currentFileId,
           let currentFileID,
           reportedFileID != currentFileID {
            return
        }
        guard metadata.hasAnyDirtyChanges else { return }

        contentScheduler.recordLatestRevision(metadata.revision)

        guard metadata.shouldPullContentSnapshot else {
            appStateSaver.schedule(
                metadata,
                currentFileID: currentFileID,
                savingType: savingType
            )
            return
        }

        appStateSaver.clear()
        contentScheduler.recordPendingContentDirtyMetadata(
            metadata,
            currentFileID: currentFileID
        )
    }

    @MainActor
    func scheduleProgrammaticMutationCommit(reason: String) {
        guard let core = delegate?.snapshotCoordinatorCore,
              let fileID = core.parent?.file?.id else { return }
        core.parent?.fileState.noteProgrammaticCanvasMutation(fileID: fileID)
        appStateSaver.clear()
        contentScheduler.recordProgrammaticMutation(fileID: fileID)
        core.logger.debug("Scheduled programmatic canvas mutation: \(reason)")
    }

    /// Forces a pending content-dirty notification to materialize into a full
    /// snapshot. Use this at boundaries such as file switches or app
    /// backgrounding; appState-only changes deliberately do not pull content.
    func flushPendingDirtySnapshot(
        reason: String,
        force: Bool = false,
        expectedFileID: String? = nil,
        validateParentFileID: Bool = true
    ) async {
        contentScheduler.beginFlush()
        defer { contentScheduler.endFlush() }
        guard await finishInFlightAutomaticSnapshot(expectedFileID: expectedFileID) else { return }
        let liveFileID = expectedFileID ?? delegate?.snapshotCoordinatorCore?.documentSyncController.currentLoadedFileID
        let hasLiveEdits = await unsavedCanvasSceneRevision(fileID: liveFileID) != nil
        let flushState = contentScheduler.takeFlushState()
        if flushState != nil || hasLiveEdits {
            await commitDirtySnapshot(
                reason: reason,
                expectedFileID: liveFileID ?? flushState?.expectedFileID,
                expectedRevision: flushState?.expectedRevision,
                programmaticMutationID: flushState?.programmaticMutationID,
                requirePendingDirty: false,
                validateParentFileID: validateParentFileID
            )
        } else {
            await appStateSaver.flush(reason: reason, useLiveState: force)
        }
    }

    @MainActor
    func flushPendingDirtySnapshotToCapturedTarget(
        reason: String,
        expectedFileID: String,
        target: FileState.CapturedCanvasSaveTarget,
        forceCurrentAppState: Bool = false
    ) async -> Bool {
        let id = UUID()
        let previousFlush = capturedFlush?.task
        let task = Task {
            _ = await previousFlush?.value
            return await self.flushCapturedCanvas(
                reason: reason,
                expectedFileID: expectedFileID,
                target: target,
                forceCurrentAppState: forceCurrentAppState
            )
        }
        capturedFlush = (id, task)
        let saved = await task.value
        if capturedFlush?.id == id { capturedFlush = nil }
        return saved
    }

    private func commitScheduledDirtySnapshot() async {
        guard let commitState = contentScheduler.takeScheduledCommitState() else {
            return
        }
        let result = await commitDirtySnapshot(
            reason: "stateChangedThrottled",
            expectedFileID: commitState.expectedFileID,
            expectedRevision: commitState.expectedRevision,
            programmaticMutationID: commitState.programmaticMutationID,
            requirePendingDirty: true,
            validateParentFileID: true,
            deferWhileDrawing: true
        )
        contentScheduler.completeScheduledCommit(
            deferredForCanvasInput: result == .deferredForCanvasInput
        )
    }

    /// Pulls the current full scene and applies it through the same
    /// persistence path as legacy full `onStateChanged`.
    @discardableResult
    private func commitDirtySnapshot(
        reason: String,
        expectedFileID: String?,
        expectedRevision: Int?,
        programmaticMutationID: UUID?,
        requirePendingDirty: Bool = true,
        validateParentFileID: Bool = true,
        deferWhileDrawing: Bool = false
    ) async -> CommitResult {
        guard let delegate,
              let core = delegate.snapshotCoordinatorCore else { return .finished }
        if requirePendingDirty {
            guard contentScheduler.hasPendingDirtySnapshot() else { return .finished }
        }

        let onError = core.publishError
        let parentFileID = await MainActor.run { core.parent?.file?.id }
        if validateParentFileID,
           let expectedFileID,
           parentFileID != expectedFileID {
            core.logger.debug(
                "Skipped dirty canvas snapshot \(reason): parent file mismatch expected=\(expectedFileID) actual=\(parentFileID ?? "nil")"
            )
            return .finished
        }
        let currentFileID = expectedFileID ?? parentFileID

        let type = await MainActor.run { core.parent?.type }
        let savingType = await MainActor.run { core.parent?.savingType }

        do {
            let loadedID = core.documentSyncController.currentLoadedFileID
            let generation = core.documentSyncController.currentLoadedDocumentGeneration
            guard type == .collaboration || generation != nil,
                  delegate.snapshotCoordinatorCanApplyStateChanged(
                currentFileID: currentFileID,
                webLoadedFileID: loadedID,
                isCollaboration: type == .collaboration
            ) else {
                core.logger.debug(
                    "Skipped dirty canvas snapshot \(reason): loaded file mismatch expected=\(currentFileID ?? "nil") loaded=\(loadedID ?? "nil")"
                )
                return .finished
            }

#if DEBUG
            if deferWhileDrawing, await core.isAutosaveInputBusy() {
                return .deferredForCanvasInput
            }
            let finishDebugSave = await core.beginDebugCanvasSave(for: currentFileID)
            defer { Task { @MainActor in finishDebugSave?() } }
#endif
            let liveRevision = await unsavedCanvasSceneRevision(fileID: currentFileID)
            let snapshot = try await captureSnapshot(using: core, deferWhileDrawing: deferWhileDrawing)
            guard core.documentSyncController.currentLoadedDocumentGeneration == generation else { return .finished }
            guard await unsavedCanvasSceneRevision(fileID: currentFileID) == liveRevision else {
                return .deferredForCanvasInput
            }
            if let expectedRevision,
               let snapshotRevision = snapshot.revision,
               snapshotRevision < expectedRevision {
                core.logger.debug(
                    "Skipped dirty canvas snapshot \(reason): stale snapshot revision=\(snapshotRevision) expected=\(expectedRevision)"
                )
                return .finished
            }
            let fileData = try delegate.snapshotCoordinatorMakeFileData(from: snapshot)
            guard try await delegate.snapshotCoordinatorApplyCanvasFileData(
                fileData,
                currentFileID: currentFileID,
                type: type,
                savingType: savingType,
                markProgrammaticCommit: programmaticMutationID != nil
            ), core.documentSyncController.currentLoadedDocumentGeneration == generation else { return .finished }
            contentScheduler.markCommitted(
                snapshotRevision: snapshot.revision,
                fallbackRevision: expectedRevision,
                fileID: currentFileID,
                programmaticMutationID: programmaticMutationID
            )
            if let liveRevision, let currentFileID {
                await core.markCanvasSceneSaved(fileID: currentFileID, revision: liveRevision)
            }
        } catch ExcalidrawCore.CurrentFileSaveStreamError.deferredForCanvasInput {
            return .deferredForCanvasInput
        } catch is CancellationError {
            return .finished
        } catch {
            core.logger.error("Failed to commit dirty canvas snapshot \(reason): \(error)")
            onError(error)
        }
        return .finished
    }

    private func flushCapturedCanvas(
        reason: String,
        expectedFileID: String,
        target: FileState.CapturedCanvasSaveTarget,
        forceCurrentAppState: Bool = false
    ) async -> Bool {
        contentScheduler.beginFlush()
        defer { contentScheduler.endFlush() }
        guard await finishInFlightAutomaticSnapshot(expectedFileID: expectedFileID) else { return false }
        var capturedContent: Data?
        var needsContentRetry = false
        if let core = delegate?.snapshotCoordinatorCore {
            // Drain queued autosave writes before a new snapshot or an
            // appState-only flush can write to the same destination.
            await core.parent?.fileState.waitForPendingCanvasWrites(for: expectedFileID)
            needsContentRetry = await core.parent?.fileState.needsCanvasContentWriteRetry(for: expectedFileID) == true
            let currentContent = await MainActor.run { () -> Data? in
                guard let file = core.parent?.file, file.id == expectedFileID else { return nil }
                return file.content
            }
            capturedContent = currentContent
        }
        if case .localFile(let url, _, _, let accessStore?) = target.kind {
            let needsOpenInPlaceRetry = await accessStore.needsSaveRetry(for: url)
            needsContentRetry = needsContentRetry || needsOpenInPlaceRetry
        }
        let liveRevision = await unsavedCanvasSceneRevision(fileID: expectedFileID)
        let flushState = contentScheduler.takeFlushState()
        if flushState != nil || needsContentRetry || liveRevision != nil {
            return await commitDirtySnapshotToCapturedTarget(
                reason: reason,
                expectedFileID: expectedFileID,
                expectedRevision: flushState?.expectedRevision,
                programmaticMutationID: flushState?.programmaticMutationID,
                liveRevision: liveRevision,
                target: target,
                capturedContent: capturedContent
            )
        }
        await appStateSaver.flushToCapturedTarget(target, reason: reason, useLiveState: forceCurrentAppState)
        guard await unsavedCanvasSceneRevision(fileID: expectedFileID) == nil,
              !contentScheduler.hasPendingDirtySnapshot() else { return false }
        if case .localFile(let url, _, _, let accessStore?) = target.kind {
            return await !accessStore.needsSaveRetry(for: url)
        }
        return true
    }

    private func unsavedCanvasSceneRevision(fileID: String?) async -> Int? {
        guard let fileID, let core = delegate?.snapshotCoordinatorCore else { return nil }
        return await core.unsavedCanvasSceneRevision(fileID: fileID)
    }

    @MainActor
    private func finishInFlightAutomaticSnapshot(expectedFileID: String?) async -> Bool {
        if let core = delegate?.snapshotCoordinatorCore,
           expectedFileID == nil || core.documentSyncController.currentLoadedFileID == expectedFileID {
            await core.currentFileSaveStreamBridge.cancelAutomaticRequest(webView: core.webView)
        }
        return await contentScheduler.waitForCommitToFinish()
    }

    @MainActor
    private func captureSnapshot(
        using core: ExcalidrawCore,
        deferWhileDrawing: Bool
    ) async throws -> ExcalidrawCore.CurrentFileSnapshot {
        if deferWhileDrawing, !contentScheduler.canRequestScheduledSnapshot() {
            throw CancellationError()
        }
        return try await core.getCurrentFileSnapshot(deferWhileDrawing: deferWhileDrawing)
    }

    private func commitDirtySnapshotToCapturedTarget(
        reason: String,
        expectedFileID: String,
        expectedRevision: Int?,
        programmaticMutationID: UUID?,
        liveRevision: Int?,
        target: FileState.CapturedCanvasSaveTarget,
        capturedContent: Data?
    ) async -> Bool {
        guard let delegate,
              let core = delegate.snapshotCoordinatorCore else { return false }
        do {
            let loadedID = core.documentSyncController.currentLoadedFileID
            guard loadedID == expectedFileID,
                  let generation = core.documentSyncController.currentLoadedDocumentGeneration else {
                core.logger.debug(
                    "Skipped background dirty canvas snapshot \(reason): loaded file mismatch expected=\(expectedFileID) loaded=\(loadedID ?? "nil")"
                )
                return false
            }

#if DEBUG
            let finishDebugSave = await core.beginDebugCanvasSave(for: expectedFileID)
            defer { Task { @MainActor in finishDebugSave?() } }
#endif
            let snapshot = try await core.getCurrentFileSnapshot()
            guard core.documentSyncController.currentLoadedDocumentGeneration == generation,
                  await unsavedCanvasSceneRevision(fileID: expectedFileID) == liveRevision else {
                return false
            }
            if let expectedRevision,
               let snapshotRevision = snapshot.revision,
               snapshotRevision < expectedRevision {
                core.logger.debug(
                    "Skipped background dirty canvas snapshot \(reason): stale snapshot revision=\(snapshotRevision) expected=\(expectedRevision)"
                )
                return false
            }
            let fileData = try await capturedCanvasFileDataForPersistence(
                delegate.snapshotCoordinatorMakeFileData(from: snapshot),
                expectedFileID: expectedFileID,
                target: target
            )
            var file = ExcalidrawFile()
            file.id = expectedFileID
            file.content = capturedContent ?? file.content
            try file.update(data: fileData)
            guard core.documentSyncController.currentLoadedDocumentGeneration == generation else { return false }
            try await FileState.persistCapturedCanvasUpdate(target, with: file)
            await core.parent?.fileState.noteCanvasContentWriteSucceeded(for: expectedFileID)
            if core.documentSyncController.currentLoadedDocumentGeneration == generation {
                contentScheduler.markCommitted(
                    snapshotRevision: snapshot.revision,
                    fallbackRevision: expectedRevision,
                    fileID: expectedFileID,
                    programmaticMutationID: programmaticMutationID
                )
                if let liveRevision {
                    await core.markCanvasSceneSaved(fileID: expectedFileID, revision: liveRevision)
                }
            }
            core.logger.debug("Committed background dirty canvas snapshot: \(reason) id=\(expectedFileID)")
            guard await unsavedCanvasSceneRevision(fileID: expectedFileID) == nil else { return false }
            return !contentScheduler.hasPendingDirtySnapshot()
        } catch is CancellationError {
            return false
        } catch {
            core.logger.error("Failed to commit background dirty canvas snapshot \(reason): \(error)")
            core.publishError(error)
            return false
        }
    }

    private func capturedCanvasFileDataForPersistence(
        _ fileData: ExcalidrawCore.ExcalidrawFileData,
        expectedFileID: String,
        target: FileState.CapturedCanvasSaveTarget
    ) async throws -> ExcalidrawCore.ExcalidrawFileData {
        var fileDataForPersistence = fileData

        if target.kind.usesLocalViewportSidecar {
            fileDataForPersistence.documentData = try await ExcalidrawViewportStateStore.shared
                .contentDataBySeparatingViewport(
                    from: fileDataForPersistence.documentData,
                    fileID: expectedFileID
                )
            if let fileName = target.kind.nativeFileName {
                fileDataForPersistence.documentData = try ExcalidrawDocumentAppStatePersistence.documentData(
                    fileDataForPersistence.documentData,
                    settingNativeFileName: fileName
                )
            }
        }

        return fileDataForPersistence
    }
}
