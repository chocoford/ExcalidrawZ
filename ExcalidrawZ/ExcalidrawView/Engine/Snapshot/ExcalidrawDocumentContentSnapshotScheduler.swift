//
//  ExcalidrawDocumentContentSnapshotScheduler.swift
//  ExcalidrawZ
//
//  Tracks content-dirty revisions and schedules full canvas snapshot commits.
//

import Foundation

final class ExcalidrawDocumentContentSnapshotScheduler: @unchecked Sendable {
    struct CommitState {
        let expectedFileID: String?
        let expectedRevision: Int?
        let programmaticMutationID: UUID?
    }

    private let lock = NSLock()
    private let onScheduledCommit: @Sendable () async -> Void

    private var commitTask: Task<Void, Never>?
    private var isCommitInFlight = false
    private var flushesInProgress = 0
    private var latestStateRevision: Int?
    private var pendingRevision: Int?
    private var pendingFileID: String?
    private var hasPendingWithoutRevision = false
    private var pendingProgrammaticMutationID: UUID?
    private var lastCommitStartedAt: UInt64?

    private let throttleIntervalNanoseconds: UInt64 = 5_000_000_000
    private let canvasInputRetryDelayNanoseconds: UInt64 = 250_000_000

    init(onScheduledCommit: @escaping @Sendable () async -> Void) {
        self.onScheduledCommit = onScheduledCommit
    }

    func reset() {
        lock.lock()
        commitTask?.cancel()
        commitTask = nil
        latestStateRevision = nil
        pendingRevision = nil
        pendingFileID = nil
        hasPendingWithoutRevision = false
        pendingProgrammaticMutationID = nil
        lastCommitStartedAt = nil
        lock.unlock()
    }

    func recordLatestRevision(_ revision: Int?) {
        guard let revision else { return }
        lock.lock()
        latestStateRevision = max(latestStateRevision ?? revision, revision)
        lock.unlock()
    }

    func recordPendingContentDirtyMetadata(
        _ metadata: ExcalidrawCore.StateChangedMetadata,
        currentFileID: String?
    ) {
        let expectedFileID = metadata.currentFileId ?? currentFileID
        let expectedRevision = metadata.revision

        lock.lock()
        setPendingFileLocked(expectedFileID)
        if let expectedRevision {
            latestStateRevision = max(latestStateRevision ?? expectedRevision, expectedRevision)
            pendingRevision = max(pendingRevision ?? expectedRevision, expectedRevision)
            hasPendingWithoutRevision = false
        } else if pendingRevision == nil {
            if let latestStateRevision {
                pendingRevision = latestStateRevision
            } else {
                hasPendingWithoutRevision = true
            }
        }

        scheduleCommitIfNeededLocked()
        lock.unlock()
    }

    func recordProgrammaticMutation(fileID: String) {
        lock.lock()
        setPendingFileLocked(fileID)
        // A native edit can arrive before Web metadata advances its revision.
        pendingProgrammaticMutationID = UUID()
        scheduleCommitIfNeededLocked()
        lock.unlock()
    }

