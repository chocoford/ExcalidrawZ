//
//  LocalFilesProvider.swift
//  ExcalidrawZ
//
//  Created by Chocoford on 12/22/25.
//

import SwiftUI
import SwiftyAlert
import CoreData
import Logging

import ChocofordUI

private let localFilesProviderLogger = Logger(label: "LocalFilesProvider")

struct LocalFilesProvider<Content: View>: View {
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.alertToast) private var alertToast
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass
    
    @Environment(FileState.self) private var fileState
    @Environment(LocalFolderState.self) private var localFolderState
    
    var folder: LocalFolder
    var sortField: ExcalidrawFileSortField
    var content: (_ files: [URL], _ values: [URL: ExcalidrawFileSortProvider.Values]) -> Content
    
    init(
        folder: LocalFolder,
        sortField: ExcalidrawFileSortField,
        @ViewBuilder content: @escaping (_ files: [URL], _ values: [URL: ExcalidrawFileSortProvider.Values]) -> Content
    ) {
        self.folder = folder
        self.sortField = sortField
        self.content = content
    }
    
    static func withSibling(
        file: URL,
        sortField: ExcalidrawFileSortField,
        @ViewBuilder content: @escaping (_ files: [URL], _ values: [URL: ExcalidrawFileSortProvider.Values]) -> Content
    ) -> Self? {
        let fetchRequest = NSFetchRequest<LocalFolder>(entityName: "LocalFolder")
        fetchRequest.predicate = NSPredicate(format: "filePath == %@", file.deletingLastPathComponent().filePath)
        fetchRequest.fetchLimit = 1
        
        guard let folder = (try? PersistenceController.shared.container.viewContext.fetch(fetchRequest))?.first else {
            return nil
        }
        
        return LocalFilesProvider(
            folder: folder,
            sortField: sortField,
            content: content
        )
    }
    
    
    @State private var files: [URL] = []
    @State private var sortValues: [URL: ExcalidrawFileSortProvider.Values] = [:]
    @State private var loadedFolderKey: LocalFilesProviderCache.Key?
    @State private var loadTask: Task<Void, Never>?
    @State private var loadGeneration = UUID()
#if os(iOS)
    @State private var statusBrowserID = UUID()

    private var visibleFilesForStatus: Set<URL> {
        guard scenePhase == .active else { return [] }
        if case .localFile(let activeURL) = fileState.currentActiveFile {
            return Set(files.filter { !$0.hasSameFileSystemPath(as: activeURL) })
        }
        return Set(files)
    }
#endif
    
#if canImport(AppKit)
    @State private var window: NSWindow?
#elseif canImport(UIKit)
    @State private var window: UIWindow?
