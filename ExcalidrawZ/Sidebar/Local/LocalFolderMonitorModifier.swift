//
//  LocalFolderMonitorModifier.swift
//  ExcalidrawZ
//
//  Created by Claude on 12/22/25.
//

import SwiftUI
import SwiftyAlert
import ChocofordUI
import CoreData
import Logging

/// ViewModifier that monitors all LocalFolders for file system and iCloud changes
/// Should be applied once at the root view level to avoid duplicate monitoring
struct LocalFolderMonitorModifier: ViewModifier {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) private var alertToast
    @Environment(\.scenePhase) private var scenePhase
    @Environment(FileState.self) private var fileState
    
    @State private var localFolderState = LocalFolderState()
    
    private let logger = Logger(label: "LocalFolderMonitor")
    
    @FetchRequest(
        sortDescriptors: [
            SortDescriptor(\.rank, order: .forward),
            SortDescriptor(\.importedAt, order: .forward),
        ],
        predicate: NSPredicate(format: "parent == nil")
    )
    var folders: FetchedResults<LocalFolder>

    @State private var eventStreamTask: Task<Void, Never>?
    @State private var registeredFolders: Set<NSManagedObjectID> = []
    @State private var registeringFolders: Set<NSManagedObjectID> = []
    @State private var folderURLs: [NSManagedObjectID: URL] = [:]

    private var indexRoots: [LinkedFolderIndex.Root] {
        folders.compactMap { folder in
            folder.url.map {
                LinkedFolderIndex.Root(id: folder.objectID.uriRepresentation().absoluteString,
                                       url: $0, bookmark: folder.bookmarkData)
            }
        }
    }

    func body(content: Content) -> some View {
        content
            .environment(localFolderState)
            .task(id: indexRoots) {
                await LinkedFolderIndexState.configureFromPersistence()
            }
            .watch(value: folders) { newValue in
                handleFoldersObservation(folders: newValue)
            }
            .watch(value: scenePhase) { newValue in
                guard newValue == .active else { return }
                handleFoldersObservation(folders: folders)
                Task {
                    await LinkedFolderIndexState.configureFromPersistence()
                    await LinkedFolderIndex.shared.reconcile()
                }
            }
            .onReceive(
                NotificationCenter.default.publisher(for: .localFolderResolvedLocationDidChange)
            ) { notification in
                handleResolvedLocationChange(notification)
            }
            .onAppear {
                startListeningToFileChanges()
            }
            .onDisappear {
                eventStreamTask?.cancel()
                eventStreamTask = nil
            }
    }

    @MainActor
    private func handleResolvedLocationChange(_ notification: Notification) {
        guard let folderID = notification.object as? NSManagedObjectID,
              let oldURL = notification.userInfo?[LocalFolderLocationChangeUserInfoKey.oldURL] as? URL,
              let newURL = notification.userInfo?[LocalFolderLocationChangeUserInfoKey.newURL] as? URL else {
            return
        }

        fileState.rebaseLinkedFolderSession(from: oldURL, to: newURL)

        guard registeredFolders.contains(folderID) else { return }
        let resolvedObject = try? viewContext.existingObject(with: folderID)
        let bookmarkData = (resolvedObject as? LocalFolder)?.bookmarkData
        Task {
            await FileSyncCoordinator.shared.removeFolder(at: oldURL)
            do {
                try await FileSyncCoordinator.shared.addFolder(
                    at: newURL,
                    options: .default,
                    securityScopeBookmarkData: bookmarkData
                )
                await MainActor.run {
                    folderURLs[folderID] = newURL
                }
                logger.info("Re-registered renamed linked folder: \(newURL.filePath)")
            } catch {
                logger.error("Failed to re-register renamed linked folder: \(error)")
                await MainActor.run {
                    registeredFolders.remove(folderID)
                    folderURLs.removeValue(forKey: folderID)
                    alertToast(error)
                }
            }
        }
    }
    
    private func handleFoldersObservation(folders newValue: FetchedResults<LocalFolder>) {
        // Get current folder IDs
        let currentFolderIDs = Set(newValue.map { $0.objectID })

        // Find folders to add (in newValue but not in registeredFolders)
        let folderIDsToAdd = currentFolderIDs
            .subtracting(registeredFolders)
            .subtracting(registeringFolders)

        // Find folders to remove (in registeredFolders but not in newValue)
        let folderIDsToRemove = registeredFolders.subtracting(currentFolderIDs)

        // Register new folders
        for folderID in folderIDsToAdd {
            guard let folder = try? viewContext.existingObject(with: folderID) as? LocalFolder else {
                continue
            }

            let bookmarkData = folder.bookmarkData
            registeringFolders.insert(folderID)
            Task {
                do {
                    try await folder.withSecurityScopedURL { scopedURL in
                        try await FileSyncCoordinator.shared.addFolder(
                            at: scopedURL,
                            options: .default,
                            securityScopeBookmarkData: bookmarkData
                        )
                        await MainActor.run {
                            folderURLs[folderID] = scopedURL
                            registeredFolders.insert(folderID)
                            registeringFolders.remove(folderID)
                        }
                        logger.info("Registered folder with FileSyncCoordinator: \(scopedURL.filePath)")
                    }
                } catch {
                    logger.error("Failed to access security-scoped URL: \(error)")
                    await MainActor.run {
                        registeringFolders.remove(folderID)
                        alertToast(error)
                    }
                }
            }
        }

        // Unregister removed folders
        for folderID in folderIDsToRemove {
            registeredFolders.remove(folderID)
            guard let url = folderURLs[folderID] else {
                logger.warning("Cannot unregister folder - URL not found: \(folderID)")
                continue
            }

            Task {
                await FileSyncCoordinator.shared.removeFolder(at: url)
                await MainActor.run {
                    _ = folderURLs.removeValue(forKey: folderID)
                }
                logger.info("Unregistered folder from FileSyncCoordinator: \(url.lastPathComponent)")
            }
        }
    }
    
    /// Listen to FileSyncCoordinator events and forward to LocalFolderState
    private func startListeningToFileChanges() {
        eventStreamTask = Task {
            for await event in await FileSyncCoordinator.shared.fileChangesStream {
                handleFileChangeEvent(event)
            }
        }
    }
    
    @MainActor
    private func handleFileChangeEvent(_ event: FSChangeEvent) {
        let path = switch event {
            case .created(let url): url.filePath
            case .modified(let url): url.filePath
            case .deleted(let url): url.filePath
            case .renamed(_, let newURL): newURL.filePath
            case .statusChanged(let url, _): url.filePath
        }
        
        guard LinkedFolderScanner.isDrawing(URL(fileURLWithPath: path)) else { return }
        // Download state changes update the status box, not the folder listing.
        let changedURLs: [URL] = switch event {
            case .created(let url), .deleted(let url): [url]
            case .renamed(let oldURL, let newURL): [oldURL, newURL]
            case .modified, .statusChanged: []
        }
        if !changedURLs.isEmpty {
            Task { await LinkedFolderIndex.shared.invalidate(changedURLs) }
        }
        
        switch event {
            case .created(let url):
                logger.debug("File created: \(url.lastPathComponent)")
                localFolderState.itemCreatedPublisher.send(path)
                
                // Refresh parent folder if it's a directory
                refreshParentFolderIfNeeded(for: url)
                
            case .modified(let url):
                logger.debug("File modified: \(url.lastPathComponent)")
                Task {
                    // The index's own FSEvents stream already sees this write.
                    // Use this event only for roots without that stream.
                    if !(await LinkedFolderIndex.shared.invalidate([url], preferFileSystemEvents: true)) {
                        localFolderState.itemUpdatedPublisher.send(path)
                    }
                }
                
            case .deleted(let url):
                logger.debug("File deleted: \(url.lastPathComponent)")
                discardActiveSessionIfNeeded(for: url)
                localFolderState.itemRemovedPublisher.send(path)
                
            case .renamed(let oldURL, let newURL):
                logger.debug("File renamed: \(oldURL.lastPathComponent) -> \(newURL.lastPathComponent)")
                localFolderState.itemRenamedPublisher.send(newURL.filePath)
                
                // Refresh parent folder
                refreshParentFolderIfNeeded(for: newURL)
                
            case .statusChanged(let url, let status):
                logger.debug("File status changed: \(url.lastPathComponent) - \(status)")
                
                // Forward to NotificationCenter for backward compatibility
                NotificationCenter.default.post(
                    name: .iCloudFileStatusDidChange,
                    object: url,
                    userInfo: ["status": status]
                )
                
                // Handle download events
                if case .downloading = status {
                    NotificationCenter.default.post(
                        name: .iCloudFileDidStartDownloading,
                        object: url
                    )
                } else if case .downloaded = status {
                    NotificationCenter.default.post(
                        name: .iCloudFileDidFinishDownloading,
                        object: url
                    )
                }
        }
    }

    @MainActor
    private func discardActiveSessionIfNeeded(for deletedURL: URL) {
        guard case .localFile(let activeURL) = fileState.currentActiveFile,
              activeURL.standardizedFileURL == deletedURL.standardizedFileURL else {
            return
        }
        fileState.discardAndCloseActiveFile()
        fileState.resetSelections()
    }
    
    @MainActor
    private func refreshParentFolderIfNeeded(for url: URL) {
        let parentURL = url.deletingLastPathComponent()
        // Browsers refresh only materialized, affected branches. No root traversal.
        NotificationCenter.default.post(name: .linkedFolderContentsDidChange, object: [parentURL])
    }
}
