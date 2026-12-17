//
//  AppDelegate.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2022/12/30.
//

import Observation
import Foundation
import SwiftUI
import Logging
import CoreSpotlight
import MSAL

extension Notification.Name {
    static let didOpenFromUrls = Notification.Name("DidOpenFromUrls")
}

#if os(macOS)
import AppKit

@MainActor
final class ApplicationTerminationCanvasFlushCoordinator {
    static let shared = ApplicationTerminationCanvasFlushCoordinator()

    private weak var fileState: FileState?

    private init() {}

    func register(fileState: FileState) {
        self.fileState = fileState
    }

    func flushPendingCanvasSnapshot() async -> Bool {
        await fileState?.flushPendingCanvasSnapshotBeforeTermination() ?? true
    }
}

@MainActor
@Observable
final class ApplicationTerminationPresentationCoordinator {
    static let shared = ApplicationTerminationPresentationCoordinator()

    private(set) var targetWindowNumber: Int?
    private(set) var stage: ApplicationTerminationStage = .screenAnnotationSaves
    private(set) var backupProgress: Double?

    private var cancelAction: (() -> Void)?
    private var forceQuitAction: (() -> Void)?

    private init() {}

    func update(stage: ApplicationTerminationStage) {
        self.stage = stage
        backupProgress = nil
    }

    func update(backupProgress: Double) {
        self.backupProgress = backupProgress
    }

    func present(
        on windowNumber: Int,
        cancelAction: @escaping () -> Void,
        forceQuitAction: @escaping () -> Void
    ) {
        self.cancelAction = cancelAction
        self.forceQuitAction = forceQuitAction
        targetWindowNumber = windowNumber
    }

    func dismiss() {
        targetWindowNumber = nil
        backupProgress = nil
        cancelAction = nil
        forceQuitAction = nil
    }

    func cancelTermination() {
        let action = cancelAction
        dismiss()
        action?()
    }

    func forceQuit() {
        let action = forceQuitAction
        dismiss()
        action?()
    }
}

enum ApplicationTerminationStage {
    case screenAnnotationSaves
    case backgroundDocumentOperations
    case currentDrawing
    case applicationData
    case backup
}

class AppDelegate: NSObject, NSApplicationDelegate {
    let logger = Logger(label: "AppDelegate")
    private var isHandlingApplicationTermination = false
    private var terminationTask: Task<Void, Never>?
    private var terminationPresentationTask: Task<Void, Never>?

    private static let terminationPresentationDelay: UInt64 = 600_000_000
    
    func applicationWillTerminate(_ notification: Notification) {
        PersistenceController.shared.save()
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard !isHandlingApplicationTermination else {
            return .terminateCancel
        }

        isHandlingApplicationTermination = true
        scheduleTerminationSheetIfNeeded(for: sender)
        terminationTask = Task { @MainActor [weak self, weak sender] in
            guard let self, let sender else { return }
            let canTerminate = await prepareForApplicationTermination()
            guard !Task.isCancelled, isHandlingApplicationTermination else {
                return
            }
            finishTerminationRequest(sender, shouldTerminate: canTerminate)
        }
        return .terminateLater
    }

    @MainActor
    private func scheduleTerminationSheetIfNeeded(for application: NSApplication) {
        guard application.isActive,
              let window = application.mainWindow,
              window.isVisible,
              !window.isMiniaturized else {
            return
        }

        let windowNumber = window.windowNumber
        terminationPresentationTask = Task { @MainActor [weak self, weak application] in
            try? await Task.sleep(nanoseconds: Self.terminationPresentationDelay)
            guard let self,
                  let application,
                  !Task.isCancelled,
                  isHandlingApplicationTermination,
                  application.isActive,
                  let targetWindow = application.windows.first(where: {
                      $0.windowNumber == windowNumber
                  }),
                  targetWindow.isVisible,
                  !targetWindow.isMiniaturized else {
                return
            }

            ApplicationTerminationPresentationCoordinator.shared.present(
                on: windowNumber,
                cancelAction: { [weak self, weak application] in
                    guard let self, let application else { return }
                    self.finishTerminationRequest(application, shouldTerminate: false)
                },
                forceQuitAction: { [weak self, weak application] in
                    guard let self, let application else { return }
                    self.finishTerminationRequest(application, shouldTerminate: true)
                }
            )
        }
    }

