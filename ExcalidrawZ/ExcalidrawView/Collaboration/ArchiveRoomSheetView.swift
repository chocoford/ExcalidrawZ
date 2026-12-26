//
//  ArchiveSheetView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/19/25.
//

import SwiftUI
import CoreData
import SwiftyAlert

struct ArchiveRoomModifier: ViewModifier {
    @Binding var collaborationFile: CollaborationFile?
    
    @Environment(FileState.self) private var parentFileState
    
     @State private var fileState = FileState()
    
    func body(content: Content) -> some View {
        content
            .sheet(item: $collaborationFile) { file in
                ArchiveRoomSheetView(file: file, parentFileState: parentFileState)
                    .padding()
                    .frame(width: 350, height: 500)
                    .environment(fileState)
            }
    }
}

struct ArchiveRoomSheetView: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.dismiss) private var dismiss
    @AppStorage(AppPreference.showMyFilesInSidebarKey) private var showsMyFiles = true
    @Environment(\.alertToast) private var alertToast
    
    @Environment(FileState.self) private var fileState
    
    var file: CollaborationFile
    @Bindable var parentFileState: FileState
    
    var body: some View {
        VStack {
            HStack {
                Text(.localizable(.collaborationFileArchiveSheetTitle))
                    .font(.title)
                Spacer()
            }
            ExcalidrawGroupBrowser()
                .background {
                    let roundedRectangle = RoundedRectangle(cornerRadius: 12)
                    
                    ZStack {
                        roundedRectangle.fill(.regularMaterial)
                        roundedRectangle.stroke(.separator)
                    }
                }
            HStack {
                Spacer()
                
                Button(role: .cancel) {
                    dismiss()
                } label: {
                    Text(.localizable(.generalButtonCancel))
                        .frame(width: 60)
                }
                
                Button {
                    archiveCollaborationFile()
                } label: {
                    Text(.localizable(.generalButtonSave))
                        .frame(width: 60)
                }
                .modernButtonStyle(style: .glassProminent)
                .disabled(fileState.currentActiveGroup == nil || (!showsMyFiles && fileState.linkedDrawingDestination == nil))
            }
            .modernButtonStyle(shape: .capsule)
        }
    }
    
    private func archiveCollaborationFile()  {
        guard let activeGroup = fileState.currentActiveGroup else { return }
        let fileID = file.objectID

        Task.detached {
            do {
                let result: CollaborationFileRepository.ArchiveTarget

                switch activeGroup {
                    case .group(let group):
                        guard AppPreference.showsMyFiles else { return }
                        let groupID = group.objectID
                        result = try await PersistenceController.shared.collaborationFileRepository.archiveToGroup(
                            collaborationFileObjectID: fileID,
                            targetGroupObjectID: groupID,
                            delete: false
                        )

                    case .localFolder(let localFolder):
                        let folderID = localFolder.objectID
                        result = try await PersistenceController.shared.collaborationFileRepository.archiveToLocalFolder(
                            collaborationFileObjectID: fileID,
                            targetLocalFolderObjectID: folderID,
                            delete: false
                        )

                    default:
                        return
                }

                await MainActor.run {
                    switch result {
                        case .file(_, let newFileID):
                            if let file = viewContext.object(with: newFileID) as? File {
                                parentFileState.setActiveFile(.file(file))
                            }

                        case .localFile(_, let url):
                            parentFileState.setActiveFile(.localFile(url))
                    }
                    dismiss()
                }
            } catch {
                await alertToast(error)
            }
        }
    }
}
