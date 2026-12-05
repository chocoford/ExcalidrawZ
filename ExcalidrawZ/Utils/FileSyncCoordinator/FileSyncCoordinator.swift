//
//  FileSyncCoordinator.swift
//  ExcalidrawZ
//
//  Created by Claude on 12/23/25.
//

import Foundation
import Logging

/// System-level coordinator for file synchronization and status monitoring.
///
/// This actor manages:
/// - Folder monitoring (file system events)
/// - iCloud status tracking (per-file via FileStatusService)
/// - Safe file access coordination
///
/// Usage:
/// ```swift
/// // Register a folder for monitoring
/// try await FileSyncCoordinator.shared.addFolder(at: folderURL, options: .default)
///
/// // Get status from FileStatusService
/// let statusBox = FileStatusService.shared.getOrCreateBox(
///     fileID: fileURL.absoluteString,
///     defaultStatus: .localFileDefault
/// )
/// ```
actor FileSyncCoordinator {
    // MARK: - Singleton

    static let shared = FileSyncCoordinator()

    // MARK: - Properties

    private let logger = Logger(label: "FileSyncCoordinator")

    /// Active folder monitors (keyed by folder URL)
    private var folderMonitors: [URL: FolderMonitor] = [:]
#if os(iOS)
    private var visibleFilesByBrowser: [UUID: Set<URL>] = [:]
    private var visibilityRevision: UInt64 = 0
#endif

    /// File coordinator for safe file operations
    private let fileCoordinator = FileCoordinator.shared
    private var downloadTasks: [URL: Task<Void, Error>] = [:]

    /// AsyncStream continuation for file change events
    private var eventContinuation: AsyncStream<FSChangeEvent>.Continuation?

    // MARK: - Initialization

    private init() {
        logger.info("FileSyncCoordinator initialized")
    }
    
    // MARK: - Folder Management
    
    /// Register a folder for monitoring
    /// - Parameters:
    ///   - url: The folder URL to monitor
    ///   - options: Configuration options
    /// - Throws: FolderError if folder is invalid or inaccessible
    func addFolder(
        at url: URL,
        options: FolderSyncOptions,
        securityScopeBookmarkData: Data? = nil
    ) async throws {
        // Validate URL
        guard url.isFileURL else {
            throw FolderError.invalidFolder
        }
        
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: url.filePath, isDirectory: &isDirectory),
              isDirectory.boolValue else {
            throw FolderError.folderNotFound
        }
        
        // Check if already monitoring
        guard folderMonitors[url] == nil else {
            logger.warning("Folder already being monitored: \(url.filePath)")
            throw FolderError.alreadyMonitoring
        }
        
        // Create and start monitor
        let monitor = FolderMonitor(
            folderURL: url,
            securityScopeBookmarkData: securityScopeBookmarkData,
            options: options,
            onFileEvent: { [weak self] event in
                await self?.handleFileEvent(event)
            }
        )
        
        do {
            try await monitor.start()
            folderMonitors[url] = monitor
#if os(iOS)
            await updateVisibleFileMonitors()
#endif
        } catch {
            await monitor.stop()
            throw error
        }
        
        logger.info("Successfully started monitoring folder: \(url.filePath)")
    }
    
    /// Remove a folder from monitoring
    /// - Parameter url: The folder URL to stop monitoring
    func removeFolder(at url: URL) async {
        guard let monitor = folderMonitors[url] else {
            logger.warning("Attempted to remove folder that wasn't being monitored: \(url.lastPathComponent)")
            return
        }

        logger.info("Removing folder from monitoring: \(url.lastPathComponent)")

        await monitor.stop()
        folderMonitors.removeValue(forKey: url)
#if os(iOS)
        await updateVisibleFileMonitors()
#endif

        logger.info("Successfully stopped monitoring folder: \(url.lastPathComponent)")
    }
    
    /// Remove all folders from monitoring
    func removeAllFolders() async {
        logger.info("Removing all folders from monitoring")

        for (_, monitor) in folderMonitors {
            await monitor.stop()
        }

        folderMonitors.removeAll()

        logger.info("All folders removed from monitoring")
    }
    
    // MARK: - File Status Update

    /// Update file status directly (called by ICloudStatusMonitor)
    /// - Parameters:
    ///   - fileURL: The file URL
    ///   - status: The new status
    func updateFileStatus(for fileURL: URL, status: ICloudFileStatus) async {
        // Metadata can still report a placeholder while a coordinated read is waiting for iCloud.
        guard downloadTasks[fileURL.standardizedFileURL] == nil else { return }
        await publishFileStatus(for: fileURL, status: status)
    }

    private func publishFileStatus(for fileURL: URL, status: ICloudFileStatus) async {
        let didChange = await MainActor.run {
            let file = FileState.ActiveFile.localFile(fileURL)
            let box = FileStatusService.shared.statusBox(for: file)
            let previous = box.status.iCloudStatus
            guard previous != status else { return false }
            box.updateICloudStatus(status)
            if status.isAvailable, previous == .notDownloaded || previous == .loading || previous.isInProgress {
                FileCoverCacheCoordinator.shared.refreshCoverIfTracked(for: file, priority: .background)
            }
            return true
        }

        if didChange {
            eventContinuation?.yield(.statusChanged(url: fileURL, status: status))
        }
    }

