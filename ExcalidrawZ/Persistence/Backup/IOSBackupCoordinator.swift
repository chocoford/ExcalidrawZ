#if os(iOS)
import Logging
import Observation
import SwiftUI

/// One scheduler for the app, including all open iPad windows.
@MainActor
@Observable
final class IOSBackupCoordinator {
    static let shared = IOSBackupCoordinator()

    private let logger = Logger(label: "IOSBackupCoordinator")
    private var isActive = false
    private var scheduledCheck: Task<Void, Never>?
    private var backupTask: Task<Bool, Error>?
    private var completedDay: Date?
    private var needsUnlockedRefresh = false

    private(set) var completedBackupCount = 0

    private init() {}

    func scenePhaseChanged(_ phase: ScenePhase) {
        isActive = phase == .active
        if isActive {
            scheduleCheck(after: needsUnlockedRefresh ? .seconds(5) : .seconds(60))
        } else {
            scheduledCheck?.cancel()
            scheduledCheck = nil
            if phase == .background {
                backupTask?.cancel()
            }
        }
    }

    func canvasDidClose() {
        needsUnlockedRefresh = true
        scheduleCheck(after: .seconds(5))
    }

    func didWriteBackup() {
        completedBackupCount += 1
    }

    private func scheduleCheck(after delay: Duration) {
        guard isActive, backupTask == nil else { return }
        scheduledCheck?.cancel()
        scheduledCheck = Task(priority: .background) {
            do {
                try await Task.sleep(for: delay)
                scheduledCheck = nil
                await runDailyBackup()
            } catch is CancellationError {
            } catch {
                logger.error("Could not schedule daily backup: \(error)")
            }
        }
    }

    private func runDailyBackup() async {
        guard isActive, backupTask == nil else { return }
        // Also check during long sessions that stay in the foreground across midnight.
        var nextCheckDelay = Duration.seconds(30 * 60)
        defer { scheduleCheck(after: needsUnlockedRefresh ? .seconds(5) : nextCheckDelay) }
        let refreshUnlocked = needsUnlockedRefresh
        needsUnlockedRefresh = false
        if !refreshUnlocked, let completedDay, Calendar.current.isDateInToday(completedDay) {
            return
        }

        let startDate = Date()
        let task = Task.detached(priority: .background) {
            try Task.checkCancellation()
            let context = PersistenceController.shared.newTaskContext()
            return try await BackupCoordinator.backupDay(
                context: context, date: startDate, refreshUnlocked: refreshUnlocked
            )
        }
        backupTask = task
        defer { backupTask = nil }

        do {
            if try await task.value {
                didWriteBackup()
            }
            completedDay = startDate
        } catch is CancellationError {
            needsUnlockedRefresh = needsUnlockedRefresh || refreshUnlocked
            nextCheckDelay = .seconds(60)
        } catch {
            logger.warning("Daily backup failed: \(error)")
        }
    }
}
#endif
