//
//  LibraryItemView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/9/2.
//

import SwiftUI
import SwiftyAlert
import CoreData
import UniformTypeIdentifiers
import Logging

import ChocofordUI

private let libraryItemLogger = Logger(label: "LibraryItemView")

private enum LibraryItemInsertionError: LocalizedError {
    case canvasNotReady
    case noItemsInserted

    var errorDescription: String? {
        switch self {
            case .canvasNotReady:
                return "Canvas is not ready yet."
            case .noItemsInserted:
                return "No library item was added to the canvas."
        }
    }
}

struct LibraryItemView: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) var alertToast
#if os(iOS)
    @Environment(\.containerHorizontalSizeClass) private var containerHorizontalSizeClass
#endif
    
    @Environment(FileState.self) var fileState
    @Environment(LibraryViewModel.self) var libraryViewModel
    
    @ObservedObject var item: LibraryItem
    var size: CGFloat = 80
    var selections: Binding<Set<LibraryItem>>?
    var libraries: FetchedResults<Library>
    
    init(
        item: LibraryItem,
        size: CGFloat = 80,
        selections: Binding<Set<LibraryItem>>?,
        libraries: FetchedResults<Library>
    ) {
        self._item = ObservedObject(wrappedValue: item)
        self.size = size
        self.selections = selections
        self.libraries = libraries
    }
    
    @State private var isDeleteConfirmPresented = false
    @State private var isEditPresented = false
    @State private var editedName: String = ""

#if os(iOS)
    @State private var insertionSuccessFeedback = false
    @State private var insertionErrorFeedback = false
#endif

    var body: some View {
        let _ = libraryViewModel.metadataRevision
        if let selections {
            selectionButton(selections)
        } else {
            itemWithCanvasActions
        }
    }

    private func selectionButton(_ selections: Binding<Set<LibraryItem>>) -> some View {
        let isSelected = selections.wrappedValue.contains(item)
        return Button {
            selections.wrappedValue.insertOrRemove(item)
        } label: {
            content()
#if os(macOS)
                .modifier(LibraryItemContentBackgroundModifier())
#endif
                .overlay(alignment: .bottomTrailing) {
                    ZStack {
                        if isSelected {
                            Circle().fill(.green)
                            Circle().stroke(.green)
                        } else {
                            Circle().stroke(.primary)
                        }

                        Image(systemSymbol: .checkmark)
                            .resizable()
                            .scaledToFit()
                            .font(.body.bold())
                            .padding(3)
                            .foregroundStyle(isSelected ? AnyShapeStyle(.white) : AnyShapeStyle(.primary))
                    }
                    .padding(2)
                    .frame(width: 18, height: 18)
                    .padding(4)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
                }
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Text(item.name ?? String(localizable: .generalUntitled)))
        .accessibilityAddTraits(isSelected ? [.isSelected] : [])
    }

    private var itemWithCanvasActions: some View {
#if os(macOS)
        content()
            .onDrag {
                makeLibraryItemDragProvider()
            }
            .modifier(LibraryItemContentBackgroundModifier())
            .simultaneousGesture(TapGesture(count: 2).onEnded {
                addToCanvas()
            })
            .contextMenu { contextMenu().labelStyle(.titleAndIcon) }
            .confirmationDialog(
                String(localizable: .librariesRemoveItemConfirmationTitle),
                isPresented: $isDeleteConfirmPresented
            ) {
                AsyncButton(role: .destructive) {
                    try await deleteLibraryItem()
                } label: {
                    Label(.localizable(.librariesRemoveItemConfirmationConfirm), systemSymbol: .trash)
                }
            } message: {
                Text(.localizable(.generalCannotUndoMessage))
            }
            .sheet(isPresented: $isEditPresented) {
                EditLibraryItemSheet(name: $editedName) {
                    Task { await saveEditedMetadata() }
                }
            }
#elseif os(iOS)
        Menu {
            contextMenu()
        } label: {
            content()
        } primaryAction: {
            addToCanvas(showsSuccessToast: true)
        }
        .buttonStyle(.borderless)
        .sensoryFeedback(.success, trigger: insertionSuccessFeedback)
        .sensoryFeedback(.error, trigger: insertionErrorFeedback)
        .sheet(isPresented: $isEditPresented) {
            EditLibraryItemSheet(name: $editedName) {
                Task { await saveEditedMetadata() }
            }
        }
#endif
    }

#if os(macOS)
    private func makeLibraryItemDragProvider() -> NSItemProvider {
        var result: Result<Data, Error>?
        viewContext.performAndWait {
            result = Result {
                let json = try item.excalidrawLibrary.jsonStringified()
                return Data(json.utf8)
            }
        }

        guard let result else {
            return NSItemProvider()
        }

        switch result {
            case .success(let data):
                return NSItemProvider(
                    item: data as NSData,
                    typeIdentifier: UTType.excalidrawlibJSON.identifier
                )
            case .failure(let error):
                alertToast(error)
                return NSItemProvider()
        }
    }
