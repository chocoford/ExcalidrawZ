import CoreData
import Foundation

enum BackupCoordinator {
    @discardableResult
    static func backupDay(
        context: NSManagedObjectContext,
        date: Date,
        refreshUnlocked: Bool = false,
        reportProgress: BackupProgressHandler? = nil
    ) async throws -> Bool {
        let task = await BackupWriteQueue.shared.enqueue {
            try await writeDailyBackup(
                context: context, date: date, refreshUnlocked: refreshUnlocked, reportProgress: reportProgress
            )
        }
        return try await withTaskCancellationHandler {
            try await task.value
        } onCancel: {
            task.cancel()
        }
    }
}

actor BackupWriteQueue {
    static let shared = BackupWriteQueue()

    private var previousWrite: Task<Void, Never>?

    /// Serialize snapshot writes so that installing a full day also preserves
    /// unlock backups queued immediately before it.
    func enqueue<Value: Sendable>(
        _ operation: @escaping @Sendable () async throws -> Value
    ) -> Task<Value, Error> {
        let precedingWrite = previousWrite
        let task = Task.detached(priority: .utility) {
            await precedingWrite?.value
            try Task.checkCancellation()
            return try await operation()
        }
        previousWrite = Task { _ = await task.result }
        return task
    }
}
