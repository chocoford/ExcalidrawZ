import Foundation
import UniformTypeIdentifiers

/// Records an unlock-only snapshot until the day's regular backup is installed.
/// Snapshots written by older versions have no progress file and count as complete.
struct BackupSnapshotProgress: Codable {
    var dailyBackupCompleted: Bool
    var unlockedFilePaths: [String: [String]] = [:]

    private static let filename = ".backup-progress.json"

    static func load(from snapshot: URL) throws -> Self? {
        do {
            let data = try Data(contentsOf: snapshot.appendingPathComponent(filename))
            let progress = try JSONDecoder().decode(Self.self, from: data)
            guard progress.unlockedFilePaths.values.allSatisfy({ path in
                path.first == "Cloud" && path.last?.hasSuffix(".excalidraw") == true &&
                path.allSatisfy { !$0.isEmpty && $0 != "." && $0 != ".." && !$0.contains("/") }
            }) else {
                throw CocoaError(.fileReadCorruptFile)
            }
            return progress
        } catch let error as NSError
            where error.domain == NSCocoaErrorDomain && error.code == CocoaError.fileReadNoSuchFile.rawValue {
            return nil
        }
    }

    func save(to snapshot: URL) throws {
        try JSONEncoder().encode(self).write(
            to: snapshot.appendingPathComponent(Self.filename), options: .atomic
        )
    }

    mutating func discardMissingUnlockedDrawings(in snapshot: URL) {
        unlockedFilePaths = unlockedFilePaths.filter { _, path in
            FileManager.default.fileExists(atPath: path.reduce(snapshot) { $0.appendingPathComponent($1) }.path)
        }
    }

    static func availableDrawingURL(
        named name: String, in directory: URL, reservedNames: Set<String> = []
    ) -> URL {
        let fileManager = FileManager.default
        var destination = directory.appendingPathComponent(name).appendingPathExtension("excalidraw")
        var suffix = 1
        while fileManager.fileExists(atPath: destination.path) || reservedNames.contains(destination.lastPathComponent) {
            destination = directory.appendingPathComponent("\(name) (\(suffix))").appendingPathExtension("excalidraw")
            suffix += 1
        }
        return destination
    }

    static func writeUnlockedDrawing(
        id: UUID,
        name: String,
        groupPath: [String],
        in snapshot: URL,
        replacingExisting: Bool = false,
        content: () async -> Data
    ) async throws -> Bool {
        let fileManager = FileManager.default
        let snapshotExists = fileManager.fileExists(atPath: snapshot.path)
        let workingSnapshot = snapshotExists ? snapshot : snapshot.deletingLastPathComponent()
            .appendingPathComponent(".\(snapshot.lastPathComponent)-staging.\(UUID())", conformingTo: .directory)
        defer {
            if !snapshotExists { try? fileManager.removeItem(at: workingSnapshot) }
        }

        var progress = try load(from: workingSnapshot) ?? .init(dailyBackupCompleted: snapshotExists)
        let fileID = id.uuidString
        let destination: URL
        let reservedPath = progress.unlockedFilePaths[fileID]
        if let path = reservedPath {
            destination = path.reduce(workingSnapshot) { $0.appendingPathComponent($1) }
            if !replacingExisting, fileManager.fileExists(atPath: destination.path) { return false }
        } else {
            let parentPath = ["Cloud"] + groupPath
            let directory = parentPath.reduce(workingSnapshot) { $0.appendingPathComponent($1, conformingTo: .directory) }
            let reservedNames = Set(progress.unlockedFilePaths.values.compactMap { path in
                path.dropLast().elementsEqual(parentPath) ? path.last : nil
            })
            destination = availableDrawingURL(named: name, in: directory, reservedNames: reservedNames)
            progress.unlockedFilePaths[fileID] = parentPath + [destination.lastPathComponent]
        }

        try Task.checkCancellation()
        let plaintext = await content()
        try Task.checkCancellation()
        let encrypted = try EncryptedBackupService.encrypt(plaintext)
        try Task.checkCancellation()
        try fileManager.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        // Reserve the filename before writing. If a write fails, retry the same
        // path and treat the drawing as backed up only once its file exists.
        if reservedPath == nil { try progress.save(to: workingSnapshot) }
        do {
            try encrypted.write(to: destination, options: .atomic)
        } catch {
            if reservedPath == nil {
                progress.unlockedFilePaths[fileID] = nil
                try? progress.save(to: workingSnapshot)
            }
            throw error
        }
        if !snapshotExists {
            try fileManager.moveItem(at: workingSnapshot, to: snapshot)
        }
        return true
    }
}
