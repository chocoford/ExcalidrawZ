//
//  SyncCoordinator.swift
//  ExcalidrawZ
//
//  Created by Claude on 2025/11/26.
//

import Foundation
import Logging
import Combine
import CoreData

/// Coordinator for bidirectional file synchronization
actor SyncCoordinator {
    private let logger = Logger(label: "SyncCoordinator")
    
    // Dependencies
    private let localManager: LocalStorageManager
    private let iCloudManager: iCloudDriveFileManager
    
    // Components
    private let syncQueue: SyncQueue
    private let fileEnumerator: FileEnumerator
    private let orphanCleaner: OrphanCleaner
    
    // Sync state
    private var isSyncing = false
    private var lastKnownICloudAvailability: Bool? = nil
    private var iCloudStatusSubscription: AnyCancellable?
    
    // Debounce state
    private var pendingProcessTask: Task<Void, Never>?
    private let debounceInterval: TimeInterval = 0.5  // 500ms debounce

    // DiffScan retry state
    private var diffScanRetryTask: Task<Void, Never>?
    private var diffScanRetryCount = 0
    
    // Orphan cleanup scheduling
    private var orphanCleanupTask: Task<Void, Never>?
    private let orphanCleanupDelay: TimeInterval = 60
    
    // Constants
    private let maxRetryCount = 3
    
    // MARK: - Initialization
    
    init(localManager: LocalStorageManager, iCloudManager: iCloudDriveFileManager) {
        self.localManager = localManager
        self.iCloudManager = iCloudManager
        
        // Initialize components
        self.syncQueue = SyncQueue()
        self.fileEnumerator = FileEnumerator(localManager: localManager, iCloudManager: iCloudManager)
        self.orphanCleaner = OrphanCleaner(localManager: localManager, iCloudManager: iCloudManager)
        
        // Start monitoring and process queued operations
        Task {
            await startMonitoring()
            
            // Process any queued operations loaded from persistent storage
            let queueCount = await syncQueue.count()
            if queueCount > 0 {
                logger.info("Processing \(queueCount) operations loaded from persistent storage")
                await processQueue()
            }
        }
    }
    
    // MARK: - Public Queue Methods
    
    /// Queue an upload operation
    /// - Parameters:
    ///   - fileID: File identifier
    ///   - relativePath: Relative path for storage
    ///   - priority: Sync priority (.high for user-triggered operations, .normal for background DiffScan)
    func queueUpload(fileID: String, relativePath: String, priority: SyncPriority = .high) {
        let event = SyncEvent(
            fileID: fileID,
            relativePath: relativePath,
            operation: .uploadToCloud,
            timestamp: Date(),
            priority: priority
        )
        Task {
            await enqueue(event)
        }
    }
    
    /// Queue a download operation
    /// - Parameters:
    ///   - fileID: File identifier
    ///   - relativePath: Relative path for storage
    ///   - priority: Sync priority (.high for user-triggered operations, .normal for background DiffScan)
    func queueDownload(fileID: String, relativePath: String, priority: SyncPriority = .high) {
        let event = SyncEvent(
            fileID: fileID,
            relativePath: relativePath,
            operation: .downloadFromCloud,
            timestamp: Date(),
            priority: priority
        )
        Task {
            await enqueue(event)
        }
    }
    
    /// Queue a delete operation for cloud
    /// - Parameters:
    ///   - fileID: File identifier
    ///   - relativePath: Relative path for storage
    ///   - priority: Sync priority (.high for user-triggered operations, .normal for background DiffScan)
    func queueCloudDelete(fileID: String, relativePath: String, priority: SyncPriority = .high) {
        let event = SyncEvent(
            fileID: fileID,
            relativePath: relativePath,
            operation: .deleteFromCloud,
            timestamp: Date(),
            priority: priority
        )
        Task {
            await enqueue(event)
        }
    }
    
    /// Get current queue count
    func getQueueCount() async -> Int {
        return await syncQueue.count()
    }
    
    // MARK: - Queue Management
    
    /// Add event to queue and persist
    /// Automatically triggers processing after a short debounce interval
    /// - Parameter autoProcess: If true, automatically schedules queue processing (default: true)
    func enqueue(_ event: SyncEvent, autoProcess: Bool = true) async {
        await syncQueue.enqueue(event)

        if event.priority == .high {
            let queuedOp: FileSyncStatus.QueuedOperation = switch event.operation {
                case .uploadToCloud: .upload
                case .downloadFromCloud: .download
                case .deleteFromCloud, .deleteFromLocal: .delete
            }
            Task { @MainActor in
                FileStatusService.shared.markSyncQueued(fileID: event.fileID, operation: queuedOp)
            }
        }

        guard autoProcess else { return }

        // Cancel pending task if exists
        pendingProcessTask?.cancel()

        // Schedule new processing task with debounce
        pendingProcessTask = Task { [weak self] in
            guard let self = self else { return }

            // Wait for debounce interval
            try? await Task.sleep(nanoseconds: UInt64(self.debounceInterval * 1_000_000_000))

            // Check if task was cancelled during sleep
            guard !Task.isCancelled else { return }

            // Process the queue
            await self.processQueue()
        }
    }
    
    // MARK: - iCloud Monitoring
    
    /// Start monitoring iCloud availability
    private func startMonitoring() async {
        await iCloudManager.startMonitoringICloudAvailability()
        
        // Subscribe to status changes
        iCloudStatusSubscription = await iCloudManager.iCloudStatusPublisher
            .sink { [weak self] status in
                guard let self = self else { return }
                Task {
                    await self.handleICloudStatusChange(status)
                }
            }
    }
    
    /// Handle iCloud status changes
    private func handleICloudStatusChange(_ status: ICloudAvailabilityStatus) async {
        let wasAvailable = lastKnownICloudAvailability ?? false
        let isNowAvailable = status.isAvailable
        
        // Update last known status
        lastKnownICloudAvailability = isNowAvailable
        
        if isNowAvailable {
            if !wasAvailable {
                // iCloud just became available - perform full DiffScan
                // to discover any files that exist only in iCloud
                logger.info("iCloud became available, triggering DiffScan")
                do {
                    try await performDiffScan()
                } catch {
                    logger.error("Failed to perform DiffScan after iCloud became available: \(error.localizedDescription)")
                }
            } else {
                // iCloud was already available - just process queue
                await processQueue()
            }
        }
    }
    
    // MARK: - Queue Processing
    
    /// Process all queued sync operations
    /// Uses dynamic dequeue to allow high-priority tasks to jump the queue
    func processQueue() async {
        guard !isSyncing else { return }
        
        let initialCount = await syncQueue.count()
        guard initialCount > 0 else { return }
        let initialEvents = await syncQueue.getAll()
        let initialUserVisibleCount = initialEvents.filter { $0.priority == .high }.count
        let tracksOverallProgress = initialUserVisibleCount >= 3
        
        isSyncing = true
        
        if initialCount > 1 {
            logger.debug("Processing \(initialCount) queued sync operations")
        }
        
        var processedCount = 0
        var processedUserVisibleCount = 0
        var failedCount = 0
        
        if tracksOverallProgress {
            await FileStatusService.shared.updateOverallProgress(current: 0, total: initialUserVisibleCount)
        } else {
            await FileStatusService.shared.clearOverallProgress()
        }
        
        // Process operations one by one from the queue
        // This allows high-priority tasks added during processing to be processed immediately
        while let event = await syncQueue.dequeueFirst() {
            processedCount += 1
            let isUserVisibleEvent = event.priority == .high
            
            // Mark as syncing
            let syncOp: FileSyncStatus.QueuedOperation = switch event.operation {
                case .uploadToCloud: .upload
                case .downloadFromCloud: .download
                case .deleteFromCloud, .deleteFromLocal: .delete
            }
            if isUserVisibleEvent {
                await FileStatusService.shared.markSyncInProgress(fileID: event.fileID, operation: syncOp)
            }
            
            do {
                try await executeSyncOperation(event)
                
                if isUserVisibleEvent {
                    // Success - mark as completed in UI
                    await FileStatusService.shared.markSyncCompleted(fileID: event.fileID)
                    processedUserVisibleCount += 1
                    if tracksOverallProgress {
                        await FileStatusService.shared.updateOverallProgress(
                            current: processedUserVisibleCount,
                            total: initialUserVisibleCount
                        )
                    }
                }
            } catch {
                logger.error("Failed to execute sync operation: \(error.localizedDescription)")
                if isUserVisibleEvent {
                    processedUserVisibleCount += 1
                }
                
                // Check retry count
                if event.retryCount < maxRetryCount {
                    // Re-queue with incremented retry count
                    let retryEvent = event.withIncrementedRetry()
                    // Use enqueue() to ensure proper status updates, but don't auto-process
                    // since we're already in processQueue
                    await enqueue(retryEvent, autoProcess: false)
                    failedCount += 1
                } else {
                    logger.warning("Max retry count reached for sync operation, dropping")
                    
                    // Mark as failed in UI
                    if isUserVisibleEvent {
                        await FileStatusService.shared.markSyncFailed(fileID: event.fileID, error: error.localizedDescription)
                    }
                }
                
                if tracksOverallProgress {
                    await FileStatusService.shared.updateOverallProgress(
                        current: processedUserVisibleCount,
                        total: initialUserVisibleCount
                    )
                }
            }
        }
        
        if initialCount > 1 || failedCount > 0 {
            logger.debug("Completed processing: \(processedCount) total, \(failedCount) failed and re-queued")
        }
        
        // Release the lock before checking for more work
        isSyncing = false
    }
    
    /// Execute a single sync operation
    private func executeSyncOperation(_ event: SyncEvent) async throws {
        let status = await iCloudManager.checkICloudAvailability()
        
        switch event.operation {
            case .uploadToCloud:
                guard status.isAvailable else {
                    throw FileStorageError.storageUnavailable
                }
                try await uploadToCloud(event: event)
                
            case .downloadFromCloud:
                guard status.isAvailable else {
                    throw FileStorageError.storageUnavailable
                }
                try await downloadFromCloud(event: event)
                
            case .deleteFromCloud:
                guard status.isAvailable else {
                    throw FileStorageError.storageUnavailable
                }
                try await iCloudManager.deleteContent(relativePath: event.relativePath)
                
            case .deleteFromLocal:
                try await localManager.deleteContent(relativePath: event.relativePath)
        }
    }
    
    // MARK: - Sync Operations
    
    /// Upload file to iCloud (force overwrite)
    ///
    /// This method unconditionally uploads local content to iCloud, overwriting any existing file.
    /// It does NOT perform conflict detection - the caller is responsible for checking
    /// whether iCloud has a newer version before queueing this operation.
    ///
    /// Conflict detection should happen at the decision layer (DiffScan, FileState),
    /// not in the execution layer (SyncCoordinator).
    private func uploadToCloud(event: SyncEvent) async throws {
        // Load from local storage
        let localData = try await localManager.loadContent(relativePath: event.relativePath)
        let metadata = try await localManager.getFileMetadata(relativePath: event.relativePath)
        
        // Determine content type from file extension
        guard let contentType = FileStorageContentType.from(relativePath: event.relativePath) else {
            throw FileStorageError.writeFailed("Unknown file type for path: \(event.relativePath)")
        }
        
        // Upload to iCloud with conflict resolution
        let _ = try await iCloudManager.uploadToICloud(
            fileID: event.fileID,
            localData: localData,
            localUpdatedAt: metadata.modifiedAt,
            type: contentType
        )
    }
    
    /// Download file from iCloud
    ///
    /// Downloads file content from iCloud and saves to local storage.
    /// Note: On iOS, the modificationDate read from iCloud may be cached/stale
    /// if metadata wasn't refreshed before calling this method.
    private func downloadFromCloud(event: SyncEvent) async throws {
        // Load from iCloud
        let iCloudData = try await iCloudManager.loadContent(relativePath: event.relativePath)
        
        // Get iCloud metadata
        let iCloudURL = try await iCloudManager.getFileURL(relativePath: event.relativePath)
        let attributes = try FileManager.default.attributesOfItem(atPath: iCloudURL.filePath)
        let iCloudModifiedAt = attributes[.modificationDate] as? Date ?? Date()
        
        // Determine content type from file extension
        guard let contentType = FileStorageContentType.from(relativePath: event.relativePath) else {
            logger.error("Unknown file type for path: \(event.relativePath), skipping download")
            return
        }
        
        // Save to local storage
        _ = try await localManager.saveContent(
            iCloudData,
            fileID: event.fileID,
            type: contentType,
            updatedAt: iCloudModifiedAt
        )
    }
    
    // MARK: - DiffScan
    
    /// Perform differential scan between local and iCloud storage
    /// Call this on app startup to synchronize state
    ///
    /// Logic (以 CoreData 为 Source of Truth):
    /// 1. Enumerate all files that should exist from CoreData
    /// 2. For each expected file, check if it exists locally and in iCloud
    /// 3. Create sync operations based on the state
    /// 4. Schedule orphan cleanup (filesystem has but CoreData doesn't)
    /// 5. If many files are missing (possible first sync), trigger container download and retry once
    func performDiffScan(allowRetry: Bool = true) async throws {
        logger.info("Starting DiffScan...")
        if allowRetry {
            diffScanRetryCount = 0
        }
        
        // Check iCloud availability
        let status = await iCloudManager.checkICloudAvailability()
        lastKnownICloudAvailability = status.isAvailable
        
        // Step 1: Get all files that should exist from CoreData
        let expectedFiles = await fileEnumerator.enumerateExpectedFiles()
        
        // Step 2: Enumerate actual files in local and iCloud
        let localFiles = try await fileEnumerator.enumerateLocalFiles()
        
        var iCloudFiles: [SyncFileState] = []
        if status.isAvailable {
            iCloudFiles = try await fileEnumerator.enumerateICloudFiles()
        } else {
            logger.warning("iCloud unavailable, skipping cloud comparison")
        }
        
        // Step 3: Build maps for quick lookup
        let localMap = Dictionary(grouping: localFiles, by: \.compositeKey)
        let iCloudMap = Dictionary(grouping: iCloudFiles, by: \.compositeKey)
        
        // Step 4: Compare expected files against actual files
        var syncOperations: [SyncEvent] = []
        var missingCount = 0  // Track (nil, nil) cases
        let tolerance: TimeInterval = 2.0  // 2 seconds tolerance for filesystem precision
        
        for expectedFile in expectedFiles {
            let compositeKey = expectedFile.compositeKey
            let localMatches = localMap[compositeKey] ?? []
            let cloudMatches = iCloudMap[compositeKey] ?? []
            guard localMatches.count <= 1, cloudMatches.count <= 1 else {
                // Multiple paths or extensions can share a sync key. Preserve both
                // copies instead of choosing which one is allowed to overwrite the other.
                logger.warning("Skipping sync for duplicate storage key: \(compositeKey)")
                continue
            }
            let localFile = localMatches.first
            let iCloudFile = cloudMatches.first
            
            switch (localFile, iCloudFile) {
                case (let local?, let cloud?):
                    // File exists in both
                    
#if os(macOS)
                    // macOS: For .notDownloaded files, compare timestamps first to avoid unnecessary downloads
                    // macOS placeholder metadata is synced from iCloud and is reliable for timestamp comparison
                    if let downloadStatus = cloud.downloadStatus, downloadStatus == .notDownloaded {
                        // Compare timestamps
                        let timeDifference = local.modifiedAt.timeIntervalSince(cloud.modifiedAt)

                        if timeDifference < -tolerance {
                            // Cloud is newer, but only a placeholder is local.
                            // Request iCloud Drive download and retry DiffScan later;
                            // do not enqueue an immediate read of unavailable bytes.
                            await requestICloudDownload(
                                relativePath: cloud.relativePath,
                                fileID: cloud.fileID
                            )
                            scheduleDiffScanRetry(after: 10, allowRetry: false)
                        } else if timeDifference > tolerance {
                            // Local is newer, upload to ensure cloud has latest
                            syncOperations.append(SyncEvent(
                                fileID: local.fileID,
                                relativePath: local.relativePath,
                                operation: .uploadToCloud,
                                timestamp: Date(),
                                priority: .normal  // DiffScan: background priority
                            ))
                        }
                        continue
                    }
#endif
                    
                    // Compare timestamps
                    let timeDifference = local.modifiedAt.timeIntervalSince(cloud.modifiedAt)
                    
                    if timeDifference > tolerance {
                        syncOperations.append(SyncEvent(
                            fileID: local.fileID,
                            relativePath: local.relativePath,
                            operation: .uploadToCloud,
                            timestamp: Date(),
                            priority: .normal  // DiffScan: background priority
                        ))
                    } else if timeDifference < -tolerance {
                        syncOperations.append(SyncEvent(
                            fileID: cloud.fileID,
                            relativePath: cloud.relativePath,
                            operation: .downloadFromCloud,
                            timestamp: Date(),
                            priority: .normal  // DiffScan: background priority
                        ))
                    }
                    // If within tolerance, files are in sync - skip
                    
                case (let local?, nil):
                    // File exists locally but not in iCloud
                    if status.isAvailable {
                        syncOperations.append(SyncEvent(
                            fileID: local.fileID,
                            relativePath: local.relativePath,
                            operation: .uploadToCloud,
                            timestamp: Date(),
                            priority: .normal  // DiffScan: background priority
                        ))
                    }
                    
                case (nil, let cloud?):
                    // File exists in iCloud but not locally
#if os(macOS)
                    if cloud.downloadStatus == .notDownloaded {
                        await requestICloudDownload(
                            relativePath: cloud.relativePath,
                            fileID: cloud.fileID
                        )
                        scheduleDiffScanRetry(after: 10, allowRetry: false)
                        continue
                    }
#endif
                    syncOperations.append(SyncEvent(
                        fileID: cloud.fileID,
                        relativePath: cloud.relativePath,
                        operation: .downloadFromCloud,
                        timestamp: Date(),
                        priority: .normal  // DiffScan: background priority
                    ))
                    
                case (nil, nil):
                    // File missing from both local and iCloud
                    missingCount += 1
                    logger.warning("File missing from both: \(compositeKey) (fileID: \(expectedFile.fileID))")
                    
                    // Mark as missing in UI
                    Task { @MainActor in
                        FileStatusService.shared.markMissing(fileID: expectedFile.fileID, failureCount: 3)
                    }
            }
        }

        if status.isAvailable, !expectedFiles.isEmpty {
            let missingRatio = Double(missingCount) / Double(expectedFiles.count)
            if missingRatio >= 0.5 {
                if allowRetry {
                    logger.warning("High missing ratio (\(Int(missingRatio * 100))%) detected, triggering container download and retrying DiffScan")
                    await triggerContainerDownloadIfNeeded()
                    scheduleDiffScanRetry(after: 2, allowRetry: false)
                } else if diffScanRetryCount < 1 {
                    diffScanRetryCount += 1
                    logger.warning("Missing ratio still high (\(Int(missingRatio * 100))%), scheduling DiffScan retry in 10s")
                    scheduleDiffScanRetry(after: 10, allowRetry: false)
                }
            } else {
                diffScanRetryCount = 0
            }
        }
        
        // Step 5: Schedule orphan cleanup (delayed to avoid first-sync data loss)
        scheduleOrphanCleanup()
        
        logger.info("DiffScan complete: expected=\(expectedFiles.count), local=\(localFiles.count), iCloud=\(iCloudFiles.count), operations=\(syncOperations.count)")

        // Queue all sync operations without auto-processing
        for operation in syncOperations {
            await enqueue(operation, autoProcess: false)
        }

        // Process queue once after all operations are queued
        await processQueue()
    }

    private func scheduleOrphanCleanup() {
        guard orphanCleanupTask == nil else { return }
        orphanCleanupTask = Task { [weak self] in
            guard let self = self else { return }
            try? await Task.sleep(nanoseconds: UInt64(self.orphanCleanupDelay * 1_000_000_000))
            guard !Task.isCancelled else { return }
            await self.performOrphanCleanup()
        }
    }

    private func performOrphanCleanup() async {
        defer { orphanCleanupTask = nil }

        let status = await iCloudManager.checkICloudAvailability()
        guard status.isAvailable else {
            scheduleOrphanCleanup()
            return
        }

        let expectedFiles = await fileEnumerator.enumerateExpectedFiles()
        if expectedFiles.isEmpty {
            do {
                let localFiles = try await fileEnumerator.enumerateLocalFiles()
                let iCloudFiles = try await fileEnumerator.enumerateICloudFiles()
                if !localFiles.isEmpty || !iCloudFiles.isEmpty {
                    logger.warning("Skipping orphan cleanup: CoreData empty but storage has files, rescheduling")
                    scheduleOrphanCleanup()
                    return
                }
            } catch {
                logger.warning("Skipping orphan cleanup: failed to enumerate files: \(error.localizedDescription)")
                scheduleOrphanCleanup()
                return
            }
        }

        do {
            let localFiles = try await fileEnumerator.enumerateLocalFiles()
            let iCloudFiles = try await fileEnumerator.enumerateICloudFiles()
            await orphanCleaner.cleanupOrphanedFiles(
                localFiles: localFiles,
                iCloudFiles: iCloudFiles
            )
        } catch {
            logger.warning("Orphan cleanup failed: \(error.localizedDescription)")
        }
    }

    private func scheduleDiffScanRetry(after delay: TimeInterval, allowRetry: Bool) {
        diffScanRetryTask?.cancel()
        diffScanRetryTask = Task { [weak self] in
            guard let self = self else { return }
            try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000))
            guard !Task.isCancelled else { return }
            do {
                try await self.performDiffScan(allowRetry: allowRetry)
            } catch {
                self.logger.error("DiffScan retry failed: \(error.localizedDescription)")
            }
        }
    }

    private func triggerContainerDownloadIfNeeded() async {
        guard let containerURL = await iCloudManager.containerURL else {
            logger.warning("iCloud container URL unavailable, cannot trigger download")
            return
        }
        do {
            try FileManager.default.startDownloadingUbiquitousItem(at: containerURL)
            logger.info("Triggered iCloud container download")
        } catch {
            logger.warning("Failed to start iCloud container download: \(error.localizedDescription)")
        }
    }

    @discardableResult
    private func requestICloudDownload(relativePath: String, fileID: String) async -> Bool {
        let status = await iCloudManager.checkICloudAvailability()
        guard status.isAvailable else {
            logger.debug("Skipped iCloud Drive download request because iCloud is unavailable: \(relativePath)")
            return false
        }

        do {
            let iCloudURL = try await iCloudManager.getFileURL(relativePath: relativePath)
            logger.debug("Requesting iCloud Drive download: \(relativePath)")
            try FileManager.default.startDownloadingUbiquitousItem(at: iCloudURL)
            logger.debug("Requested iCloud Drive download: \(relativePath)")
            return true
        } catch {
            logger.warning("Failed to request iCloud Drive download for \(relativePath): \(error.localizedDescription)")
            return false
        }
    }

    private func isICloudContentUnavailableForRead(_ status: ICloudFileStatus) -> Bool {
        switch status {
            case .notDownloaded, .downloading(_):
                return true
            default:
                return false
        }
    }

    private func iCloudModificationDate(for url: URL) -> Date? {
        if let attributes = try? FileManager.default.attributesOfItem(atPath: url.filePath),
           let modifiedAt = attributes[.modificationDate] as? Date {
            return modifiedAt
        }

        return try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
    }
    
    // MARK: - Helper Methods
    
    /// Check if iCloud has newer version than local
    func checkForICloudUpdate(relativePath: String, fileID: String? = nil) async throws -> Bool {
        // Check if file exists locally
        guard await localManager.fileExists(relativePath: relativePath) else {
            // File doesn't exist locally, check if it exists in iCloud
            let status = await iCloudManager.checkICloudAvailability()
            guard status.isAvailable else {
                return false
            }

            let iCloudURL = try await iCloudManager.getFileURL(relativePath: relativePath)
#if os(macOS)
            if let iCloudStatus = try? await ICloudStatusChecker.shared.checkStatus(for: iCloudURL),
               isICloudContentUnavailableForRead(iCloudStatus) {
                if let fileID {
                    await requestICloudDownload(relativePath: relativePath, fileID: fileID)
                }
                return false
            }
#endif

            return true
        }
        
        // Get local modification date
        let metadata = try await localManager.getFileMetadata(relativePath: relativePath)
        let localModifiedAt = metadata.modifiedAt
        
        // Check iCloud availability
        let status = await iCloudManager.checkICloudAvailability()
        guard status.isAvailable else {
            return false
        }
        
        // Get iCloud modification date
        let iCloudURL = try await iCloudManager.getFileURL(relativePath: relativePath)
#if os(macOS)
        if let iCloudStatus = try? await ICloudStatusChecker.shared.checkStatus(for: iCloudURL),
           isICloudContentUnavailableForRead(iCloudStatus) {
            if let fileID {
                await requestICloudDownload(relativePath: relativePath, fileID: fileID)
            }
            return false
        }
#endif
        
#if os(iOS)
        // iOS: Force refresh metadata from iCloud before checking timestamps
        // On iOS, placeholder files may have cached/stale timestamps that don't reflect
        // the actual iCloud state. startDownloadingUbiquitousItem forces iOS to refresh
        // metadata from iCloud, ensuring we get accurate modification times.
        do {
            try FileManager.default.startDownloadingUbiquitousItem(at: iCloudURL)
            // Give it a moment to update metadata
            try? await Task.sleep(nanoseconds: 100_000_000)  // 100ms
        } catch {
            logger.warning("Failed to refresh iCloud metadata for \(relativePath): \(error)")
            // Continue anyway and check with cached metadata
        }
#endif
        
        guard let iCloudModifiedAt = iCloudModificationDate(for: iCloudURL) else {
            logger.debug("Skipped iCloud update check because modification date is unavailable: \(relativePath)")
            return false
        }
        
        // Compare dates with tolerance
        let timeDifference = iCloudModifiedAt.timeIntervalSince(localModifiedAt)
        let tolerance: TimeInterval = 2.0  // 2 seconds tolerance for filesystem precision
        let hasNewerVersion = timeDifference > tolerance

        return hasNewerVersion
    }
    
    /// Load content with iCloud version check
    func loadContentWithSync(relativePath: String, fileID: String) async throws -> Data {
        // Check if iCloud has newer version
        if try await checkForICloudUpdate(relativePath: relativePath, fileID: fileID) {
            // Download from iCloud
            let downloadEvent = SyncEvent(
                fileID: fileID,
                relativePath: relativePath,
                operation: .downloadFromCloud,
                timestamp: Date()
            )
            try await downloadFromCloud(event: downloadEvent)
        }
        
        // Load from local storage
        return try await localManager.loadContent(relativePath: relativePath)
    }

    /// Load content after refreshing the local cache from iCloud when possible.
    ///
    /// Use this when an iCloud Drive status event already told us the remote
    /// file is stale locally. In that case the event is a stronger signal than
    /// filesystem modification dates, which can lag behind iCloud metadata.
    func loadContentByRefreshingFromCloud(relativePath: String, fileID: String) async throws -> Data {
        let status = await iCloudManager.checkICloudAvailability()
        if status.isAvailable {
            let downloadEvent = SyncEvent(
                fileID: fileID,
                relativePath: relativePath,
                operation: .downloadFromCloud,
                timestamp: Date()
            )
            try await downloadFromCloud(event: downloadEvent)
        }

        return try await localManager.loadContent(relativePath: relativePath)
    }
}
