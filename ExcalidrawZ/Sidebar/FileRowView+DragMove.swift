//
//  FileRow+DragMove.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/27/25.
//

import SwiftUI
import SwiftyAlert
import CoreData
import UniformTypeIdentifiers

protocol DragMovableFile: NSManagedObject {
    var rank: Int64 { get set }
    var updatedAt: Date? { get set }
    var createdAt: Date? { get set }
    var name: String? { get set }
    var group: Group? { get set }
}

extension File: DragMovableFile {}
extension CollaborationFile: DragMovableFile {
    var group: Group? {
        get { nil }
        set { }
    }
}

@available(macOS 13.0, *)
struct FileRowTransferable: Transferable {
    var objectID: NSManagedObjectID?
    
    static var transferRepresentation: some TransferRepresentation {
        ProxyRepresentation { item in
            item.objectID?.uriRepresentation() ?? URL(fileURLWithPath: "/dev/null")
        } importing: { uri in
            FileRowTransferable(
                objectID: PersistenceController.shared.container.persistentStoreCoordinator.managedObjectID(forURIRepresentation: uri)
            )
        }
    }
}

extension UTType {
    static let excalidrawFileRow = UTType("com.chocoford.excalidrawFileRow")!
}

struct FileRowDragModifier<DraggableFile: DragMovableFile>: ViewModifier {
    @Environment(ItemDragState.self) private var sidebarDragState
    
    var file: DraggableFile
    
    func body(content: Content) -> some View {
        content
#if os(macOS)
            .opacity({
                sidebarDragState.currentDragItem == .file(file.objectID) ||
                sidebarDragState.currentDragItem == .collaborationFile(file.objectID)
            }() ? 0.3 : 1)
#endif
            .contentShape(Rectangle())
            .onDrag {
                let url = file.objectID.uriRepresentation()
                if let file = file as? File {
                    sidebarDragState.currentDragItem = .file(file.objectID)
                } else if let file = file as? CollaborationFile {
                    sidebarDragState.currentDragItem = .collaborationFile(file.objectID)
                }
                return NSItemProvider(
                    item: url.dataRepresentation as NSData,
                    typeIdentifier: UTType.excalidrawFileRow.identifier
                )
            }
    }
}

