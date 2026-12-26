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
#if os(iOS)
    private var linkedDownloadTasks: [String: Task<Void, Error>] = [:]
    private var linkedDownloadsReading: [String: Int] = [:]
#endif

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
        
#if os(iOS)
        // A bookmarked iCloud folder can exist while its directory listing
        // is unavailable locally. Let the presenter reopen the saved grant.
        let requiresLocalDirectory = securityScopeBookmarkData == nil
#else
        let requiresLocalDirectory = true
#endif
        if requiresLocalDirectory {
            var isDirectory: ObjCBool = false
            guard FileManager.default.fileExists(atPath: url.filePath, isDirectory: &isDirectory),
                  isDirectory.boolValue else {
                throw FolderError.folderNotFound
            }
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
#if os(iOS)
        let key = fileURL.linkedFileStatusKey
        guard linkedDownloadTasks[key] == nil, linkedDownloadsReading[key] == nil else { return }
#endif
        await publishFileStatus(for: fileURL, status: status)
    }

    private func publishFileStatus(
        for fileURL: URL,
        status: ICloudFileStatus,
        replacingWhen shouldReplace: @Sendable (ICloudFileStatus) -> Bool = { _ in true }
    ) async {
        let didChange = await MainActor.run {
            let file = FileState.ActiveFile.localFile(fileURL)
            let box = FileStatusService.shared.statusBox(for: file)
            let previous = box.status.iCloudStatus
            guard previous != status, shouldReplace(previous) else { return false }
            box.updateICloudStatus(status)
            if status.isAvailable, !previous.isAvailable {
                FileCoverCacheCoordinator.shared.refreshCoverIfTracked(for: file, priority: .background)
                NotificationCenter.default.post(name: .iCloudFileDidFinishDownloading, object: fileURL)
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
        try await readFile(url) { try Data(contentsOf: $0) }
    }

    func readFile<T: Sendable>(
        _ url: URL,
        reportsReadFailure: Bool = true,
        read: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        do {
            let result = try await LocalFolder.withResolvedLinkedFileAccess(at: url) { resolvedURL, rootURL in
#if os(iOS)
                if let rootURL {
                    return try await self.readLinkedFile(
                        resolvedURL, root: rootURL, statusURL: url, reportsReadFailure: reportsReadFailure, read: read
                    )
                }
#endif
                return try await self.readAccessibleFile(resolvedURL, read: read)
            }
            await FileStatusService.shared.updateLinkedFileReadError(nil, at: url)
            return result
        } catch where reportsReadFailure && LocalFolder.isReadPermissionDenied(error) {
            await FileStatusService.shared.updateLinkedFileReadError(error.localizedDescription, at: url)
            throw error
        }
    }

    /// Opens a URL whose file-scoped security grant is already retained by
    /// the caller, such as a document delivered through SwiftUI `onOpenURL`.
    /// Do not resolve a containing Linked Folder bookmark for these files: it
    /// may be stale and is unrelated to the direct grant.
    func openFileWithActiveSecurityScope(_ url: URL) async throws -> Data {
        try await readAccessibleFile(url) { try Data(contentsOf: $0) }
    }

    private func readAccessibleFile<T: Sendable>(
        _ url: URL,
        read: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        if let status = try? await ICloudStatusChecker.shared.checkStatus(for: url) {
            switch status {
                case .notDownloaded, .outdated, .downloading:
                    try await downloadFileWithActiveSecurityScope(url)
                default:
                    break
            }
        }
        try Task.checkCancellation()
        return try await fileCoordinator.coordinatedRead(url: url, accessor: read)
    }

#if os(iOS)
    private func readLinkedFile<T: Sendable>(
        _ url: URL,
        root: URL,
        statusURL: URL,
        reportsReadFailure: Bool,
        read: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        do {
            do {
                return try await readLinkedFileOnce(url, root: root, statusURL: statusURL, read: read)
            } catch where reportsReadFailure && LocalFolder.isReadPermissionDenied(error) {
                // A newly created item can take a moment to become readable through File Provider.
                try await Task.sleep(for: .milliseconds(600))
                return try await readLinkedFileOnce(url, root: root, statusURL: statusURL, read: read)
            }
        } catch is CancellationError {
            if let status = try? LinkedFolderScanner.downloadStatus(at: url) {
                await updateFileStatus(for: statusURL, status: status)
            }
            throw CancellationError()
        } catch {
            let key = statusURL.linkedFileStatusKey
            if linkedDownloadTasks[key] == nil, linkedDownloadsReading[key] == nil {
                if reportsReadFailure {
                    await publishFileStatus(for: statusURL, status: .error(error.localizedDescription))
                } else {
                    // Leave a failed preview in the download workflow so the monitor can retry it when ready.
                    let pending = LinkedFolderScanner.pendingDownload(at: url)?.status ?? .notDownloaded
                    await publishFileStatus(for: statusURL, status: pending) { previous in
                        if case .downloading = previous { return true }
                        return false
                    }
                }
            }
            throw error
        }
    }

    private func readLinkedFileOnce<T: Sendable>(
        _ url: URL,
        root: URL,
        statusURL: URL,
        read: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        try Task.checkCancellation()
        let status = try? LinkedFolderScanner.downloadStatus(at: url)
        let readError: Error?
        switch status {
            case .notDownloaded, .outdated, .downloading:
                readError = nil
            default:
                do {
                    // A metadata probe can fail even when the coordinator can grant access to the file.
                    let result = try await fileCoordinator.coordinatedLinkedRead(at: url, accessor: read)
                    await publishFileStatus(for: statusURL, status: status ?? .downloaded) { previous in
                        switch previous {
                            case .notDownloaded, .downloading, .loading, .error: return true
                            default: return false
                        }
                    }
                    return result
                } catch where Self.shouldTryLinkedDownload(after: error) {
                    // An evicted iCloud ancestor can leave a cached drawing URL
                    // that cannot be stat'ed or read until the directory returns.
                    readError = error
                }
        }
        do {
            try await materializeLinkedFile(url, root: root, statusURL: statusURL, readError: readError)
            try Task.checkCancellation()
            return try await readMaterializedLinkedFile(url, statusURL: statusURL, read: read)
        } catch where LocalFolder.isReadPermissionDenied(error) {
            guard let components = url.relativeFilePathComponents(in: root), !components.isEmpty else { throw error }
            return try await readFromLinkedRoot(root, path: components, statusURL: statusURL, read: read)
        }
    }

    private func readFromLinkedRoot<T: Sendable>(
        _ root: URL,
        path: ArraySlice<String>,
        statusURL: URL,
        read: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        var item = root
        var childScopes: [URL] = []
        defer {
            for url in childScopes.reversed() { url.stopAccessingSecurityScopedResource() }
        }
        for component in path {
            try Task.checkCancellation()
            // Enumerating with the provider's directory URL can yield a fresh
            // scoped child URL. Rebuilding a path from the cache loses it.
            item = try await fileCoordinator.coordinatedLinkedRead(at: item) { directory in
                let children = try FileManager.default.contentsOfDirectory(
                    at: directory, includingPropertiesForKeys: [.isSymbolicLinkKey], options: [.skipsHiddenFiles]
                )
                guard let child = children.first(where: { $0.lastPathComponent == component }) else {
                    throw CocoaError(.fileReadNoSuchFile)
                }
                if (try? child.resourceValues(forKeys: [.isSymbolicLinkKey]))?.isSymbolicLink == true {
                    throw CocoaError(.fileReadNoPermission)
                }
                return child
            }
            if item.startAccessingSecurityScopedResource() { childScopes.append(item) }
        }

        switch try? LinkedFolderScanner.downloadStatus(at: item) {
            case .notDownloaded, .outdated, .downloading:
                try await materializeLinkedFile(item, root: root, statusURL: statusURL)
            default:
                break
        }
        try Task.checkCancellation()
        return try await readMaterializedLinkedFile(item, statusURL: statusURL, read: read)
    }

    private func readMaterializedLinkedFile<T: Sendable>(
        _ url: URL, statusURL: URL, read: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        let key = statusURL.linkedFileStatusKey
        linkedDownloadsReading[key, default: 0] += 1
        defer {
            if let remaining = linkedDownloadsReading[key], remaining > 1 {
                linkedDownloadsReading[key] = remaining - 1
            } else {
                linkedDownloadsReading.removeValue(forKey: key)
            }
        }
        let result = try await fileCoordinator.coordinatedLinkedRead(at: url, accessor: read)
        // The coordinated read has succeeded even if metadata still says downloading.
        await publishFileStatus(for: statusURL, status: .downloaded)
        return result
    }

    private func materializeLinkedFile(
        _ url: URL,
        root: URL,
        statusURL: URL,
        readError: Error? = nil
    ) async throws {
        try Task.checkCancellation()
        let key = statusURL.linkedFileStatusKey
        if let task = linkedDownloadTasks[key] {
            return try await task.value
        }
        guard let components = url.relativeFilePathComponents(in: root), !components.isEmpty else {
            throw readError ?? CocoaError(.fileReadNoPermission)
        }
        let task = Task {
            var items = [root]
            var parent = root
            for component in components.dropLast() {
                parent.appendPathComponent(component, isDirectory: true)
                items.append(parent)
            }
            items.append(url)

            let clock = ContinuousClock()
            let deadline = clock.now + .seconds(60)
            for item in items {
                let isFile = item == url
                let status = try? LinkedFolderScanner.downloadStatus(at: item)
                if !isFile, status?.isAvailable == true, FileManager.default.isReadableFile(atPath: item.path) {
                    continue
                }
                if case .downloading = status {
                    // The system already has this request in flight.
                } else {
                    do {
                        try FileManager.default.startDownloadingUbiquitousItem(at: item)
                        logger.debug("Requested iCloud download for linked item: \(item.lastPathComponent)")
                    } catch {
                        logger.debug("iCloud download request failed for linked item \(item.lastPathComponent): \(error)")
                        // A provider may only serve download requests for the
                        // file itself. Try its descendants before failing.
                        if !isFile { continue }
                        throw readError ?? error
                    }
                }
                await publishFileStatus(for: statusURL, status: .downloading(progress: nil))
                // The coordinated read waits for the file itself. A stale
                // resource value must not block that read from starting.
                if isFile { return }

                while true {
                    let status = try? LinkedFolderScanner.downloadStatus(at: item)
                    if status?.isAvailable == true, FileManager.default.isReadableFile(atPath: item.path) {
                        break
                    }
                    guard clock.now < deadline else { throw Foundation.URLError(.timedOut) }
                    try await Task.sleep(for: .milliseconds(500))
                }
            }
        }
        linkedDownloadTasks[key] = task
        defer { linkedDownloadTasks[key] = nil }
        try await task.value
    }

    private static func shouldTryLinkedDownload(after error: Error) -> Bool {
        if LocalFolder.isReadPermissionDenied(error) { return true }
        let failure = error as NSError
        if failure.domain == NSCocoaErrorDomain {
            return failure.code == CocoaError.fileNoSuchFile.rawValue
                || failure.code == CocoaError.fileReadNoSuchFile.rawValue
        }
        return failure.domain == NSPOSIXErrorDomain && failure.code == Int(POSIXErrorCode.ENOENT.rawValue)
    }
#endif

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
#if os(iOS)
        try await readFile(url) { coordinatedURL in
            let handle = try FileHandle(forReadingFrom: coordinatedURL)
            try handle.close()
        }
#else
        try await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
            try await self.downloadFileWithActiveSecurityScope(url)
        }
#endif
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
