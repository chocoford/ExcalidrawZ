import Foundation

struct BackupRecord: Identifiable, Hashable, Sendable {
    let url: URL
    let date: Date?

    var id: URL { url }
}

struct BackupFolderItem: Identifiable, Sendable {
    let url: URL
    let name: String
    let isDirectory: Bool

    var id: URL { url }

    static func drawingName(for url: URL) -> String {
        let nameURL = url.deletingPathExtension()
        return url.pathExtension != "excalidraw" && nameURL.pathExtension == "excalidraw"
            ? nameURL.deletingPathExtension().lastPathComponent
            : nameURL.lastPathComponent
    }
}

struct BackupFolderTree {
    struct Row: Identifiable {
        let item: BackupFolderItem
        let depth: Int

        var id: URL { item.id }
    }

    private let roots: [BackupFolderItem]
    private var childrenByFolder: [URL: [BackupFolderItem]] = [:]
    private(set) var expandedFolders: Set<URL>
    private(set) var rows: [Row] = []

    init(roots: [BackupFolderItem] = []) {
        self.roots = roots
        expandedFolders = Set(roots.filter(\.isDirectory).map(\.url))
        updateRows()
    }

    func needsChildren(for folder: URL) -> Bool {
        expandedFolders.contains(folder) && childrenByFolder[folder] == nil
    }

    mutating func setExpanded(_ expanded: Bool, for folder: URL) {
        if expanded {
            expandedFolders.insert(folder)
        } else {
            expandedFolders.remove(folder)
        }
        updateRows()
    }

    mutating func load(_ children: [BackupFolderItem], for folder: URL) {
        childrenByFolder[folder] = children
        updateRows()
    }

    private mutating func updateRows() {
        var visible: [Row] = []
        func append(_ items: [BackupFolderItem], depth: Int) {
            for item in items {
                visible.append(Row(item: item, depth: depth))
                if expandedFolders.contains(item.url), let children = childrenByFolder[item.url] {
                    append(children, depth: depth + 1)
                }
            }
        }
        append(roots, depth: 0)
        rows = visible
    }
}

enum BackupBrowserData {
    static func records() async throws -> [BackupRecord] {
        try await read {
#if os(macOS)
            let dateKey = URLResourceKey.creationDateKey
#else
            let dateKey = URLResourceKey.contentModificationDateKey
#endif
            let keys: Set<URLResourceKey> = [.isDirectoryKey, dateKey]
            let urls = try FileManager.default.contentsOfDirectory(
                at: getBackupsDir(), includingPropertiesForKeys: Array(keys), options: .skipsHiddenFiles
            )
            return try urls.compactMap { url -> BackupRecord? in
                try Task.checkCancellation()
                guard let values = try? url.resourceValues(forKeys: keys), values.isDirectory == true else { return nil }
#if os(macOS)
                return BackupRecord(url: url, date: values.creationDate)
#else
                guard let date = values.contentModificationDate else { return nil }
                return BackupRecord(url: url, date: date)
#endif
            }.sorted { left, right in
                let leftDate = left.date ?? .distantPast
                let rightDate = right.date ?? .distantPast
                if leftDate != rightDate { return leftDate > rightDate }
                return left.url.lastPathComponent > right.url.lastPathComponent
            }
        }
    }

    static func contents(of directory: URL) async throws -> [BackupFolderItem] {
        try await read {
            let keys: Set<URLResourceKey> = [.isDirectoryKey, .isRegularFileKey, .isSymbolicLinkKey]
            let urls = try FileManager.default.contentsOfDirectory(
                at: directory, includingPropertiesForKeys: Array(keys), options: .skipsHiddenFiles
            )
            return try urls.compactMap { url -> BackupFolderItem? in
                try Task.checkCancellation()
                guard let values = try? url.resourceValues(forKeys: keys), values.isSymbolicLink != true else { return nil }
                if values.isDirectory == true {
                    return BackupFolderItem(url: url, name: url.lastPathComponent, isDirectory: true)
                }
                guard values.isRegularFile == true, LinkedFolderScanner.isDrawing(url) else { return nil }
                return BackupFolderItem(url: url, name: BackupFolderItem.drawingName(for: url), isDirectory: false)
            }.sorted { left, right in
                if left.isDirectory != right.isDirectory { return left.isDirectory }
                let order = left.name.localizedStandardCompare(right.name)
                if order != .orderedSame { return order == .orderedAscending }
                return left.url.lastPathComponent < right.url.lastPathComponent
            }
        }
    }

    static func drawingSize(in backup: URL) async throws -> Int {
        try await read {
            let keys: Set<URLResourceKey> = [.isRegularFileKey, .fileSizeKey]
            guard let items = FileManager.default.enumerator(
                at: backup, includingPropertiesForKeys: Array(keys), options: .skipsHiddenFiles
            ) else {
                throw CocoaError(.fileReadUnknown)
            }
            var total = 0
            for case let url as URL in items {
                try Task.checkCancellation()
                guard LinkedFolderScanner.isDrawing(url),
                      let values = try? url.resourceValues(forKeys: keys), values.isRegularFile == true else { continue }
                total += values.fileSize ?? 0
            }
            return total
        }
    }

    private static func read<Value: Sendable>(_ operation: @escaping @Sendable () throws -> Value) async throws -> Value {
        let task = Task.detached(priority: .utility, operation: operation)
        return try await withTaskCancellationHandler {
            try await task.value
        } onCancel: {
            task.cancel()
        }
    }
}