struct FileRowDragDropModifier<DraggableFile: DragMovableFile>: ViewModifier {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) private var alertToast
    
    @Environment(FileState.self) private var fileState
    @Environment(ItemDragState.self) private var sidebarDragState
    
    var file: DraggableFile
    var files: FetchedResults<DraggableFile>
    
    init(
        file: File,
        sameGroupFiles files: FetchedResults<File>,
    ) where DraggableFile == File {
        self.file = file
        self.files = files
    }
        
    init(
        file: CollaborationFile,
        allCollaborationFiles files: FetchedResults<CollaborationFile>
    ) where DraggableFile == CollaborationFile {
        self.file = file
        self.files = files
    }
    
    
    @State private var localFileWillBeDropped: (URL, ItemDragState.FileRowDropTarget)? = nil
    @State private var collaborationFileWillBeDropped: (NSManagedObjectID, ItemDragState.FileRowDropTarget)? = nil

    func body(content: Content) -> some View {
        content
            .modifier(FileRowDragModifier(file: file))
            .overlay {
                let canDrop = if case .file = sidebarDragState.currentDragItem {
                    true
                } else if case .localFile = sidebarDragState.currentDragItem {
                    true
                } else if case .collaborationFile = sidebarDragState.currentDragItem {
                    true
                } else if case .temporaryFile = sidebarDragState.currentDragItem  {
                    true
                } else {
                    false
                }
                
                if canDrop {
                    VStack(spacing: 0) {
                        Color.clear
                            .contentShape(Rectangle())
                            .modifier(
                                SidebarRowDropModifier(
                                    allow: [.excalidrawFileRow, .fileURL],
                                    onTargeted: { val in
                                        if val {
                                            if let index = files.firstIndex(of: file) {
                                                if index > 0 {
                                                    sidebarDragState.currentDropFileRowTarget = .after(.file(files[index-1].objectID))
                                                } else if let group = file.group {
                                                    sidebarDragState.currentDropFileRowTarget = .startOfGroup(.group(group.objectID))
                                                }
                                            }
                                        } else {
                                            sidebarDragState.currentDropFileRowTarget = nil
                                        }
                                    },
                                    onDrop: { item, _ in
                                        if let index = files.firstIndex(of: file) {
                                            let dropTarget: ItemDragState.FileRowDropTarget = {
                                                if index > 0 {
                                                    return .after(.file(files[index-1].objectID))
                                                } else if let group = file.group {
                                                    return .startOfGroup(.group(group.objectID))
                                                } else {
                                                    return .after(.file(file.objectID))
                                                }
                                            }()
                                            switch item {
                                                case .file(let fileID):
                                                    self.sortFiles(
                                                        draggedItemID: fileID,
                                                        droppedTargt: dropTarget,
                                                        files: files.map{$0},
                                                        context: viewContext
                                                    )
                                                case .localFile(let url):
                                                    localFileWillBeDropped = (url, dropTarget)
                                                case .collaborationFile(let roomID):
                                                    collaborationFileWillBeDropped = (roomID, dropTarget)
                                                case .temporaryFile(let url):
                                                   handleDropTemporaryFile(payload: (url, dropTarget))
                                                default:
                                                    break
                                            }
                                        }

                                    }
                                )
                            )
                            .simultaneousGesture(TapGesture().onEnded {
                                sidebarDragState.currentDragItem = nil
                                sidebarDragState.currentDropFileRowTarget = nil
                                sidebarDragState.currentDropGroupTarget = nil
                            })
                        
                        Color.clear
                            .contentShape(Rectangle())
                            .modifier(
                                SidebarRowDropModifier(
                                    allow: [
                                        .excalidrawFileRow, .fileURL
                                    ],
                                    onTargeted: { isTargeted in
                                        if isTargeted {
                                            if let index = files.firstIndex(of: file) {
                                                sidebarDragState.currentDropFileRowTarget = .after(.file(files[index].objectID))
                                            }
                                        } else {
                                            sidebarDragState.currentDropFileRowTarget = nil
                                        }
                                    },
                                    onDrop: { item, _ in
                                        let dropTarget: ItemDragState.FileRowDropTarget = .after(.file(file.objectID))
                                        switch item {
                                            case .file(let fileID):
                                                self.sortFiles(
                                                    draggedItemID: fileID,
                                                    droppedTargt: dropTarget,
                                                    files: files.map{$0},
                                                    context: viewContext
                                                )
                                            case .localFile(let url):
                                                localFileWillBeDropped = (url, dropTarget)
                                            case .collaborationFile(let roomID):
                                                collaborationFileWillBeDropped = (roomID, dropTarget)
                                            case .temporaryFile(let url):
                                                handleDropTemporaryFile(payload: (url, dropTarget))
                                            default:
                                                break
                                        }
                                    }
                                )
                            )
                            .simultaneousGesture(TapGesture().onEnded {
                                sidebarDragState.currentDragItem = nil
                                sidebarDragState.currentDropFileRowTarget = nil
                                sidebarDragState.currentDropGroupTarget = nil
                            })
                    }
                }
            }
            .overlay(alignment: .bottom) {
                if sidebarDragState.currentDropFileRowTarget == .after(.file(file.objectID)) {
                    DropTargetPlaceholder()
                }
            }
            .sheet(
                isPresented: Binding {
                    collaborationFileWillBeDropped != nil
                } set: { val in
                    if !val {
                        collaborationFileWillBeDropped = nil
                    }
                }
            ) {
                DropToGroupSheetView(
                    object: collaborationFileWillBeDropped!,
                    title: "Import collaboration room",
                    message: "This will import the collaboration room to file stored in database, and it will be synced with iCloud.",
                    deleteOldSourceLabel: "Also delete the collaboration room after import?",
                ) { object, delete in
                    self.perfromDropCollaborationFile(payload: object, delete: delete)
                }
            }
            .sheet(isPresented: Binding {
                localFileWillBeDropped != nil
            } set: { val in
                if !val { localFileWillBeDropped = nil }
            }) {
                DropToGroupSheetView(
                    object: localFileWillBeDropped!,
                    title: "Import local file",
                    message: "This will import the local file to database, and it will be synced with iCloud.",
                    deleteOldSourceLabel: "Also delete the local file after import.",
                ) { object, delete in
                    self.performDropLocalFile(payload: object, delete: delete)
                }
            }
    }
    
    /// Drop to the position before the target file.
    private func sortFiles<DragFile: DragMovableFile>(
        draggedItemID draggedObjectID: NSManagedObjectID,
        droppedTargt target: ItemDragState.FileRowDropTarget,
        files allFiles: [DragFile],
        context: NSManagedObjectContext,
        completionHandler: (() -> Void)? = nil
    ) {
        // guard itemID != draggedObjectID else { return }
        Task { [context, allFiles] in
            do {
                let reindexFileID: UUID? = try await context.perform {
                guard let draggedFile = context.object(with: draggedObjectID) as? DragFile else {
                    return nil
                }
                switch target {
                    case .after(let item):
                        guard case .file(let itemID) = item,
                              let targetFile = context.object(with: itemID) as? DragFile else {
                            return nil
                        }
                        // update rank
                        guard let toIndex = allFiles.firstIndex(of: targetFile) else {
                            return nil
                        }
                        
                        
                        if let fromIndex = allFiles.firstIndex(of: draggedFile) {
                            // In Group Drag
                            if fromIndex == toIndex { return nil }
                            
                            withAnimation {
                                /// If  move up to a certain cell, it is always considered that you are moving to the cell above it.
                                /// And vice versa.
                                if fromIndex < toIndex { // Move down ⬇️
                                    for (i, file) in allFiles.enumerated() {
                                        if i < fromIndex {
                                            file.rank = Int64(i)
                                        } else if i <= toIndex {
                                            file.rank = Int64(i-1)
                                        } else {
                                            file.rank = Int64(i)
                                        }
                                    }
                                    draggedFile.rank = Int64(toIndex)
                                } else if toIndex < fromIndex  { // Move up ⬆️
                                    for (i, file) in allFiles.enumerated() {
                                        if i <= toIndex {
                                            file.rank = Int64(i)
                                        } else if i <= fromIndex {
                                            file.rank = Int64(i+1)
                                        } else {
                                            file.rank = Int64(i)
                                        }
                                    }
                                    draggedFile.rank = Int64(toIndex+1)
                                }
                            }
                        } else {
                            withAnimation {
                                // Not in Group Drag
                                for (i, file) in allFiles.enumerated() {
                                    if i <= toIndex {
                                        file.rank = Int64(i)
                                    } else if i > toIndex {
                                        file.rank = Int64(i+1)
                                    }
                                }
                                draggedFile.group = targetFile.group
                                draggedFile.rank = Int64(toIndex+1)
                                
                                if let group = targetFile.group {
                                    fileState.expandToGroup(group.objectID)
                                }
                            }
                        }
                        
                        
                    case .startOfGroup(let item):
                        guard case .group(let groupID) = item else { return nil }
                        if draggedFile.group?.objectID == groupID,
                           let fromIndex = allFiles.firstIndex(of: draggedFile),
                           fromIndex == 0 {
                            return nil
                        }
                        
                        withAnimation {
                            for (i, file) in allFiles.enumerated() {
                                if let fromIndex = allFiles.firstIndex(of: draggedFile),
                                   i > fromIndex {
                                    file.rank = Int64(i)
                                } else {
                                    file.rank = Int64(i+1)
                                }
                            }
                            draggedFile.rank = Int64(0)
                            
                            if let group = context.object(with: groupID) as? Group {
                                draggedFile.group = group
                                fileState.expandToGroup(group.objectID)
                            }
                            
                        }
                        
                }
                
                fileState.sortField = .rank

                try context.save()
                return (draggedFile as? File)?.id
            }
                if let reindexFileID {
                    await PersistenceController.shared.spotlightIndexingService.indexFile(id: reindexFileID)
                }

                await MainActor.run {
                    completionHandler?()
                }
            } catch {
                alertToast(error)
            }
        }
    }
    
    private func performDropLocalFile(payload: (URL, ItemDragState.FileRowDropTarget), delete: Bool) {
        let (url, dropTarget) = payload
        Task {
            do {
                guard let groupID = file.group?.objectID else {
                    throw AppError.groupError(.notFound(nil))
                }
                
                let newFileID = try await PersistenceController.shared.fileRepository.createFileFromURL(
                    url,
                    groupObjectID: groupID
                )

                await MainActor.run {
                    withAnimation {
                        self.sortFiles(
                            draggedItemID: newFileID,
                            droppedTargt: dropTarget,
                            files: files.map{$0},
                            context: viewContext
                        )
                    }

                    if delete {
                        try? FileManager.default.trashItem(at: url, resultingItemURL: nil)
                    }
                }
            } catch {
                await MainActor.run {
                    alertToast(error)
                }
            }
        }
    }
    
    private func perfromDropCollaborationFile(payload: (NSManagedObjectID, ItemDragState.FileRowDropTarget), delete: Bool) {
        let (roomID, dropTarget) = payload
        guard let group = file.group else {
            return
        }
        let groupID = group.objectID

        Task.detached {
            do {
                let result = try await PersistenceController.shared.collaborationFileRepository.archiveToGroup(
                    collaborationFileObjectID: roomID,
                    targetGroupObjectID: groupID,
                    delete: delete
                )

                if case .file(_, let fileID) = result {
                    await MainActor.run {
                        sortFiles(
                            draggedItemID: fileID,
                            droppedTargt: dropTarget,
                            files: files.map{$0},
                            context: viewContext
                        )
                    }
                }
            } catch {
                await alertToast(error)
            }
        }
    }
    
    private func handleDropTemporaryFile(payload: (URL, ItemDragState.FileRowDropTarget)) {
        let (url, dropTarget) = payload
        guard let group = file.group else { return }
        let groupID = group.objectID
        Task.detached {
            do {
                guard let fileID = try await fileState.createLibraryFileFromTemporaryFile(
                    url,
                    groupObjectID: groupID
                ) else { return }

                await MainActor.run {
                    withAnimation {
                        sortFiles(
                            draggedItemID: fileID,
                            droppedTargt: dropTarget,
                            files: files.map{$0},
                            context: viewContext
                        )
                    }

                    if let file = viewContext.object(with: fileID) as? File {
                        if fileState.currentActiveFile == .temporaryFile(url) {
                            fileState.setActiveFile(.file(file))
                        } else if fileState.currentActiveGroup == .temporary, fileState.temporaryFiles == [url] {
                            fileState.setActiveFile(.file(file))
                        }
                    }
                    fileState.temporaryFiles.removeAll { $0 == url }
                }

            } catch {
                await alertToast(error)
            }
        }
    }
}

fileprivate struct NotFoundError: Error {}

struct DropTargetPlaceholder: View {
    @Environment(\.diclosureGroupDepth) private var depth

    var body: some View {
        HStack(spacing: 0) {
            Circle()
                .stroke(Color.accentColor, lineWidth: 2)
                .frame(width: 5, height: 5)
            Rectangle()
                .fill(Color.accentColor)
                .frame(height: 2)
        }
        .frame(height: 5)
        .padding(.leading, 14 + CGFloat(depth+1) * 8)
    }
}
