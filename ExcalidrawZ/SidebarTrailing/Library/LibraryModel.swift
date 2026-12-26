//
//  ExcalidrawLibraryModel.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/9/4.
//

import Foundation

struct ExcalidrawLibrary: Codable, Hashable, Sendable {
    var id: UUID = UUID()
    var name: String?
    var type: String
    var version: Int
    var source: String?
    var libraryItems: [Item]
    
    enum CodingKeys: String, CodingKey {
        case type, version, source, libraryItems, library
    }
    
    init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        self.id = UUID()
        self.name = nil
        self.type = try container.decode(String.self, forKey: .type)
        self.version = try container.decode(Int.self, forKey: .version)
        switch self.version {
            case 1:
                let items = try container.decode([[ExcalidrawElement]].self, forKey: .library)
                self.libraryItems = items.map{
                    Item(id: UUID().uuidString, status: .published, createdAt: .now, name: String(localizable: .generalUntitled), elements: $0)
                }
            default:
                self.source = try container.decode(String.self, forKey: .source)
                self.libraryItems = try container.decode([Item].self, forKey: .libraryItems)
        }
        
    }
    
    init(id: UUID = UUID(), name: String? = nil, type: String, version: Int, source: String?, libraryItems: [Item]) {
        self.id = id
        self.name = name
        self.type = type
        self.version = version
        self.source = source
        self.libraryItems = libraryItems
    }
    
    func encode(to encoder: any Encoder) throws {
        var container = encoder.container(keyedBy: CodingKeys.self)
        try container.encode(self.type, forKey: .type)
        try container.encode(self.version, forKey: .version)
        try container.encodeIfPresent(self.source, forKey: .source)
        switch self.version {
            case 1:
                try container.encode(self.libraryItems.map{$0.elements}, forKey: .library)
            default:
                try container.encode(self.libraryItems, forKey: .libraryItems)
        }
    }
    
    struct Item: Codable, Hashable, Sendable {
        enum Status: String, Codable, Sendable {
            case published = "published"
            case unpublished = "unpublished"
        }
        
        var id: String
        var status: Status
        var createdAt: Date
        var name: String
        var elements: [ExcalidrawElement]
        
        var content: Data?
        
        enum CodingKeys: String, CodingKey {
            case id, status, name, elements
            case createdAt = "created"
        }
        
        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            
            self.id = try container.decode(String.self, forKey: .id)
            self.status = try container.decode(Status.self, forKey: .status)
            let ts = try container.decode(Int.self, forKey: .createdAt)
            self.createdAt = Date(timeIntervalSince1970: Double(ts) / 1000)
            self.name = try container.decodeIfPresent(String.self, forKey: .name) ?? String(localizable: .generalUntitled)
            self.elements = try container.decode([ExcalidrawElement].self, forKey: .elements)
        }
        
        init(id: String, status: Status, createdAt: Date, name: String, elements: [ExcalidrawElement]) {
            self.id = id
            self.status = status
            self.createdAt = createdAt
            self.name = name
            self.elements = elements
        }
        
        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            try container.encode(self.id, forKey: .id)
            try container.encode(self.status, forKey: .status)
            try container.encode(Int(self.createdAt.timeIntervalSince1970 * 1000), forKey: .createdAt)
            try container.encode(self.name, forKey: .name)
            try container.encode(self.elements, forKey: .elements)
        }
        
    }
}

struct LibraryImportIdentity {
    enum Match: Int {
        case sameName
        case mostlySameItems
        case sameNameAndSharedItems
        case sameItems
        case sameNameAndItems
    }

    private let name: String
    private let itemIDs: Set<String>

    init(name: String?, itemIDs: [String]) {
        self.name = name?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        self.itemIDs = Set(itemIDs.filter { !$0.isEmpty })
    }

    func match(_ candidate: Self) -> Match? {
        let sameName = !name.isEmpty && name == candidate.name
        if !itemIDs.isEmpty, itemIDs == candidate.itemIDs {
            if sameName { return .sameNameAndItems }
            // A single item can be reused in an unrelated library.
            if itemIDs.count > 1 { return .sameItems }
        }

        let sharedItemCount = itemIDs.intersection(candidate.itemIDs).count
        if sameName {
            return sharedItemCount > 0 ? .sameNameAndSharedItems : .sameName
        }
        if sharedItemCount > 1, sharedItemCount > max(itemIDs.count, candidate.itemIDs.count) / 2 {
            return .mostlySameItems
        }
        return nil
    }
}
