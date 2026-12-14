//
//  CompactBrowseRootView.swift
//  ExcalidrawZ
//
//  Created by Chocoford on 12/19/25.
//

import SwiftUI
import CoreData

import ChocofordUI
import SFSafeSymbols

#if os(iOS)
struct CompactBrowseRootView: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(FileState.self) private var fileState
    @State private var cloudStorageConnections = CloudStorageConnectionStore.shared
    @AppStorage(LinkedStorageRootOrder.storageKey) private var savedRootOrder = ""

    @FetchRequest
    private var groups: FetchedResults<Group>

    @FetchRequest(
        sortDescriptors: [],
        predicate: File.trashedPredicate
    )
    private var trashedFiles: FetchedResults<File>

    init() {
        self._groups = FetchRequest(
            sortDescriptors: SidebarGroupOrder.sortDescriptors(isTopLevel: true),
            predicate: NSPredicate(format: "parent = nil"),
            animation: .smooth
        )
    }

    var body: some View {
        if #available(iOS 17.0, *) {
            NavigationStack {
                content()
            }

        } else {
            NavigationStack {
                content()
            }
        }
    }
    
    @AppStorage(AppPreference.showMyFilesInSidebarKey) private var showsMyFiles = true
    @State private var isICloudSectionExpanded = true
    @State private var isLocalSectionExpanded = true

    @State private var editMode: EditMode = .inactive
    @State private var groupPendingDeletionID: NSManagedObjectID?

    @ViewBuilder
    private func content() -> some View {
        List {
            if !fileState.temporaryFiles.isEmpty {
                Section {
                    ForEach(fileState.temporaryFiles, id: \.self) { file in
                        TemporaryFileBrowseRow(file: file)
                    }
                } header: {
                    Text(localizable: .sidebarGroupRowTitleTemporary)
                }
            }

            if showsMyFiles {
                expandableSection(isExpanded: $isICloudSectionExpanded) {
                    ForEach(displayedGroups) { group in
                        NavigationLink(value: group.objectID) {
                            Label {
                                Text(group.name ?? String(localizable: .generalUntitled))
                            } icon: {
                                if group.groupType == .trash {
                                    Image(systemSymbol: .trash)
                                        .foregroundStyle(.red)
                                } else {
                                    Image(systemSymbol: .folderFill)
                                        .foregroundStyle(.blue)
                                }

                            }
                        }
                        .modifier(
                            GroupContextMenuViewModifier(
                                group: group,
                                canExpand: false,
                                showsSwipeActions: true,
                                onRequestDelete: {
                                    groupPendingDeletionID = group.objectID
                                }
                            )
                        )
                        .modifier(
                            GroupDeletionConfirmationModifier(
                                group: group,
                                selectedGroupObjectID: $groupPendingDeletionID
                            )
                        )
                    }
                } header: {
                    Text(localizable: .sidebarGroupListSectionHeaderMyFiles)
                        .modifier(MyFilesHideMenuModifier())
                }
            }

            // Linked Storage Section
            expandableSection(isExpanded: $isLocalSectionExpanded) {
                LocalFoldersProvider { folders in
                    let roots = LinkedStorageRoot.ordered(
                        LinkedStorageRoot.defaults(localFolders: Array(folders), connections: cloudStorageConnections),
                        savedOrder: savedRootOrder
                    )
                    ForEach(roots) { root in
                        switch root {
                            case .local(let folder):
                                NavigationLink(value: folder.objectID) {
                                    HStack {
                                        Label {
                                            Text(folder.name ?? String(localizable: .generalUntitled))
                                        } icon: {
                                            Image(systemSymbol: .folderFill)
                                                .foregroundStyle(.gray)
                                        }
                                        Spacer()
                                        LocalFolderAvailabilityIndicator(folder: folder)
                                    }
                                }
                                .modifier(
                                    LocalFolderContextMenuModifier(
                                        folder: folder,
                                        canExpand: false,
                                        showsSwipeActions: true
                                    )
                                )
                            case .cloud(let location):
                                let rootFolder = CloudStorageFolderReference.root(of: location)
                                NavigationLink(value: rootFolder) {
                                    Label {
                                        Text(location.displayName)
                                    } icon: {
                                        CloudStorageProviderIcon(
                                            providerID: location.providerID,
                                            size: 20,
                                            accountDisplayName: cloudStorageConnections
                                                .account(for: location)?
                                                .displayName
                                        )
                                    }
                                }
                                .modifier(
                                    CloudStorageLocationActionsModifier(
                                        location: location,
                                        showsSwipeActions: true
                                    )
                                )
                        }
                    }

                    if roots.isEmpty {
                        LinkedStorageAddMenu { isLoading in
                            if isLoading {
                                ProgressView()
                                    .controlSize(.small)
                            } else {
                                Label("Add Storage", systemImage: "link.badge.plus")
                            }
                        }
                    }
                }
            } header: {
                Text("Linked Storage")
            }
        }
        .listStyle(.sidebar)
        .navigationTitle(.localizable(.compactBrowserTitle))
        .toolbar(content: toolbarContent)
        .navigationDestination(for: NSManagedObjectID.self) { objectID in
            if #available(iOS 18.0, *) {
                navigationDestination(objectID)
                    .toolbarVisibility(editMode.isEditing ? .hidden : .visible, for: .tabBar)
            } else {
                navigationDestination(objectID)
            }
        }
        .navigationDestination(for: CloudStorageFolderReference.self) { folder in
            if #available(iOS 18.0, *) {
                CompactCloudStorageBrowserView(folder: folder)
                    .environment(\.editMode, $editMode)
                    .toolbarVisibility(editMode.isEditing ? .hidden : .visible, for: .tabBar)
            } else {
                CompactCloudStorageBrowserView(folder: folder)
                    .environment(\.editMode, $editMode)
            }
        }
    }

    private var displayedGroups: [Group] {
        groups
            .filter { $0.groupType != .trash || !trashedFiles.isEmpty }
            .sorted { $0.groupType < $1.groupType }
    }

    @ViewBuilder
    private func navigationDestination(_ objectID: NSManagedObjectID) -> some View {
        ZStack {
            if let group = viewContext.object(with: objectID) as? (any ExcalidrawGroup) {
                if group is LocalFolder {
                    LocalFoldersProvider { _ in
                        CompactBrowserDestinationView(group: group)
                    }
                } else {
                    CompactBrowserDestinationView(group: group)
                }
            }
        }
        .environment(\.editMode, $editMode)
    }
    
    @ViewBuilder
    private func expandableSection<Content: View, Header: View>(
        isExpanded: Binding<Bool>,
        content: () -> Content,
        header: () -> Header = { EmptyView() }
    ) -> some View {
        if #available(iOS 17.0, *) {
            Section(isExpanded: isExpanded) {
                content()
            } header: { header() }
        } else {
            Section {
                content()
            } header: { header() }
        }
    }
    
    @State private var isCreateGroupDialogPresented = false
    
    @MainActor @ToolbarContentBuilder
    private func toolbarContent() -> some ToolbarContent {
        ToolbarItem(placement: .topBarLeading) {
            SettingsViewButton()
        }
        
        ToolbarItemGroup(placement: .automatic) {
            LinkedStorageAddMenu {
                if showsMyFiles {
                    Button {
                        isCreateGroupDialogPresented.toggle()
                    } label: {
                        Label(.localizable(.fileHomeButtonCreateNewGroup), systemSymbol: .plusCircleFill)
                    }
                    .labelStyle(.titleAndIcon)
                }
            } label: { isLoading in
                if isLoading {
                    ProgressView()
                        .controlSize(.small)
                } else {
                    Label(.localizable(.generalButtonMore), systemSymbol: .ellipsis)
                        .labelStyle(.iconOnly)
                }
            }
            .modifier(
                CreateGroupModifier(
                    isPresented: $isCreateGroupDialogPresented,
                    parentGroupID: nil,
                )
            )
        }
    }
}

