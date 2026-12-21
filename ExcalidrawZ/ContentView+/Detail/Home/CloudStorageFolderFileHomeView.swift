//
//  CloudStorageFolderFileHomeView.swift
//  ExcalidrawZ
//

import SwiftUI
import SwiftyAlert
import ChocofordUI

struct CloudStorageFolderFileHomeView: View {
    @AppStorage(GoogleDriveAccessBanner.dismissalKey) private var isGoogleDriveAccessHintDismissed = false
    @Environment(\.alertToast) private var alertToast
    @Environment(FileState.self) private var fileState

    let folder: CloudStorageFolderReference

    @Bindable private var documentStore = CloudStorageDocumentStore.shared
    @State private var browser: CloudStorageSidebarBrowserModel
    @State private var connections: CloudStorageConnectionStore
    @State private var selection: String?
    @State private var isShowingRefreshError = false
    @State private var isRetryingRefresh = false
#if os(iOS)
    @Environment(\.usesDesktopToolbarActions) private var usesDesktopToolbarActions
    @Environment(AppPreference.self) private var appPreference
    @Environment(LayoutState.self) private var layoutState
    @State private var editMode: EditMode = .inactive
#endif

    private let fileItemWidth: CGFloat = 240
    private let folderItemWidth: CGFloat = 220

    init(folder: CloudStorageFolderReference) {
        self.folder = folder
        self._browser = State(
            initialValue: CloudStorageSidebarBrowserModel(location: folder.location)
        )
        self._connections = State(initialValue: .shared)
    }

