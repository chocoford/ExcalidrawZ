//
//  LocalFileRowView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2/24/25.
//

import SwiftUI
import SwiftyAlert
import CoreData
import UniformTypeIdentifiers

import ChocofordUI

extension Notification.Name {
    static var fileMetadataDidModified = Notification.Name("FileMetadataDidModified")
    static var fileXattrDidModified = Notification.Name("FileXattrDidModified")
}

struct LocalFileRowView: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) private var alertToast
    
    var file: URL
    var updateFlag: Date?
    var files: [URL]
    var fileState: FileState
    
    init(file: URL, updateFlag: Date?, files: [URL], fileState: FileState) {
        self.file = file
        self.updateFlag = updateFlag
        self.files = files
        self.fileState = fileState
    }
    
    @State private var modifiedDate: Date = .distantPast
    
    
    @State private var isDeleteConfirmationDialogPresented = false
    
    @State private var isWaitingForOpeningFile = false
    @State private var selectionState = SidebarLocalFileRowSelectionState()

    var body: some View {
        FileRowButton(
            isSelected: selectionState.isSelected || isWaitingForOpeningFile,
            isMultiSelected: selectionState.isMultiSelected
        ) {
#if os(macOS)
            if NSEvent.modifierFlags.contains(.shift) {
                // 1. If this is the first shift-click, remember it and select that file.
                if fileState.selectedLocalFiles.isEmpty {
                    fileState.selectedLocalFiles.insert(file)
                } else {
                    guard let startFile = fileState.selectedStartLocalFile,
                          let startIdx = files.firstIndex(of: startFile),
                          let endIdx = files.firstIndex(of: file) else {
                        return
                    }
                    let range = startIdx <= endIdx
                    ? startIdx...endIdx
                    : endIdx...startIdx
                    let sliceItems = files[range]
                    let sliceSet = Set(sliceItems)
                    fileState.selectedLocalFiles = sliceSet
                }
            } else if NSEvent.modifierFlags.contains(.command) {
                fileState.selectedLocalFiles.insertOrRemove(file)
                fileState.selectedStartLocalFile = file
            } else {
                activeFile(file)
                fileState.selectedStartLocalFile = file
            }
#else
            activeFile(file)
            fileState.selectedStartLocalFile = file
#endif
        } label: {
            var fileType: UTType {
                file.pathExtension == "svg"
                ? .excalidrawSVG
                : file.pathExtension == "png"
                ? .excalidrawPNG
                : .excalidrawFile
            }
            
            
            FileRowLabel(
                name: fileType == .excalidrawPNG || fileType == .excalidrawSVG
                ? file.deletingPathExtension().deletingPathExtension().lastPathComponent
                : file.deletingPathExtension().lastPathComponent,
                fileType: fileType,
                updatedAt: modifiedDate
            ) {
                if isWaitingForOpeningFile {
                    ProgressView()
                        .controlSize(.mini)
                } else {
                    FileICloudStatusIndicator(file: .localFile(file))
                        .foregroundStyle(.secondary)
                        .font(.footnote)
                        .controlSize(.mini)
                }
            }
        }
        .modifier(LocalFileRowContextMenuModifier(file: file))
        .modifier(LocalFileDragModifier(file: file))
        .watch(value: file) { newValue in
            updateModifiedDate()
            isWaitingForOpeningFile = false
        }
        .watch(value: updateFlag) { _ in
            updateModifiedDate()
        }
        .watch(value: file, initial: true) {
            selectionState.bind(file: file, fileState: fileState)
        }
        .onChange(of: fileState.activeFiles, initial: true) { _, activeFiles in
            if isWaitingForOpeningFile,
               !activeFiles.contains(where: { $0 == .localFile(file) }) {
                isWaitingForOpeningFile = false
            }
        }
    }
    
    private func activeFile(_ file: URL) {
        fileState.setActiveFile(.localFile(file))

        withOpenFileDelay {
            // fetch file's folder
            let fetchRequest = NSFetchRequest<LocalFolder>(entityName: "LocalFolder")
            fetchRequest.predicate = NSPredicate(format: "url == %@", file.deletingLastPathComponent() as CVarArg)
            fetchRequest.fetchLimit = 1
            
            if let folder = (try? viewContext.fetch(fetchRequest))?.first {
                fileState.currentActiveGroup = .localFolder(folder)
            }
        }
    }
    
    private func updateModifiedDate() {
        let file = self.file
        Task {
            do {
                let modifiedDate = try await LocalFolder.modificationDate(
                    forLocalFileAt: file
                )
                guard self.file == file else { return }
                self.modifiedDate = modifiedDate ?? .distantPast
            } catch {
                guard self.file == file else { return }
                self.modifiedDate = .distantPast
                alertToast(error)
            }
        }
    }
    
}