private struct TemporaryFileBrowseRow: View {
    @Environment(\.fileHomeItemTransitionSourceEnabled) private var transitionSourceEnabled
    @Environment(FileState.self) private var fileState
    @Environment(FileHomeItemTransitionItemState.self) private var fileHomeItemTransitionItemState

    let file: URL

    private var fileID: String {
        FileState.ActiveFile.temporaryFile(file).canonicalID
    }

    var body: some View {
        Button {
            fileState.setActiveFile(.temporaryFile(file))
        } label: {
            HStack(spacing: 12) {
                ExcalidrawIconView()
                    .frame(width: 20, height: 20)

                Text(file.deletingPathExtension().lastPathComponent)
                    .lineLimit(1)
                    .truncationMode(.middle)

                Spacer(minLength: 0)

                Image(systemSymbol: .clock)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .background(alignment: .center) {
            Color.clear
                .frame(height: 0)
                .anchorPreference(
                    key: FileHomeItemPreferenceKey.self,
                    value: .bounds
                ) { value in
                    transitionSourceEnabled && fileHomeItemTransitionItemState.sourceFileID == fileID
                        ? [FileHomeItemTransitionPreferenceID.source(for: fileID): value]
                        : [:]
                }
        }
        .opacity(fileHomeItemTransitionItemState.shouldHideItem == fileID ? 0 : 1)
        .modifier(TemporaryFileContextMenuModifier(file: file))
        .swipeActions(edge: .trailing, allowsFullSwipe: true) {
            Button {
                TemporaryFileActions.close([file], fileState: fileState)
            } label: {
                Label(
                    .localizable(.sidebarTemporaryFileRowContextMenuCloseFile),
                    systemSymbol: .xmarkCircle
                )
            }
            .tint(.red)
        }
    }
}

struct CompactBrowserDestinationView: View {
    @AppStorage(AppPreference.showMyFilesInSidebarKey) private var showsMyFiles = true
    @Environment(\.dismiss) private var dismiss
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.editMode) private var editMode
    
    @Environment(FileState.self) private var fileState
    @Environment(LayoutState.self) private var layoutState

    var objectID: NSManagedObjectID

    init<HomeGroup: ExcalidrawGroup>(group: HomeGroup) {
        self.objectID = group.objectID
    }
    
    @State private var isImportFilesDialogPresented = false
    @State private var isCreateGroupDialogPresented = false
    
    var body: some View {
        if !showsMyFiles, objectID.entity.name == "Group" {
            Color.clear.task { dismiss() }
        } else if #available(iOS 18.0, *) {
            content()
        } else {
            content()
                .overlay(alignment: .bottomLeading) {
                    if editMode?.wrappedValue.isEditing == true {
                        if #available(iOS 26.0, *) {
                            editModeToolbarContent()
                                .glassEffect(in: .capsule)
                                .safeAreaPadding(.bottom, 10)
                                .safeAreaPadding(.horizontal, 20)
                        } else {
                            editModeToolbarContent()
                        }
                        
                    }
                }
        }
    }
    
    @ViewBuilder
    private func content() -> some View {
        let group = viewContext.object(with: objectID)
        SwiftUI.Group {
            if let group = group as? Group {
                CompactGroupBrowserView(
                    group: group,
                    sortField: fileState.sortField
                )
            } else if let folder = group as? LocalFolder {
                CompactLocalFolderBrowserView(
                    folder: folder
                )
            }
        }
        .navigationBarBackButtonHidden(editMode?.wrappedValue.isEditing == true)
        .toolbar {
            ToolbarItemGroup(placement: .automatic) {
                if let group = group as? Group {
                    if group.groupType == .trash {
                        
                    } else {
                        NewFileButton(usesFileHomeOpenTransition: true)

                        CompactContentMoreMenu(group: group)
                    }
                } else if let group = group as? LocalFolder {
                    NewFileButton(usesFileHomeOpenTransition: true)

                    CompactContentMoreMenu(group: group)
                }
            }
            
            ToolbarItem(placement: .navigation) {
                if editMode?.wrappedValue.isEditing == true {
                    if let group = group as? Group {
                        SelectAllToolbarButton(group: group)
                    } else if let group = group as? LocalFolder {
                        SelectAllToolbarButton(group: group)
                    }
                }
            }
            
            ToolbarItem(placement: .principal) {
                if let group = group as? Group {
                    GroupMenuProvider(
                        group: group
                    ) { triggers in
                        Menu {
                            Section {
                                GroupMenuItems(
                                    group: group,
                                    canExpand: false
                                ) {
                                    triggers.onToggleRename()
                                } onToogleCreateSubfolder: {
                                    triggers.onToogleCreateSubfolder()
                                } onToggleDelete: {
                                    triggers.onToggleDelete()
                                }
                                .labelStyle(.titleAndIcon)
                            } header: {
                                CompactFolderItemView(group: group)
                            }
                        } label: {
                            HStack(spacing: 6) {
                                Text(group.name ?? String(localizable: .generalUntitled))
                                    .truncationMode(.middle)
                                Image(systemSymbol: .chevronDownCircleFill)
                                    .font(.footnote)
                                    .foregroundStyle(.secondary)
                            }
                            .frame(maxWidth: 150)
                        }
                    }
                } else if let folder = group as? LocalFolder {
                    LocalFolderMenuProvider(folder: folder) { triggers in
                        Menu {
                            Section {
                                LocalFolderMenuItems(
                                    folder: folder,
                                    canExpand: false
                                ) {
                                    triggers.onToogleCreateSubfolder()
                                } onToggleRemoveObservation: {
                                    triggers.onToggleRemoveObservation()
                                    dismiss()
                                }
                                .labelStyle(.titleAndIcon)
                            } header: {
                                CompactFolderItemView(group: folder)
                            }
                        } label: {
                            HStack(spacing: 6) {
                                Text(folder.name ?? String(localizable: .generalUntitled))
                                    .truncationMode(.middle)
                                Image(systemSymbol: .chevronDownCircleFill)
                                    .font(.footnote)
                                    .foregroundStyle(.secondary)
                            }
                            .frame(maxWidth: 150)
                        }
                    }
                }
            }
            
            ToolbarItemGroup(placement: .bottomBar) {
                if #available(iOS 18.0, *), editMode?.wrappedValue.isEditing == true {
                    FileMenuProvider(file: nil, fileState: fileState) { triggers in
                        HStack(spacing: 16) {
                            FileMenuItems(
                                file: nil,
                                fileState: fileState
                            ) {
                                triggers.onToggleRename()
                            } onTogglePermanentlyDelete: {
                                triggers.onTogglePermanentlyDelete()
                            }
                            .labelStyle(.iconOnly)
                        }.padding(.horizontal, 16)
                    }
                    .disabled(!fileState.selectedGroups.isEmpty)
                }
            }
        }
    }
    
    
    @ViewBuilder
    private func editModeToolbarContent() -> some View {
        HStack(spacing: 16) {
            FileMenuProvider(file: nil, fileState: fileState) { triggers in
                FileMenuItems(
                    file: nil,
                    fileState: fileState
                ) {
                    triggers.onToggleRename()
                } onTogglePermanentlyDelete: {
                    triggers.onTogglePermanentlyDelete()
                }
                .labelStyle(.iconOnly)
            }
        }
        .padding(.horizontal, 16)
        .frame(height: 36)
    }
    
}


