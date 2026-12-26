//
//  SidebarRowDropModifier.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 8/18/25.
//

import SwiftUI
import CoreData
import UniformTypeIdentifiers

protocol SidebarRowDropable: DropDelegate { }
extension SidebarRowDropable {
    func handleDrop(info: DropInfo, onDrop: @escaping (ItemDragState.DragItem) -> Void) {
        // Start reading the payload while SwiftUI still grants access in performDrop.
        let folderType = UTType.excalidrawLocalFolderRow
        for provider in info.itemProviders(for: [folderType]) {
            provider.loadDataRepresentation(forTypeIdentifier: folderType.identifier) { data, _ in
                guard let data,
                      let url = URL(dataRepresentation: data, relativeTo: nil),
                      url.scheme == "x-coredata" else { return }
                DispatchQueue.main.async {
                    let coordinator = PersistenceController.shared.container.persistentStoreCoordinator
                    guard let folderID = coordinator.managedObjectID(forURIRepresentation: url),
                          folderID.entity.name == "LocalFolder" else { return }
                    onDrop(.localFolder(folderID))
                }
            }
        }

        let providers = info.itemProviders(for: [
            .excalidrawFileRow,
            .excalidrawGroupRow,
            .excalidrawlibFile,
            .fileURL
        ])
        Task {
            for provider in providers {
                // handle drop file
                if let data = try? await provider.loadItem(
                    forTypeIdentifier: UTType.excalidrawFileRow.identifier
                ) as? Data,
                   let url = URL(dataRepresentation: data, relativeTo: nil),
                   url.scheme == "x-coredata",
                   let draggedObjectID = PersistenceController.shared.container.persistentStoreCoordinator.managedObjectID(forURIRepresentation: url) {
                    let context = PersistenceController.shared.container.viewContext
                    if context.object(with: draggedObjectID) is File {
                        onDrop(.file(draggedObjectID))
                    } else if  context.object(with: draggedObjectID) is CollaborationFile {
                        onDrop(.collaborationFile(draggedObjectID))
                    }
                }
                
                // handle drop group
                if let data = try? await provider.loadItem(
                    forTypeIdentifier: UTType.excalidrawGroupRow.identifier
                ) as? Data,
                   let url = URL(dataRepresentation: data, relativeTo: nil),
                   url.scheme == "x-coredata",
                   let draggedObjectID = PersistenceController.shared.container.persistentStoreCoordinator.managedObjectID(forURIRepresentation: url) {
                    onDrop(.group(draggedObjectID))
                }
                
                handleDropExcalidrawLibrary(providers: [provider])
                
                // handle drop url
                if let data = try? await provider.loadItem(
                    forTypeIdentifier: UTType.fileURL.identifier
                ) as? Data,
                   let url = URL(dataRepresentation: data, relativeTo: nil),
                   url.isFileURL == true {
                    if url.isDirectory {
                        
                    } else if url.pathExtension == UTType.excalidrawFile.preferredFilenameExtension {
                        onDrop(.localFile(url))
                    } else if url.pathExtension == UTType.excalidrawlibFile.preferredFilenameExtension {
                        
                    }
                }
                
            }
        }
    }
}

struct SidebarRowDropDelegate: SidebarRowDropable {
    var onTargeted: (_ isTargeted: Bool) -> Void
    var onDrop: (ItemDragState.DragItem, CGPoint) -> Void
    var resolveLocalDrag: (() -> ItemDragState.DragItem?)? = nil
    var onDragUpdated: ((DropInfo) -> Void)? = nil
    var fileBatch: FileHomeBatchDrop? = nil

    func validateDrop(info: DropInfo) -> Bool {
        guard let resolveLocalDrag else { return true }
        return resolveLocalDrag() != nil
    }
    
    func dropEntered(info: DropInfo) {
        onTargeted(true)
        onDragUpdated?(info)
    }
    func dropExited(info: DropInfo) {
        onTargeted(false)
    }
    
    func dropUpdated(info: DropInfo) -> DropProposal? {
        onDragUpdated?(info)
        if let fileBatch, info.hasItemsConforming(to: [fileBatch.type]) {
            return DropProposal(operation: .move)
        }
        if info.hasItemsConforming(
            to: [
                .excalidrawFileRow,
                .excalidrawGroupRow,
                .excalidrawLocalFolderRow,
                .excalidrawLinkedStorageRoot,
            ]
        ) {
            return DropProposal(operation: .move)
        } else {
            return DropProposal(operation: .copy)
        }
    }
    
    func performDrop(info: DropInfo) -> Bool {
        let location = info.location
        if let fileBatch, let provider = info.itemProviders(for: [fileBatch.type]).first {
            onTargeted(false)
            fileBatch.load(from: provider)
            return true
        }
        if let resolveLocalDrag {
            let item = resolveLocalDrag()
            onTargeted(false)
            guard let item else { return false }
            onDrop(item, location)
            return true
        }
        handleDrop(info: info) { item in
            DispatchQueue.main.async {
                self.onDrop(item, location)
            }
        }
        
        onTargeted(false)
        return true
    }
    
}


struct SidebarRowDropModifier: ViewModifier {
    @Environment(ItemDragState.self) private var sidebarDragState
    
    var allow: [UTType]
    var onTargeted: (_ isTargeted: Bool) -> Void
    var onDrop: (ItemDragState.DragItem, CGPoint) -> Void
    var onDragUpdated: ((DropInfo) -> Void)? = nil
    var fileBatch: FileHomeBatchDrop? = nil
    
    @FetchRequest(sortDescriptors: [], predicate: NSPredicate(format: "parent == nil"))
    private var topLevelFolders: FetchedResults<LocalFolder>

    func body(content: Content) -> some View {
        let batch = fileBatch.map { batch in
            FileHomeBatchDrop(type: batch.type) { urls in
                sidebarDragState.reset()
                await batch.perform(urls)
            }
        }
        content
            .onDrop(
                of: allow + (batch.map { [$0.type] } ?? []),
                delegate: SidebarRowDropDelegate(
                    onTargeted: onTargeted,
                    onDrop: { item, location in
                        sidebarDragState.reset()
                        
                        switch item {
                            case .localFile(let url):
                                if topLevelFolders.contains(where: {
                                    if let folderURL = $0.url {
                                        return url.filePath.contains(folderURL.filePath)
                                    } else {
                                        return false
                                    }
                                }) {
                                    self.onDrop(.localFile(url), location)
                                } else {
                                    self.onDrop(.temporaryFile(url), location)
                                }
                            default:
                                self.onDrop(item, location)
                        }
                    },
                    onDragUpdated: onDragUpdated,
                    fileBatch: batch
                )
            )
    }
}