    func hasPendingDirtySnapshot() -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return hasPendingSnapshotLocked
    }

    func takeScheduledCommitState() -> CommitState? {
        lock.lock()
        guard !Task.isCancelled, !isCommitInFlight, flushesInProgress == 0 else {
            lock.unlock()
            return nil
        }
        guard hasPendingSnapshotLocked else {
            commitTask = nil
            lock.unlock()
            return nil
        }

        let state = pendingSnapshotLocked
        commitTask = nil
        isCommitInFlight = true
        lastCommitStartedAt = DispatchTime.now().uptimeNanoseconds
        lock.unlock()
        return state
    }

    func completeScheduledCommit(deferredForCanvasInput: Bool) {
        lock.lock()
        isCommitInFlight = false
        // A deferred snapshot is still pending. Retry without waiting for
        // another full autosave interval.
        scheduleCommitIfNeededLocked(
            delay: deferredForCanvasInput ? canvasInputRetryDelayNanoseconds : nil
        )
        lock.unlock()
    }

    func beginFlush() {
        lock.lock()
        flushesInProgress += 1
        commitTask?.cancel()
        commitTask = nil
        lock.unlock()
    }

    func endFlush() {
        lock.lock()
        flushesInProgress -= 1
        scheduleCommitIfNeededLocked()
        lock.unlock()
    }

    func canRequestScheduledSnapshot() -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return isCommitInFlight && flushesInProgress == 0
    }

    func takeFlushState() -> CommitState? {
        lock.lock()
        guard hasPendingSnapshotLocked else {
            lock.unlock()
            return nil
        }

        let state = pendingSnapshotLocked
        commitTask?.cancel()
        commitTask = nil
        lock.unlock()
        return state
    }

    func waitForCommitToFinish() async -> Bool {
        while commitIsInFlight() {
            do {
                try await Task.sleep(nanoseconds: 50_000_000)
            } catch {
                return false
            }
        }
        return !Task.isCancelled
    }

    func markCommitted(
        snapshotRevision: Int?,
        fallbackRevision: Int?,
        fileID: String?,
        programmaticMutationID: UUID? = nil
    ) {
        lock.lock()
        defer { lock.unlock() }
        if let pendingFileID, pendingFileID != fileID {
            return
        }
        let committedRevision = snapshotRevision ?? fallbackRevision
        if let committedRevision,
           let pendingRevision,
           committedRevision < pendingRevision {
            return
        }

        pendingRevision = nil
        hasPendingWithoutRevision = false
        if pendingProgrammaticMutationID == programmaticMutationID {
            pendingProgrammaticMutationID = nil
        }
        clearPendingFileIfCleanLocked()
        if let committedRevision {
            latestStateRevision = max(latestStateRevision ?? committedRevision, committedRevision)
        }
    }

    private var hasPendingSnapshotLocked: Bool {
        pendingRevision != nil || hasPendingWithoutRevision || pendingProgrammaticMutationID != nil
    }

    private var pendingSnapshotLocked: CommitState {
        CommitState(
            expectedFileID: pendingFileID,
            expectedRevision: pendingRevision,
            programmaticMutationID: pendingProgrammaticMutationID
        )
    }

    private func setPendingFileLocked(_ fileID: String?) {
        guard pendingFileID != fileID else { return }
        pendingFileID = fileID
        pendingRevision = nil
        hasPendingWithoutRevision = false
        pendingProgrammaticMutationID = nil
    }

    private func clearPendingFileIfCleanLocked() {
        guard !hasPendingSnapshotLocked else { return }
        pendingFileID = nil
        commitTask?.cancel()
        commitTask = nil
    }

    private func scheduleCommitIfNeededLocked(delay: UInt64? = nil) {
        guard hasPendingSnapshotLocked,
              flushesInProgress == 0,
              !isCommitInFlight,
              commitTask == nil else {
            return
        }
        commitTask = makeCommitTask(delay: delay ?? commitDelayLocked())
    }

    private func commitDelayLocked() -> UInt64 {
        guard let lastCommitStartedAt else {
            // The WebView measures the quiet period from the actual edit.
            return 0
        }

        let elapsed = DispatchTime.now().uptimeNanoseconds - lastCommitStartedAt
        return throttleIntervalNanoseconds - min(elapsed, throttleIntervalNanoseconds)
    }

    private func makeCommitTask(delay: UInt64) -> Task<Void, Never> {
        Task { [onScheduledCommit] in
            do {
                if delay > 0 {
                    try await Task.sleep(nanoseconds: delay)
                }
                try Task.checkCancellation()
                await onScheduledCommit()
            } catch {
                return
            }
        }
    }

    private func commitIsInFlight() -> Bool {
        lock.lock()
        let isInFlight = isCommitInFlight
        lock.unlock()
        return isInFlight
    }
}