struct CompactContentMoreMenu<HomeGroup: ExcalidrawGroup>: View {
    @Environment(\.editMode) private var editMode
    @Environment(LayoutState.self) private var layoutState
    @Environment(FileState.self) private var fileState
    
    enum Capability {
        case select
        case createGroup
        case importFiles
    }
    
    var group: HomeGroup
    var capability: Set<Capability>
    
    init(group: HomeGroup, capability: Capability...) {
        self.group = group
        self.capability = Set(capability)
    }
    
    init(group: HomeGroup) {
        self.group = group
        var capability: Set<Capability> = [.select, .createGroup]
        if let group = group as? Group, group.groupType != .trash {
            capability.insert(.importFiles)
        }
        self.capability = capability
    }
    
    init() where HomeGroup == Group {
        self.group = .init()
        self.capability = Set(
            [
               
            ]
        )
    }
    
    @State private var isImportFilesDialogPresented = false
    @State private var isCreateGroupDialogPresented = false
    
    
    var body: some View {
        if editMode?.wrappedValue.isEditing == true {
            Button {
                editMode?.wrappedValue = .inactive
            } label: {
                Label(.localizable(.generalButtonDone), systemSymbol: .checkmark)
                    .labelStyle(.iconOnly)
            }
            .modernButtonStyle(style: .glassProminent)
        } else {
            let groupType: NewGroupButton.GroupType = group is Group ? .group : .localFolder
            Menu {
                if !capability.intersection([.createGroup, .importFiles, .select]).isEmpty {
                    Section {
                        if capability.contains(.select) {
                            Button {
                                editMode?.wrappedValue = .active
                            } label: {
                                Label(.localizable(.librariesButtonSelect), systemSymbol: .checkmarkCircle)
                            }
                        }
                        
                        if capability.contains(.createGroup) {
                            Button {
                                isCreateGroupDialogPresented.toggle()
                            } label: {
                                switch groupType {
                                    case .localFolder:
                                        AnyView(Label(.localizable(.fileHomeButtonCreateNewFolder), systemSymbol: .folderBadgePlus))
                                    case .group:
                                        AnyView(Label(.localizable(.fileHomeButtonCreateNewGroup), systemSymbol: .folderBadgePlus))
                                    case .cloudStorageFolder:
                                        AnyView(Label(.localizable(.fileHomeButtonCreateNewFolder), systemSymbol: .folderBadgePlus))
                                }
                            }
                        }
                        
                        if capability.contains(.importFiles) {
                            Button {
                                isImportFilesDialogPresented.toggle()
                            } label: {
                                Label(
                                    .localizable(.menubarButtonImport),
                                    systemSymbol: .squareAndArrowDown
                                )
                            }
                        }
                    }
                }

                Section {
                    Picker("", selection: Bindable(layoutState).compactBrowserLayout) {
                        Label(
                            .localizable(.compactBrowserLayoutGrid),
                            systemSymbol: .squareGrid2x2
                        ).tag(LayoutState.CompactBrowserLayout.grid)
                        Label(
                            .localizable(.compactBrowserLayoutList),
                            systemSymbol: .listDash
                        ).tag(LayoutState.CompactBrowserLayout.list)
                    }
                    .pickerStyle(.inline)
                }
            } label: {
                Label(.localizable(.generalButtonMore), systemSymbol: .ellipsis)
                    .labelStyle(.iconOnly)
            }
            .modifier(ImportFilesModifier(isPresented: $isImportFilesDialogPresented))
            .modifier(
                CreateGroupModifier(
                    isPresented: Binding {
                        isCreateGroupDialogPresented && groupType == .group
                    } set: {
                        isCreateGroupDialogPresented = $0
                    },
                    parentGroupID: group.objectID,
                )
            )
            .modifier(
                CreateFolderModifier(
                    isPresented: Binding {
                        isCreateGroupDialogPresented && groupType == .localFolder
                    } set: {
                        isCreateGroupDialogPresented = $0
                    },
                    parentFolderID: group.objectID
                )
            )
        }
    }
}

