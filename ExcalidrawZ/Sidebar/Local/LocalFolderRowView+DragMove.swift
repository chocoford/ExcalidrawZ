//
//  LocalFolderRowView+DragMove.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 8/14/25.
//

import SwiftUI
import SwiftyAlert
import UniformTypeIdentifiers
import CoreData

extension UTType {
    static let excalidrawLocalFolderRow = UTType("com.chocoford.excalidrawLocalFolderRow")!
}


struct LocalFolderRowDragDropModifier: ViewModifier {
    var folder: LocalFolder
    
    init(folder: LocalFolder) {
        self.folder = folder
    }
    

    func body(content: Content) -> some View {
        content
            .modifier(LocalFolderDragModifier(folder: folder))
            .modifier(LocalFolderDropModifier(folder: folder) {.exact($0)})
    }
    
}

struct LocalFolderDragModifier: ViewModifier {
    @Environment(ItemDragState.self) private var sidebarDragState

    var folder: LocalFolder

    func body(content: Content) -> some View {
        content
            .opacity(sidebarDragState.currentDragItem == .localFolder(folder.objectID) ? 0.3 : 1)
            .contentShape(Rectangle())
            .onDrag {
                let data = folder.objectID.uriRepresentation().dataRepresentation
                sidebarDragState.currentDragItem = .localFolder(folder.objectID)
                let provider = NSItemProvider()
                provider.registerDataRepresentation(
                    forTypeIdentifier: UTType.excalidrawLocalFolderRow.identifier,
                    visibility: .ownProcess
                ) { completion in
                    completion(data, nil)
                    return nil
                }
                return provider
            }
    }
}


