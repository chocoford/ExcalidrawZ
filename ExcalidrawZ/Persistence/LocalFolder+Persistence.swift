//
//  LocalFolder+Persisitence.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2/25/25.
//

import Foundation
import CoreData
import SwiftUI
import UniformTypeIdentifiers

extension Notification.Name {
    static let localFolderResolvedLocationDidChange = Notification.Name("localFolderResolvedLocationDidChange")
}

enum LocalFolderLocationChangeUserInfoKey {
    static let oldURL = "oldURL"
    static let newURL = "newURL"
}

extension LocalFolder {

    static func refreshImmediateChildren(of folderID: NSManagedObjectID) async throws {
        do {
            try await LinkedFolderDirectoryLoader.shared.refresh(folderID)
        } catch let pending as LinkedFolderScanner.PendingDownload {
            await LocalFolderDownloadState.shared.notePending(pending.status, for: folderID)
        }
    }

    struct ResolvedLocationChange: Sendable {
        let oldURL: URL
        let newURL: URL
    }

#if os(macOS)
    var bookmarkResolutionOptions: URL.BookmarkResolutionOptions {
        [.withSecurityScope]
    }
    var bookmarkCreationOptions: URL.BookmarkCreationOptions {
        [.withSecurityScope]
    }
#elseif os(iOS)
    // iOS document-picker bookmarks implicitly start their ephemeral security
    // scope when resolved. The matching stop happens after each operation.
    var bookmarkResolutionOptions: URL.BookmarkResolutionOptions { [] }
    var bookmarkCreationOptions: URL.BookmarkCreationOptions { [] }
#endif
    
    private func resolvedBookmark(
        options: URL.BookmarkResolutionOptions? = nil
    ) throws -> (url: URL, isStale: Bool)? {
        guard let bookmarkData else { return nil }
        var isStale = false
        let url = try URL(
            resolvingBookmarkData: bookmarkData,
            options: options ?? bookmarkResolutionOptions,
            bookmarkDataIsStale: &isStale
        )
        // Balance the security scope on the URL returned by bookmark resolution.
        return (url, isStale)
    }
    
    public convenience init(url: URL, context: NSManagedObjectContext) throws {
        self.init(context: context)
        self.url = url
        self.filePath = url.filePath
        self.importedAt = Date()
        self.bookmarkData = try url.bookmarkData(
            options: bookmarkCreationOptions,
            includingResourceValuesForKeys: [.nameKey],
            relativeTo: nil
        )
    }
    
