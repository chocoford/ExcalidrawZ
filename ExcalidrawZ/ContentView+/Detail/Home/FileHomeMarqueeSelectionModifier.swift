#if os(macOS)
import AppKit
import SwiftUI

struct FileHomeMarqueeCardBounds: PreferenceKey {
    static let defaultValue: [FileState.ActiveFile: Anchor<CGRect>] = [:]

    static func reduce(value: inout Value, nextValue: () -> Value) {
        value.merge(nextValue(), uniquingKeysWith: { _, latest in latest })
    }
}

struct FileHomeMarqueeSelectionModifier: ViewModifier {
    @Environment(FileState.self) private var fileState
    @GestureState private var isDragging = false
    @State private var drag: Drag?

    let background: AnyView?

    private struct Drag {
        let initialSelection: [FileState.ActiveFile]
        let togglesSelection: Bool
        var rect: CGRect
    }

    func body(content: Content) -> some View {
        content
            .backgroundPreferenceValue(FileHomeMarqueeCardBounds.self) { cardBounds in
                GeometryReader { geometry in
                    background
                        // The background receives blank-area drags. Cards and header controls
                        // keep their own gestures, including the existing file drag and drop.
                        .highPriorityGesture(selectionGesture(cardBounds: cardBounds, geometry: geometry))
                }
            }
            .overlay(alignment: .topLeading) {
                if let rect = drag?.rect {
                    Rectangle()
                        .fill(Color.accentColor.opacity(0.14))
                        .overlay { Rectangle().strokeBorder(Color.accentColor.opacity(0.8)) }
                        .frame(width: rect.width, height: rect.height)
                        .position(x: rect.midX, y: rect.midY)
                        .allowsHitTesting(false)
                        .accessibilityHidden(true)
                }
            }
            .onChange(of: isDragging) { _, isDragging in
                if !isDragging { drag = nil }
            }
    }

    private func selectionGesture(
        cardBounds: FileHomeMarqueeCardBounds.Value,
        geometry: GeometryProxy
    ) -> some Gesture {
        DragGesture(minimumDistance: 4)
            .updating($isDragging) { _, isDragging, _ in isDragging = true }
            .onChanged { value in
                if drag == nil {
                    let flags = NSEvent.modifierFlags
                    let extendsSelection = flags.contains(.shift) || flags.contains(.command)
                    drag = Drag(initialSelection: extendsSelection ? fileState.selectedFileCards : [],
                                togglesSelection: flags.contains(.command), rect: .zero)
                }
                updateSelection(value, cardBounds: cardBounds, geometry: geometry)
            }
            .onEnded { value in
                updateSelection(value, cardBounds: cardBounds, geometry: geometry)
                drag = nil
            }
    }

    private func updateSelection(
        _ value: DragGesture.Value,
        cardBounds: FileHomeMarqueeCardBounds.Value,
        geometry: GeometryProxy
    ) {
        guard var drag else { return }
        drag.rect = FileHomeMarquee.rect(from: value.startLocation, to: value.location)
        self.drag = drag
        let hits = cardBounds.compactMap { file, anchor -> (FileState.ActiveFile, CGRect)? in
            let frame = geometry[anchor]
            return FileHomeMarquee.intersects(drag.rect, card: frame) ? (file, frame) : nil
        }
        .sorted { lhs, rhs in
            lhs.1.minY != rhs.1.minY ? lhs.1.minY < rhs.1.minY : lhs.1.minX < rhs.1.minX
        }
        .map(\.0)

        fileState.applyMarqueeSelection(FileHomeMarquee.selection(
            startingWith: drag.initialSelection, hits: hits, toggling: drag.togglesSelection
        ))
    }
}

enum FileHomeMarquee {
    static func rect(from start: CGPoint, to end: CGPoint) -> CGRect {
        CGRect(x: min(start.x, end.x), y: min(start.y, end.y),
               width: max(1, abs(start.x - end.x)), height: max(1, abs(start.y - end.y)))
    }

    static func intersects(_ rect: CGRect, card: CGRect) -> Bool {
        !rect.intersection(card).isEmpty
    }

    static func selection<Item: Hashable>(startingWith initial: [Item], hits: [Item], toggling: Bool) -> [Item] {
        let initialItems = Set(initial)
        if toggling {
            let hitItems = Set(hits)
            return initial.filter { !hitItems.contains($0) } + hits.filter { !initialItems.contains($0) }
        }
        return initial + hits.filter { !initialItems.contains($0) }
    }
}

private extension FileState {
    var selectedFileCards: [ActiveFile] {
        selectedFiles.map(ActiveFile.file) + selectedLocalFiles.map(ActiveFile.localFile)
            + selectedTemporaryFiles.map(ActiveFile.temporaryFile) + selectedCloudStorageFiles.map(ActiveFile.cloudStorageFile)
    }

    func applyMarqueeSelection(_ cards: [ActiveFile]) {
        updateMarqueeSelection(cards.compactMap { if case .file(let file) = $0 { file } else { nil } },
                               selection: \.selectedFiles, anchor: \.selectedStartFile)
        updateMarqueeSelection(cards.compactMap { if case .localFile(let url) = $0 { url } else { nil } },
                               selection: \.selectedLocalFiles, anchor: \.selectedStartLocalFile)
        updateMarqueeSelection(cards.compactMap { if case .temporaryFile(let url) = $0 { url } else { nil } },
                               selection: \.selectedTemporaryFiles, anchor: \.selectedStartTemporaryFile)
        updateMarqueeSelection(cards.compactMap { if case .cloudStorageFile(let file) = $0 { file } else { nil } },
                               selection: \.selectedCloudStorageFiles, anchor: \.selectedStartCloudStorageFile)
    }

    private func updateMarqueeSelection<Item: Hashable>(
        _ items: [Item], selection: ReferenceWritableKeyPath<FileState, Set<Item>>,
        anchor: ReferenceWritableKeyPath<FileState, Item?>
    ) {
        let selected = Set(items)
        if self[keyPath: selection] != selected { self[keyPath: selection] = selected }
        let previous = self[keyPath: anchor]
        if previous.map(selected.contains) != true, previous != items.first {
            self[keyPath: anchor] = items.first
        }
    }
}
#endif
