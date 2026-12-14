//
//  FileCheckpointListView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/8/6.
//

import SwiftUI
import CoreData
import ChocofordUI
import ChocofordEssentials

/// Inspector content that lists checkpoints for the currently active file.
/// Picks the right `FileCheckpointListView` overload based on the file type.
struct FileHistoryInspectorContent: View {
#if os(iOS)
    @Environment(\.containerHorizontalSizeClass) private var containerHorizontalSizeClass
#else
    @Environment(AppPreference.self) var appPreference
#endif

    @Environment(FileState.self) var fileState
    @Environment(LayoutState.self) var layoutState

    @ViewBuilder
    private var contentView: some View {
        switch fileState.currentActiveFile {
            case .file(let file):
                FileCheckpointListView(file: file)
            case .localFile(let url):
                FileCheckpointListView(localFile: url)
            case .temporaryFile(let url):
                FileCheckpointListView(localFile: url)
            case .collaborationFile(let collaborationFile):
                FileCheckpointListView(file: collaborationFile)
            case .cloudStorageFile(let reference):
                FileCheckpointListView(cloudStorageFile: reference)
            default:
                EmptyView()
        }
    }

    var body: some View {
#if os(iOS)
        NavigationStack {
            contentView
                .navigationTitle(.localizable(.checkpoints))
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    if containerHorizontalSizeClass == .compact {
                        ToolbarItem(placement: .topBarTrailing) {
                            ToolbarDoneButton {
                                layoutState.isInspectorPresented = false
                            }
                        }
                    }
                }
        }
        .id(fileState.currentActiveFile?.id)
#else
        if appPreference.inspectorLayout == .sidebar {
            contentView
                .toolbar {
                    if layoutState.isInspectorPresented {
                        InspectorHeaderToolbar(
                            title: String(localizable: .checkpoints),
                            isInspectorPresented: layoutState.isInspectorPresented
                        )
                    }
                }
        } else {
            contentView
        }
#endif
    }
}

struct FileCheckpointListView<Checkpoint: FileCheckpointRepresentable>: View {
    @FetchRequest
    var fileCheckpoints: FetchedResults<Checkpoint>

    init(file: File) where Checkpoint == FileCheckpoint {
        self._fileCheckpoints = FetchRequest(
            sortDescriptors: [SortDescriptor(\.updatedAt, order: .reverse)],
            predicate: NSPredicate(format: "file == %@", file)
        )
    }

    init(file: CollaborationFile) where Checkpoint == FileCheckpoint {
        self._fileCheckpoints = FetchRequest(
            sortDescriptors: [SortDescriptor(\.updatedAt, order: .reverse)],
            predicate: NSPredicate(format: "collaborationFile == %@", file)
        )
    }

    init(localFile: URL) where Checkpoint == LocalFileCheckpoint {
        self._fileCheckpoints = FetchRequest(
            sortDescriptors: [SortDescriptor(\.updatedAt, order: .reverse)],
            predicate: NSPredicate(format: "url == %@", localFile as NSURL)
        )
    }

    init(cloudStorageFile reference: CloudStorageDocumentReference) where Checkpoint == LocalFileCheckpoint {
        self._fileCheckpoints = FetchRequest(
            sortDescriptors: [SortDescriptor(\.updatedAt, order: .reverse)],
            predicate: NSPredicate(
                format: "url == %@",
                reference.checkpointURL as NSURL
            )
        )
    }
    
    var body: some View {
        ScrollView {
            LazyVStack(spacing: 8) {
                ForEach(fileCheckpoints, id: \.objectID) { checkpoint in
                    FileCheckpointRowView(checkpoint: checkpoint)
                }
            }
            .inspectorContentPadding()
        }
    }
}