#endif
    
    @ViewBuilder
    private func content() -> some View {
        LibraryItemContentView(item: item)
        .font(.footnote)
        .lineLimit(1)
        .truncationMode(.middle)
    }
    
    @ViewBuilder
    private func contextMenu() -> some View {
        Button {
            editedName = item.name ?? ""
            isEditPresented = true
        } label: {
            Label("Edit", systemSymbol: .pencil)
        }

        if fileState.currentActiveFile != nil {
            Button {
                addToCanvas(showsSuccessToast: true)
            } label: {
                Label(.localizable(.librariesButtonItemAddToCanvas), systemSymbol: .plusSquare)
            }
        }
        if libraries.count > 1 {
            Menu {
                ForEach(libraries.filter({$0.name != nil && $0 != self.item.library})) { library in
                    Button {
                        moveToLibrary(library)
                    } label: {
                        Text(library.name ?? String(localizable: .generalUntitled))
                    }
                }
            } label: {
                Label(.localizable(.generalMoveTo), systemSymbol: .trayAndArrowUp)
            }
        }

        Divider()
        Button(role: .destructive) {
            isDeleteConfirmPresented.toggle()
        } label: {
            Label(.localizable(.librariesItemRemove), systemSymbol: .trash)
                .foregroundStyle(.red)
        }
    }
    
    private var activeCanvasCoordinator: ExcalidrawCanvasView.Coordinator? {
        switch fileState.currentActiveFile {
            case .collaborationFile:
                fileState.excalidrawCollaborationWebCoordinator
            case .file, .localFile, .temporaryFile, .cloudStorageFile:
                fileState.excalidrawWebCoordinator
            case nil:
                nil
        }
    }

    private func addToCanvas(showsSuccessToast: Bool = false) {
        guard fileState.currentActiveFile != nil else {
            return
        }
        Task { @MainActor in
            do {
                guard let coordinator = activeCanvasCoordinator else {
                    throw LibraryItemInsertionError.canvasNotReady
                }
                let sourceElements = item.excalidrawLibrary.libraryItems.flatMap { $0.elements }
                let viewportCenter = try await coordinator.getViewportCenter()
                let elements = try LibraryItemCanvasElementPreprocessor.prepare(
                    elements: sourceElements,
                    placement: .center(x: viewportCenter.x, y: viewportCenter.y)
                )
                guard !elements.isEmpty else {
                    throw LibraryItemInsertionError.noItemsInserted
                }
                guard !coordinator.webView.isLoading else {
                    throw LibraryItemInsertionError.canvasNotReady
                }
                try await coordinator.addElements(elements)
#if os(iOS)
                if containerHorizontalSizeClass == .compact {
                    insertionSuccessFeedback.toggle()
                }
#endif
                if showsSuccessToast {
                    alertToast(.init(
                        displayMode: .hud,
                        type: .complete(.green),
                        title: String(localizable: .librariesButtonItemAddToCanvas)
                    ))
                }
            } catch {
                libraryItemLogger.error("Failed to add library item to canvas: \(error.localizedDescription)")
                alertToast(error)
#if os(iOS)
                if containerHorizontalSizeClass == .compact {
                    insertionErrorFeedback.toggle()
                }
#endif
            }
        }
    }
    
    private func moveToLibrary(_ library: Library)  {
        let context = PersistenceController.shared.container.newBackgroundContext()
        let alertToast = alertToast
        let itemID = item.objectID
        let libraryID = library.objectID
        Task.detached {
            do {
                try await context.perform {
                    guard let item = context.object(with: itemID) as? LibraryItem,
                          let targetLibrary = context.object(with: libraryID) as? Library else { return }
                    
                    if targetLibrary.items?.contains(where: { ($0 as? LibraryItem)?.id == item.id }) == true {
                        context.delete(item)
                    } else {
                        item.library = targetLibrary
                    }
                    try context.save()
                    DispatchQueue.main.async {
                        libraryViewModel.refreshLibraryMetadata()
                    }
                }
            } catch {
                alertToast(error)
            }
        }
    }
    
    private func deleteLibraryItem() async throws {
        let context = PersistenceController.shared.container.newBackgroundContext()
        let itemID = self.item.objectID
        try await context.perform {
            guard let item = context.object(with: itemID) as? LibraryItem else {
                return
            }
            context.delete(item)
            try context.save()
        }
    }

    private func saveEditedMetadata() async {
        let context = PersistenceController.shared.container.newBackgroundContext()
        let itemID = self.item.objectID
        let trimmed = editedName.trimmingCharacters(in: .whitespacesAndNewlines)
        let alertToast = self.alertToast
        do {
            try await context.perform {
                guard let item = context.object(with: itemID) as? LibraryItem else { return }
                item.name = trimmed.isEmpty ? nil : trimmed
                try context.save()
            }
            await MainActor.run {
                libraryViewModel.refreshLibraryMetadata()
            }
        } catch {
            await MainActor.run { alertToast(error) }
        }
    }
}

private struct EditLibraryItemSheet: View {
    @Environment(\.dismiss) private var dismiss

    @Binding var name: String
    var onSave: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Edit")
                .font(.headline)

