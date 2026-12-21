//
//  ICloudStatusMonitor.swift
//  ExcalidrawZ
//
//  Created by Chocoford on 12/26/25.
//

import Foundation
import Logging

actor ICloudStatusMonitor {
    private let logger = Logger(label: "ICloudStatusMonitor")
    
    private let folderURL: URL
    private let options: FolderSyncOptions
    private let statusChecker = ICloudStatusChecker.shared
    
#if os(macOS)
    @MainActor
    private var query: NSMetadataQuery?
#elseif os(iOS)
    private var visiblePollingTask: Task<Void, Never>?
    private var visibleFiles: Set<URL> = []
    private var visibilityRevision: UInt64 = 0
#endif
    
    private var isMonitoring = false
    
    init(folderURL: URL, options: FolderSyncOptions) {
        self.folderURL = folderURL
        self.options = options
    }
    
    func start() async {
        guard !isMonitoring else { return }
        
#if os(macOS)
        await MainActor.run {
            setupMetadataQuery()
        }
#endif
        
        isMonitoring = true
        logger.info("iCloud monitoring started for: \(folderURL.filePath)")
    }
    
    func stop() async {
        guard isMonitoring else { return }
        
#if os(macOS)
        await MainActor.run {
            query?.stop()
            query = nil
            NotificationCenter.default.removeObserver(self)
        }
#elseif os(iOS)
        visiblePollingTask?.cancel()
        visiblePollingTask = nil
        visibleFiles.removeAll()
#endif
        
        isMonitoring = false
        logger.info("iCloud monitoring stopped for: \(folderURL.filePath)")
    }
    
    // MARK: - macOS Implementation (NSMetadataQuery)
    
#if os(macOS)
    @MainActor
    private func setupMetadataQuery() {
        query = NSMetadataQuery()
        guard let query = query else { return }
        
        // Set search scope to this specific folder
        query.searchScopes = [folderURL]
        
        // Build predicate for file extensions
        let predicates: [NSPredicate]
        if options.fileExtensions.isEmpty {
            predicates = []
        } else {
            predicates = options.fileExtensions.map { ext in
                NSPredicate(format: "%K LIKE %@", NSMetadataItemFSNameKey, "*.\(ext)")
            }
        }
        
        query.predicate = predicates.count > 1
        ? NSCompoundPredicate(orPredicateWithSubpredicates: predicates)
        : predicates.first
        
        // Register for notifications
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(metadataQueryDidUpdate(_:)),
            name: .NSMetadataQueryDidUpdate,
            object: query
        )
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(metadataQueryDidFinishGathering(_:)),
            name: .NSMetadataQueryDidFinishGathering,
            object: query
        )
        
        query.start()
    }
    
    @MainActor
    @objc private func metadataQueryDidFinishGathering(_ notification: Notification) {
        self.logger.info("metadataQueryDidFinishGathering...")
        Task {
            guard let query = notification.object as? NSMetadataQuery else { return }
            query.disableUpdates()
            await processMetadataResults(query.results)
            query.enableUpdates()
        }
        
    }
    
    @MainActor
    @objc private func metadataQueryDidUpdate(_ notification: Notification) {
        Task {
            guard let query = notification.object as? NSMetadataQuery else { return }
            query.disableUpdates()
            await processMetadataResults(query.results)
            query.enableUpdates()
        }
    }
    
    private func processMetadataResults(_ results: [Any]) async {
        for item in results {
            guard let metadataItem = item as? NSMetadataItem else { continue }
            await processMetadataItem(metadataItem)
        }
    }
    
    private func processMetadataItem(_ item: NSMetadataItem) async {
        // Extract file URL
        let fileURL: URL?
        
        if let url = item.value(forAttribute: NSMetadataItemURLKey) as? URL {
            fileURL = url
        } else if let path = item.value(forAttribute: NSMetadataItemPathKey) as? String {
            fileURL = URL(fileURLWithPath: path)
        } else {
            fileURL = nil
        }
        guard let fileURL else { return }
        guard fileURL.filePath.hasPrefix(folderURL.filePath) else { return }
        
        // Use ICloudStatusChecker to get actual iCloud status
        // NSMetadataQuery only tells us the file changed, not its actual status
        let status: ICloudFileStatus
        do {
            status = try await statusChecker.checkStatus(for: fileURL)
            logger.info("Resolved iCloud status for \(fileURL.lastPathComponent): \(String(describing: status))")
        } catch {
            logger.error("Failed to resolve iCloud status for \(fileURL.lastPathComponent): \(error)")
            status = .error(error.localizedDescription)
        }
        
        // Update status registry directly
        await FileSyncCoordinator.shared.updateFileStatus(for: fileURL, status: status)
    }
#endif
    
#if os(iOS)
    func setVisibleFiles(_ urls: Set<URL>, revision: UInt64) {
        guard isMonitoring, revision >= visibilityRevision else { return }
        visibilityRevision = revision
        guard urls != visibleFiles else { return }
        visibleFiles = urls
        visiblePollingTask?.cancel()
        visiblePollingTask = urls.isEmpty ? nil : startPollingTask()
    }
#endif
    
    // MARK: - iOS Implementation (URLResourceValues Polling)
    
#if os(iOS)
    private func startPollingTask() -> Task<Void, Never> {
        Task {
            while !Task.isCancelled {
                await pollVisibleFiles()
                
                // Wait for next polling interval
                try? await Task.sleep(for: .seconds(15))
            }
        }
    }
    
    private func pollVisibleFiles() async {
        for fileURL in visibleFiles {
            guard !Task.isCancelled else { break }
            
            let status: ICloudFileStatus
            do {
                status = try await statusChecker.checkStatus(for: fileURL)
            } catch where LocalFolder.isReadPermissionDenied(error) {
                // The status of a placeholder may be temporarily unreadable during download.
                continue
            } catch {
                logger.error("Failed to check status for \(fileURL.lastPathComponent): \(error)")
                status = .error(error.localizedDescription)
            }
            guard !Task.isCancelled, visibleFiles.contains(fileURL) else { continue }
            await FileSyncCoordinator.shared.updateFileStatus(for: fileURL, status: status)
        }
    }
#endif
    
}
