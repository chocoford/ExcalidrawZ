import Foundation
import Logging
import UniformTypeIdentifiers

actor UnlockTriggeredBackupCoordinator {
    static let shared = UnlockTriggeredBackupCoordinator()

    private let logger = Logger(label: "UnlockTriggeredBackupCoordinator")
    private var pendingRecoveryKeys: [RecoveryKey] = []

    func schedule(authorizedBy recoveryKey: RecoveryKey) async {
        guard !pendingRecoveryKeys.contains(recoveryKey) else { return }
        pendingRecoveryKeys.append(recoveryKey)
        let day = backupDateFormatter().string(from: .now)
        let write = await BackupWriteQueue.shared.enqueue {
            let snapshot = try getBackupsDir().appendingPathComponent(day, conformingTo: .directory)
            let context = PersistenceController.shared.newTaskContext()
            let groups = try await cloudBackupGroups(context: context)
            var progress = try BackupSnapshotProgress.load(from: snapshot)
            progress?.discardMissingUnlockedDrawings(in: snapshot)
            let drawings = protectedCloudBackupDrawings(in: groups, excluding: progress?.unlockedFilePaths ?? [:])
            return try await backupProtectedCloudFiles(
                in: snapshot,
                context: context,
                drawings: drawings,
                replacingExisting: false
            ) { encryptedContent, fileID in
                try decryptProtectedBackupFile(encryptedContent, fileID: fileID, using: recoveryKey)
            }
        }
        Task {
            defer { pendingRecoveryKeys.removeAll { $0 == recoveryKey } }
            do {
#if os(iOS)
                if try await write.value { await IOSBackupCoordinator.shared.didWriteBackup() }
#else
                _ = try await write.value
#endif
            } catch is CancellationError {
            } catch {
                logger.warning("Unlock-triggered backup failed: \(error)")
            }
        }
    }
}
