//
//  LibraryImportSheetView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/9/3.
//

import CoreData
import SwiftUI
import SwiftyAlert
import UniformTypeIdentifiers
import Logging
import ChocofordUI
#if os(iOS)
import UIKit
#endif

private let libraryImportLogger = Logger(label: "LibraryImport")

extension Notification.Name {
    static let shouldImportExternalLibraryFile = Notification.Name("ShouldImportExternalLibraryFile")
    static let addLibrary = Notification.Name("AddLibrary")
}


struct ExcalidrawLibraryImporter: ViewModifier {
    @Environment(\.alertToast) var alertToast

    @Binding var librariesToImport: [ExcalidrawLibrary]
    
    init(items: Binding<[ExcalidrawLibrary]>) {
        self._librariesToImport = items
    }

    func body(content: Content) -> some View {
        content
            .sheet(isPresented: Binding {
                !librariesToImport.isEmpty
            } set: { val in
                if !val {
                    librariesToImport = []
                }
            }) {
                ExcalidrawLibraryImportSheetView(libraries: librariesToImport)
#if os(macOS)
                    .frame(minWidth: 700)
#endif
            }
            .onReceive(NotificationCenter.default.publisher(for: .shouldImportExternalLibraryFile)) { output in
                guard let url = output.object as? URL else { return }
                let accessed = url.startAccessingSecurityScopedResource()
                defer { if accessed { url.stopAccessingSecurityScopedResource() } }
                do {
                    let data = try Data(contentsOf: url)
                    var library = try JSONDecoder().decode(ExcalidrawLibrary.self, from: data)
                    library.name = url.deletingPathExtension().lastPathComponent
                    librariesToImport.append(library)
                } catch {
                    librariesToImport = []
                    alertToast(error)
                }
            }
            .onReceive(NotificationCenter.default.publisher(for: .addLibrary)) { output in
                guard let libraries = output.object as? [ExcalidrawLibrary] else { return }
                librariesToImport = libraries
            }
    }
}

struct ExcalidrawLibraryDropHandler: ViewModifier {
    @Environment(\.alertToast) var alertToast

    @State private var isDropTargeted: Bool = false

    func body(content: Content) -> some View {
        content
            .onDrop(of: [.excalidrawlibFile], isTargeted: $isDropTargeted) { providers in
                let canDrop = providers.contains(where: {$0.hasItemConformingToTypeIdentifier(UTType.excalidrawlibFile.identifier)})
                guard canDrop else { return false }
                handleDropExcalidrawLibrary(providers: providers)
                return true
            }
    }
}

func handleDropExcalidrawLibrary(providers: [NSItemProvider]) {
    let canDrop = providers.contains(where: {$0.hasItemConformingToTypeIdentifier(UTType.excalidrawlibFile.identifier)})
    guard canDrop else { return }
    Task {
        var librariesToImport: [ExcalidrawLibrary] = []
        do {
            for provider in providers {
                let url: URL? = try await withCheckedThrowingContinuation { continuation in
                    provider.loadFileRepresentation(forTypeIdentifier: UTType.excalidrawlibFile.identifier) { url, error in
                        if let error {
                            continuation.resume(throwing: error)
                            return
                        }
                        continuation.resume(returning: url)
                    }
                }
                guard url != nil else { continue }
                let data: Data? = try await withCheckedThrowingContinuation { continuation in
                    provider.loadDataRepresentation(forTypeIdentifier: UTType.excalidrawlibFile.identifier) { url, error in
                        if let error {
                            continuation.resume(throwing: error)
                            return
                        }
                        continuation.resume(returning: url)
                    }
                }
                guard data != nil else { continue }
                var library = try JSONDecoder().decode(ExcalidrawLibrary.self, from: data!)
                library.name = url!.deletingPathExtension().lastPathComponent
                librariesToImport.append(library)
            }
            
            await MainActor.run { [librariesToImport] in
                NotificationCenter.default.post(
                    name: .addLibrary,
                    object: librariesToImport
                )
            }
        } catch {
            libraryImportLogger.warning("Failed to import dropped library: \(error)")
        }
    }
}

struct ExcalidrawLibraryImportSheetView: View {
    @Environment(\.dismiss) var dismiss
    @Environment(\.alertToast) var alertToast
#if os(iOS)
    @Environment(\.containerHorizontalSizeClass) private var containerHorizontalSizeClass
#endif
    
