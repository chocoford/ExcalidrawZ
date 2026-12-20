//
//  TemporaryFileMenu.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 8/7/25.
//

import SwiftUI
import SwiftyAlert
import CoreData
import Logging

import ChocofordUI

private let temporaryFileMenuLogger = Logger(label: "TemporaryFileMenu")

struct TemporaryFileContextMenuModifier: ViewModifier {
    var file: URL

    func body(content: Content) -> some View {
        content
            .contextMenu {
                TemporaryFileMenuItems(file: file)
                    .labelStyle(.titleAndIcon)
            }
    }
}

enum TemporaryFileActions {
    @MainActor
    static func close(_ files: Set<URL>, fileState: FileState) {
        Task { @MainActor in
            let filesToClose = fileState.temporaryFiles.filter { files.contains($0) }
            guard !filesToClose.isEmpty else { return }

            if case .temporaryFile(let current) = fileState.currentActiveFile, files.contains(current) {
                let next = fileState.temporaryFiles.first { !files.contains($0) }
                guard await fileState.requestActiveFileChange(next.map(FileState.ActiveFile.temporaryFile)) else {
                    return
                }
            }

            fileState.temporaryFiles.removeAll { files.contains($0) }
            deleteAIConversations(for: filesToClose)
            if fileState.temporaryFiles.isEmpty, fileState.currentActiveGroup == .temporary {
                fileState.currentActiveGroup = nil
            }
        }
    }

    private static func deleteAIConversations(for temporaryFiles: [URL]) {
        Task.detached {
            for file in temporaryFiles {
                let scope = AIConversationFileScope(
                    kind: .temporaryFile,
                    id: file.absoluteString
                )
                do {
                    try await PersistenceController.shared.aiConversationRepository
                        .deleteConversations(forFileScope: scope)
                    await AIChatPreferences.shared.deleteFileAccessOverride(for: scope)
                } catch {
                    temporaryFileMenuLogger.warning(
                        "Failed to delete AI conversations for temporary file \(file): \(error)"
                    )
                }
            }
        }
    }
}


