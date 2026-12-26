//
//  LocalFilesListView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2/21/25.
//

import SwiftUI
import SwiftyAlert
import CoreData

import ChocofordUI

struct LocalFilesListView: View {
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.alertToast) private var alertToast
    @Environment(\.containerHorizontalSizeClass) private var horizontalSizeClass
    
    @Environment(FileState.self) private var fileState
    @Environment(LocalFolderState.self) private var localFolderState
    
    var folder: LocalFolder
    var sortField: ExcalidrawFileSortField
    
    init(
        folder: LocalFolder,
        sortField: ExcalidrawFileSortField
    ) {
        self.folder = folder
        self.sortField = sortField
    }
    
    var body: some View {
        ScrollView {
            LocalFilesListContentView(folder: folder, sortField: sortField)
                .padding(.horizontal, 8)
                .padding(.vertical, 12)
#if os(macOS)
                .background {
                    Color.clear
                        .contentShape(Rectangle())
                        .onTapGesture {
                            if NSEvent.modifierFlags.contains(.command) || NSEvent.modifierFlags.contains(.shift) {
                                return
                            }
                            fileState.resetSelections()
                        }
                }
#endif
        }
        .suppressSidebarHoverWhileScrolling()
    }
}

struct LocalFilesListContentView: View {
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.alertToast) private var alertToast
    @Environment(\.containerHorizontalSizeClass) private var horizontalSizeClass
    
    @Environment(FileState.self) private var fileState
    @Environment(LocalFolderState.self) private var localFolderState
    @Environment(ItemDragState.self) private var sidebarDragState
    
    var folder: LocalFolder
    var sortField: ExcalidrawFileSortField
    
    @State private var isBeingDropped: Bool = false
    
    var body: some View {
        LocalFilesProvider(folder: folder, sortField: sortField) { files, values in
            LazyVStack(alignment: .leading, spacing: 0) {
                ForEach(files, id: \.sidebarLocalFileScrollTarget) { file in
                    LocalFileRowView(
                        file: file,
                        modifiedDate: values[file]?.updatedAt ?? .distantPast,
                        files: files,
                        fileState: fileState
                    )
                    .id(SidebarActiveFileScrollTarget.localFile(file))
                }
            }
            .reportSidebarFileRevealContents(
                of: folder.sidebarGroupScrollTarget,
                fileAvailable: containsActiveFile(in: files)
            )
            .animation(.default, value: files)
            .modifier(LocalFolderDropModifier(folder: folder) {.below($0)})
        }
    }

    private func containsActiveFile(in files: [URL]) -> Bool {
        guard case .localFile(let url) = fileState.currentActiveFile else { return false }
        return files.contains(url)
    }
}
