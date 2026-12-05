//
//  GroupRowView+DragMove.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 8/9/25.
//

import SwiftUI
import SwiftyAlert
import UniformTypeIdentifiers
import CoreData

import ChocofordUI

extension UTType {
    static let excalidrawGroupRow = UTType("com.chocoford.excalidrawGroupRow")!
}

struct GroupRowDragDropModifier: ViewModifier {

    var group: Group
    
    func body(content: Content) -> some View {
        content
            .modifier(GroupRowDragModifier(group: group))
            .modifier(GroupRowDropModifier(
                group: group,
                allow: [
                    .excalidrawFileRow,
                    .excalidrawGroupRow,
                    .excalidrawLocalFolderRow,
                    .fileURL
                ],
                dropTarget: {.exact($0)}
            ))
    }

}

struct GroupRowDragModifier: ViewModifier {
    @Environment(ItemDragState.self) private var sidebarDragState

    var group: Group

    func body(content: Content) -> some View {
        if group.groupType == .normal {
            content
                .contentShape(Rectangle())
                .onDrag {
                    let url = group.objectID.uriRepresentation()
                    sidebarDragState.currentDragItem = .group(group.objectID)
                    return NSItemProvider(
                        item: url.dataRepresentation as NSData,
                        typeIdentifier: UTType.excalidrawGroupRow.identifier
                    )
                }
        } else {
            content
        }
    }
}

