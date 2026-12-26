//
//  BackupFoldersView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2/28/25.
//

import SwiftUI

import ChocofordUI

struct BackupFolderRow: View {
    let row: BackupFolderTree.Row
    let isExpanded: Bool
    let isLoading: Bool
    let isSelected: Bool
    let onActivate: () -> Void

    private var icon: String {
        guard row.item.isDirectory else { return "doc" }
        if row.depth == 0 {
            switch row.item.name {
                case "Cloud": return "cloud"
                case "Local": return "externaldrive"
                default: break
            }
        }
        return "folder"
    }

    var body: some View {
        Button(action: onActivate) {
            HStack(spacing: 6) {
                SwiftUI.Group {
                    if row.item.isDirectory {
                        Image(systemName: isExpanded ? "chevron.down" : "chevron.right")
                            .font(.caption2.weight(.semibold))
                            .foregroundStyle(.secondary)
                    } else {
                        Color.clear
                    }
                }
                .frame(width: 10, height: 10)
                .accessibilityHidden(true)

                Label(row.item.name, systemImage: icon)
                    .lineLimit(1)
                    .truncationMode(.middle)

                Spacer(minLength: 0)
                if isLoading {
                    ProgressView().controlSize(.small)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
        }
        .buttonStyle(.excalidrawSidebarRow(isSelected: isSelected, isMultiSelected: false))
        .padding(.leading, CGFloat(row.depth) * 14)
    }
}
