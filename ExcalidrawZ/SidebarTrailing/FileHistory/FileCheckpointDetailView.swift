//
//  FileCheckpointDetailView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/11/15.
//

import SwiftUI
import CoreData
import SwiftyAlert

struct FileCheckpointDetailView<Checkpoint: FileCheckpointRepresentable>: View {
    @Environment(\.alertToast) private var alertToast
    @Environment(\.colorScheme) var colorScheme
    @Environment(\.managedObjectContext) var viewContext
    @Environment(\.dismiss) private var dismiss

    @Environment(FileState.self) var fileState

    var checkpoint: Checkpoint

    @State private var decodedPreview: (file: ExcalidrawFile, elementCount: Int)?
    @State private var fileSize: Int?
    @State private var isRecoverAlertPresented = false

    init(checkpoint: Checkpoint) {
        self.checkpoint = checkpoint
    }

    var body: some View {
        content
        .task {
            await loadPreview()
        }
        .alert(
            String(localizable: .deletedFileRecoverAlertTitle),
            isPresented: $isRecoverAlertPresented
        ) {
            Button(role: .cancel) {
                isRecoverAlertPresented.toggle()
            } label: {
                Text(.localizable(.deletedFileRecoverAlertButtonCancel))
            }

            Button(role: {
                if #available(iOS 26.0, macOS 26.0, *) {
                    return .confirm
                } else {
                    return .none
                }
            }()) {
                recoverActiveTrashedFile()
            } label: {
                Text(.localizable(.deletedFileRecoverAlertButtonRecover))
            }
        } message: {
            Text(.localizable(.deletedFileRecoverAlertMessage))
        }
    }

    @ViewBuilder
    private var content: some View {
#if os(iOS)
        List {
            Section {
                checkpointInfoRows
            } header: {
                checkpointPreview
                    .aspectRatio(4.0 / 3.0, contentMode: .fit)
                    .frame(maxWidth: 400)
                    .clipShape(RoundedRectangle(cornerRadius: 8))
                    .frame(maxWidth: .infinity)
                    .padding(.bottom, 4)
            }

            Section {
                restoreButton
                Button(.localizable(.checkpointButtonDelete), role: .destructive, action: deleteCheckpoint)
            }
        }
        .listStyle(.insetGrouped)
        .navigationTitle(checkpoint.checkpointDisplayTitle)
        .navigationBarTitleDisplayMode(.inline)
#else
        VStack(spacing: 0) {
            checkpointPreview
                .frame(width: 400, height: 300)
                .clipShape(RoundedRectangle(cornerRadius: 8))

            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(checkpoint.checkpointDisplayTitle)
                        .font(.title2.bold())
                        .lineLimit(2)
                        .multilineTextAlignment(.leading)
                    Text(checkpoint.updatedAt?.formatted() ?? "")
                        .font(.footnote)
                }

                Spacer()

                if #available(macOS 26.0, *) {
                    HStack {
                        popoverDeleteButton
                            .buttonBorderShape(.circle)
                            .buttonStyle(.glass)
                        restoreButton
                            .buttonBorderShape(.capsule)
                            .buttonStyle(.glassProminent)
                    }
                    .controlSize(.extraLarge)
                } else {
                    HStack {
                        popoverDeleteButton
                        restoreButton
                            .buttonStyle(.borderedProminent)
                    }
                    .controlSize(.large)
                }
            }
            .padding(20)
        }
#endif
    }

#if os(iOS)
    @ViewBuilder
    private var checkpointInfoRows: some View {
        LabeledContent(.localizable(.generalName)) {
            Text(checkpoint.filename ?? checkpoint.checkpointDisplayTitle)
                .lineLimit(2)
                .truncationMode(.middle)
        }
        LabeledContent(.localizable(.sortFileKeyUpdatedAt)) {
            Text(checkpoint.updatedAt?.formatted(date: .abbreviated, time: .shortened) ?? "—")
        }
        LabeledContent(.localizable(.mediasInfoLabelFileSize)) {
            Text(fileSize?.formatted(.byteCount(style: .file)) ?? "—")
        }
        LabeledContent(.localizable(.checkpointInfoElements)) {
            Text(decodedPreview?.elementCount.formatted() ?? "—")
        }
    }
#endif

    private var checkpointPreview: some View {
        ZStack {
            if let decodedPreview, decodedPreview.elementCount > 0 {
                ExcalidrawRenderer(file: decodedPreview.file)
            } else {
                colorScheme == .light ? Color.white : Color.black
            }
        }
    }

    private func loadPreview() async {
        let data: Data?
        if let fileCheckpoint = checkpoint as? FileCheckpoint {
            data = try? await fileCheckpoint.loadContent()
        } else {
            data = checkpoint.content
        }
        guard let data, !Task.isCancelled else { return }

        let preview = try? await FileCheckpointContentDecoder.shared.decodePreview(data, id: checkpoint.fileID)
        guard !Task.isCancelled else { return }
        fileSize = data.count
        decodedPreview = preview
    }

#if os(macOS)
    private var popoverDeleteButton: some View {
        Button(action: deleteCheckpoint) {
            Image(systemSymbol: .trash)
                .foregroundStyle(.red)
        }
    }
#endif

    private var restoreButton: some View {
        Button(action: restoreCheckpoint) {
            Text(.localizable(.checkpointButtonRestore))
        }
    }

    private func deleteCheckpoint() {
        viewContext.delete(checkpoint)
        dismiss()
    }

    private func restoreCheckpoint() {
        guard !fileState.currentActiveFileIsInTrash else {
            isRecoverAlertPresented = true
            return
        }

        Task {
            do {
                // Step 1: Load checkpoint content (background)
                let content: Data
                if let fileCheckpoint = checkpoint as? FileCheckpoint {
                    content = try await fileCheckpoint.loadContent()
                } else {
                    guard let checkpointContent = checkpoint.content else { return }
                    content = checkpointContent
                }

                // Step 2: Restore the currently active canvas through the
                // same path used by AI-chat revert, so database and local
                // file reload semantics stay aligned.
                try await fileState.restoreActiveCanvas(
                    fromCheckpointContent: content,
                    filename: checkpoint.filename
                )
                await MainActor.run {
                    dismiss()
                }
            } catch {
                await MainActor.run {
                    alertToast(error)
                }
            }
        }
    }

    private func recoverActiveTrashedFile() {
        guard case .file(let currentFile) = fileState.currentActiveFile else { return }
        Task {
            do {
                try await fileState.recoverFile(
                    fileID: currentFile.objectID,
                    context: viewContext
                )
            } catch {
                await MainActor.run {
                    alertToast(error)
                }
            }
        }
    }
}

#if DEBUG
#Preview {
    FileCheckpointDetailView(checkpoint: FileCheckpoint.preview)
}
#endif