struct GroupRowDropModifier: ViewModifier {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) private var alertToast
    @Environment(FileState.self) private var fileState
    @Environment(ItemDragState.self) private var sidebarDragState

    var group: Group
    var allow: [UTType] = [
        .excalidrawFileRow,
        .excalidrawGroupRow,
        .excalidrawLocalFolderRow,
        .excalidrawlibFile,
        .fileURL
    ]
    var reorder: SidebarRowReorderAction? = nil
    var dropTarget: (ItemDragState.DragItem) -> ItemDragState.GroupDropTarget

    var ancestors: Set<Group> {
        var result = Set<Group>()
        var current: Group? = group
        while let parent = current?.parent {
            result.insert(parent)
            current = parent
        }
        return result
    }
    
    @State private var folderWillBeImported: NSManagedObjectID?
    @State private var localFileWillBeImported: URL?
    @State private var collaborationFileWillBeImported: NSManagedObjectID?
    
    @State private var importFolderSuccessCallback: ((Bool) -> Void)?
    @State private var importLocalFileSuccessCallback: ((Bool) -> Void)?
    @State private var importCollaborationFileSuccessCallback: ((Bool) -> Void)?
    
    @State private var rowHeight: CGFloat = 0

    private var groupItem: ItemDragState.DragItem { .group(group.objectID) }

    func body(content: Content) -> some View {
        let reorderTarget = sidebarDragState.currentRowReorderTarget
        let highlightedEdge = reorder != nil && reorderTarget?.item == groupItem ? reorderTarget?.edge : nil
        content
            .opacity(sidebarDragState.currentDragItem == groupItem ? 0.3 : 1)
            .onGeometryChange(for: CGFloat.self) { proxy in
                reorder == nil ? 0 : proxy.size.height
            } action: { height in
                rowHeight = height
            }
            .modifier(
                SidebarRowDropModifier(
                    allow: allow,
                    onTargeted: { isTargeted in
                        if !isTargeted || reorder == nil {
                            updateDropHighlight(isTargeted)
                        }
                    },
                    onDrop: { item, location in
                        if let reorder, let source = reorder.source(for: item),
                           let edge = reorderEdge(at: location.y) {
                            reorder.move(source, edge)
                            return
                        }
                        Task {
                            let success: Bool = await {
                                switch item {
                                    case .group(let groupID):
                                        return await self.handleDropGroup(id: groupID, context: viewContext)
                                    case .file(let fileID):
                                        return await self.handleDropFile(id: fileID, context: viewContext)
                                    case .localFolder(let folderID):
                                        return await self.handleImportFolder(id: folderID)
                                    case .localFile(let url):
                                        return await self.handleImportFile(url: url)
                                    case .collaborationFile(let roomID):
                                        return await self.handleDropCollaborationFile(id: roomID)
                                    case .temporaryFile(let url):
                                        return await self.handleDropTemporaryFile(url: url)
                                    case .cloudStorageLocation:
                                        return false
                                }
                            }()
                            
                            if success {
                                if case .file = item {
                                    fileState.expandToGroup(group.objectID)
                                } else if group.groupType != .trash {
                                    fileState.expandToGroup(group.objectID)
                                } else {
                                    return
                                }
                            }
                        }
                        
                    },
                    onDragUpdated: reorder == nil ? nil : updateDropLocation,
                    fileBatch: group.groupType == .trash ? nil : FileHomeBatchDrop(type: .excalidrawLibraryFileBatch) { urls in
                        await moveLibraryFileBatch(urls)
                    }
                )
            )
            .overlay(alignment: highlightedEdge == .bottom ? .bottom : .top) {
                if highlightedEdge != nil {
                    DropTargetPlaceholder()
                        .allowsHitTesting(false)
                }
            }
            .sheet(
                isPresented: Binding {
                    folderWillBeImported != nil
                } set: { val in
                    if !val {
                        folderWillBeImported = nil
                    }
                }
            ) {
                DropToGroupSheetView(
                    object: folderWillBeImported!,
                    title: .localizable(.dropLocalFolderToGroupConfirmationTitle),
                    message: .localizable(.dropLocalFolderToGroupConfirmationMessage),
                    deleteOldSourceLabel: .localizable(.dropLocalFolderToGroupConfirmationToggleAlsoDeleteSource)
                ) { folder, delete in
                    Task {
                        let success = await performImportFolder(id: folder, delete: delete, context: viewContext)
                        self.importFolderSuccessCallback?(success)
                    }
                } onCancel: {
                    self.importFolderSuccessCallback?(false)
                }
            }
            .sheet(
                isPresented: Binding {
                    localFileWillBeImported != nil
                } set: { val in
                    if !val {
                        localFileWillBeImported = nil
                    }
                }
            ) {
                DropToGroupSheetView(
                    object: localFileWillBeImported!,
                    title: .localizable(.dropLocalFileToGroupConfirmationTitle),
                    message: .localizable(.dropLocalFileToGroupConfirmationMessage),
                    deleteOldSourceLabel: .localizable(.dropLocalFileToGroupConfirmationToggleAlsoDeleteSource)
                ) { file, delete in
                    Task {
                        let success = await performImportFile(url: file, delete: delete, context: viewContext)
                        self.importLocalFileSuccessCallback?(success)
                    }
                } onCancel: {
                    self.importLocalFileSuccessCallback?(false)
                }
            }
    }

    private func reorderEdge(at y: CGFloat) -> VerticalEdge? {
        guard rowHeight > 0, y >= 0, y <= rowHeight else { return nil }
        let edgeHeight = min(3, rowHeight / 3)
        if y < edgeHeight { return .top }
        if y > rowHeight - edgeHeight { return .bottom }
        return nil
    }

    private func updateDropLocation(_ info: DropInfo) {
        guard let reorder else { return }
        let canReorder = info.hasItemsConforming(to: reorder.dropTypes)
            && (sidebarDragState.currentDragItem == nil || reorder.source(for: sidebarDragState.currentDragItem) != nil)
        updateDropHighlight(true, reorderEdge: canReorder ? reorderEdge(at: info.location.y) : nil)
    }

    private func updateDropHighlight(_ isTargeted: Bool, reorderEdge: VerticalEdge? = nil) {
        let target = dropTarget(groupItem)
        if isTargeted, reorderEdge == nil {
            sidebarDragState.currentDropGroupTarget = target
        } else if sidebarDragState.currentDropGroupTarget == target {
            sidebarDragState.currentDropGroupTarget = nil
        }

        if let reorderEdge {
            sidebarDragState.currentRowReorderTarget = .init(item: groupItem, edge: reorderEdge)
        } else if reorder != nil, sidebarDragState.currentRowReorderTarget?.item == groupItem {
            sidebarDragState.currentRowReorderTarget = nil
        }
    }

    @MainActor
    private func moveLibraryFileBatch(_ urls: [URL]) async {
        let container = PersistenceController.shared.container
        let context = container.newBackgroundContext()
        let groupID = group.objectID
        do {
            let moved = try await context.perform { () -> (objectIDs: Set<NSManagedObjectID>, fileIDs: [UUID]) in
                guard let target = try context.existingObject(with: groupID) as? Group,
                      target.groupType != .trash else { throw AppError.groupError(.notFound(nil)) }
                var seen: Set<NSManagedObjectID> = []
                var files: [File] = []
                for url in urls {
                    guard let id = container.persistentStoreCoordinator.managedObjectID(forURIRepresentation: url),
                          let file = try context.existingObject(with: id) as? File,
                          !file.inTrash else { throw AppError.fileError(.notFound) }
                    if seen.insert(id).inserted, file.group != target { files.append(file) }
                }
                guard !files.isEmpty else { return ([], []) }
                let existingFiles = target.files as? Set<File> ?? []
                let firstRank = (existingFiles.map(\.rank).max() ?? -1) + 1
                for (offset, file) in files.enumerated() {
                    file.group = target
                    file.rank = firstRank + Int64(offset)
                }
                try context.save()
                return (Set(files.map(\.objectID)), files.compactMap(\.id))
            }
            guard !moved.objectIDs.isEmpty else { return }
            fileState.selectedFiles = fileState.selectedFiles.filter { !moved.objectIDs.contains($0.objectID) }
            if let start = fileState.selectedStartFile, moved.objectIDs.contains(start.objectID) {
                fileState.selectedStartFile = fileState.selectedFiles.first
            }
            await PersistenceController.shared.spotlightIndexingService.indexFiles(ids: moved.fileIDs)
            fileState.expandToGroup(groupID)
        } catch {
            alertToast(error)
        }
    }

    private func handleDropFile(id fileID: NSManagedObjectID, context: NSManagedObjectContext) async -> Bool {
        // add files to Group
        // or move files to trash
        do {
            let movedFileID: UUID? = try await viewContext.perform {
                guard let file = context.object(with: fileID) as? File else { return nil }
                
                if group.groupType == .trash && !file.inTrash ||
                    group.groupType != .trash && file.group == self.group { return nil }
                
                let movedFileID = file.id
                if group.groupType == .trash {
                    file.inTrash = true
                } else {
                    group.addToFiles(file)
                    file.rank = Int64((group.files?.count ?? 1) - 1)
                }
                
                try context.save()
                return movedFileID
            }
            if let movedFileID {
                if group.groupType == .trash {
                    await PersistenceController.shared.spotlightIndexingService.deleteFile(id: movedFileID)
                } else {
                    await PersistenceController.shared.spotlightIndexingService.indexFile(id: movedFileID)
                }
            }
            return true
        } catch {
            alertToast(error)
        }
        return false
    }
    
    private func handleDropGroup(id groupID: NSManagedObjectID, context: NSManagedObjectContext) async -> Bool {
        if group.groupType == .trash { return false }
        if groupID == group.objectID { return false }
        if ancestors.contains(where: {$0.objectID == groupID}) { return false }
        do {
            return try await context.perform {
                guard let group = context.object(with: groupID) as? Group else { return false }
                
                if group == self.group { return false }
                
                self.group.addToChildren(group)
                
                group.rank = Int64((self.group.children?.count ?? 1) - 1)
                
                try context.save()
                
                return true
            }
        } catch {
            alertToast(error)
        }
        return false
    }
    
    private func handleImportFolder(id folderID: NSManagedObjectID) async -> Bool {
        if group.groupType == .trash { return false }
        folderWillBeImported = folderID
        
        return await withCheckedContinuation { continuation in
            self.importFolderSuccessCallback = {
                continuation.resume(returning: $0)
                DispatchQueue.main.async {
                    self.importFolderSuccessCallback = nil
                }
            }
        }
    }
    
    private func performImportFolder(
        id folderID: NSManagedObjectID,
        delete: Bool,
        context: NSManagedObjectContext
    ) async -> Bool {
        do {
            let parentGroupID = self.group.objectID

            // Import folder using repository
            let groupID = try await PersistenceController.shared.localFolderRepository.importToGroup(
                localFolderObjectID: folderID,
                delete: delete,
                parentGroupObjectID: nil
            )

            // Update parent relationship in context
            try await context.perform {
                guard let group = context.object(with: groupID) as? Group,
                      let parentGroup = context.object(with: parentGroupID) as? Group else {
                    return
                }

                group.parent = parentGroup

                withAnimation(.smooth) {
                    // Group already inserted by importToGroup
                }

                try context.save()
            }

            return true
        } catch {
            alertToast(error)
        }
        return false
    }
    
    private func handleImportFile(url: URL) async -> Bool {
        if group.groupType == .trash { return false }
        localFileWillBeImported = url
        
        return await withCheckedContinuation { continuation in
            self.importLocalFileSuccessCallback = {
                continuation.resume(returning: $0)
                DispatchQueue.main.async {
                    self.importLocalFileSuccessCallback = nil
                }
            }
        }
    }
    
    private func performImportFile(url: URL, delete: Bool, context: NSManagedObjectContext) async -> Bool {
        // import file to this group
        do {
            _ = try await PersistenceController.shared.fileRepository.createFileFromURL(
                url,
                groupObjectID: self.group.objectID
            )

            if delete {
                try FileManager.default.trashItem(at: url, resultingItemURL: nil)
            }
            return true
        } catch {
            alertToast(error)
        }
        return false
    }
    
    private func handleDropCollaborationFile(id roomID: NSManagedObjectID) async -> Bool {
        if group.groupType == .trash { return false }
        collaborationFileWillBeImported = roomID
        return await withCheckedContinuation { continuation in
            self.importCollaborationFileSuccessCallback = {
                continuation.resume(returning: $0)
                DispatchQueue.main.async {
                    self.importCollaborationFileSuccessCallback = nil
                }
            }
        }
    }
    
    private func performImportCollaborationFile(
        id roomID: NSManagedObjectID,
        delete: Bool,
        context: NSManagedObjectContext
    ) async -> Bool {
        // import file to this group
        let groupID = self.group.objectID

        do {
            let result = try await PersistenceController.shared.collaborationFileRepository.archiveToGroup(
                collaborationFileObjectID: roomID,
                targetGroupObjectID: groupID,
                delete: delete
            )

            if case .file(_, let fileID) = result {
                await MainActor.run {
                    if fileState.currentActiveFile?.id == roomID.description {
                        fileState.currentActiveGroup = .group(self.group)
                        if let file = viewContext.object(with: fileID) as? File {
                            fileState.setActiveFile(.file(file))
                        } else {
                            fileState.setActiveFile(nil)
                        }
                    }
                }
                return true
            }
            return false
        } catch {
            return false
        }
    }
    
    private func handleDropTemporaryFile(url: URL) async -> Bool {
        let groupID = group.objectID
        
        do {
            guard let fileID = try await fileState.createLibraryFileFromTemporaryFile(
                url,
                groupObjectID: groupID
            ) else { return false }
            
            await MainActor.run {
                guard case let group as Group = viewContext.object(with: groupID) else { return }
                if let file = viewContext.object(with: fileID) as? File ?? group.files?.allObjects.first as? File {
                    if fileState.currentActiveGroup == .temporary && fileState.temporaryFiles == [url] ||
                        fileState.currentActiveFile == .temporaryFile(url) {
                        fileState.setActiveFile(.file(file))
                    }
                } else {
                    fileState.currentActiveGroup = .group(group)
                    fileState.setActiveFile(nil)
                }
                fileState.temporaryFiles.removeAll(where: {$0 == url})
                fileState.expandToGroup(group.objectID)
            }
            return true
        } catch {
            alertToast(error)
        }
        return false
    }
}