    var body: some View {
        ZStack {
            if #available(macOS 13.0, iOS 15.0, *) {
                content
                    .scrollContentBackground(.hidden)
            } else {
                content
            }
        }
        .background {
            Color.clear
                .contentShape(Rectangle())
                .onTapGesture {}
        }
        .toolbar {
            if isActiveFolder {
#if os(iOS)
                if showsToolbarCreationActions, usesDesktopToolbarActions || !layoutState.isSidebarPresented {
                    ToolbarItem(placement: folderToolbarPlacement) {
                        NewFileButton(usesFileHomeOpenTransition: true)
                            .labelStyle(.iconOnly)
                    }
                    if #available(iOS 26.0, *) {
                        ToolbarSpacer(.fixed, placement: folderToolbarPlacement)
                    }
                }
#endif
                if let refreshErrorMessage = browser.errorMessage {
                    ToolbarItem(placement: folderToolbarPlacement) {
                        refreshWarningButton(message: refreshErrorMessage)
                    }
                    if #available(macOS 26.0, iOS 26.0, *) {
                        ToolbarSpacer(.fixed, placement: folderToolbarPlacement)
                    }
                }
#if os(iOS)
                ToolbarItemGroup(placement: folderToolbarPlacement) {
                    if showsToolbarCreationActions {
                        newFolderButton
                            .labelStyle(.iconOnly)
                    }

                    folderActions
                }
#endif
            }
        }
        .onChange(of: isActiveFolder && browser.errorMessage != nil) { _, showsWarning in
            if !showsWarning { isShowingRefreshError = false }
        }
    }

    private var isActiveFolder: Bool {
        fileState.currentActiveFile == nil && fileState.currentActiveGroup == .cloudStorageFolder(folder)
    }

    private var folderToolbarPlacement: ToolbarItemPlacement {
#if os(iOS)
        .topBarTrailing
#else
        .primaryAction
#endif
    }

    private var content: some View {
        FileHomeGridContainer(
            files: files,
            itemWidth: fileItemWidth,
            contentRevision: documentStore.metadataRevision(for: folder.location.id),
            showsPlaceholder: items?.isEmpty == true,
            headerSpacing: fileGridHeaderSpacing
        ) {
            containerHeader
        } background: {
            Color.clear
                .contentShape(Rectangle())
                .onTapGesture {
                    selection = nil
                    fileState.resetSelections()
                }
        }
        .overlay {
            if items == nil, browser.errorMessage == nil || browser.isRefreshing {
                ProgressView()
                    .controlSize(.small)
            }
        }
        .task(id: folder.id) {
            await CloudStorageSyncService.shared.prioritizeDocuments(
                in: folder.location,
                parentID: folder.itemID,
                connections: connections
            )
        }
#if os(iOS)
        .overlay(alignment: .bottom) {
            if editMode.isEditing, !fileState.selectedCloudStorageFiles.isEmpty {
                Button(role: .destructive) {
                    deleteSelectedFiles()
                } label: {
                    Label(.localizable(.generalButtonDelete), systemSymbol: .trash)
                }
                .modernButtonStyle(style: .glassProminent, shape: .capsule)
                .padding(.bottom, 12)
            }
        }
        .environment(\.editMode, $editMode)
#endif
    }

    private var containerHeader: some View {
        VStack(spacing: 30) {
#if os(iOS)
            if showsInlineCreationActions {
                HStack(spacing: 10) {
                    NewFileButton(usesFileHomeOpenTransition: true)
                    newFolderButton
                    Spacer()
                }
                .modernButtonStyle(style: .glass, size: .regular, shape: .capsule)
                .padding(.horizontal, 30)
            }
#endif
            if showsGoogleDriveAccessBanner {
                GoogleDriveAccessBanner(folder: folder) {
                    isGoogleDriveAccessHintDismissed = true
                }
                .padding(.horizontal, 30)
            }

            if !childFolders.isEmpty {
                childFolderGrid
                    .padding(.horizontal, 30)
            }
        }
        .padding(.top, 36)
    }

    private var showsGoogleDriveAccessBanner: Bool {
        folder.location.providerID == .googleDrive && !isGoogleDriveAccessHintDismissed
    }

    private var fileGridHeaderSpacing: CGFloat {
#if os(iOS)
        if showsInlineCreationActions { return 30 }
#endif
        return showsGoogleDriveAccessBanner || !childFolders.isEmpty ? 30 : 0
    }

    private var items: [CloudStorageItem]? {
        browser.items(in: folder.itemID, sortedBy: fileState.sortField)
    }

    private var childFolders: [CloudStorageItem] {
        items?.filter { $0.kind == .folder } ?? []
    }

    private var files: [FileState.ActiveFile] {
        (items ?? []).compactMap { item in
            guard item.kind == .file else { return nil }
            return .cloudStorageFile(
                CloudStorageDocumentReference(
                    locationID: folder.location.id,
                    providerID: folder.location.providerID,
                    accountID: folder.location.accountID,
                    itemID: item.id,
                    lastKnownName: item.name,
                    lastKnownModifiedAt: item.modifiedAt
                )
            )
        }
    }

    private var isRefreshingFolder: Bool {
        isRetryingRefresh || browser.isRefreshing
    }

    private var refreshIssueTitle: Text {
        Text(.localizable(.cloudStorageSyncIssueFormat(folder.location.providerID.displayName)))
    }

    private func refreshWarningButton(message: String) -> some View {
        Button {
            isShowingRefreshError = true
        } label: {
            Image(systemSymbol: .exclamationmarkTriangleFill)
                .foregroundStyle(.yellow)
        }
        .accessibilityLabel(refreshIssueTitle)
        .accessibilityValue(Text(message))
        .help(message)
        .popover(isPresented: $isShowingRefreshError) {
            refreshErrorPopover(message: message)
#if os(iOS)
                .presentationCompactAdaptation(.popover)
#endif
        }
    }

    private func refreshErrorPopover(message: String) -> some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(alignment: .top, spacing: 12) {
                Image(systemSymbol: .exclamationmarkTriangleFill)
                    .font(.callout.weight(.semibold))
                    .foregroundStyle(.orange)
                    .frame(width: 32, height: 32)
                    .background(.yellow.opacity(0.15), in: RoundedRectangle(cornerRadius: 9))
                    .accessibilityHidden(true)

                VStack(alignment: .leading, spacing: 4) {
                    refreshIssueTitle
                        .font(.headline)
                        .accessibilityAddTraits(.isHeader)
                    Text(message)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                .fixedSize(horizontal: false, vertical: true)
            }

            HStack {
                Spacer()
                if isRefreshingFolder {
                    ProgressView()
                        .controlSize(.small)
                    Text(.localizable(.iCloudStatusSyncing))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                } else {
                    Button(.localizable(.generalButtonRetry), action: retryFolderRefresh)
                        .buttonStyle(.borderedProminent)
                        .buttonBorderShape(.capsule)
                }
            }
        }
        .frame(width: 268, alignment: .leading)
        .padding(16)
    }

    private func retryFolderRefresh() {
        guard !isRefreshingFolder else { return }
        isRetryingRefresh = true
        Task {
            defer { isRetryingRefresh = false }
            await CloudStorageSyncService.shared.prioritizeDocumentsAfterUserEntry(
                in: folder.location,
                parentID: folder.itemID,
                connections: connections
            )
        }
    }

