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
    }

    private let lock = NSLock()
    private let onScheduledCommit: @Sendable () async -> Void

    private var commitTask: Task<Void, Never>?
    private var isCommitInFlight = false
    private var latestStateRevision: Int?
    private var pendingRevision: Int?
    private var pendingFileID: String?
    private var hasPendingWithoutRevision = false
    private var lastCommitStartedAt: Date?

    private let initialDelayNanoseconds: UInt64 = 1_000_000_000
    private let throttleIntervalNanoseconds: UInt64 = 5_000_000_000
    private let canvasInputRetryDelayNanoseconds: UInt64 = 250_000_000

    init(onScheduledCommit: @escaping @Sendable () async -> Void) {
        self.onScheduledCommit = onScheduledCommit
    }

    func reset() {
        lock.lock()
        commitTask?.cancel()
        commitTask = nil
        isCommitInFlight = false
        latestStateRevision = nil
        pendingRevision = nil
        pendingFileID = nil
        hasPendingWithoutRevision = false
        lastCommitStartedAt = nil
        lock.unlock()
    }

    func recordLatestRevision(_ revision: Int?) {
        guard let revision else { return }
        lock.lock()
        latestStateRevision = max(latestStateRevision ?? revision, revision)
        lock.unlock()
    }

    func markClean(_ revision: Int?) {
        lock.lock()
        if let revision {
            if let latestStateRevision, revision < latestStateRevision {
                lock.unlock()
                return
            }
            latestStateRevision = revision
        }
        pendingRevision = nil
        pendingFileID = nil
        hasPendingWithoutRevision = false
        commitTask?.cancel()
        commitTask = nil
        lock.unlock()
    }

    func recordPendingContentDirtyMetadata(
        _ metadata: ExcalidrawCore.StateChangedMetadata,
        currentFileID: String?
    ) {
        let expectedFileID = metadata.currentFileId ?? currentFileID
        let expectedRevision = metadata.revision

        lock.lock()
        pendingFileID = expectedFileID
        if let expectedRevision {
            latestStateRevision = expectedRevision
            pendingRevision = expectedRevision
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

    func hasPendingDirtySnapshot() -> Bool {
        lock.lock()
        let hasPending = pendingRevision != nil || hasPendingWithoutRevision
        lock.unlock()
        return hasPending
    }

    func takeScheduledCommitState() -> CommitState? {
        lock.lock()
        guard !Task.isCancelled else {
            lock.unlock()
            return nil
        }
        let shouldCommit = pendingRevision != nil || hasPendingWithoutRevision
        guard shouldCommit else {
            commitTask = nil
            lock.unlock()
            return nil
        }

        let state = CommitState(
            expectedFileID: pendingFileID,
            expectedRevision: pendingRevision
        )
        commitTask = nil
        isCommitInFlight = true
        lastCommitStartedAt = Date()
        lock.unlock()
        return state
    }

    func completeScheduledCommit(deferredForCanvasInput: Bool) {
        lock.lock()
        isCommitInFlight = false
        let hasPendingChanges = pendingRevision != nil || hasPendingWithoutRevision
        if hasPendingChanges {
            // The snapshot has not started yet. Retry without waiting for
            // another full autosave interval.
            scheduleCommitIfNeededLocked(
                delay: deferredForCanvasInput ? canvasInputRetryDelayNanoseconds : nil
            )
        }
        lock.unlock()
    }

    func takeFlushState() -> CommitState? {
        lock.lock()
        let shouldFlush = pendingRevision != nil || hasPendingWithoutRevision
        guard shouldFlush else {
            lock.unlock()
            return nil
        }

        let state = CommitState(
            expectedFileID: pendingFileID,
            expectedRevision: pendingRevision
        )
        commitTask?.cancel()
        commitTask = nil
        lock.unlock()
        return state
    }

    func waitForCommitToFinish() async {
        while true {
            guard !commitIsInFlight() else {
                try? await Task.sleep(nanoseconds: 50_000_000)
                continue
            }
            return
        }
    }

    func markCommitted(
        snapshotRevision: Int?,
        fallbackRevision: Int?
    ) {
        lock.lock()
        let committedRevision = snapshotRevision ?? fallbackRevision
        if let committedRevision,
           let latestStateRevision,
           committedRevision < latestStateRevision {
            lock.unlock()
            return
        }

        pendingRevision = nil
        pendingFileID = nil
        hasPendingWithoutRevision = false
        commitTask = nil
        if let committedRevision {
            latestStateRevision = committedRevision
        }
        lock.unlock()
    }

    private func scheduleCommitIfNeededLocked(delay: UInt64? = nil) {
        guard !isCommitInFlight,
              commitTask == nil else {
            return
        }
        commitTask = makeCommitTask(delay: delay ?? commitDelayLocked())
    }

    private func commitDelayLocked() -> UInt64 {
        guard let lastCommitStartedAt else {
            return initialDelayNanoseconds
        }

        let elapsed = Date().timeIntervalSince(lastCommitStartedAt)
        let throttleInterval = TimeInterval(throttleIntervalNanoseconds) / 1_000_000_000
        let remaining = max(0, throttleInterval - elapsed)
        return UInt64(remaining * 1_000_000_000)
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