struct TemporaryFileMenuItems: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) private var alertToast
    
    @Environment(FileState.self) private var fileState
    @Environment(LocalFolderState.self) private var localFolderState
    @AppStorage(AppPreference.showMyFilesInSidebarKey) private var showsMyFiles = true
    
    var file: URL?
    
    @FetchRequest(
        sortDescriptors: [SortDescriptor(\.createdAt, order: .forward)],
        predicate: NSPredicate(format: "parent = nil"),
        animation: .default
    )
    var topLevelGroups: FetchedResults<Group>
    
    
    @FetchRequest(
        sortDescriptors: [SortDescriptor(\.filePath, order: .forward)],
        predicate: NSPredicate(format: "parent = nil"),
        animation: .default
    )
    private var topLevelLocalFolders: FetchedResults<LocalFolder>
    
    private var files: Set<URL> {
        if let file {
            if fileState.selectedTemporaryFiles.contains(file) {
                return fileState.selectedTemporaryFiles
            }
            return [file]
        }
        return fileState.selectedTemporaryFiles
    }
    
    private var isSingleFile: Bool {
        !files.isEmpty && files.count == 1
    }

    private var firstFile: URL? {
        files.first
    }
    
    var body: some View {
        // Open - only for single file
        Button {
            if let file = firstFile {
                fileState.setActiveFile(.temporaryFile(file))
            }
        } label: {
            Label(
                .localizable(.generalButtonOpen),
                systemSymbol: .arrowUpRightSquare
            )
        }
        .disabled(!isSingleFile || fileState.showsActiveFileSaveProgress)
        
        if showsMyFiles {
            Menu {
                let groups: [Group] = topLevelGroups
                    .filter{ $0.groupType != .trash }
                    .sorted { a, b in
                        a.groupType == .default && b.groupType != .default ||
                        a.groupType == b.groupType && b.groupType == .normal && a.createdAt ?? .distantPast < b.createdAt ?? .distantPast
                    }
                ForEach(groups) { group in
                    MoveToGroupMenu(
                        destination: group,
                        sourceGroup: nil,
                        childrenSortKey: \Group.name,
                        allowSubgroups: true
                    ) { targetGroupID in
                        moveFile(to: targetGroupID)
                    }
                }
            } label: {
                Label {
                    if files.count > 1 {
                        Text(
                            localizable: .sidebarTemporaryGroupRowContextMenuSaveFilesTo(
                                files.count
                            )
                        )
                    } else {
                        Text(localizable: .sidebarTemporaryGroupRowContextMenuSaveTo)
                    }
                } icon: {
                    Image(systemSymbol: .trayAndArrowDown)
                }
            }
        }
        
        Menu {
            ForEach(topLevelLocalFolders) { folder in
                MoveToGroupMenu(
                    destination: folder,
                    sourceGroup: nil,
                    childrenSortKey: \LocalFolder.filePath,
                    allowSubgroups: true
                ) { targetFolderID in
                     moveLocalFile(to: targetFolderID)
                }
            }
        } label: {
            Label(
                .localizable(
                    files.count > 1
                    ? .generalMoveFilesTo(files.count)
                    : .generalMoveTo
                ),
                systemSymbol: .trayAndArrowUp
            )
        }
        
        Divider()
        
        Button {
            TemporaryFileActions.close(files, fileState: fileState)
        } label: {
            Label {
                if #available(macOS 13.0, iOS 16.0, *), files.count > 1 {
                    Text(localizable: .sidebarTemporaryFileRowContextMenuCloseFiles(
                        files.count
                    ))
                } else {
                    Text(localizable: .sidebarTemporaryFileRowContextMenuCloseFile)
                }
            } icon: {
                Image(systemSymbol: .xmarkCircle)
            }
        }
    }
    
    private func moveFile(to groupID: NSManagedObjectID) {
        let currentFileURL: URL? = if case .temporaryFile(let file) = fileState.currentActiveFile {
            file
        } else {
            nil
        }
        let context = PersistenceController.shared.container.newBackgroundContext()
        let filesToMove = Array(files)
        let didMoveCurrent = currentFileURL.map { filesToMove.contains($0) } ?? false
        guard !filesToMove.isEmpty else { return }
        
        Task.detached {
            do {
                var currentTemporaryFileID :NSManagedObjectID? = nil
                for file in filesToMove {
                    guard let newFileID = try await fileState.createLibraryFileFromTemporaryFile(
                        file,
                        groupObjectID: groupID
                    ) else { return }
                    let result: (id: NSManagedObjectID?, scopeID: String?) = try await context.perform {
                        guard case let group as Group = context.object(with: groupID) else {
                            return (nil, nil)
                        }
                        var currentTemporaryFileID :NSManagedObjectID? = nil
                        guard let newFile = context.object(with: newFileID) as? File else {
                            return (nil, nil)
                        }
                        newFile.group = group
                        context.insert(newFile)
                        if file == currentFileURL {
                            currentTemporaryFileID = newFile.objectID
                        }
                        try context.save()
                        let scopeID = newFile.id?.uuidString
                            ?? newFile.objectID.uriRepresentation().absoluteString
                        return (currentTemporaryFileID, scopeID)
                    }
                    
                    if let id = result.id {
                        currentTemporaryFileID = id
                    }
                    if let scopeID = result.scopeID {
                        do {
                            let oldScope = AIConversationFileScope(kind: .temporaryFile, id: file.absoluteString)
                            let newScope = AIConversationFileScope(kind: .libraryFile, id: scopeID)
                            try await PersistenceController.shared.aiConversationRepository.rebindConversations(
                                from: oldScope,
                                to: newScope
                            )
                            await AIChatPreferences.shared.rebindFileAccessOverride(
                                from: oldScope,
                                to: newScope
                            )
                        } catch {
                            temporaryFileMenuLogger.warning("Failed to rebind AI conversations for saved temporary file: \(error)")
                        }
                    }
                }
                
                
                await MainActor.run { [currentTemporaryFileID, didMoveCurrent] in
                    fileState.expandToGroup(groupID)
                    fileState.temporaryFiles.removeAll(where: {filesToMove.contains($0)})
                    
                    guard fileState.currentActiveGroup == .temporary else { return }
                    
                    // in temporary group, but no destination group.
                    guard case let group as Group = viewContext.object(with: groupID) else {
                        if fileState.temporaryFiles.isEmpty {
                            fileState.currentActiveGroup = nil
                            if didMoveCurrent {
                                fileState.setActiveFile(nil)
                            }
                        }
                        return
                    }
                    if fileState.temporaryFiles.isEmpty {
                        fileState.currentActiveGroup = .group(group)
                    }
                    if didMoveCurrent {
                        if let currentFileURL,
                           fileState.currentActiveFile == .temporaryFile(currentFileURL),
                           let currentTemporaryFileID,
                           case let file as File = viewContext.object(with: currentTemporaryFileID) {
                            fileState.setActiveFile(.file(file))
                        } else {
                            fileState.setActiveFile(nil)
                        }
                    }
                }
            } catch {
                await alertToast(error)
            }
        }
    }
    
    private func moveLocalFile(to targetFolderID: NSManagedObjectID) {
        let context = PersistenceController.shared.container.newBackgroundContext()
        let filesToMove = Array(files)
        let currentActiveFile: URL? = if case .temporaryFile(let file) = fileState.currentActiveFile {
            file
        } else {
            nil
        }
        let didMoveCurrent = currentActiveFile.map { filesToMove.contains($0) } ?? false
        guard !filesToMove.isEmpty else { return }
        Task.detached {
            do {
                guard await fileState.flushActiveTemporaryFileBeforeTransfer(filesToMove) else {
                    return
                }
                let mapping = try await LocalFileUtils.moveLocalFiles(
                    filesToMove,
                    to: targetFolderID,
                    context: context
                )
                await localFolderState.publishMovedItems(mapping)
                await MainActor.run {
                    fileState.expandToGroup(targetFolderID)
                    fileState.temporaryFiles.removeAll { mapping[$0] != nil }
                    
                    
                    guard fileState.currentActiveGroup == .temporary else { return }
                    
                    // in temporary group, but no destination folder.
                    guard let folder = viewContext.object(with: targetFolderID) as? LocalFolder else {
                        if fileState.temporaryFiles.isEmpty {
                            fileState.currentActiveGroup = nil
                            if didMoveCurrent {
                                fileState.setActiveFile(nil)
                            }
                        }
                        return
                    }
                    
                    if fileState.temporaryFiles.isEmpty {
                        fileState.currentActiveGroup = .localFolder(folder)
                    }

                    if didMoveCurrent,
                       let currentActiveFile,
                       case .temporaryFile(let localFile) = fileState.currentActiveFile,
                       localFile == currentActiveFile,
                       let newURL = mapping[localFile] {
                        fileState.setActiveFile(.localFile(newURL))
                    } else if didMoveCurrent, fileState.temporaryFiles.isEmpty {
                        fileState.setActiveFile(nil)
                    }
                }
                
            } catch {
                await alertToast(error)
            }
        }
    }
}
