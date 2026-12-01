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

    func decode(_ content: Data, id: String? = nil) throws -> ExcalidrawFile {
        try Task.checkCancellation()
        return try ExcalidrawFile(data: content, id: id)
    }

    func visibleElementCount(in content: Data) throws -> Int {
        try decode(content).elements.reduce(into: 0) { count, element in
            if !element.isDeleted { count += 1 }
        }
    }
}
 