    var libraries: [ExcalidrawLibrary]
    var validateBeforeImport: (() throws -> Void)? = nil
    var onCancel: (() -> Void)? = nil
    
    @State private var selectedItems: [UUID: Set<String>] = [:]
    @State private var pendingImport: LibraryImportPlan?
    @State private var isImporting = false

    private var selectionCount: Int {
        selectedItems.values.reduce(0) { $0 + $1.count }
    }
    
    var body: some View {
        sizedSheet
            .disabled(isImporting)
            .interactiveDismissDisabled(isImporting)
            .alert(
                pendingImport.map(confirmationTitle) ?? "",
                isPresented: Binding {
                    pendingImport != nil
                } set: { isPresented in
                    if !isPresented { pendingImport = nil }
                },
                presenting: pendingImport
            ) { plan in
                if !plan.updateNames.isEmpty {
                    Button(String(localized: "librariesImportUpdateExisting", defaultValue: "Update Existing"), role: .destructive) {
                        performImport(plan.requests, confirmMatches: false)
                    }
                }
                Button(String(localized: "librariesImportCreateNew", defaultValue: "Import as New")) {
                    let copies = plan.requests.map { LibraryImportRequest(library: $0.library, items: $0.items) }
                    performImport(copies, confirmMatches: false)
                }
                Button(String(localizable: .generalButtonCancel), role: .cancel) {}
            } message: { plan in
                Text(confirmationMessage(for: plan))
            }
            .onChange(of: libraries.map(\.id), initial: true) { _, ids in
                let incomingIDs = Set(ids)
                selectedItems = selectedItems.filter { incomingIDs.contains($0.key) }
                for library in libraries where selectedItems[library.id] == nil {
                    setSelection(true, for: library)
                }
            }
    }

