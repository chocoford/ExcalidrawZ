//
//  FileCoordinator.swift
//  ExcalidrawZ
//
//  Created by Claude on 12/30/25.
//

import Foundation
import Logging

/// Safe file access coordinator for local and iCloud Drive files
///
/// This actor provides safe file operations using NSFileCoordinator
/// and handles automatic downloading for iCloud files.
///
/// **Design Philosophy**:
/// - Unified handling of local and iCloud files based on NSFileCoordinator
/// - iCloud-specific methods (downloadFile, evictLocalCopy) auto-check file type
/// - Progress tracking via optional callbacks
/// - Operation deduplication to prevent redundant downloads
///
/// Usage:
/// ```swift
/// // Read file (auto-downloads if iCloud file)
/// let data = try await FileCoordinator.shared.coordinatedRead(
///     url: fileURL,
///     trackProgress: true,
///     progressHandler: { progress in
///         print("Progress: \(progress)")
///     }
/// ) { url in
///     try Data(contentsOf: url)
/// }
///
/// // Write file
/// try await FileCoordinator.shared.coordinatedWrite(url: fileURL, data: data)
///
/// // Download iCloud file explicitly
/// try await FileCoordinator.shared.downloadFile(url: fileURL) { progress in
///     print("Download: \(progress)")
/// }
/// ```
public actor FileCoordinator {
    // MARK: - Singleton

    public static let shared = FileCoordinator()

    // MARK: - Properties

    private let logger = Logger(label: "FileCoordinator")
    private let statusChecker = ICloudStatusChecker.shared

    /// Cache of ongoing file operations (for deduplication)
    private var ongoingOperations: [URL: Task<Data, Error>] = [:]

#if os(iOS)
    private static let linkedAccessQueue = OperationQueue()

    private final class LinkedAccessRequest: @unchecked Sendable {
        let coordinator = NSFileCoordinator()
        private let lock = NSLock()
        private var beganAccess = false
        private var cancellation: Error?

        func beginAccess() -> Error? {
            lock.withLock {
                beganAccess = true
                return cancellation
            }
        }

        func cancel(with error: Error) {
            let shouldCancel = lock.withLock {
                guard !beganAccess else { return false }
                if cancellation == nil { cancellation = error }
                return true
            }
            if shouldCancel { coordinator.cancel() }
        }

        func cancelIfRequested() {
            if lock.withLock({ !beganAccess && cancellation != nil }) {
                coordinator.cancel()
            }
        }
    }

    func coordinatedLinkedRead<T: Sendable>(
        at url: URL,
        accessor: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        let intent = NSFileAccessIntent.readingIntent(with: url, options: .withoutChanges)
        return try await coordinatedLinkedAccess(intent, accessor: accessor)
    }

    private func coordinatedLinkedAccess<T: Sendable>(
        _ intent: NSFileAccessIntent,
        accessor: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        let request = LinkedAccessRequest()
        return try await withTaskCancellationHandler {
            try Task.checkCancellation()
            return try await withCheckedThrowingContinuation { continuation in
                let timeout = Task.detached {
                    do {
                        try await Task.sleep(for: .seconds(60))
                        request.cancel(with: Foundation.URLError(.timedOut))
                    } catch {}
                }
                request.coordinator.coordinate(with: [intent], queue: Self.linkedAccessQueue) { error in
                    let cancellation = request.beginAccess()
                    timeout.cancel()
                    continuation.resume(with: Result {
                        if let error = cancellation ?? error { throw error }
                        return try accessor(intent.url)
                    })
                }
                request.cancelIfRequested()
            }
        } onCancel: {
            request.cancel(with: CancellationError())
        }
    }
#endif

    // MARK: - Initialization

    private init() {
        logger.info("FileCoordinator initialized")
    }

    // MARK: - Public API - Universal File Operations

    /// Read a file safely with coordinated access
    ///
    /// For iCloud files, this automatically triggers download if needed.
    /// Progress tracking is optional via the progressHandler callback.
    ///
    /// - Parameters:
    ///   - url: The file URL to read
    ///   - trackProgress: Whether to track download progress
    ///   - progressHandler: Optional callback for progress updates (0.0 to 1.0)
    ///   - accessor: Closure that reads the file and returns result
    /// - Returns: Result from accessor closure
    /// - Throws: Error if unable to read file
    public func coordinatedRead<T>(
        url: URL,
        trackProgress: Bool = false,
        progressHandler: (@Sendable (Double) -> Void)? = nil,
        accessor: @Sendable @escaping (URL) throws -> T
    ) async throws -> T {
        return try await withCheckedThrowingContinuation { continuation in
            DispatchQueue.global(qos: .userInitiated).async {
                var coordinationError: NSError?
                let coordinator = NSFileCoordinator()

                coordinator.coordinate(
                    readingItemAt: url,
                    options: [],
                    error: &coordinationError
                ) { coordinatedURL in
                    var observation: NSKeyValueObservation?

                    // Track progress if requested
                    if trackProgress, let progress = Progress.current(), let handler = progressHandler {
                        self.logger.info("Tracking download progress for \(url.lastPathComponent)")

                        // Initial progress report
                        Task { @MainActor in
                            handler(progress.fractionCompleted)
                        }

                        // Observe progress changes
                        observation = progress.observe(
                            \.fractionCompleted,
                            options: [.new]
                        ) { prog, _ in
                            Task { @MainActor in
                                handler(prog.fractionCompleted)
                            }
                        }
                    }

                    do {
                        let result = try accessor(coordinatedURL)
                        observation?.invalidate()
                        continuation.resume(returning: result)
                    } catch {
                        observation?.invalidate()
                        self.logger.error("Failed to read file \(url.lastPathComponent): \(error)")
                        continuation.resume(throwing: error)
                    }
                }

                if let error = coordinationError {
                    self.logger.error("File coordination error: \(error)")
                    continuation.resume(throwing: error)
                }
            }
        }
    }

    /// Convenience method to read file data with coordinated access
    ///
    /// This is a convenience wrapper that returns Data directly.
    /// For iCloud files, this automatically triggers download if needed.
    ///
    /// - Parameters:
    ///   - url: The file URL to read
    ///   - trackProgress: Whether to track download progress
    ///   - progressHandler: Optional callback for progress updates (0.0 to 1.0)
    /// - Returns: File data
    /// - Throws: Error if unable to read file
    public func coordinatedRead(
        url: URL,
        trackProgress: Bool = false,
        progressHandler: (@Sendable (Double) -> Void)? = nil
    ) async throws -> Data {
        return try await coordinatedRead(
            url: url,
            trackProgress: trackProgress,
            progressHandler: progressHandler
        ) { url in
            try Data(contentsOf: url)
        }
    }

    /// Write data to a file safely with coordinated access
    ///
    /// Works for both local and iCloud files.
    /// Automatically detects if file exists and uses appropriate coordination options:
    /// - .forReplacing if file exists (triggers "modified" event)
    /// - No options if file doesn't exist (triggers "created" event)
    ///
    /// - Parameters:
    ///   - url: The file URL to write to
    ///   - data: The data to write
    ///   - requiresExistingFile: Rejects writes to a missing document while holding coordinated access.
    ///   - ensuresModificationDateChange: Updates the timestamp if the replacement preserved it.
    ///   - expectedContent: Skips the write if a newer file was saved after the read.
    /// - Throws: Error if unable to write file
    public func coordinatedWrite(
        url: URL,
        data: Data,
        requiresExistingFile: Bool = false,
        allowsReplacing: Bool = true,
        ensuresModificationDateChange: Bool = false,
        expectedContent: Data? = nil
    ) async throws {
        _ = try writeUnderCoordination(
            url: url, data: data, requiresExistingFile: requiresExistingFile,
            allowsReplacing: allowsReplacing, ensuresModificationDateChange: ensuresModificationDateChange,
            expectedContent: expectedContent, skipsUnchangedContent: false
        )
    }

    func coordinatedWriteIfChanged(url: URL, data: Data) throws -> Bool {
        try writeUnderCoordination(
            url: url, data: data, requiresExistingFile: true,
            allowsReplacing: true, ensuresModificationDateChange: true,
            expectedContent: nil, skipsUnchangedContent: true
        )
    }

    /// Creates a new file in an authorized linked folder, trying a numbered name on collisions.
    func coordinatedCreateFile(named filename: String, in directory: URL, data: Data) async throws -> URL {
#if os(iOS)
        try Task.checkCancellation()
        let stagingDirectory = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: stagingDirectory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: stagingDirectory) }
        let stagedFile = stagingDirectory.appendingPathComponent(filename, isDirectory: false)
        try data.write(to: stagedFile)

        // Coordinate the existing folder. The new item has no provider URL until it is created.
        let intent = NSFileAccessIntent.writingIntent(with: directory, options: [])
        let createdURL = try await coordinatedLinkedAccess(intent) { coordinatedDirectory in
            let preferredURL = coordinatedDirectory.appendingPathComponent(filename, isDirectory: false)
            return try Self.createFile(atAvailableName: preferredURL) { url in
                try FileManager.default.moveItem(at: stagedFile, to: url)
            }
        }
        logger.debug("Created linked file: \(createdURL.lastPathComponent) (\(data.count) bytes)")
        return createdURL