#if os(iOS)
    func setVisibleFiles(_ urls: Set<URL>, browserID: UUID) async {
        guard !Task.isCancelled else { return }
        let files = Set(urls.map(\.standardizedFileURL))
        guard (visibleFilesByBrowser[browserID] ?? []) != files else { return }
        visibleFilesByBrowser[browserID] = files.isEmpty ? nil : files
        await updateVisibleFileMonitors()
    }

    private func updateVisibleFileMonitors() async {
        visibilityRevision &+= 1
        let revision = visibilityRevision
        let roots = folderMonitors.keys.sorted { $0.path.count > $1.path.count }
        var visibleFilesByRoot: [URL: Set<URL>] = [:]
        for fileURL in Set(visibleFilesByBrowser.values.joined()) {
            if let root = roots.first(where: { fileURL.isContained(in: $0) }) {
                visibleFilesByRoot[root, default: []].insert(fileURL)
            }
        }

        for root in roots {
            guard revision == visibilityRevision else { return }
            await folderMonitors[root]?.setVisibleFiles(visibleFilesByRoot[root] ?? [], revision: revision)
        }
    }
#endif

    // MARK: - File Change Events

    /// Subscribe to file change events
    ///
    /// Usage:
    /// ```swift
    /// Task {
    ///     for await event in await FileSyncCoordinator.shared.fileChangesStream {
    ///         switch event {
    ///             case .created(let url):
    ///                 print("File created: \(url)")
    ///             case .statusChanged(let url, let status):
    ///                 print("Status changed: \(url) - \(status)")
    ///             // ...
    ///         }
    ///     }
    /// }
    /// ```
    /// - Returns: AsyncStream of FSChangeEvent
    var fileChangesStream: AsyncStream<FSChangeEvent> {
        AsyncStream { continuation in
            self.eventContinuation = continuation

            continuation.onTermination = { @Sendable [weak self] _ in
                Task {
                    await self?.clearEventContinuation()
                }
            }
        }
    }

    private func clearEventContinuation() {
        eventContinuation = nil
    }

    // MARK: - File Operations

    /// Open a file safely, downloading if necessary
    /// - Parameter url: The file URL to open
    /// - Returns: File data
    /// - Throws: FileCoordinatorError if unable to open file
    func openFile(_ url: URL) async throws -> Data {
        return try await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
            try await self.openAccessibleFile(url)
        }
    }

    /// Opens a URL whose file-scoped security grant is already retained by
    /// the caller, such as a document delivered through SwiftUI `onOpenURL`.
    /// Do not resolve a containing Linked Folder bookmark for these files: it
    /// may be stale and is unrelated to the direct grant.
    func openFileWithActiveSecurityScope(_ url: URL) async throws -> Data {
        try await openAccessibleFile(url)
    }

    private func openAccessibleFile(_ url: URL) async throws -> Data {
        if let status = try? await ICloudStatusChecker.shared.checkStatus(for: url),
           status == .notDownloaded || status == .outdated || status.isInProgress {
            try await downloadFileWithActiveSecurityScope(url)
        }
        return try await fileCoordinator.coordinatedRead(url: url) { coordinatedURL in
            try Data(contentsOf: coordinatedURL)
        }
    }

    /// Save data to a file safely
    /// - Parameters:
    ///   - url: The file URL to save to
    ///   - data: The data to write
    /// - Throws: FileCoordinatorError if unable to save file
    func saveFile(at url: URL, data: Data) async throws {
        let fileCoordinator = self.fileCoordinator
        try await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
            try await fileCoordinator.coordinatedWrite(url: url, data: data)
        }
    }

    /// Download an iCloud file
    /// - Parameter url: The file URL to download
    /// - Throws: FileCoordinatorError if unable to download
    func downloadFile(_ url: URL) async throws {
        try await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
            try await self.downloadFileWithActiveSecurityScope(url)
        }
    }

    func downloadFileWithActiveSecurityScope(_ url: URL) async throws {
        let key = url.standardizedFileURL
        if let task = downloadTasks[key] {
            return try await task.value
        }

        let task = Task {
            do {
                let status = try await ICloudStatusChecker.shared.checkStatus(for: url)
                switch status {
                    case .notDownloaded, .outdated, .downloading:
                        await publishFileStatus(for: url, status: .downloading(progress: nil))
                    default:
                        break
                }
                try await fileCoordinator.downloadFile(url: url)
            } catch {
                await publishFileStatus(for: url, status: .error(error.localizedDescription))
                throw error
            }

            do {
                let status = try await ICloudStatusChecker.shared.checkStatus(for: url)
                await publishFileStatus(for: url, status: status)
            } catch {
                await publishFileStatus(for: url, status: .error(error.localizedDescription))
            }
        }
        downloadTasks[key] = task
        defer { downloadTasks[key] = nil }
        try await task.value
    }

    func evictLocalCopy(of url: URL) async throws {
        let fileCoordinator = self.fileCoordinator
        try await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
            try await fileCoordinator.evictLocalCopy(of: url)
            await self.refreshFileStatus(for: url)
        }
    }

    private func refreshFileStatus(for url: URL) async {
        if let status = try? await ICloudStatusChecker.shared.checkStatus(for: url) {
            await updateFileStatus(for: url, status: status)
        }
    }

    /// Delete a file safely
    /// - Parameter url: The file URL to delete
    /// - Throws: FileCoordinatorError if unable to delete
    func deleteFile(_ url: URL) async throws {
        let fileCoordinator = self.fileCoordinator
        try await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
            try await fileCoordinator.deleteFile(url: url)
        }
    }

    // MARK: - File Event Handling

    /// Handle file system events
    ///
    /// Note: For iCloud files, ICloudStatusMonitor will handle status updates.
    private func handleFileEvent(_ event: FileEvent) async {
        switch event {
            case .created(let url):
                logger.debug("File created: \(url.lastPathComponent)")
                eventContinuation?.yield(.created(url))

            case .modified(let url):
                logger.debug("File modified: \(url.lastPathComponent)")
                eventContinuation?.yield(.modified(url))

            case .deleted(let url):
                logger.debug("File deleted: \(url.lastPathComponent)")
                eventContinuation?.yield(.deleted(url))

            case .renamed(let oldURL, let newURL):
                logger.debug("File renamed: \(oldURL.lastPathComponent) -> \(newURL.lastPathComponent)")
                eventContinuation?.yield(.renamed(old: oldURL, new: newURL))
        }
    }
}