            VStack(alignment: .leading, spacing: 4) {
                Text("Name")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                TextField("Name", text: $name)
                    .textFieldStyle(.roundedBorder)
            }

            HStack {
                Spacer()
                Button(role: .cancel) {
                    dismiss()
                } label: {
                    Text("Cancel")
                }
                .modernButtonStyle(style: .glass, shape: .capsule)
                
                Button {
                    onSave()
                    dismiss()
                } label: {
                    Text("Save")
                }
                .keyboardShortcut(.defaultAction)
                .modernButtonStyle(style: .glassProminent, shape: .capsule)
            }
        }
        .padding(20)
#if os(macOS)
        .frame(minWidth: 360)
#endif
    }
}
struct LibraryItemContentView: View {
    @Environment(\.colorScheme) var colorScheme
    @Environment(AppPreference.self) var appPreference

    @Environment(ExportState.self) var exportState
    
    private let previewSource: LibraryItemPreviewSource
    private let previewColorScheme: ColorScheme?
    var size: CGFloat = 80
    
    init(item: ExcalidrawLibrary.Item, libraryID: UUID, size: CGFloat, colorScheme: ColorScheme? = nil) {
        self.previewSource = LibraryItemPreviewSource(item: item, libraryID: libraryID)
        self.previewColorScheme = colorScheme
        self.size = size
    }
    
    init(item: LibraryItem, size: CGFloat = 80) {
        self.previewSource = LibraryItemPreviewSource(item: item)
        self.previewColorScheme = nil
        self.size = size
    }
    
    @State private var preview: LibraryItemPreviewUpdate?

    var displayColorScheme: ColorScheme {
        if let previewColorScheme { return previewColorScheme }
        return appPreference.excalidrawAppearance == .dark || (appPreference.excalidrawAppearance == .auto && colorScheme == .dark) ? .dark : .light
    }

    private var cacheKey: String {
        LibraryItemPreviewCache.cacheKey(forID: previewSource.id, colorScheme: displayColorScheme) as String
    }
    
    var body: some View {
        content()
            .onAppear {
                updatePreview()
            }
            .onDisappear {
                LibraryItemPreviewCoordinator.shared.cancelRequest(cacheKey: cacheKey)
            }
            .onChange(of: cacheKey) { previousKey, _ in
                LibraryItemPreviewCoordinator.shared.cancelRequest(cacheKey: previousKey)
                updatePreview()
            }
            .onReceive(
                NotificationCenter.default.publisher(for: .libraryItemPreviewDidUpdate)
            ) { notification in
                guard let preview = notification.object as? LibraryItemPreviewUpdate,
                      preview.sourceID == previewSource.id,
                      preview.colorScheme == displayColorScheme else { return }

                self.preview = preview
            }
    }
    
    @ViewBuilder
    private func content() -> some View {
        Center {
            VStack {
                if let preview, preview.sourceID == previewSource.id, preview.colorScheme == displayColorScheme {
                    Image(platformImage: preview.image)
                        .resizable()
                        .scaledToFit()
                } else {
                    Color.clear
                }
            }
        }
        .frame(height: size)
        .aspectRatio(1, contentMode: .fit)
        .contentShape(Rectangle())
//        .apply { content in
//            if #available(macOS 26.0, iOS 26.0, *) {
//                content
//                    .glassEffect(
//                        .clear,
//                        in: RoundedRectangle(cornerRadius: 20)
//                    )
//                    .background(.black, in: RoundedRectangle(cornerRadius: 20))
//            } else {
//                content
//                    .background(
//                        displayColorScheme == .dark ? Color(red: 18/255.0, green: 18/255.0, blue: 18/255.0) : .white,
//                        in: RoundedRectangle(cornerRadius: 6)
//                    )
//            }
//        }
    }

    private func updatePreview() {
        let colorScheme = displayColorScheme
        if let image = LibraryItemPreviewCache.shared.object(forKey: cacheKey as NSString) {
            preview = LibraryItemPreviewUpdate(sourceID: previewSource.id, colorScheme: colorScheme, image: image)
            return
        }

        preview = nil
        LibraryItemPreviewCoordinator.shared.request(
            source: previewSource,
            colorScheme: colorScheme,
            coordinator: exportState.excalidrawWebCoordinator
        )
    }
    
}

struct LibraryItemContentBackgroundModifier: ViewModifier {
    @Environment(\.colorScheme) var colorScheme
    @Environment(AppPreference.self) var appPreference
    var displayColorScheme: ColorScheme {
        appPreference.excalidrawAppearance == .dark || (appPreference.excalidrawAppearance == .auto && colorScheme == .dark) ? .dark : .light
    }
    func body(content: Content) -> some View {
        content
        .background {
            let radius: CGFloat = if #available(macOS 26.0, iOS 26.0, *) {
                20
            } else {
                6
            }
            
            RoundedRectangle(cornerRadius: radius)
                .stroke(.separator, lineWidth: 1)
            
            RoundedRectangle(cornerRadius: radius)
                .fill(
                    displayColorScheme == .dark ? Color(red: 18/255.0, green: 18/255.0, blue: 18/255.0) : .white
                )
        }
    }
}