    public override func willSave() {
        super.willSave()
        setPrimitiveValue(url?.filePath, forKey: #keyPath(LocalFolder.filePath))
    }

    /// Reconciles the persisted folder tree with the URL currently resolved by
    /// the top-level security-scoped bookmark. Bookmarks can continue resolving
    /// after a folder is renamed or moved, while the Core Data URL remains a
    /// snapshot of the location that was originally linked.
    @discardableResult
    func refreshResolvedLocation(context: NSManagedObjectContext) throws -> ResolvedLocationChange? {
        guard parent == nil, let resolved = try resolvedBookmark() else { return nil }

        try Self.beginResolvedBookmarkAccess(to: resolved.url)
        defer { resolved.url.stopAccessingSecurityScopedResource() }

        let oldURL = (url ?? filePath.map { URL(fileURLWithPath: $0) })?.standardizedFileURL
        let newURL = resolved.url.standardizedFileURL
        let locationChanged = oldURL.map { !$0.hasSameFileSystemPath(as: newURL) } ?? true
        guard locationChanged || resolved.isStale else { return nil }
        if LinkedFolderScanner.pendingDownload(at: resolved.url) != nil { return nil }
        let renewedBookmark = try resolved.url.bookmarkData(
            options: bookmarkCreationOptions,
            includingResourceValuesForKeys: [.nameKey],
            relativeTo: nil
        )

        let change = try context.performAndWait { () throws -> ResolvedLocationChange? in
            let previousURL = (self.url ?? self.filePath.map { URL(fileURLWithPath: $0) })?
                .standardizedFileURL

            if let previousURL, !previousURL.hasSameFileSystemPath(as: newURL) {
                try self.rebasePersistedURLs(
                    from: previousURL,
                    to: newURL,
                    context: context
                )
            } else {
                self.url = newURL
                self.filePath = newURL.filePath
            }

            self.bookmarkData = renewedBookmark

            if context.hasChanges {
                try context.save()
            }

            guard let previousURL, !previousURL.hasSameFileSystemPath(as: newURL) else { return nil }
            return ResolvedLocationChange(oldURL: previousURL, newURL: newURL)
        }

        if let change {
            let folderID = objectID
            DispatchQueue.main.async {
                ExcalidrawFile.rebaseLocalFileIDs(from: change.oldURL, to: change.newURL)
                NotificationCenter.default.post(
                    name: .localFolderResolvedLocationDidChange,
                    object: folderID,
                    userInfo: [
                        LocalFolderLocationChangeUserInfoKey.oldURL: change.oldURL,
                        LocalFolderLocationChangeUserInfoKey.newURL: change.newURL,
                    ]
                )
            }
        }
        return change
    }

    private func rebasePersistedURLs(
        from oldRootURL: URL,
        to newRootURL: URL,
        context: NSManagedObjectContext
    ) throws {
        func updateFolder(_ folder: LocalFolder) {
            if let sourceURL = folder.url ?? folder.filePath.map({ URL(fileURLWithPath: $0) }),
               let destinationURL = sourceURL.rebased(from: oldRootURL, to: newRootURL) {
                folder.url = destinationURL
                folder.filePath = destinationURL.filePath
            }
            for case let child as LocalFolder in folder.children?.allObjects ?? [] {
                updateFolder(child)
            }
        }
        updateFolder(self)

        let checkpointRequest = NSFetchRequest<LocalFileCheckpoint>(entityName: "LocalFileCheckpoint")
        for checkpoint in try context.fetch(checkpointRequest) {
            if let sourceURL = checkpoint.url,
               let destinationURL = sourceURL.rebased(from: oldRootURL, to: newRootURL) {
                checkpoint.url = destinationURL
            }
        }

    }
    
    private struct InvalidScopedURLError: Error {}
    private struct StartAccessingSecurityScopedResourceError: LocalizedError {
        var errorDescription: String? { "Start accessing security scoped resource failed." }
    }

    private static func beginSecurityScopedAccess(to url: URL) throws {
        guard url.startAccessingSecurityScopedResource() else {
            throw StartAccessingSecurityScopedResourceError()
        }
    }

    private static func beginResolvedBookmarkAccess(to url: URL) throws {
#if os(macOS)
        try beginSecurityScopedAccess(to: url)
#elseif os(iOS)
        // Resolving the document-picker bookmark starts access implicitly.
        // Calling startAccessing again can return false even though the URL is
        // accessible, so the resolved scope is balanced only by stop below.
#endif
    }

    private static func isPendingUbiquitousDownload(_ url: URL) -> Bool {
        let values = try? url.resourceValues(forKeys: [
            .isUbiquitousItemKey,
            .ubiquitousItemDownloadingStatusKey,
        ])
        return values?.isUbiquitousItem == true
            && values?.ubiquitousItemDownloadingStatus == .notDownloaded
    }

    /// Returns nil while a File Provider-backed directory is still being
    /// materialized. Callers must preserve their current UI or Core Data tree
    /// instead of interpreting that state as an empty directory.
    static func materializedDirectoryContents(
        at url: URL,
        includingPropertiesForKeys keys: [URLResourceKey]?,
        options: FileManager.DirectoryEnumerationOptions = []
    ) throws -> [URL]? {
#if os(iOS)
        if isPendingUbiquitousDownload(url) {
            try? FileManager.default.startDownloadingUbiquitousItem(at: url)
            return nil
        }
#endif

        var contents = try FileManager.default.contentsOfDirectory(
            at: url,
            includingPropertiesForKeys: keys,
            options: options
        )

#if os(iOS)
        // Some File Provider implementations transiently return an empty first
        // enumeration immediately after a bookmark is restored.
        if contents.isEmpty {
            contents = try FileManager.default.contentsOfDirectory(
                at: url,
                includingPropertiesForKeys: keys,
                options: options
            )
            if contents.isEmpty, isPendingUbiquitousDownload(url) {
                try? FileManager.default.startDownloadingUbiquitousItem(at: url)
                return nil
            }
        }
#endif
        return contents
    }

    private var securityScopeRoot: LocalFolder {
        var folder = self
        while let parent = folder.parent {
            folder = parent
        }
        return folder
    }

    func resolvedAccessURLs(
        options: URL.BookmarkResolutionOptions? = nil
    ) throws -> (target: URL, scope: URL) {
        let root = securityScopeRoot
        let isRoot = objectID == root.objectID
        let childURL = isRoot ? nil : url ?? filePath.map { URL(fileURLWithPath: $0) }
        guard isRoot || childURL != nil, let scopeURL = try root.resolvedBookmark(options: options)?.url else {
            throw InvalidScopedURLError()
        }
        return (childURL ?? scopeURL, scopeURL)
    }

    @discardableResult
    public func withSecurityScopedURL<T>(actions: (_ scopedURL: URL) throws -> T) throws -> T {
        let urls = try resolvedAccessURLs()
        try Self.beginResolvedBookmarkAccess(to: urls.scope)
        defer { urls.scope.stopAccessingSecurityScopedResource() }

        return try actions(urls.target)
    }

    @discardableResult
    public func withSecurityScopedURL<T>(actions: @escaping (_ scopedURL: URL) async throws -> T) async throws -> T {
        let root = securityScopeRoot
        guard let bookmark = root.bookmarkData else { throw InvalidScopedURLError() }

        let relativePath: ArraySlice<String>
        if objectID == root.objectID {
            relativePath = []
        } else {
            guard let rootURL = root.url ?? root.filePath.map({ URL(fileURLWithPath: $0, isDirectory: true) }),
                  let folderURL = url ?? filePath.map({ URL(fileURLWithPath: $0, isDirectory: true) }),
                  let components = folderURL.relativeFilePathComponents(in: rootURL) else {
                throw InvalidScopedURLError()
            }
            relativePath = components
        }

        return try await Self.withSecurityScopedBookmark(bookmark) { scopedRoot in
            let target = relativePath.reduce(scopedRoot) { $0.appendingPathComponent($1, isDirectory: true) }
            return try await actions(target)
        }
    }

    static func withSecurityScopedAccessToContainingFolder<T>(
        for fileURL: URL,
        action: () async throws -> T
    ) async throws -> T {
        try await withResolvedLinkedFileAccess(at: fileURL) { _, _ in
            try await action()
        }
    }

    static func withResolvedLinkedFileAccess<T>(
        at fileURL: URL,
        action: (URL, URL?) async throws -> T
    ) async throws -> T {
        let context = PersistenceController.shared.newTaskContext()
        let linkedRoot = try await context.perform { () -> (url: URL, bookmark: Data)? in
            // The picker grants access to the linked root and its descendants.
            guard let root = try rootFolder(containing: fileURL, in: context),
                  let path = root.filePath, let bookmark = root.bookmarkData else { return nil }
            return (URL(fileURLWithPath: path, isDirectory: true), bookmark)
        }
        guard let linkedRoot else { return try await action(fileURL, nil) }
        do {
            return try await withSecurityScopedBookmark(linkedRoot.bookmark) { rootURL in
                let resolvedFileURL = fileURL.relativeFilePathComponents(in: linkedRoot.url)?
                    .reduce(rootURL) { $0.appendingPathComponent($1) } ?? fileURL
                return try await action(resolvedFileURL, rootURL)
            }
        } catch is StartAccessingSecurityScopedResourceError {
            // A direct Files open can provide a valid file-scoped grant even
            // when the saved containing-folder bookmark is unavailable.
            return try await action(fileURL, nil)
        }
    }

    static func modificationDate(forLocalFileAt fileURL: URL) async throws -> Date? {
        try await withSecurityScopedAccessToContainingFolder(for: fileURL) {
            try fileURL.resourceValues(
                forKeys: [.contentModificationDateKey]
            ).contentModificationDate
        }
    }

    static func rootFolder(
        containing url: URL,
        in context: NSManagedObjectContext
    ) throws -> LocalFolder? {
        let request = NSFetchRequest<LocalFolder>(entityName: "LocalFolder")
        request.predicate = NSPredicate(format: "parent == nil")

        return try context.fetch(request)
            .compactMap { folder -> (folder: LocalFolder, rootURL: URL)? in
                guard let folderPath = folder.filePath else { return nil }
                let rootURL = URL(fileURLWithPath: folderPath, isDirectory: true)
                    .standardizedFileURL
                guard url.isContained(in: rootURL) else { return nil }
                return (folder, rootURL)
            }
            .max { $0.rootURL.path.count < $1.rootURL.path.count }?
            .folder
    }

    static func deepestFolder(
        containingLocalFileAt fileURL: URL,
        in context: NSManagedObjectContext
    ) throws -> LocalFolder? {
        let parentURL = fileURL.deletingLastPathComponent().standardizedFileURL
        guard let root = try rootFolder(containing: parentURL, in: context) else { return nil }
        return try root.withSecurityScopedURL { rootURL in
            guard let relative = parentURL.relativeFilePathComponents(in: rootURL) else { return root }
            // Opening a recent/deep-linked file materializes only its ancestors.
            // Its siblings and other branches are discovered when browsed.
            var folder = root
            var url = rootURL.standardizedFileURL
            for component in relative {
                url.appendPathComponent(component, isDirectory: true)
                folder = try Self.localFolder(for: url, parent: folder, context: context)
            }
            if context.hasChanges { try context.save() }
            return folder
        }
    }

    private static func withSecurityScopedBookmark<T>(
        _ bookmarkData: Data,
        action: (URL) async throws -> T
    ) async throws -> T {
        let scopedURL = try startAccessingBookmark(bookmarkData)
        defer { scopedURL.stopAccessingSecurityScopedResource() }
        return try await action(scopedURL)
    }

    static func startAccessingBookmark(_ bookmarkData: Data) throws -> URL {
        var isStale = false
#if os(macOS)
        let options: URL.BookmarkResolutionOptions = [.withSecurityScope]
#else
        // Hold an explicit grant for the whole file operation, including work
        // performed by NSFileCoordinator after this task suspends.
        if let scopedURL = try? URL(
            resolvingBookmarkData: bookmarkData,
            options: [.withoutImplicitStartAccessing],
            bookmarkDataIsStale: &isStale
        ), scopedURL.startAccessingSecurityScopedResource() {
            return scopedURL
        }
        // Retain support for bookmarks that resolve with implicit access.
        let options: URL.BookmarkResolutionOptions = []
#endif
        let scopedURL = try URL(
            resolvingBookmarkData: bookmarkData,
            options: options,
            bookmarkDataIsStale: &isStale
        )

        try beginResolvedBookmarkAccess(to: scopedURL)
        return scopedURL
    }

    private static func localFolder(
        for url: URL,
        parent: LocalFolder,
        context: NSManagedObjectContext
    ) throws -> LocalFolder {
        let fetchRequest = NSFetchRequest<LocalFolder>(entityName: "LocalFolder")
        // An independently linked descendant must retain its own root bookmark.
        fetchRequest.predicate = NSPredicate(format: "filePath == %@ AND parent == %@", url.filePath, parent)
        fetchRequest.fetchLimit = 1

        if let existingFolder = try context.fetch(fetchRequest).first {
            existingFolder.parent = parent
            return existingFolder
        }

        let child = try LocalFolder(url: url, context: context)
        child.parent = parent
        return child
    }
    
    func refreshChildren(
        context: NSManagedObjectContext,
        recursively: Bool = false,
        cancellation: LinkedFolderScanCancellation? = nil
    ) throws {
        do {
            try refreshResolvedLocation(context: context)
        } catch {
            if let pending = pendingDownloadAtSavedLocation {
                if recursively { return }
                throw pending
            }
#if os(iOS)
            if !Self.isReadPermissionDenied(error) { throw error }
#else
            throw error
#endif
        }
        do {
            // Keep only directories rather than retaining a URL for every build output.
            try withDirectoryAccess { url in
                try LinkedFolderScanner.immediateDirectories(at: url) {
                    cancellation?.isCancelled == true || Task.isCancelled
                }
            } apply: { contents in
                if cancellation?.isCancelled == true { throw CancellationError() }
                try self.updateChildren(contents, context: context, recursively: recursively, cancellation: cancellation)
            }
        } catch is LinkedFolderScanner.PendingDownload where recursively {
            // Keep the cached children of a cloud-only subfolder.
        }
    }

    private func updateChildren(
        _ contents: [URL],
        context: NSManagedObjectContext,
        recursively: Bool,
        cancellation: LinkedFolderScanCancellation?
    ) throws {
        try context.performAndWait {
            let fetchRequest = NSFetchRequest<LocalFolder>(entityName: "LocalFolder")
            fetchRequest.predicate = NSPredicate(format: "parent = %@", self)
            let existingChildren = try context.fetch(fetchRequest)
            let existingURLs = Set(existingChildren.compactMap { $0.url?.standardizedFileURL })
            let currentURLs = Set(contents.map(\.standardizedFileURL))
            let missingChildren = existingChildren.filter { child in
                guard let url = child.url else { return true }
                return !currentURLs.contains(url.standardizedFileURL)
            }

            for url in contents where !existingURLs.contains(url.standardizedFileURL) {
                if cancellation?.isCancelled == true { throw CancellationError() }
                let child = try Self.localFolder(for: url, parent: self, context: context)
                self.addToChildren(child)
            }

            for folder in missingChildren {
                try deleteLocalFolder(folder, context: context)
            }
            if cancellation?.isCancelled == true { throw CancellationError() }

            if recursively {
                for case let subfolder as LocalFolder in self.children?.allObjects ?? [] {
                    try Task.checkCancellation()
                    try subfolder.refreshChildren(context: context, recursively: true, cancellation: cancellation)
                }
            }

            if context.hasChanges { try context.save() }
        }
    }
    
    func getFiles<T>(
        deep: Bool,
        limit: Int? = nil,
        properties: [URLResourceKey]? = nil,
        action: (_ fileURL: URL) throws -> T = { $0 }
    ) throws -> [T] {
        if let limit, limit <= 0 { return [] }
        return try self.withSecurityScopedURL { scopedURL in
            var rootError: Error?
            let options: FileManager.DirectoryEnumerationOptions = deep
                ? [.skipsHiddenFiles] : [.skipsHiddenFiles, .skipsSubdirectoryDescendants]
            guard let enumerator = FileManager.default.enumerator(
                at: scopedURL, includingPropertiesForKeys: properties, options: options,
                errorHandler: { url, error in
                    if url.path == scopedURL.path { rootError = error }
                    return true
                }
            ) else { return [] }
            var results: [T] = []
            for case let file as URL in enumerator {
                try Task.checkCancellation()
                if file.pathExtension == "excalidraw" {
                    try results.append(action(file))
                    if let limit, results.count >= limit { break }
                }
            }
            if let rootError { throw rootError }
            return results
        }
    }
    
    func getFolders() throws -> [URL] {
        try self.withSecurityScopedURL { scopedURL in
            let filemanager = FileManager.default
            let urls = try filemanager.contentsOfDirectory(
                at: scopedURL,
                includingPropertiesForKeys: []
            )
            return urls.filter({ $0.isDirectory })
        }
    }

    var pendingDownloadAtSavedLocation: LinkedFolderScanner.PendingDownload? {
        guard let url else { return nil }
        return LinkedFolderScanner.pendingDownload(at: url)
    }

    func withDirectoryAccess<T>(_ read: (URL) throws -> T) throws -> T {
        try withDirectoryAccess(read, apply: { $0 })
    }

    func withDirectoryAccess<T, R>(
        options: NSFileCoordinator.ReadingOptions = .withoutChanges,
        _ read: (URL) throws -> T,
        apply: (T) throws -> R
    ) throws -> R {
#if os(iOS)
        func recover(from error: Error, currentURL: URL? = nil) throws -> R {
            try Task.checkCancellation()
            // Reopen the existing grant explicitly when implicit access failed.
            if let reopened = try? resolvedAccessURLs(options: [.withoutImplicitStartAccessing]),
               reopened.scope.startAccessingSecurityScopedResource() {
                defer { reopened.scope.stopAccessingSecurityScopedResource() }
                let contents: T
                do {
                    contents = try read(reopened.target)
                } catch where Self.isReadPermissionDenied(error) {
                    contents = try Self.coordinatedDirectoryRead(at: reopened.target, options: options, read: read)
                }
                return try apply(contents)
            }
            guard let currentURL else { throw error }
            return try apply(Self.coordinatedDirectoryRead(at: currentURL, options: options, read: read))
        }
#endif

        do {
#if os(iOS)
            let urls: (target: URL, scope: URL)
            do {
                urls = try resolvedAccessURLs()
            } catch where Self.isReadPermissionDenied(error) {
                return try recover(from: error)
            }
            defer { urls.scope.stopAccessingSecurityScopedResource() }

            let contents: T
            do {
                contents = try read(urls.target)
            } catch where Self.isReadPermissionDenied(error) {
                return try recover(from: error, currentURL: urls.target)
            }
            return try apply(contents)
#else
            return try withSecurityScopedURL { url in
                try apply(read(url))
            }
#endif
        } catch is CancellationError {
            throw CancellationError()
        } catch let pending as LinkedFolderScanner.PendingDownload {
            throw pending
        } catch {
            if let pending = pendingDownloadAtSavedLocation { throw pending }
            throw error
        }
    }

    static func isReadPermissionDenied(_ error: Error) -> Bool {
        let failure = error as NSError
        switch failure.domain {
            case NSCocoaErrorDomain:
                return failure.code == CocoaError.fileReadNoPermission.rawValue
            case NSPOSIXErrorDomain:
                return failure.code == Int(POSIXErrorCode.EPERM.rawValue) || failure.code == Int(POSIXErrorCode.EACCES.rawValue)
            default:
                return false
        }
    }

#if os(iOS)
    private static func coordinatedDirectoryRead<T>(
        at url: URL,
        options: NSFileCoordinator.ReadingOptions,
        read: (URL) throws -> T
    ) throws -> T {
        if !options.contains(.immediatelyAvailableMetadataOnly) {
            try LinkedFolderScanner.checkForPendingDownload(at: url)
        }
        var coordinationError: NSError?
        var result: Result<T, Error>?
        NSFileCoordinator().coordinate(readingItemAt: url, options: options, error: &coordinationError) { coordinatedURL in
            result = Result { try read(coordinatedURL) }
        }
        if let result { return try result.get() }
        if let coordinationError { throw coordinationError }
        throw CocoaError(.fileReadUnknown)
    }
#endif

    /// Check if folder path exists and is accessible
    /// - Returns: Result with success or error with localized description
    func checkPathExists(allowPendingDownload: Bool = false) -> Result<Void, LocalFolderPathError> {
        do {
            return try withDirectoryAccess { url in
                try LinkedFolderScanner.checkForPendingDownload(at: url)
                if try url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory == true {
                    return .success(())
                }
                return .failure(
                    LocalFolderPathError(
                        message: "The folder \"\(url.lastPathComponent)\" could not be found. It may have been moved or deleted.\n\nPath: \(url.filePath)"
                    )
                )
            }
        } catch is LinkedFolderScanner.PendingDownload where allowPendingDownload {
            return .success(())
        } catch {
            return .failure(
                LocalFolderPathError(
                    message: error.localizedDescription
                )
            )
        }
    }
}

/// Error type for LocalFolder path validation
struct LocalFolderPathError: LocalizedError {
    let message: String