// MARK: - File Events

enum FileEvent {
    case created(URL)
    case modified(URL)
    case deleted(URL)
    case renamed(old: URL, new: URL)
}

/// File system change events emitted by FileSyncCoordinator
///
/// Subscribe to these events to be notified of file system changes and iCloud status updates.
enum FSChangeEvent: Sendable {
    /// File was created
    case created(URL)

    /// File content was modified
    case modified(URL)

    /// File was deleted
    case deleted(URL)

    /// File was renamed
    case renamed(old: URL, new: URL)

    /// File iCloud status changed (downloading, downloaded, uploading, etc.)
    case statusChanged(url: URL, status: ICloudFileStatus)
}

// MARK: - Folder Errors

enum FolderError: LocalizedError {
    case permissionDenied
    case folderNotFound
    case invalidFolder
    case alreadyMonitoring

    var errorDescription: String? {
        switch self {
            case .permissionDenied:
                return String(localizable: .folderErrorDescriptionPermissionDenied)
            case .folderNotFound:
                return String(localizable: .folderErrorDescriptionNotFound)
            case .invalidFolder:
                return String(localizable: .folderErrorDescriptionInvalid)
            case .alreadyMonitoring:
                return String(localizable: .folderErrorDescriptionAlreadyMonitoring)
        }
    }
}
