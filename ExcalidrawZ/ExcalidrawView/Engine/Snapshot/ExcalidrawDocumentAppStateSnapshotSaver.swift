//
//  ExcalidrawDocumentAppStateSnapshotSaver.swift
//  ExcalidrawZ
//
//  Persists appState-only canvas changes without pulling a full content snapshot.
//

import Foundation
import UniformTypeIdentifiers

final class ExcalidrawDocumentAppStateSnapshotSaver: @unchecked Sendable {
    private struct PendingUpdate {
        let id = UUID()
        let fileID: String
        let appState: ExcalidrawCore.JSONValue
    }

    private let lock = NSLock()
    private weak var delegate: ExcalidrawDocumentSnapshotCoordinatorDelegate?

    private var commitTask: Task<Void, Never>?
    private var pendingUpdate: PendingUpdate?

    private let trailingDebounceNanoseconds: UInt64 = 2_000_000_000

    func attach(delegate: ExcalidrawDocumentSnapshotCoordinatorDelegate) {
        self.delegate = delegate
    }

    func clear() {
        lock.lock()
        defer { lock.unlock() }
        commitTask?.cancel()
        commitTask = nil
        pendingUpdate = nil
    }

    func schedule(
        _ metadata: ExcalidrawCore.StateChangedMetadata,
        currentFileID: String?,
        savingType: UTType?
    ) {
        guard metadata.appStateDirty == true,
              let appState = metadata.appState,
              let fileID = metadata.currentFileId ?? currentFileID,
              savingType == nil || savingType == .excalidrawFile else { return }

        lock.lock()
        defer { lock.unlock() }
        commitTask?.cancel()
        let update = PendingUpdate(fileID: fileID, appState: appState)
        pendingUpdate = update
        commitTask = Task { [weak self, trailingDebounceNanoseconds] in
            do {
                try await Task.sleep(nanoseconds: trailingDebounceNanoseconds)
            } catch {
                return
            }
            guard let self, let update = self.takePendingUpdate(id: update.id) else { return }
            _ = await self.saveCurrentFile(update, reason: "appStateOnlyDebounced")
        }
    }

    func flush(reason: String, useLiveState: Bool = false) async {
        let pending = takePendingUpdate()
        guard let core = delegate?.snapshotCoordinatorCore else { return }
        if useLiveState, let fileID = core.documentSyncController.currentLoadedFileID,
           let appState = try? await core.getCurrentAppState() {
            let update = PendingUpdate(fileID: fileID, appState: appState)
            if await saveCurrentFile(update, reason: reason) { return }
        }
        if let pending { _ = await saveCurrentFile(pending, reason: reason) }
    }

    func flushToCapturedTarget(
        _ target: FileState.CapturedCanvasSaveTarget,
        reason: String,
        useLiveState: Bool
    ) async {
        let pending = takePendingUpdate(fileID: target.id)
        guard let core = delegate?.snapshotCoordinatorCore else { return }
        if case .collaborationFile = target.kind { return }

        var appState = pending?.appState
        if useLiveState, core.documentSyncController.currentLoadedFileID == target.id {
            appState = (try? await core.getCurrentAppState()) ?? appState
        }
        guard let appState else { return }

        do {
            let persistentState = try await appStateForPersistence(
                appState,
                fileID: target.id,
                usesLocalViewportSidecar: target.kind.usesLocalViewportSidecar
            )
            try await FileState.saveCapturedAppStateOnlyUpdate(target, appState: persistentState)
        } catch is CancellationError {
            return
        } catch {
            core.logger.error("Failed to save appState \(reason) id=\(target.id): \(error)")
            core.publishError(error)
        }
    }

    private func saveCurrentFile(_ update: PendingUpdate, reason: String) async -> Bool {
        guard let core = delegate?.snapshotCoordinatorCore else { return false }
        let usesLocalViewportSidecar = await MainActor.run { () -> Bool? in
            guard let parent = core.parent, parent.type == .normal,
                  parent.file?.id == update.fileID,
                  parent.savingType == .excalidrawFile,
                  let activeFile = parent.fileState.currentActiveFile,
                  activeFile.id == update.fileID else { return nil }
            return activeFile.usesLocalViewportSidecar
        }
        guard let usesLocalViewportSidecar else { return false }

        do {
            let persistentState = try await appStateForPersistence(
                update.appState,
                fileID: update.fileID,
                usesLocalViewportSidecar: usesLocalViewportSidecar
            )
            let write = try await MainActor.run { () -> Task<Bool, Never>? in
                try Task.checkCancellation()
                guard core.documentSyncController.currentLoadedFileID == update.fileID else { return nil }
                return core.parent?.fileState.updateAppStateOnlyForCurrentFile(
                    expectedFileID: update.fileID,
                    appState: persistentState
                )
            }
            return await write?.value == true
        } catch is CancellationError {
            return false
        } catch {
            core.logger.error("Failed to prepare appState \(reason) id=\(update.fileID): \(error)")
            core.publishError(error)
            return false
        }
    }

    private func takePendingUpdate(id: UUID? = nil, fileID: String? = nil) -> PendingUpdate? {
        lock.lock()
        defer { lock.unlock() }
        if let id, (pendingUpdate?.id != id || Task.isCancelled) { return nil }
        if let fileID, pendingUpdate?.fileID != fileID { return nil }
        if id == nil { commitTask?.cancel() }
        commitTask = nil
        defer { pendingUpdate = nil }
        return pendingUpdate
    }

    private func appStateForPersistence(
        _ appState: ExcalidrawCore.JSONValue,
        fileID: String,
        usesLocalViewportSidecar: Bool
    ) async throws -> ExcalidrawCore.JSONValue {
        guard usesLocalViewportSidecar else { return appState }

        return try await ExcalidrawViewportStateStore.shared.appStateBySeparatingViewport(
            appState,
            fileID: fileID
        )
    }
}
