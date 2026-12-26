//
//  BackupContentView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/7/25.
//

import SwiftUI
import SwiftyAlert

struct BackupContentView: View {
    @Environment(\.alertToast) private var alertToast

    let backup: URL
    @Binding var selectedFile: URL?

    @State private var tree = BackupFolderTree()
    @State private var loadedBackup: URL?
    @State private var isLoading = true

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                if isLoading {
                    ProgressView().controlSize(.small)
                        .frame(maxWidth: .infinity)
                        .padding(12)
                }
                ForEach(tree.rows) { row in
                    let isExpanded = tree.expandedFolders.contains(row.id)
                    let needsChildren = tree.needsChildren(for: row.id)
                    BackupFolderRow(
                        row: row, isExpanded: isExpanded, isLoading: needsChildren,
                        isSelected: selectedFile == row.id
                    ) {
                        if row.item.isDirectory {
                            tree.setExpanded(!isExpanded, for: row.id)
                        } else {
                            selectedFile = row.id
                        }
                    }
                    .task(id: needsChildren) {
                        if needsChildren { await loadChildren(of: row.id) }
                    }
                }
            }
            .padding(.horizontal, 8)
            .frame(minHeight: 400, alignment: .top)
            .background {
                Color.clear
                    .contentShape(Rectangle())
                    .onTapGesture { selectedFile = nil }
            }
        }
        .task(id: backup) {
            await loadRoot()
        }
    }

    private func loadRoot() async {
        guard loadedBackup != backup else { return }
        tree = BackupFolderTree()
        isLoading = true
        do {
            let items = try await BackupBrowserData.contents(of: backup)
            try Task.checkCancellation()
            tree = BackupFolderTree(roots: items)
            loadedBackup = backup
        } catch is CancellationError {
            return
        } catch {
            guard !Task.isCancelled else { return }
            alertToast(error)
        }
        isLoading = false
    }

    private func loadChildren(of folder: URL) async {
        do {
            let items = try await BackupBrowserData.contents(of: folder)
            guard !Task.isCancelled, tree.needsChildren(for: folder) else { return }
            tree.load(items, for: folder)
        } catch {
            guard !Task.isCancelled, tree.needsChildren(for: folder) else { return }
            tree.setExpanded(false, for: folder)
            alertToast(error)
        }
    }
}
