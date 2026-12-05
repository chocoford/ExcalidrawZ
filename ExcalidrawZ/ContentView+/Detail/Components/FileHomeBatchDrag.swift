import SwiftUI
import UniformTypeIdentifiers

extension UTType {
    static let excalidrawLibraryFileBatch = UTType(exportedAs: "com.chocoford.excalidraw.library-file-batch")
    static let excalidrawLinkedFileBatch = UTType(exportedAs: "com.chocoford.excalidraw.linked-file-batch")
}

struct FileHomeBatchDrop {
    let type: UTType
    let perform: @MainActor ([URL]) async -> Void

    func load(from provider: NSItemProvider) {
        provider.loadDataRepresentation(forTypeIdentifier: type.identifier) { data, _ in
            guard let data, let urls = try? JSONDecoder().decode([URL].self, from: data), urls.count > 1 else { return }
            Task { await perform(urls) }
        }
    }

    static func itemProvider(urls: [URL], type: UTType) -> NSItemProvider {
        let provider = NSItemProvider()
        // A batch is only accepted by the matching in-app folder target.
        provider.registerDataRepresentation(forTypeIdentifier: type.identifier, visibility: .ownProcess) { complete in
            do { complete(try JSONEncoder().encode(urls), nil) }
            catch { complete(nil, error) }
            return nil
        }
        return provider
    }
}

#if os(macOS)
struct FileHomeBatchDragPreview: View {
    let file: FileState.ActiveFile
    let count: Int

    var body: some View {
        FileHomeItemView(file: file, interactionMode: .presentationOnly, coverMode: .cachedOnly)
            .frame(width: 180)
            .background {
                RoundedRectangle(cornerRadius: FileHomeItemView.roundedCornerRadius)
                    .fill(.background)
            }
            .background {
                ForEach((1..<min(count, 4)).reversed(), id: \.self) { depth in
                    RoundedRectangle(cornerRadius: FileHomeItemView.roundedCornerRadius)
                        .fill(.background)
                        .strokeBorder(.separator)
                        .offset(x: CGFloat(depth) * 5, y: CGFloat(depth) * 5)
                }
            }
            .overlay(alignment: .topTrailing) {
                Text(count.formatted())
                    .font(.caption.bold().monospacedDigit())
                    .foregroundStyle(.white)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 4)
                    .background(Color.accentColor, in: Capsule())
                    .offset(x: 5, y: -5)
            }
            .padding(15)
    }
}
#endif