#if os(iOS)
    private var showsToolbarCreationActions: Bool {
        !editMode.isEditing && appPreference.sidebarLayout == .sidebar
    }

    private var showsInlineCreationActions: Bool {
        !editMode.isEditing && appPreference.sidebarLayout == .floatingBar
    }

    private var newFolderButton: some View {
        NewGroupButton(
            type: .cloudStorageFolder,
            parentID: nil,
            cloudStorageParent: folder
        )
    }

    @ViewBuilder
    private var folderActions: some View {
        if editMode.isEditing {
            Button {
                withAnimation(.smooth) {
                    editMode = .inactive
                }
                fileState.resetSelections()
            } label: {
                Label(.localizable(.generalButtonDone), systemSymbol: .checkmark)
                    .labelStyle(.iconOnly)
            }
            .modernButtonStyle(style: .glassProminent, size: .regular, shape: .circle)
        } else {
            CloudStorageFileHomeActionsMenu(folder: folder)
                .environment(\.editMode, $editMode)
        }
    }
#endif

    @ViewBuilder
    private var childFolderGrid: some View {
        LazyVGrid(
            columns: [
                .init(
                    .adaptive(
                        minimum: folderItemWidth,
                        maximum: folderItemWidth * 2 - 0.1
                    ),
                    spacing: 20
                )
            ],
            spacing: 20
        ) {
            ForEach(childFolders) { item in
                let reference = CloudStorageFolderReference(
                    location: folder.location,
                    item: item
                )
                HomeFolderItemView(
                    isSelected: selection == reference.id,
                    isHighlighted: false,
                    name: item.name,
                    itemsCount: browser.items(
                        in: item.id,
                        sortedBy: fileState.sortField
                    )?.count ?? 0,
                    isLoading: browser.folderSyncState(in: item.id) == .synchronizing
                )
                .modifier(CloudStorageFolderActionsModifier(folder: reference))
#if os(macOS)
                .simultaneousGesture(TapGesture(count: 2).onEnded {
                    fileState.setActiveGroupIfNeeded(.cloudStorageFolder(reference))
                })
                .simultaneousGesture(TapGesture().onEnded {
                    selection = reference.id
                    fileState.resetSelections()
                })
#else
                .onTapGesture {
                    fileState.setActiveGroupIfNeeded(.cloudStorageFolder(reference))
                }
#endif
            }
        }
        .watch(value: fileState.selectedCloudStorageFiles.isEmpty) { isEmpty in
            if !isEmpty { selection = nil }
        }
    }

    private func deleteSelectedFiles() {
        let references = fileState.selectedCloudStorageFiles
        guard !references.isEmpty else { return }
        Task {
            do {
                guard await fileState.closeActiveFileIfDeleting(
                    anyOf: references
                ) else {
                    return
                }
                try await documentStore.deleteDocuments(
                    references,
                    connections: connections
                )
                fileState.resetSelections()
#if os(iOS)
                editMode = .inactive
#endif
            } catch {
                alertToast(error)
            }
        }
    }
}

/// Cloud folder actions used by the file-home toolbar.
struct CloudStorageFileHomeActionsMenu: View {
    let folder: CloudStorageFolderReference

    var body: some View {
        SwiftUI.Group {
            if folder.isLocationRoot {
                menuLabel.modifier(
                    CloudStorageLocationActionsModifier(
                        location: folder.location,
                        presentation: .fileHomeMenu
                    )
                )
            } else {
                menuLabel.modifier(
                    CloudStorageFolderActionsModifier(
                        folder: folder,
                        presentation: .fileHomeMenu
                    )
                )
            }
        }
        .menuIndicator(.hidden)
        .labelStyle(.iconOnly)
    }

    private var menuLabel: some View {
        Label(.localizable(.generalButtonMore), systemSymbol: .ellipsis)
    }
}