struct DropToGroupSheetView<T: Sendable>: View {
    @AppStorage("AlsoDeleteOldFileOnImport") private var alsoDeleteOldFileOnImport = false
    
    @Environment(\.dismiss) private var dismiss
    @Environment(\.isPresented) private var isPresented
    
    var object: T
    var title: LocalizedStringKey
    var message: LocalizedStringKey
    var deleteOldSourceLabel: LocalizedStringKey
    var onConfirm: (_ object: T, _ delete: Bool) -> Void
    var onCancel: () -> Void
    
    init(
        object: T,
        title: LocalizedStringKey,
        message: LocalizedStringKey,
        deleteOldSourceLabel: LocalizedStringKey,
        onConfirm: @escaping (_ object: T, _ delete: Bool) -> Void,
        onCancel: @escaping () -> Void = {}
    ) {
        self.object = object
        self.title = title
        self.message = message
        self.deleteOldSourceLabel = deleteOldSourceLabel
        self.onConfirm = onConfirm
        self.onCancel = onCancel
    }
    
    var body: some View {
        VStack(spacing: 16) {
            Text(title)
                .font(.title2.bold())
            
            Text(message)
                .multilineTextAlignment(.center)
            
            Toggle(deleteOldSourceLabel, isOn: $alsoDeleteOldFileOnImport)

            HStack(spacing: 10) {
                if #available(iOS 26.0, macOS 26.0, *) {
                    Button {
                        dismiss()
                    } label: {
                        Text(.localizable(.generalButtonCancel))
                            .frame(maxWidth: .infinity)
                    }
                    .buttonBorderShape(.capsule)

                    Button {
                        onConfirm(object, alsoDeleteOldFileOnImport)
                        dismiss()
                    } label: {
                        Text(.localizable(.generalButtonConfirm))
                            .frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.glassProminent)
                    .buttonBorderShape(.capsule)
                } else {
                    Button {
                        dismiss()
                    } label: {
                        Text(.localizable(.generalButtonCancel))
                            .frame(maxWidth: .infinity)
                    }
                    
                    Button {
                        onConfirm(object, alsoDeleteOldFileOnImport)
                        dismiss()
                    } label: {
                        Text(.localizable(.generalButtonConfirm))
                            .frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.borderedProminent)
                }
            }
            .controlSize(.large)
        }
        .padding(20)
        .frame(width: 360)
    }
}
