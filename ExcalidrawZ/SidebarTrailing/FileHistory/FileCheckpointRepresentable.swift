//
//  FileCheckpointRepresentable.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2/25/25.
//

import Foundation
import CoreData

protocol FileCheckpointRepresentable: Equatable, Identifiable, NSManagedObject {
    var fileID: String? { get }
    var updatedAt: Date? { get }
    var filename: String? { get }
    var content: Data? { get }

    // AI-history fields. Both Core Data entities auto-generate these
    // via the schema; message/checkpoint ownership lives in
    // AIMessageCheckpointLink instead of on checkpoint rows.
    var source: String? { get set }
    var historyDescription: String? { get set }
}

extension FileCheckpoint: FileCheckpointRepresentable {
    var fileID: String? {
        file?.id?.uuidString
    }
}

extension LocalFileCheckpoint: FileCheckpointRepresentable {
    var filename: String? {
        url?.deletingPathExtension().lastPathComponent
    }
    var fileID: String? { nil }
}

/// Serializes full checkpoint decoding away from the main actor.
actor FileCheckpointContentDecoder {
    static let shared = FileCheckpointContentDecoder()

    private struct ElementSummary: Decodable {
        let isDeleted: Bool
    }

    private struct CheckpointSummary: Decodable {
        let elements: [ElementSummary]
    }

    func decode(_ content: Data, id: String? = nil) throws -> ExcalidrawFile {
        try Task.checkCancellation()
        return try ExcalidrawFile(data: content, id: id)
    }

    func visibleElementCount(in content: Data) throws -> Int {
        try Task.checkCancellation()
        let summary = try JSONDecoder().decode(CheckpointSummary.self, from: content)
        return summary.elements.reduce(into: 0) { count, element in
            if !element.isDeleted { count += 1 }
        }
    }

    func decodePreview(_ content: Data, id: String? = nil) throws -> (file: ExcalidrawFile, elementCount: Int) {
        let file = try decode(content, id: id)
        let elementCount = file.elements.reduce(into: 0) { count, element in
            if !element.isDeleted { count += 1 }
        }
        return (file, elementCount)
    }
}
 