    var errorDescription: String? {
        message
    }

//    func moveUnder(destination url: URL) throws {
//        guard let sourceURL = self.url,
//              let enumerator = FileManager.default.enumerator(
//                at: sourceURL,
//                includingPropertiesForKeys: [.isDirectoryKey]
//              ) else {
//            return
//        }
//        
//        try withSecurityScopedURL { scopedURL in
//            let fileCoordinator = NSFileCoordinator()
//            let filemanager = FileManager.default
//            
//            var destinationURL = url.appendingPathComponent(
//                self.name ?? scopedURL.lastPathComponent,
//                conformingTo: .directory
//            )
//            
//            var i = 1
//            while filemanager.fileExists(atPath: destinationURL.filePath) {
//                destinationURL = url.appendingPathComponent(
//                    self.name ?? scopedURL.lastPathComponent + " (\(i))",
//                    conformingTo: .directory
//                )
//            }
//            // Move
//            fileCoordinator.coordinate(
//                writingItemAt: scopedURL,
//                options: .forMoving,
//                writingItemAt: destinationURL,
//                options: .forReplacing,
//                error: nil
//            ) { src, dist in
//                try? FileManager.default.moveItem(
//                    at: src,
//                    to: dist
//                )
//            }
//        }
//    }
}


func deleteLocalFolder(
    _ folder: LocalFolder,
    withChildren: Bool = true,
    context: NSManagedObjectContext
) throws {
    try context.performAndWait {
        var pending = [folder]
        while let current = pending.popLast() {
            if withChildren {
                pending.append(contentsOf: current.children?.allObjects.compactMap { $0 as? LocalFolder } ?? [])
            }
            context.delete(current)
        }
        if context.hasChanges { try context.save() }
    }
}