#endif
    
    var body: some View {
        content(files, sortValues)
            .bindWindow($window)
            .task(id: folderCacheKey) {
                loadCachedListing()
                getFolderContents()
            }
            .onReceive(NotificationCenter.default.publisher(for: .localFolderListingDidChange)) { notification in
                guard let key = notification.object as? LocalFilesProviderCache.Key, key == folderCacheKey,
                      let listing = LocalFilesProviderCache.listing(for: key) else { return }
                applyListing(listing)
            }
#if os(macOS)
            .onReceive(
                NotificationCenter.default.publisher(for: NSWindow.didBecomeKeyNotification)
            ) { notification in
                if let window = notification.object as? NSWindow,
                   window == self.window {
                    DispatchQueue.main.async {
                        guard fileState.currentActiveGroup == .localFolder(folder) else { return }
                        getFolderContents()
                        if fileState.currentActiveFile == nil || {
                            if case .localFile(let localFile) = fileState.currentActiveFile {
                                return !isDirectChildOfCurrentFolder(localFile)
                            } else {
                                return true
                            }
                        }() {
                            fileState.setActiveFile(nil)
                        }
                    }
                }
            }
#elseif os(iOS)
            .task(id: visibleFilesForStatus) {
                await FileSyncCoordinator.shared.setVisibleFiles(visibleFilesForStatus, browserID: statusBrowserID)
            }
            .onDisappear {
                let browserID = statusBrowserID
                statusBrowserID = UUID()
                Task {
                    await FileSyncCoordinator.shared.setVisibleFiles([], browserID: browserID)
                }
            }
            .watch(value: scenePhase) { newValue in
                if newValue == .active {
                    getFolderContents()
                }
            }
#endif
            .watch(value: sortField) { newValue in
                sortFiles(field: newValue)
            }
            .onReceive(localFolderState.itemCreatedPublisher) { path in
                handleItemCreated(path: path)
            }
            .onReceive(localFolderState.itemRemovedPublisher) { path in
                handleItemRemoved(path: path)
            }
            .onReceive(localFolderState.itemUpdatedPublisher) { path in
                handleItemUpdated(path: path)
            }
            .onReceive(localFolderState.itemRenamedPublisher) { path in
                handleItemRenamed(path: path)
            }
            .onReceive(localFolderState.itemsMovedPublisher) { mapping in
                handleItemsMoved(mapping)
            }
            .onReceive(localFolderState.refreshFilesPublisher) { _ in
                getFolderContents()
            }
            .onReceive(NotificationCenter.default.publisher(for: .linkedFolderContentsDidChange)) { notification in
                if LinkedFolderIndexState.affects(notification, folderURL: folder.url) { getFolderContents() }
            }
            .onReceive(NotificationCenter.default.publisher(for: .iCloudFileDidFinishDownloading)) { notification in
                guard let url = notification.object as? URL, isDirectChildOfCurrentFolder(url) else { return }
                if let listedURL = files.first(where: { $0.hasSameFileSystemPath(as: url) }),
                   sortValues[listedURL]?.updatedAt != nil { return }
                getFolderContents()
            }
            .onDisappear { loadTask?.cancel() }
            .onReceive(
                NotificationCenter.default.publisher(for: .localFolderAvailabilityDidChange)
            ) { notification in
                guard let folderID = notification.object as? NSManagedObjectID,
                      folderID == folder.objectID else { return }
                getFolderContents()
            }
    }

    private var folderCacheKey: LocalFilesProviderCache.Key {
        .init(folderID: folder.objectID, path: folder.url?.linkedFileStatusKey)
    }

    private func loadCachedListing() {
        let key = folderCacheKey
        if let listing = LocalFilesProviderCache.listing(for: key) {
            applyListing(listing)
        } else if loadedFolderKey != key {
            applyListing(.init(files: [], values: [:]))
        }
        loadedFolderKey = key
    }

    private func applyListing(_ listing: LocalFilesProviderCache.Listing) {
        if sortValues != listing.values { sortValues = listing.values }
        let sorted = sortedFiles(listing.files, by: sortField)
        if files != sorted {
            withAnimation { files = sorted }
        }
    }
    
    private func getFolderContents() {
        loadTask?.cancel()
        let generation = UUID()
        loadGeneration = generation
        let folderID = folder.objectID
        let key = folderCacheKey
        loadTask = Task {
            do {
                let entries = try await LinkedFolderDirectoryLoader.shared.files(in: folderID)
                guard !Task.isCancelled, loadGeneration == generation, folderCacheKey == key,
                      let entries else { return }
                var listed = entries.map(\.url)
                // Preserve the active provider URL as the sidebar/editor identity.
                if case .localFile(let activeURL) = fileState.currentActiveFile {
                    listed = listed.map { $0.hasSameFileSystemPath(as: activeURL) ? activeURL : $0 }
                }
                let values = Dictionary(zip(listed, entries).map { url, entry in
                    return (url, ExcalidrawFileSortProvider.Values(
                        name: url.deletingPathExtension().lastPathComponent,
                        updatedAt: entry.updatedAt, createdAt: entry.createdAt
                    ))
                }, uniquingKeysWith: { first, _ in first })
                let listing = LocalFilesProviderCache.Listing(files: listed, values: values)
                applyListing(listing)
                LocalFilesProviderCache.store(listing, for: key)
            } catch let pending as LinkedFolderScanner.PendingDownload {
                guard !Task.isCancelled, loadGeneration == generation else { return }
                await LocalFolderDownloadState.shared.notePending(pending.status, for: folderID)
            } catch {
                guard !Task.isCancelled, loadGeneration == generation else { return }
                alertToast(error)
            }
        }
    }
    
    private func sortFiles(field: ExcalidrawFileSortField) {
        let sorted = sortedFiles(files, by: field)
        if files != sorted { files = sorted }
    }

    private func sortedFiles(_ files: [URL], by field: ExcalidrawFileSortField) -> [URL] {
        ExcalidrawFileSortProvider.sorted(files, by: field) { file in
            sortValues[file] ?? ExcalidrawFileSortProvider.Values(
                name: file.deletingPathExtension().lastPathComponent,
                updatedAt: nil,
                createdAt: nil
            )
        }
    }

    private func handleItemCreated(path: String) {
        let fileURL = URL(fileURLWithPath: path)
        guard isDirectChildOfCurrentFolder(fileURL) else { return }

        if !files.contains(where: { $0.hasSameFileSystemPath(as: fileURL) }) {
            let values = try? fileURL.resourceValues(
                forKeys: [.contentModificationDateKey, .creationDateKey]
            )
            sortValues[fileURL] = ExcalidrawFileSortProvider.Values(
                name: fileURL.deletingPathExtension().lastPathComponent,
                updatedAt: values?.contentModificationDate,
                createdAt: values?.creationDate
            )
            files.append(fileURL)
            sortFiles(field: sortField)
            LocalFilesProviderCache.store(.init(files: files, values: sortValues), for: folderCacheKey)
        }
    }

    private func isDirectChildOfCurrentFolder(_ fileURL: URL) -> Bool {
        guard let folderPath = folder.filePath else { return false }
        let folderURL = URL(fileURLWithPath: folderPath, isDirectory: true)
        return fileURL.deletingLastPathComponent().hasSameFileSystemPath(as: folderURL)
    }
    
    private func handleItemRemoved(path: String) {
        let removedURL = URL(fileURLWithPath: path)
        if isDirectChildOfCurrentFolder(removedURL) {
            // A shared listing can remove this item before the current view receives the event.
            loadTask?.cancel()
        }
        let index = files.firstIndex { $0.hasSameFileSystemPath(as: removedURL) }
        if let index, case .localFile(let file) = fileState.currentActiveFile,
           file.hasSameFileSystemPath(as: removedURL) {
            if index == 0 {
                if files.count <= 1 {
                    fileState.setActiveFile(nil)
                } else {
                    fileState.setActiveFile(.localFile(files[1]))
                }
            } else {
                fileState.setActiveFile(.localFile(files[0]))
            }
        }
        if let index {
            let removed = files.remove(at: index)
            sortValues.removeValue(forKey: removed)
            LocalFilesProviderCache.store(.init(files: files, values: sortValues), for: folderCacheKey)
        }
        deleteAIConversations(forLocalFileAtPath: path)
    }

    private func deleteAIConversations(forLocalFileAtPath path: String) {
        let url = URL(fileURLWithPath: path)
        Task.detached {
            let scope = AIConversationFileScope(
                kind: .localFile,
                id: url.absoluteString
            )
            do {
                try await PersistenceController.shared.aiConversationRepository
                    .deleteConversations(
                        forFileScope: scope
                    )
                await AIChatPreferences.shared.deleteFileAccessOverride(for: scope)
            } catch {
                localFilesProviderLogger.warning("Failed to delete AI conversations for removed local file \(path): \(error)")
            }
        }
    }
    
    private func handleItemUpdated(path: String) {
        let url = URL(fileURLWithPath: path)
        guard files.contains(where: { $0.hasSameFileSystemPath(as: url) }) else { return }
        getFolderContents()
    }
    
    private func handleItemRenamed(path: String) {
        getFolderContents()
    }

    private func handleItemsMoved(_ mapping: [URL: URL]) {
        guard let folderURL = folder.url?.standardizedFileURL else { return }
        let shouldRefresh = mapping.contains { source, destination in
            folderURL == source.deletingLastPathComponent().standardizedFileURL
                || folderURL == destination.deletingLastPathComponent().standardizedFileURL
        }
        guard shouldRefresh else {
            return
        }
        getFolderContents()
    }
}

@MainActor
private enum LocalFilesProviderCache {
    struct Key: Hashable {
        let folderID: NSManagedObjectID
        let path: String?
    }

    struct Listing: Equatable {
        let files: [URL]
        let values: [URL: ExcalidrawFileSortProvider.Values]
    }

    private static var listings: [Key: Listing] = [:]

    static func listing(for key: Key) -> Listing? {
        listings[key]
    }

    static func store(_ listing: Listing, for key: Key) {
        guard listings[key] != listing else { return }
        listings[key] = listing
        NotificationCenter.default.post(name: .localFolderListingDidChange, object: key)
    }
}

private extension Notification.Name {
    static let localFolderListingDidChange = Notification.Name("localFolderListingDidChange")
}
