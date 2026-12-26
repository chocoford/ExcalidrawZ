import Foundation

/// Disk work shared by the index and directory browsers. Never runs on the UI context.
enum LinkedFolderScanner {
    struct Entry: Codable, Equatable, Sendable {
        let url: URL
        let modifiedAt: Date
        var updatedAt: Date? = nil
        var createdAt: Date? = nil
    }

    struct Result: Sendable {
        var files: [Entry] = []
        var unreadableDirectories: [URL] = []
    }

    struct PendingDownload: LocalizedError {
        let status: ICloudFileStatus

        var errorDescription: String? {
            String(localizable: status == .notDownloaded ? .fileStatusDescriptionNeedsDownload : .cloudStorageStatusDownloading)
        }
    }

    static func downloadStatus(at url: URL) throws -> ICloudFileStatus {
        var url = url
        url.removeAllCachedResourceValues()
        let values = try url.resourceValues(forKeys: [
            .isUbiquitousItemKey, .ubiquitousItemIsDownloadingKey, .ubiquitousItemDownloadingStatusKey,
        ])
        if values.ubiquitousItemIsDownloading == true { return .downloading(progress: nil) }
        guard values.isUbiquitousItem == true || values.ubiquitousItemDownloadingStatus != nil else { return .local }
        switch values.ubiquitousItemDownloadingStatus {
            case .notDownloaded: return .notDownloaded
            case .downloaded: return .outdated
            default: return .downloaded
        }
    }

    static func pendingDownload(at url: URL) -> PendingDownload? {
        guard let status = try? downloadStatus(at: url),
              status == .notDownloaded || status.isInProgress else { return nil }
        return PendingDownload(status: status)
    }

    static func checkForPendingDownload(at url: URL) throws {
        if let pending = pendingDownload(at: url) { throw pending }
    }

    static func isDrawing(_ url: URL) -> Bool {
        url.pathExtension == "excalidraw"
            || (["png", "svg"].contains(url.pathExtension)
                && url.deletingPathExtension().pathExtension == "excalidraw")
    }

    static func contains(_ child: URL, in parent: URL) -> Bool {
        child.isContained(in: parent)
    }

    static func visible(_ url: URL, under root: URL) -> Bool {
        guard let relative = url.relativeFilePathComponents(in: root) else { return false }
        return !relative.contains { $0.hasPrefix(".") }
    }

    /// Remove overlapping scan scopes; an explicitly linked hidden folder remains a root.
    static func minimalRoots(_ urls: [URL]) -> [URL] {
        var result: [URL] = []
        for url in Set(urls.map(\.standardizedFileURL)).sorted(by: { $0.path.count < $1.path.count }) {
            if !result.contains(where: { visible(url, under: $0) }) { result.append(url) }
        }
        return result
    }

    static func entry(at url: URL) throws -> Entry? {
        guard isDrawing(url) else { return nil }
        var freshURL = URL(fileURLWithPath: url.path)
        freshURL.removeAllCachedResourceValues()
        let values = try freshURL.resourceValues(forKeys: [
            .isDirectoryKey, .contentModificationDateKey, .creationDateKey,
        ])
        guard values.isDirectory != true else { return nil }
        return Entry(url: freshURL.standardizedFileURL, modifiedAt: max(
            values.contentModificationDate ?? .distantPast,
            values.creationDate ?? .distantPast
        ), updatedAt: values.contentModificationDate, createdAt: values.creationDate)
    }