    @MainActor
    private func finishTerminationRequest(
        _ application: NSApplication,
        shouldTerminate: Bool
    ) {
        guard isHandlingApplicationTermination else { return }
        terminationPresentationTask?.cancel()
        terminationPresentationTask = nil
        terminationTask?.cancel()
        terminationTask = nil
        ApplicationTerminationPresentationCoordinator.shared.dismiss()
        isHandlingApplicationTermination = false
        application.reply(toApplicationShouldTerminate: shouldTerminate)
    }
    
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return false
    }

    @MainActor
    private func prepareForApplicationTermination() async -> Bool {
        guard !Task.isCancelled else { return false }
        updateTerminationStage(.screenAnnotationSaves)
        await ScreenAnnotationSaveTaskManager.shared.waitUntilIdle()
        guard !Task.isCancelled else { return false }
        updateTerminationStage(.backgroundDocumentOperations)
        await OffscreenExcalidrawEditor.waitForPendingOperations()
        guard !Task.isCancelled else { return false }
        updateTerminationStage(.currentDrawing)
        guard await ApplicationTerminationCanvasFlushCoordinator.shared.flushPendingCanvasSnapshot(),
              !Task.isCancelled else { return false }
        updateTerminationStage(.applicationData)
        PersistenceController.shared.save()
        guard !Task.isCancelled else { return false }
        updateTerminationStage(.backup)
        do {
            try await backupBeforeTermination()
        } catch is CancellationError {
        } catch {
            logger.warning("Backup before app termination failed: \(error)")
        }
        return !Task.isCancelled
    }

    @MainActor
    private func backupBeforeTermination() async throws {
        let (updates, continuation) = AsyncStream<Double>.makeStream(bufferingPolicy: .bufferingNewest(1))
        let displayTask = Task { @MainActor in
            for await progress in updates {
                guard !Task.isCancelled else { return }
                ApplicationTerminationPresentationCoordinator.shared.update(backupProgress: progress)
            }
        }
        defer {
            displayTask.cancel()
            continuation.finish()
        }
        _ = try await withTaskCancellationHandler {
            try await BackupCoordinator.backupDay(
                context: PersistenceController.shared.newTaskContext(),
                date: .now,
                refreshUnlocked: true,
                reportProgress: { continuation.yield($0) }
            )
        } onCancel: {
            displayTask.cancel()
            continuation.finish()
        }
    }

    @MainActor
    private func updateTerminationStage(_ stage: ApplicationTerminationStage) {
        guard isHandlingApplicationTermination else { return }
        ApplicationTerminationPresentationCoordinator.shared.update(stage: stage)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        // disable auto capitalization
        UserDefaults.standard.set(false, forKey: "NSAutomaticCapitalizationEnabled")
    }

    func application(
        _ application: NSApplication,
        didRegisterForRemoteNotificationsWithDeviceToken deviceToken: Data
    ) {
        logger.info(
            "Remote notification registration succeeded tokenBytes=\(deviceToken.count)"
        )
    }

    func application(
        _ application: NSApplication,
        didFailToRegisterForRemoteNotificationsWithError error: Error
    ) {
        logger.warning("Remote notification registration failed: \(error)")
    }
    
    func application(_ sender: NSApplication, openFile filename: String) -> Bool {
        logger.info("application did open file")
        return true
    }
    
    func application(_ sender: Any, openFileWithoutUI filename: String) -> Bool {
        return true
    }
    
    func application(_ sender: NSApplication, openFiles filenames: [String]) {
        logger.info(#function)
    }
    
    func application(_ application: NSApplication, open urls: [URL]) {
        logger.info("\(#function), urls: \(urls)")
    }
    
    // Continuous Activity
    func application(
        _ application: NSApplication,
        continue userActivity: NSUserActivity,
        restorationHandler: @escaping ([any NSUserActivityRestoring]) -> Void
    ) -> Bool {
        return handleUserActivity(userActivity)
    }
}

private extension NSApplication {
    @MainActor
    var visibleMainWindows: [NSWindow] {
        windows.filter { window in
            window.isVisible && window.canBecomeMain && !window.isMiniaturized
        }
    }
}


#elseif os(iOS)
import UIKit
class AppDelegate: NSObject, UIApplicationDelegate {
    let logger = Logger(label: "AppDelegate")

    func application(
        _ application: UIApplication,
        didRegisterForRemoteNotificationsWithDeviceToken deviceToken: Data
    ) {
        logger.info(
            "Remote notification registration succeeded tokenBytes=\(deviceToken.count)"
        )
    }

    func application(
        _ application: UIApplication,
        didFailToRegisterForRemoteNotificationsWithError error: Error
    ) {
        logger.warning("Remote notification registration failed: \(error)")
    }

    func application(
        _ application: UIApplication,
        continue userActivity: NSUserActivity,
        restorationHandler: @escaping ([any UIUserActivityRestoring]?) -> Void
    ) -> Bool {
        return handleUserActivity(userActivity)
    }

    func application(
        _ app: UIApplication,
        open url: URL,
        options: [UIApplication.OpenURLOptionsKey: Any] = [:]
    ) -> Bool {
        MSALPublicClientApplication.handleMSALResponse(
            url,
            sourceApplication: options[.sourceApplication] as? String
        )
    }
}
#endif

extension AppDelegate {
//#if canImport(AppKit)
//    typealias PlatformUserActivityRestoring = NSUserActivityRestoring
//#elseif canImport(UIKit)
//    typealias PlatformUserActivityRestoring = UIUserActivityRestoring
//#endif
    func handleUserActivity(
        _ userActivity: NSUserActivity//,
        // restorationHandler: @escaping ([any PlatformUserActivityRestoring]?) -> Void
    ) -> Bool {
        logger.info("[AppDelegate] application received activity: \(userActivity.title ?? "")")
        if userActivity.activityType == CSSearchableItemActionType {
            NotificationCenter.default.post(name: .onContinueUserSearchableItemAction, object: userActivity)
            return true
        }
        if userActivity.activityType == CSQueryContinuationActionType {
            NotificationCenter.default.post(name: .onContinueUserQueryContinuationAction, object: userActivity)
            return true
        }
        
        return false
    }
}