struct SelectAllToolbarButton: View {
    @Environment(\.editMode) private var editMode
    @Environment(FileState.self) private var fileState
    
    @FetchRequest
    private var subgroups: FetchedResults<Group>
    @FetchRequest
    private var files: FetchedResults<File>
    
    @FetchRequest
    private var subfolders: FetchedResults<LocalFolder>
    
    init<HomeGroup: ExcalidrawGroup>(group: HomeGroup) {
        self._subgroups = FetchRequest(
            sortDescriptors: [],
            predicate: .init(format: "parent == %@", group)
        )
        
        self._files = FetchRequest(
            sortDescriptors: [],
            predicate: .init(format: "group == %@", group)
        )
        
        self._subfolders = FetchRequest(
            sortDescriptors: [],
            predicate: .init(format: "parent == %@", group)
        )
    }
    
    var isAllSelected: Bool {
        return fileState.selectedGroups == Set(subgroups.map{$0.objectID} + subfolders.map{$0.objectID})
        && fileState.selectedFiles == Set(files)
    }
    
    
    var body: some View {
        Button {
            if isAllSelected {
                deselectAll()
            } else {
                selectAllGroupsAndFiles()
            }
        } label: {
            Text(localizable: isAllSelected ? .generalButtonCancel : .librariesImportSelectAll)
        }
        .onDisappear {
            deselectAll()
        }
    }
    
    private func selectAllGroupsAndFiles() {
        fileState.selectedGroups = Set(subgroups.map{$0.objectID} + subfolders.map{$0.objectID})
        fileState.selectedFiles = Set(files)
    }
    
    private func deselectAll() {
        fileState.selectedGroups = []
        fileState.selectedFiles = []
    }
}

#Preview {
    CompactBrowseRootView()
}
#endif
