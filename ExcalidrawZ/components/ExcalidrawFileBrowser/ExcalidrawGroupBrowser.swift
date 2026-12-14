//
//  ExcalidrawGroupBrowser.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/19/25.
//

import SwiftUI
import CoreData

struct ExcalidrawGroupBrowser: View {
    @Environment(FileState.self) private var fileState
    @AppStorage(AppPreference.showMyFilesInSidebarKey) private var showsMyFiles = true

    @FetchRequest(
        sortDescriptors: [
            SortDescriptor(\.type, order: .forward),
            SortDescriptor(\.createdAt, order: .forward),
        ],
        predicate: NSPredicate(format: "parent = nil AND type != 'trash'")
    )
    var groups: FetchedResults<Group>
    
    var body: some View {
        ScrollView {
            LazyVStack(spacing: 8) {
                let spacing: CGFloat = 4

                if showsMyFiles {
                    VStack(alignment: .leading, spacing: spacing) {
                        Text(.localizable(.sidebarGroupListSectionHeaderMyFiles))
                            .font(.headline)
                        LazyVStack(alignment: .leading, spacing: 0) {
                            ForEach(groups) { group in
                                GroupsView(group: group, sortField: .updatedAt, showFiles: false, fileState: fileState)
                            }
                        }
                    }
                }
                
                // Local Folders
                VStack(alignment: .leading, spacing: spacing) {
                    Text(.localizable(.sidebarGroupListSectionHeaderLocal))
                        .font(.headline)
                    LocalFoldersListView(showFiles: false)
                }
            }
            .padding()
        }
    }
}

#Preview {
    ExcalidrawGroupBrowser()
}