    @ViewBuilder
    private var sizedSheet: some View {
#if os(iOS)
        if UIDevice.current.userInterfaceIdiom == .pad {
            if #available(iOS 18.0, *), containerHorizontalSizeClass != .compact {
                iPadSheet
                    .frame(idealWidth: 560, maxWidth: 600)
                    .presentationSizing(.fitted)
            } else {
                iPadSheet
            }
        } else {
            standardSheet
        }
#else
        standardSheet
#endif
    }

    private var standardSheet: some View {
        VStack(spacing: 10) {
            HStack(alignment: .lastTextBaseline) {
                Button(role: .cancel) {
                    onCancel?()
                    dismiss()
                } label: {
                    Label(.localizable(.generalButtonCancel), systemImage: "xmark")
                        .labelStyle(.iconOnly)
                }
                .modernButtonStyle(style: .glass, size: .large, shape: .circle)
                .keyboardShortcut(.cancelAction)

                Spacer()
                Text(.localizable(.librariesImportTitle))
                    .font(.largeTitle)
                Spacer()

                Toggle(.localizable(.librariesImportSelectAll), isOn: Binding {
                    libraries.allSatisfy(isFullySelected)
                } set: { isOn in
                    for library in libraries {
                        setSelection(isOn, for: library)
                    }
                })
            }

            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 160))], pinnedViews: [.sectionHeaders]) {
                    ForEach(libraries, id: \.id) { library in
                        Section {
                            ForEach(library.libraryItems, id: \.id) { item in
                                standardItemRow(item, libraryID: library.id)
                            }
                        } header: {
                            standardLibraryHeader(for: library)
                        }
                    }
                }
                .padding(.horizontal)
                .padding(.bottom)
            }
            .frame(minHeight: 300, maxHeight: 600)
            .background {
                let shape = RoundedRectangle(cornerRadius: 12)
                shape.stroke(.separator, lineWidth: 0.5)
                shape.fill(.regularMaterial)
            }

            HStack {
                if selectionCount > 0 {
                    Text(.localizable(.librariesImportSelectionsCount(selectionCount)))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }

                Spacer()

                if isImporting {
                    ProgressView().controlSize(.small)
                }

                Button {
                    importSelectedLibraries()
                } label: {
                    Text(.localizable(.librariesImportButtonImport))
                        .frame(width: 80)
                }
                .buttonStyle(.borderedProminent)
                .disabled(selectionCount == 0)
            }
            .controlSize(.large)
        }
        .padding(.vertical, 20)
        .padding(.horizontal, 40)
    }

    private func standardItemRow(_ item: ExcalidrawLibrary.Item, libraryID: UUID) -> some View {
        let isSelected = selectedItems[libraryID]?.contains(item.id) == true
        return Button {
            toggleSelection(of: item, in: libraryID)
        } label: {
            HStack(spacing: 6) {
                LibraryItemContentView(item: item, libraryID: libraryID, size: 40)
                VStack(alignment: .leading) {
                    Text(item.name)
                    Text(item.createdAt.formatted(.dateTime.year().month().day()))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
                .lineLimit(1)
                .truncationMode(.middle)

                Spacer()

                ZStack {
                    if isSelected {
                        Circle().fill(.green)
                        Circle().stroke(.green)
                    } else {
                        Circle().stroke(.primary)
                    }

                    Image(systemName: "checkmark")
                        .resizable()
                        .scaledToFit()
                        .font(.body.bold())
                        .padding(3)
                        .foregroundStyle(isSelected ? AnyShapeStyle(.white) : AnyShapeStyle(.primary))
                }
                .animation(.easeOut(duration: 0.15), value: isSelected)
                .padding(2)
                .frame(width: 18, height: 18)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private func standardLibraryHeader(for library: ExcalidrawLibrary) -> some View {
        VStack(spacing: 0) {
            HStack {
                Text(library.name ?? String(localizable: .generalUntitled))
                Text(.localizable(.librariesImportLibraryItemsCount(library.libraryItems.count)))
                    .foregroundStyle(.secondary)
                    .font(.footnote)

                Spacer()

                Toggle(.localizable(.librariesImportLibrarySelectAll), isOn: Binding {
                    isFullySelected(library)
                } set: { isOn in
                    setSelection(isOn, for: library)
                })
#if os(macOS)
                .toggleStyle(.checkbox)
#endif
            }
            Divider()
        }
        .padding(.top, 12)
        .background(.regularMaterial)
    }

#if os(iOS)
    private var iPadSheet: some View {
        VStack(spacing: 0) {
            header
                .padding(.horizontal, 24)
                .padding(.top, 18)
                .padding(.bottom, 10)

            previewViewport

            Divider()
                .padding(.top, 16)

            footer
                .padding(.horizontal, 24)
                .padding(.vertical, 12)
        }
    }

    private var header: some View {
        ZStack(alignment: .leading) {
            Text(.localizable(.librariesImportTitle))
                .font(.title2.weight(.semibold))
                .multilineTextAlignment(.center)
                .padding(.horizontal, 48)
                .frame(maxWidth: .infinity)
                .accessibilityAddTraits(.isHeader)

            Button(role: .cancel) {
                onCancel?()
                dismiss()
            } label: {
                Label(.localizable(.generalButtonCancel), systemImage: "xmark")
                    .labelStyle(.iconOnly)
            }
            .modernButtonStyle(style: .glass, shape: .circle)
            .keyboardShortcut(.cancelAction)
        }
    }

    @ViewBuilder
    private var previewViewport: some View {
        if containerHorizontalSizeClass == .compact {
            scrollableGrid
        } else {
            fittingGrid
        }
    }

    @ViewBuilder
    private var fittingGrid: some View {
        let itemCount = libraries.reduce(0) { $0 + $1.libraryItems.count }
        if itemCount <= 12, libraries.count <= 2 {
            ViewThatFits(in: .vertical) {
                previewGrid
                scrollableGrid
            }
            .frame(maxHeight: 420)
        } else {
            scrollableGrid
                .frame(idealHeight: 420, maxHeight: 420)
        }
    }

    private var scrollableGrid: some View {
        ScrollView {
            previewGrid
        }
        .scrollBounceBehavior(.basedOnSize)
    }

    private var previewGrid: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 108), spacing: 10)], spacing: 10) {
            ForEach(libraries, id: \.id) { library in
                Section {
                    ForEach(library.libraryItems, id: \.id) { item in
                        let isSelected = selectedItems[library.id]?.contains(item.id) == true
                        LibraryImportItemTile(item: item, libraryID: library.id, isSelected: isSelected) {
                            toggleSelection(of: item, in: library.id)
                        }
                    }
                } header: {
                    libraryHeader(for: library)
                }
            }
        }
        .padding(.horizontal, 24)
        .padding(.vertical, 2)
    }

    private func libraryHeader(for library: ExcalidrawLibrary) -> some View {
        let allSelected = isFullySelected(library)
        return HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(library.name ?? String(localizable: .generalUntitled))
                    .font(.headline)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Text(.localizable(.librariesImportLibraryItemsCount(library.libraryItems.count)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isHeader)

            Spacer(minLength: 0)

            if !library.libraryItems.isEmpty {
                selectAllButton(allSelected: allSelected) {
                    setSelection(!allSelected, for: library)
                }
            }
        }
        .padding(.top, 4)
    }

    private var footer: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(.localizable(.librariesImportSelectionsCount(selectionCount)))
                    .font(.subheadline.monospacedDigit())
                    .foregroundStyle(.secondary)

                if libraries.count > 1 {
                    let allSelected = libraries.allSatisfy(isFullySelected)
                    selectAllButton(allSelected: allSelected) {
                        for library in libraries {
                            setSelection(!allSelected, for: library)
                        }
                    }
                }
            }

            Spacer(minLength: 0)

            if isImporting {
                ProgressView()
                    .controlSize(.small)
            }

            Button {
                importSelectedLibraries()
            } label: {
                Text(.localizable(.librariesImportButtonImport))
            }
            .buttonStyle(.borderedProminent)
            .controlSize(.regular)
            .keyboardShortcut(.defaultAction)
            .disabled(selectionCount == 0)
        }
    }

    private func selectAllButton(allSelected: Bool, action: @escaping () -> Void) -> some View {
        let title = allSelected
            ? Text(String(localized: "librariesImportDeselectAll", defaultValue: "Deselect All"))
            : Text(.localizable(.librariesImportSelectAll))
        return Button {
            action()
        } label: {
            title
                .font(.subheadline.weight(.medium))
                .padding(.vertical, 8)
                .contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
    }
#endif

    private func toggleSelection(of item: ExcalidrawLibrary.Item, in libraryID: UUID) {
        if selectedItems[libraryID]?.contains(item.id) == true {
            selectedItems[libraryID]?.remove(item.id)
        } else {
            selectedItems[libraryID, default: []].insert(item.id)
        }
    }

    private func isFullySelected(_ library: ExcalidrawLibrary) -> Bool {
        library.libraryItems.allSatisfy { selectedItems[library.id]?.contains($0.id) == true }
    }

    private func setSelection(_ isSelected: Bool, for library: ExcalidrawLibrary) {
        selectedItems[library.id] = isSelected ? Set(library.libraryItems.map(\.id)) : []
    }

    private func confirmationTitle(for plan: LibraryImportPlan) -> String {
        if plan.updateNames.count == 1, let name = plan.updateNames.first {
            return String(localized: "librariesImportUpdateTitle", defaultValue: "Update “\(name)”?")
        }
        if !plan.updateNames.isEmpty {
            return String(localized: "librariesImportUpdateMultipleTitle", defaultValue: "Update existing libraries?")
        }
        return String(localized: "librariesImportAmbiguousTitle", defaultValue: "Library match is ambiguous")
    }

    private func confirmationMessage(for plan: LibraryImportPlan) -> String {
        guard !plan.updateNames.isEmpty else {
            return String(
                localized: "librariesImportAmbiguousMessage",
                defaultValue: "An existing library could not be identified uniquely. You can import the selected items as new libraries."
            )
        }
        var paragraphs: [String] = []
        if plan.updateNames.count > 1 {
            paragraphs.append(plan.updateNames.formatted(.list(type: .and)))
        }
        paragraphs.append(String(
            localized: "librariesImportReplaceHint",
            defaultValue: "Updating replaces all items in each matched library with the selected items."
        ))
        if plan.updateNames.count < plan.requests.count {
            paragraphs.append(String(
                localized: "librariesImportOtherCopiesHint",
                defaultValue: "Other selected libraries will be imported as new libraries."
            ))
        }
        return paragraphs.joined(separator: "\n\n")
    }

    private func importSelectedLibraries() {
        let requests = libraries.compactMap { library -> LibraryImportRequest? in
            guard let selected = selectedItems[library.id], !selected.isEmpty else { return nil }
            return LibraryImportRequest(library: library, items: library.libraryItems.filter { selected.contains($0.id) })
        }
        performImport(requests, confirmMatches: true)
    }

    private func performImport(_ requests: [LibraryImportRequest], confirmMatches: Bool) {
        guard !isImporting, !requests.isEmpty else { return }
        do {
            try validateBeforeImport?()
        } catch {
            alertToast(error)
            return
        }
        isImporting = true
        let context = PersistenceController.shared.container.newBackgroundContext()
        Task {
            defer { isImporting = false }
            do {
                if confirmMatches {
                    let plan = try await context.perform { try Library.planImport(requests, in: context) }
                    if !plan.updateNames.isEmpty || plan.hasAmbiguousMatches {
                        pendingImport = plan
                        return
                    }
                }
                try await context.perform {
                    try Library.importLibraries(requests, in: context)
                }
                dismiss()
            } catch {
                alertToast(error)
            }
        }
    }
}