#else
        let preferredURL = directory.appendingPathComponent(filename, isDirectory: false)
        return try Self.createFile(atAvailableName: preferredURL) { url in
            _ = try writeUnderCoordination(
                url: url, data: data, requiresExistingFile: false, allowsReplacing: false,
                ensuresModificationDateChange: false, expectedContent: nil
            )
        }
#endif
    }

    private static func createFile(atAvailableName preferredURL: URL, create: (URL) throws -> Void) throws -> URL {
        let directory = preferredURL.deletingLastPathComponent()
        let name = preferredURL.deletingPathExtension().lastPathComponent
        let fileExtension = preferredURL.pathExtension
        var url = preferredURL
        var suffix = 0
        while true {
            do {
                try create(url)
                return url
            } catch {
                let underlyingError: NSError
                if case FileCoordinatorError.writeFailed(let failure) = error {
                    underlyingError = failure as NSError
                } else {
                    underlyingError = error as NSError
                }
                let fileExists = underlyingError.domain == NSCocoaErrorDomain
                    && underlyingError.code == CocoaError.fileWriteFileExists.rawValue
                let posixFileExists = underlyingError.domain == NSPOSIXErrorDomain
                    && underlyingError.code == Int(POSIXErrorCode.EEXIST.rawValue)
                guard fileExists || posixFileExists else { throw error }
                suffix += 1
                url = directory.appendingPathComponent("\(name)-\(suffix)", isDirectory: false)
                if !fileExtension.isEmpty { url.appendPathExtension(fileExtension) }
            }
        }
    }

    private func writeUnderCoordination(
        url: URL,
        data: Data,
        requiresExistingFile: Bool,
        allowsReplacing: Bool,
        ensuresModificationDateChange: Bool,
        expectedContent: Data?,
        skipsUnchangedContent: Bool = false
    ) throws -> Bool {
        logger.debug("Writing file: \(url.lastPathComponent) (\(data.count) bytes)")

        var coordinationError: NSError?
        var result: Result<Bool, Error>?
        let coordinator = NSFileCoordinator()

        let fileExists = FileManager.default.fileExists(atPath: url.path)
        let options: NSFileCoordinator.WritingOptions =
            allowsReplacing && (requiresExistingFile || fileExists) ? .forReplacing : []

        coordinator.coordinate(writingItemAt: url, options: options, error: &coordinationError) { coordinatedURL in
            result = Result {
                var previousModificationDate: Date?
                // Check existence under coordination so autosave cannot recreate a deleted drawing.
                if requiresExistingFile || ensuresModificationDateChange {
                    do {
                        let attributes = try FileManager.default.attributesOfItem(atPath: coordinatedURL.path)
                        previousModificationDate = attributes[.modificationDate] as? Date
                    } catch {
                        if requiresExistingFile { throw error }
                    }
                }
                let coordinatedFileExists = FileManager.default.fileExists(atPath: coordinatedURL.path)
                if !allowsReplacing, coordinatedFileExists {
                    throw CocoaError(.fileWriteFileExists)
                }
                if expectedContent != nil || (skipsUnchangedContent && coordinatedFileExists) {
                    let stored = try Data(contentsOf: coordinatedURL)
                    if let expectedContent, stored != expectedContent { return false }
                    if skipsUnchangedContent, stored == data { return false }
                }
                try data.write(to: coordinatedURL, options: .atomic)
                if ensuresModificationDateChange, let previousModificationDate {
                    refreshModificationDateIfUnchanged(at: coordinatedURL, previousDate: previousModificationDate)
                }
                logger.debug("Successfully wrote file: \(url.lastPathComponent) (fileExists: \(coordinatedFileExists))")
                return true
            }
        }

        if let coordinationError {
            logger.error("File coordination error: \(coordinationError)")
            throw FileCoordinatorError.coordinationFailed(coordinationError)
        }
        do {
            guard let result else { throw CocoaError(.fileWriteUnknown) }
            return try result.get()
        } catch {
            logger.error("Failed to write file: \(url.lastPathComponent) - \(error)")
            throw FileCoordinatorError.writeFailed(error)
        }
    }

    private func refreshModificationDateIfUnchanged(at url: URL, previousDate: Date) {
        do {
            let fileManager = FileManager.default
            let attributes = try fileManager.attributesOfItem(atPath: url.path)
            guard attributes[.modificationDate] as? Date == previousDate else { return }
            try fileManager.setAttributes([.modificationDate: Date()], ofItemAtPath: url.path)
        } catch {
            logger.warning("Failed to update modification date for \(url.lastPathComponent): \(error.localizedDescription)")
        }
    }

    /// Delete a file safely with coordinated access
    ///
    /// Works for both local and iCloud files.
    ///
    /// - Parameter url: The file URL to delete
    /// - Throws: Error if unable to delete file
    public func deleteFile(url: URL) async throws {
        logger.info("Deleting file: \(url.lastPathComponent)")

        return try await withCheckedThrowingContinuation { continuation in
            var coordinationError: NSError?
            let coordinator = NSFileCoordinator()

            coordinator.coordinate(
                writingItemAt: url,
                options: .forDeleting,
                error: &coordinationError
            ) { coordinatedURL in
                do {
                    try FileManager.default.removeItem(at: coordinatedURL)
                    logger.info("Successfully deleted file: \(url.lastPathComponent)")
                    continuation.resume()
                } catch {
                    logger.error("Failed to delete file: \(url.lastPathComponent) - \(error)")
                    continuation.resume(throwing: FileCoordinatorError.deleteFailed(error))
                }
            }

            if let coordinationError = coordinationError {
                logger.error("File coordination error: \(coordinationError)")
                continuation.resume(throwing: FileCoordinatorError.coordinationFailed(coordinationError))
            }
        }
    }

    /// Move a file or directory safely with coordinated access
    ///
    /// Works for both local and iCloud files.
    ///
    /// - Parameters:
    ///   - source: The source file/directory URL
    ///   - destination: The destination file/directory URL
    /// - Throws: Error if unable to move item
    public func coordinatedMove(from source: URL, to destination: URL) async throws {
        logger.info("Moving \(source.lastPathComponent) to \(destination.lastPathComponent)")

        var coordinationError: NSError?
        var moveError: Error?
        let coordinator = NSFileCoordinator()

        coordinator.coordinate(
            writingItemAt: source,
            options: .forMoving,
            writingItemAt: destination,
            options: .forReplacing,
            error: &coordinationError
        ) { coordinatedSourceURL, coordinatedDestinationURL in
            do {
                try FileManager.default.moveItem(
                    at: coordinatedSourceURL,
                    to: coordinatedDestinationURL
                )
                logger.info("Successfully moved \(source.lastPathComponent) to \(destination.lastPathComponent)")
            } catch {
                moveError = error
            }
        }

        if let coordinationError {
            logger.error("File coordination error: \(coordinationError)")
            throw FileCoordinatorError.coordinationFailed(coordinationError)
        }

        if let moveError {
            logger.error("Failed to move file: \(source.lastPathComponent) - \(moveError)")
            throw FileCoordinatorError.moveFailed(moveError)
        }
    }

    /// Move a file or directory to trash with coordinated access
    ///
    /// Works for both local and iCloud files.
    ///
    /// - Parameter url: The file/directory URL to trash
    /// - Returns: The URL of the trashed item, or nil if not provided by the system
    /// - Throws: Error if unable to trash item
    public func coordinatedTrash(url: URL) async throws -> URL? {
        logger.info("Trashing: \(url.lastPathComponent)")

        return try await withCheckedThrowingContinuation { continuation in
            var coordinationError: NSError?
            let coordinator = NSFileCoordinator()

            coordinator.coordinate(
                writingItemAt: url,
                options: .forDeleting,
                error: &coordinationError
            ) { coordinatedURL in
                do {
                    var resultingURL: NSURL?
                    try FileManager.default.trashItem(
                        at: coordinatedURL,
                        resultingItemURL: &resultingURL
                    )
                    logger.info("Successfully trashed: \(url.lastPathComponent)")
                    continuation.resume(returning: resultingURL as URL?)
                } catch {
                    logger.error("Failed to trash file: \(url.lastPathComponent) - \(error)")
                    continuation.resume(throwing: FileCoordinatorError.trashFailed(error))
                }
            }

            if let coordinationError = coordinationError {
                logger.error("File coordination error: \(coordinationError)")
                continuation.resume(throwing: FileCoordinatorError.coordinationFailed(coordinationError))
            }
        }
    }

    /// Create a directory with coordinated access
    ///
    /// Works for both local and iCloud directories.
    ///
    /// - Parameters:
    ///   - url: The directory URL to create
    ///   - withIntermediateDirectories: Whether to create intermediate directories
    /// - Throws: Error if unable to create directory
    public func coordinatedCreateDirectory(
        at url: URL,
        withIntermediateDirectories: Bool = false
    ) async throws {
        logger.info("Creating directory: \(url.lastPathComponent)")

        return try await withCheckedThrowingContinuation { continuation in
            var coordinationError: NSError?
            let coordinator = NSFileCoordinator()

            coordinator.coordinate(
                writingItemAt: url,
                options: .forReplacing,
                error: &coordinationError
            ) { coordinatedURL in
                do {
                    try FileManager.default.createDirectory(
                        at: coordinatedURL,
                        withIntermediateDirectories: withIntermediateDirectories
                    )
                    logger.info("Successfully created directory: \(url.lastPathComponent)")
                    continuation.resume()
                } catch {
                    logger.error("Failed to create directory: \(url.lastPathComponent) - \(error)")
                    continuation.resume(throwing: FileCoordinatorError.writeFailed(error))
                }
            }

            if let coordinationError = coordinationError {
                logger.error("File coordination error: \(coordinationError)")
                continuation.resume(throwing: FileCoordinatorError.coordinationFailed(coordinationError))
            }
        }
    }

    // MARK: - Public API - iCloud-Specific Operations

    /// Download an iCloud file explicitly with progress tracking
    ///
    /// **Auto-check**: If the file is local (not in iCloud), this returns immediately without error.
    ///
    /// This method shares deduplication cache with coordinatedRead - if another
    /// operation is already downloading/reading this file, it waits for completion.
    ///
    /// - Parameters:
    ///   - url: The file URL to download
    ///   - progressHandler: Optional callback for progress updates (0.0 to 1.0)
    /// - Throws: Error if unable to download
    public func downloadFile(
        url: URL,
        progressHandler: (@Sendable (Double) -> Void)? = nil
    ) async throws {
        // Check if file is in iCloud first
        let status = try await statusChecker.checkStatus(for: url)
        guard status.isICloudFile else {
            logger.info("File is not in iCloud, skipping download: \(url.lastPathComponent)")
            return
        }

        // If operation is already in progress, wait for existing task
        if let existingTask = ongoingOperations[url] {
            logger.info("File operation already in progress, waiting: \(url.lastPathComponent)")
            _ = try await existingTask.value  // Ignore returned data
            return
        }

        logger.info("Starting download: \(url.lastPathComponent)")

        // Create new read task with progress tracking
        let readTask = Task<Data, Error> {
            defer {
                self.removeOperation(for: url)
            }

            let data = try await self.coordinatedRead(
                url: url,
                trackProgress: true,
                progressHandler: progressHandler
            ) { url in
                try Data(contentsOf: url)
            }

            self.logger.info("Download completed: \(url.lastPathComponent)")
            return data
        }

        // Cache the task
        ongoingOperations[url] = readTask

        // Wait for completion, ignore returned data
        _ = try await readTask.value
    }

    /// Remove local copy of an iCloud file (keeps cloud version)
    ///
    /// **Auto-check**: If the file is local (not in iCloud), this returns immediately without error.
    ///
    /// - Parameter url: The iCloud file URL
    /// - Throws: Error if unable to evict
    public func evictLocalCopy(of url: URL) async throws {
        // Check if file is in iCloud
        let values = try url.resourceValues(forKeys: [.isUbiquitousItemKey])
        guard values.isUbiquitousItem == true else {
            logger.info("File is not in iCloud, skipping eviction: \(url.lastPathComponent)")
            return
        }

        logger.info("Evicting local copy: \(url.lastPathComponent)")
        try FileManager.default.evictUbiquitousItem(at: url)
    }

    // MARK: - Private Helpers

    /// Remove operation task from cache
    private func removeOperation(for url: URL) {
        ongoingOperations.removeValue(forKey: url)
    }
}

// MARK: - Errors

public enum FileCoordinatorError: LocalizedError {
    case writeFailed(Error)
    case deleteFailed(Error)
    case moveFailed(Error)
    case trashFailed(Error)
    case coordinationFailed(Error)

    public var errorDescription: String? {
        switch self {
        case .writeFailed(let error):
            return "Failed to write file: \(error.localizedDescription)"
        case .deleteFailed(let error):
            return "Failed to delete file: \(error.localizedDescription)"
        case .moveFailed(let error):
            return "Failed to move file: \(error.localizedDescription)"
        case .trashFailed(let error):
            return "Failed to trash file: \(error.localizedDescription)"
        case .coordinationFailed(let error):
            return "File coordination failed: \(error.localizedDescription)"
        }
    }
}