struct LocalFolderDropModifier: ViewModifier {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) private var alertToast
    
    @Environment(FileState.self) private var fileState
    @Environment(ItemDragState.self) private var sidebarDragState
    @Environment(LocalFolderState.self) private var localFolderState
    
    var folder: LocalFolder
    var allowsLocalFolder: (NSManagedObjectID) -> Bool = { _ in true }
    var dropTarget: (ItemDragState.DragItem) -> ItemDragState.GroupDropTarget
    
    @State private var groupIDWillBeDropped: NSManagedObjectID?
    @State private var fileIDWillBeDropped: NSManagedObjectID?
    @State private var collborationFileIDWillBeDropped: NSManagedObjectID?
    
    @State private var dropGroupCallback: ((Bool) -> Void)?
    @State private var dropFileCallback: ((Bool) -> Void)?
    @State private var dropCollborationFileCallback: ((Bool) -> Void)?
    
    var ancestors: Set<LocalFolder> {
        var result = Set<LocalFolder>()
        var current: LocalFolder? = folder
        while let parent = current?.parent {
            result.insert(parent)
            current = parent
        }
        return result
    }
    
    func body(content: Content) -> some View {
        let acceptsLocalFolder: Bool = if case .localFolder(let folderID) = sidebarDragState.currentDragItem {
            allowsLocalFolder(folderID)
        } else {
            true
        }
        return content
            .modifier(
                SidebarRowDropModifier(
                    allow: [.excalidrawFileRow, .excalidrawGroupRow, .fileURL]
                        + (acceptsLocalFolder ? [.excalidrawLocalFolderRow] : []),
                    onTargeted: { val in
                        sidebarDragState.currentDropGroupTarget = val
                        ? dropTarget(.localFolder(folder.objectID))
                        : nil
                    },
                    onDrop: { item, _ in
                        Task {
                            let success: Bool = await {
                                switch item {
                                    case .group(let groupID):
                                        return await handleDropGroup(id: groupID)
                                    case .file(let fileID):
                                        return await handleDropFile(id: fileID)
                                    case .localFolder(let folderID):
                                        guard allowsLocalFolder(folderID) else { return false }
                                        return await handleDropLocalFolder(id: folderID, context: viewContext)
                                    case .localFile(let url):
                                        return await handleDropLocalFile(url: url, context: viewContext)
                                    case .collaborationFile(let roomID):
                                        return await handleDropCollaborationFile(id: roomID)
                                    case .temporaryFile(let url):
                                        return await handleDropTemporaryFile(url: url)
                                    case .cloudStorageLocation:
                                        return false
                                }
                            }()
                            
                            if success {
                                fileState.expandToGroup(folder.objectID)
                            }
                        }
                    },
                    fileBatch: FileHomeBatchDrop(type: .excalidrawLinkedFileBatch) { urls in
                        if await handleDropLocalFiles(urls: urls, context: viewContext) {
                            fileState.expandToGroup(folder.objectID)
                        }
                    }
                )
            )
            .sheet(
                isPresented: Binding {
                    groupIDWillBeDropped != nil
                } set: {
                    if !$0 {
                        self.groupIDWillBeDropped = nil
                    }
                }
            ) {
                DropToGroupSheetView(
                    object: groupIDWillBeDropped!,
                    title: .localizable(.dropGroupToLocalFolderConfirmationTitle),
                    message: .localizable(.dropGroupToLocalFolderConfirmationMessage),
                    deleteOldSourceLabel: .localizable(.dropGroupToLocalFolderConfirmationToggleAlsoDeleteSource)
                ) { groupID, delete in
                    Task {
                        let success = await performExportGroupToLocalFolder(id: groupID, delete: delete, context: viewContext)
                        self.dropGroupCallback?(success)
                    }
                } onCancel: {
                    self.dropGroupCallback?(false)
                }
            }
            .sheet(
                isPresented: Binding {
                    fileIDWillBeDropped != nil
                } set: {
                    if !$0 {
                        self.fileIDWillBeDropped = nil
                    }
                }
            ) {
                DropToGroupSheetView(
                    object: fileIDWillBeDropped!,
                    title: .localizable(.dropFileToLocalFolderConfirmationTitle),
                    message: .localizable(.dropFileToLocalFolderConfirmationMessage),
                    deleteOldSourceLabel: .localizable(.dropFileToLocalFolderConfirmationToggleAlsoDeleteSource)
                ) { fileID, delete in
                    Task {
                        let success = await performExportFileToLocalFolder(id: fileID, delete: delete, context: viewContext)
                        self.dropFileCallback?(success)
                    }
                } onCancel: {
                    self.dropGroupCallback?(false)
                }
            }
            .sheet(
                isPresented: Binding {
                    collborationFileIDWillBeDropped != nil
                } set: {
                    if !$0 {
                        self.collborationFileIDWillBeDropped = nil
                    }
                }
            ) {
                DropToGroupSheetView(
                    object: collborationFileIDWillBeDropped!,
                    title: "Import collaboration room",
                    message: "",
                    deleteOldSourceLabel: "Also delete the original collaboration room"
                ) { fileID, delete in
                    Task {
                        let success = await performImportCollaborationFile(
                            id: fileID,
                            delete: delete,
                            context: viewContext
                        )
                        self.dropCollborationFileCallback?(success)
                    }
                } onCancel: {
                    self.dropCollborationFileCallback?(false)
                }
            }
    }
    
    private func handleDropGroup(id groupID: NSManagedObjectID) async -> Bool {
        self.groupIDWillBeDropped = groupID
        
        return await withCheckedContinuation { continuation in
            self.dropGroupCallback = {
                continuation.resume(returning: $0)
                DispatchQueue.main.async {
                    self.dropGroupCallback = nil
                }
            }
        }
    }
    
    private func performExportGroupToLocalFolder(
        id groupID: NSManagedObjectID,
        delete: Bool,
        context: NSManagedObjectContext
    ) async -> Bool {
        guard let group = context.object(with: groupID) as? Group else {
            return false
        }
        
        do {
            try await folder.withSecurityScopedURL { scopedURL in
                let fileCoordinator = NSFileCoordinator()
                return await withCheckedContinuation { continuation in
                    fileCoordinator.coordinate(
                        writingItemAt: scopedURL,
                        options: .forReplacing,
                        error: nil
                    ) { url in
                        Task {
                            do {
                                try await PersistenceController.shared.groupRepository.exportToDisk(
                                    groupObjectID: group.objectID,
                                    folder: url
                                )
                                continuation.resume(returning: true)
                            } catch {
                                alertToast(error)
                                continuation.resume(returning: false)
                            }
                        }
                    }
                }
            }

            if delete {
                try await PersistenceController.shared.groupRepository.delete(
                    groupObjectID: group.objectID,
                    forcePermanently: true,
                    save: true
                )
            }
            
            return true
        } catch {
            alertToast(error)
        }
        return false
    }
    
    private func handleDropFile(id fileID: NSManagedObjectID) async -> Bool {
        self.fileIDWillBeDropped = fileID
        
        return await withCheckedContinuation { continuation in
            self.dropFileCallback = {
                continuation.resume(returning: $0)
                DispatchQueue.main.async {
                    self.dropFileCallback = nil
                }
            }
        }
    }
    
    private func performExportFileToLocalFolder(
        id fileID: NSManagedObjectID,
        delete: Bool,
        context: NSManagedObjectContext
    ) async -> Bool {
        guard let file = context.object(with: fileID) as? File else {
            return false
        }
        
        do {
            try await folder.withSecurityScopedURL { (scopedURL: URL) async -> Void in
                let fileCoordinator = NSFileCoordinator()
                return await withCheckedContinuation { continuation in
                    fileCoordinator.coordinate(
                        writingItemAt: scopedURL,
                        options: .forReplacing,
                        error: nil
                    ) { url in
                        Task {
                            do {
                                try await PersistenceController.shared.fileRepository.exportToDisk(
                                    fileObjectID: file.objectID,
                                    folder: url
                                )
                                continuation.resume()
                            } catch {
                                alertToast(error)
                                continuation.resume()
                            }
                        }
                    }
                }
            }

            if delete {
                try await PersistenceController.shared.fileRepository.delete(
                    fileObjectID: file.objectID,
                    forcePermanently: true,
                    save: true
                )
            }
            
            return true
        } catch {
            alertToast(error)
        }
        
        return false
    }
    
    private func handleDropLocalFolder(
        id folderID: NSManagedObjectID,
        context: NSManagedObjectContext
    ) async -> Bool {
        if folderID == folder.objectID { return false }
        
        // move folder to this folder
        do {
            try await localFolderState.moveLocalFolder(
                folderID,
                to: folder.objectID,
                forceRefreshFiles: true,
                context: context
            )
            
            return true
        } catch {
            alertToast(error)
        }
        
        return false
    }
    
    private func handleDropLocalFile(url: URL, context: NSManagedObjectContext) async -> Bool {
        await handleDropLocalFiles(urls: [url], context: context)
    }

    @MainActor
    private func handleDropLocalFiles(urls: [URL], context: NSManagedObjectContext) async -> Bool {
        let folderID = folder.objectID
        let targetURL = folder.url?.standardizedFileURL
        var processed: Set<URL> = []
        var mapping: [URL: URL] = [:]
        var firstError: Error?
        // Each completed move must be published even if another file fails.
        for url in urls where url.isFileURL && url.deletingLastPathComponent().standardizedFileURL != targetURL {
            guard processed.insert(url.standardizedFileURL).inserted else { continue }
            do {
                let moved = try await LocalFileUtils.moveLocalFiles([url], to: folderID, context: context)
                mapping.merge(moved, uniquingKeysWith: { _, latest in latest })
            } catch {
                if firstError == nil { firstError = error }
            }
        }
        if case .localFile(let url) = fileState.currentActiveFile, let newURL = mapping[url] {
            fileState.currentActiveGroup = .localFolder(folder)
            fileState.setActiveFile(.localFile(newURL))
        }
        if !mapping.isEmpty {
            let movedURLs = Set(mapping.keys.map(\.standardizedFileURL))
            fileState.selectedLocalFiles = fileState.selectedLocalFiles.filter { !movedURLs.contains($0.standardizedFileURL) }
            if let start = fileState.selectedStartLocalFile, movedURLs.contains(start.standardizedFileURL) {
                fileState.selectedStartLocalFile = fileState.selectedLocalFiles.first
            }
            localFolderState.publishMovedItems(mapping)
        }
        if let firstError { alertToast(firstError) }
        return !mapping.isEmpty
    }
    
    private func handleDropCollaborationFile(id roomID: NSManagedObjectID) async -> Bool {
        self.collborationFileIDWillBeDropped = roomID
        
        return await withCheckedContinuation { continuation in
            self.dropCollborationFileCallback = {
                continuation.resume(returning: $0)
                DispatchQueue.main.async {
                    self.dropCollborationFileCallback = nil
                }
            }
        }
    }
    
    private func performImportCollaborationFile(
        id roomID: NSManagedObjectID,
        delete: Bool,
        context: NSManagedObjectContext
    ) async -> Bool {
        let folderID = folder.objectID

        do {
            let result = try await PersistenceController.shared.collaborationFileRepository.archiveToLocalFolder(
                collaborationFileObjectID: roomID,
                targetLocalFolderObjectID: folderID,
                delete: delete
            )

            if case .localFile = result {
                return true
            }
            return false
        } catch {
            alertToast(error)
            return false
        }
    }
    
    
    private func handleDropTemporaryFile(url: URL) async -> Bool {
        let folderID = folder.objectID
        let context = PersistenceController.shared.container.newBackgroundContext()
        do {
            guard await fileState.flushActiveTemporaryFileBeforeTransfer([url]) else {
                return false
            }
            let mapping = try await LocalFileUtils.moveLocalFiles(
                [url],
                to: folderID,
                context: context
            )
            guard let newURL = mapping[url] else { return false }
            localFolderState.publishMovedItems(mapping)

            await MainActor.run {
                if fileState.currentActiveFile == .temporaryFile(url) ||
                    fileState.currentActiveGroup == .temporary && fileState.temporaryFiles == [url] {
                    fileState.setActiveFile(.localFile(newURL))
                } else {
                    fileState.currentActiveGroup = .localFolder(folder)
                    fileState.setActiveFile(nil)
                }
                fileState.temporaryFiles.removeAll(where: {$0 == url})
            }
            return true
        } catch {
            await MainActor.run {
                alertToast(error)
            }
        }
        return false
    }
}