#if os(iOS)
private struct LibraryImportItemTile: View {
    @Environment(\.colorScheme) private var colorScheme
    @ScaledMetric(relativeTo: .caption) private var height: CGFloat = 100

    let item: ExcalidrawLibrary.Item
    let libraryID: UUID
    let isSelected: Bool
    let onToggle: () -> Void

    private var itemName: String? {
        let name = item.name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, name != "Untitled", name != String(localizable: .generalUntitled) else { return nil }
        return name
    }

    var body: some View {
        Button {
            onToggle()
        } label: {
            let shape = RoundedRectangle(cornerRadius: 12)
            VStack(spacing: 4) {
                LibraryItemContentView(item: item, libraryID: libraryID, size: 64, colorScheme: colorScheme)
                    .accessibilityHidden(true)

                if let itemName {
                    Text(itemName)
                        .font(.caption)
                        .foregroundStyle(.primary)
                        .lineLimit(1)
                        .truncationMode(.middle)
                }
            }
            .padding(.horizontal, 8)
            .frame(maxWidth: .infinity)
            .frame(height: height)
            .background(isSelected ? Color.accentColor.opacity(0.08) : Color.primary.opacity(0.035), in: shape)
            .overlay {
                shape.strokeBorder(isSelected ? Color.accentColor.opacity(0.62) : Color.primary.opacity(0.12))
            }
            .overlay(alignment: .topTrailing) {
                selectionMark
                    .padding(8)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
            .contentShape(shape)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Text(itemName ?? String(localizable: .generalUntitled)))
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }

    @ViewBuilder
    private var selectionMark: some View {
        if isSelected {
            Image(systemName: "checkmark")
                .font(.system(size: 9, weight: .bold))
                .foregroundStyle(.white)
                .frame(width: 18, height: 18)
                .background(Color.accentColor, in: Circle())
        } else {
            Circle()
                .strokeBorder(Color.secondary.opacity(0.55))
                .frame(width: 18, height: 18)
        }
    }
}

#if DEBUG
#Preview("Small library import") {
    libraryImportPreview(itemCount: 7)
}