    static func immediateDirectories(at url: URL, retryIfEmpty: Bool = true,
                                     isCancelled: () -> Bool = { Task.isCancelled }) throws -> [URL] {
        try checkForPendingDownload(at: url)
        var failure: Error?
        guard let enumerator = FileManager.default.enumerator(
            at: url, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey],
            options: [.skipsHiddenFiles, .skipsSubdirectoryDescendants],
            errorHandler: { _, error in failure = error; return false }
        ) else { throw CocoaError(.fileReadUnknown) }
        var directories: [URL] = []
        var inspected = 0
        while let child = enumerator.nextObject() as? URL {
            inspected += 1
            if isCancelled() { throw CancellationError() }
            try autoreleasepool {
                let values = try child.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
                if values.isDirectory == true, values.isSymbolicLink != true { directories.append(child) }
            }
        }
        if let failure {
            try checkForPendingDownload(at: url)
            throw failure
        }
        if inspected == 0 { try checkForPendingDownload(at: url) }
#if os(iOS)
        if inspected == 0, retryIfEmpty {
            return try immediateDirectories(at: url, retryIfEmpty: false, isCancelled: isCancelled)
        }
#endif
        return directories
    }

    static func immediateItemCount(at url: URL, isCancelled: () -> Bool = { Task.isCancelled }) throws -> Int {
        try checkForPendingDownload(at: url)
        var failure: Error?
        guard let enumerator = FileManager.default.enumerator(
            at: url, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey],
            options: [.skipsHiddenFiles, .skipsSubdirectoryDescendants],
            errorHandler: { _, error in failure = error; return false }
        ) else { throw CocoaError(.fileReadUnknown) }
        var count = 0
        while let child = enumerator.nextObject() as? URL {
            if isCancelled() { throw CancellationError() }
            try autoreleasepool {
                let values = try child.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
                if values.isSymbolicLink != true, values.isDirectory == true || isDrawing(child) { count += 1 }
            }
        }
        if let failure { throw failure }
        if count == 0 { try checkForPendingDownload(at: url) }
        return count
    }

    static func scan(_ url: URL, recursively: Bool = true,
                     retryIfEmpty: Bool = true,
                     includesUnavailableDrawings: Bool = false,
                     onBatch: (([Entry]) -> Void)? = nil,
                     isCancelled: () -> Bool = { Task.isCancelled }) throws -> Result {
        if isCancelled() { throw CancellationError() }
        try checkForPendingDownload(at: url)
        // URL resource values may cache the old type after a move/deletion.
        // A fresh stat of the path is necessary before reconciling that scope.
        let attributes: [FileAttributeKey: Any]
        do {
            attributes = try FileManager.default.attributesOfItem(atPath: url.path)
        } catch {
            try checkForPendingDownload(at: url)
            throw error
        }
        if attributes[.type] as? FileAttributeType == .typeSymbolicLink { return Result() }
        if attributes[.type] as? FileAttributeType != .typeDirectory {
            return Result(files: try entry(at: url).map { [$0] } ?? [])
        }
        var result = Result()
        let canContainCloudOnlyDirectories = recursively && (try? downloadStatus(at: url))?.isICloudFile == true
        var batch: [Entry] = []
        var inspected = 0
        var lastBatchAt = Date()
        guard let enumerator = FileManager.default.enumerator(
            at: url,
            includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey],
            options: recursively ? [.skipsHiddenFiles] : [.skipsHiddenFiles, .skipsSubdirectoryDescendants],
            errorHandler: { failedURL, _ in
                result.unreadableDirectories.append(failedURL)
                return true
            }
        ) else { throw CocoaError(.fileReadUnknown) }

        while let file = enumerator.nextObject() as? URL {
            if isCancelled() { throw CancellationError() }
            inspected += 1
            if onBatch != nil, inspected % 256 == 0, Date().timeIntervalSince(lastBatchAt) >= 0.5, !batch.isEmpty {
                onBatch?(batch)
                batch.removeAll(keepingCapacity: true)
                lastBatchAt = Date()
            }
            autoreleasepool {
                let values = try? file.resourceValues(forKeys: [.isSymbolicLinkKey, .isDirectoryKey])
                if values?.isSymbolicLink == true {
                    // DirectoryEnumerator already does not follow symlinks.
                    // skipDescendants() here would skip the *next* directory.
                    return
                } else if canContainCloudOnlyDirectories, values?.isDirectory == true,
                          pendingDownload(at: file) != nil {
                    result.unreadableDirectories.append(file)
                    enumerator.skipDescendants()
                } else if values?.isDirectory != true, isDrawing(file) {
                    do {
                        if let entry = try entry(at: file) {
                            result.files.append(entry)
                            if onBatch != nil, batch.count < 128 { batch.append(entry) }
                        }
                    } catch {
                        if includesUnavailableDrawings {
                            // File Provider can list a drawing before its own metadata is readable.
                            result.files.append(Entry(url: file.standardizedFileURL, modifiedAt: .distantPast))
                        } else {
                            result.unreadableDirectories.append(file)
                        }
                    }
                }
            }
        }
        if inspected == 0 { try checkForPendingDownload(at: url) }
#if os(iOS)
        if inspected == 0, result.unreadableDirectories.isEmpty, retryIfEmpty {
            return try scan(
                url, recursively: recursively, retryIfEmpty: false,
                includesUnavailableDrawings: includesUnavailableDrawings, onBatch: onBatch, isCancelled: isCancelled
            )
        }
#endif
        return result
    }
}

/// Core Data's perform closures do not inherit the calling Swift task's cancellation.
final class LinkedFolderScanCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false
    var isCancelled: Bool { lock.withLock { cancelled } }
    func cancel() { lock.withLock { cancelled = true } }
}

/// Holds a picker grant until every cancelled worker has actually exited.
final class LinkedFolderAccess: @unchecked Sendable {
    let url: URL
    private let scopedURL: URL?

    init(url: URL, bookmark: Data?) throws {
        guard let bookmark else {
            self.url = url.standardizedFileURL
            scopedURL = nil
            return
        }
        var stale = false
#if os(macOS)
        let options: URL.BookmarkResolutionOptions = [.withSecurityScope]
#else
        let options: URL.BookmarkResolutionOptions = []
#endif
        let resolvedURL = try URL(resolvingBookmarkData: bookmark, options: options, bookmarkDataIsStale: &stale)
#if os(macOS)
        guard resolvedURL.startAccessingSecurityScopedResource() else {
            throw CocoaError(.fileReadNoPermission)
        }
#endif
        scopedURL = resolvedURL
        self.url = resolvedURL.standardizedFileURL
    }

    deinit {
        scopedURL?.stopAccessingSecurityScopedResource()
    }
}
