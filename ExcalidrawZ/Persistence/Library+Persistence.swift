//
//  Library+Persistence.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/9/3.
//

import SwiftUI
import CoreData

struct LibraryImportRequest: Sendable {
    let library: ExcalidrawLibrary
    let items: [ExcalidrawLibrary.Item]
    var replacementID: NSManagedObjectID? = nil
}

struct LibraryImportPlan: Sendable {
    var requests: [LibraryImportRequest]
    var updateNames: [String]
    var hasAmbiguousMatches: Bool
}

extension Library {
    private var importIdentity: LibraryImportIdentity {
        let itemIDs = items?.allObjects.compactMap { ($0 as? LibraryItem)?.id } ?? []
        return LibraryImportIdentity(name: name, itemIDs: itemIDs)
    }

    convenience init(name: String, context: NSManagedObjectContext) {
        self.init(context: context)
        self.id = UUID()
        self.createdAt = Date()
        self.name = name
        self.source = "https://excalidraw.com"
        self.version = 2
        self.items = []
    }

    static func planImport(_ requests: [LibraryImportRequest], in context: NSManagedObjectContext) throws -> LibraryImportPlan {
        let libraries = try context.fetch(NSFetchRequest<Library>(entityName: "Library"))
        let candidates = libraries.map { (library: $0, identity: $0.importIdentity) }
        var proposedTargets: [Library?] = []
        var ambiguous = false

        for request in requests {
            let identity = LibraryImportIdentity(name: request.library.name, itemIDs: request.library.libraryItems.map(\.id))
            let ranked = candidates.compactMap { candidate -> (library: Library, score: Int)? in
                guard let match = identity.match(candidate.identity) else { return nil }
                return (candidate.library, match.rawValue)
            }
            guard let best = ranked.map({ $0.score }).max() else {
                proposedTargets.append(nil)
                continue
            }
            let matches = ranked.filter { $0.score == best }
            ambiguous = ambiguous || matches.count > 1
            proposedTargets.append(matches.count == 1 ? matches.first?.library : nil)
        }

        let targetCounts = Dictionary(proposedTargets.compactMap { $0 }.map { ($0.objectID, 1) }, uniquingKeysWith: +)
        var plan = LibraryImportPlan(requests: requests, updateNames: [], hasAmbiguousMatches: ambiguous)
        for (index, target) in proposedTargets.enumerated() {
            plan.requests[index].replacementID = nil
            guard let target else { continue }
            guard targetCounts[target.objectID] == 1 else {
                plan.hasAmbiguousMatches = true
                continue
            }
            plan.requests[index].replacementID = target.objectID
            plan.updateNames.append(target.name ?? String(localizable: .generalUntitled))
        }
        return plan
    }

    static func importLibraries(_ requests: [LibraryImportRequest], in context: NSManagedObjectContext) throws {
        let updates = requests.filter { $0.replacementID != nil }
        if !updates.isEmpty {
            let currentPlan = try planImport(updates, in: context)
            guard currentPlan.requests.map(\.replacementID) == updates.map(\.replacementID) else {
                throw LibraryImportError.replacementUnavailable
            }
        }

        let encoder = JSONEncoder()
        do {
            for request in requests {
                guard let version = Int32(exactly: request.library.version) else {
                    throw CocoaError(.fileReadCorruptFile)
                }
                let library: Library
                if let replacementID = request.replacementID {
                    guard let existing = try? context.existingObject(with: replacementID) as? Library,
                          !existing.isDeleted else {
                        throw LibraryImportError.replacementUnavailable
                    }
                    library = existing
                    for case let item as LibraryItem in existing.items?.allObjects ?? [] {
                        context.delete(item)
                    }
                } else {
                    library = Library(context: context)
                    library.id = UUID()
                    library.createdAt = Date()
                    library.name = request.library.name
                }

                library.source = request.library.source
                library.type = request.library.type
                library.version = version
                for item in request.items {
                    let libraryItem = LibraryItem(context: context)
                    libraryItem.id = item.id
                    libraryItem.name = item.name
                    libraryItem.createdAt = item.createdAt
                    libraryItem.status = item.status.rawValue
                    libraryItem.elements = try encoder.encode(item.elements)
                    libraryItem.library = library
                }
            }
            try context.save()
        } catch {
            context.rollback()
            throw error
        }
    }
    
    static func getPersonalLibrary(context: NSManagedObjectContext) throws -> Library {
        let personalLibraryName = String(localizable: .librariesPersonalLibraryName)
        let fetchRequest = NSFetchRequest<Library>(entityName: "Library")
        fetchRequest.predicate = NSPredicate(
            format: "name = %@",
            personalLibraryName
        )
        fetchRequest.fetchLimit = 1
        let results = try context.fetch(fetchRequest)
        
        if let library = results.first {
            return library
        } else {
            let library = Library(name: personalLibraryName, context: context)
            try context.save()
            return library
        }
    }
}

private enum LibraryImportError: LocalizedError {
    case replacementUnavailable

    var errorDescription: String? {
        String(localized: "librariesImportReplacementUnavailable", defaultValue: "The library match changed. Try importing again.")
    }
}