#Preview("Large library import") {
    libraryImportPreview(itemCount: 30)
}

@MainActor
private func libraryImportPreview(itemCount: Int) -> some View {
    let symbols = ["shippingbox", "cylinder", "square.3.layers.3d", "chart.bar", "doc.text", "safari", "rectangle.inset.filled"]
    let items = (0..<itemCount).map { index in
        ExcalidrawLibrary.Item(
            id: String(index), status: .published, createdAt: .distantPast,
            name: index == 1 ? "Database" : "Untitled", elements: []
        )
    }
    let library = ExcalidrawLibrary(name: "software-architecture", type: "excalidrawlib", version: 2, source: nil, libraryItems: items)
    for (index, item) in items.enumerated() {
        let renderer = ImageRenderer(content:
            Image(systemName: symbols[index % symbols.count])
                .font(.system(size: 44))
                .foregroundStyle(index.isMultiple(of: 2) ? Color.indigo : Color.teal)
        )
        guard let image = renderer.uiImage else { continue }
        let source = LibraryItemPreviewSource(item: item, libraryID: library.id)
        for colorScheme in [ColorScheme.light, .dark] {
            let cacheKey = LibraryItemPreviewCache.cacheKey(forID: source.id, colorScheme: colorScheme)
            LibraryItemPreviewCache.shared.setObject(image, forKey: cacheKey)
        }
    }
    return ExcalidrawLibraryImportSheetView(libraries: [library], validateBeforeImport: { throw CancellationError() })
        .environment(AppPreference())
        .environment(ExportState())
}
#endif
#endif
