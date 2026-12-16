//
//  Utils.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2022/12/26.
//

import Foundation
import SwiftUI
import CoreData
import Logging
#if canImport(AppKit)
import AppKit
#endif

import WebKit

private let utilitiesLogger = Logger(label: "Utilities")

func loadResource<T: Decodable>(_ filename: String) -> T {
    let data: Data

    guard let file = Bundle.main.url(forResource: filename, withExtension: nil)
        else {
            fatalError("Couldn't find \(filename) in main bundle.")
    }

    do {
        data = try Data(contentsOf: file)
    } catch {
        fatalError("Couldn't load \(filename) from main bundle:\n\(error)")
    }

    do {
        let decoder = JSONDecoder()
        return try decoder.decode(T.self, from: data)
    } catch {
        fatalError("Couldn't parse \(filename) as \(T.self):\n\(error.localizedDescription)")
    }
}


func getBackupsDir() throws -> URL {
    let filemanager = FileManager.default
    let supportDir = try filemanager.url(for: .applicationSupportDirectory, in: .userDomainMask, appropriateFor: nil, create: true)
    let backupsDir = supportDir.appendingPathComponent("backups", conformingTo: .directory)
    try filemanager.createDirectory(at: backupsDir, withIntermediateDirectories: true)
    return backupsDir
}

func backupDateFormatter() -> DateFormatter {
    let formatter = DateFormatter()
    formatter.dateFormat = "yyyy-MM-dd"
    return formatter
}

@discardableResult
func backupFiles(
    context: NSManagedObjectContext,
    date: Date = .now
) async throws -> Bool {
    try await BackupCoordinator.backupDay(context: context, date: date)
}

func writeDailyBackup(
    context: NSManagedObjectContext,
    date: Date,
    refreshUnlocked: Bool = false,
    reportProgress: BackupProgressHandler? = nil
) async throws -> Bool {
    let fileManager = FileManager.default
    let backupsDir = try getBackupsDir()

    let today = date
    let formatter = backupDateFormatter()
    let backupFolderName = formatter.string(from: today)
    let exportURL = backupsDir.appendingPathComponent(backupFolderName, conformingTo: .directory)
    let existingBackupExists = fileManager.fileExists(atPath: exportURL.path)
    var snapshotProgress = try BackupSnapshotProgress.load(from: exportURL)
    if existingBackupExists, snapshotProgress?.dailyBackupCompleted != false {
        guard refreshUnlocked else { return false }
        let candidates = await protectedCloudBackupCandidates(from: snapshotProgress)
        guard !candidates.isEmpty else { return false }
        let groups = try await cloudBackupGroups(context: context)
        let drawings = protectedCloudBackupDrawings(in: groups, candidates: candidates)
        let backupProgress = reportProgress.map { BackupProgress(drawings: drawings.count, report: $0) }
        let didBackUp = try await refreshProtectedCloudBackups(
            in: exportURL, context: context, drawings: drawings, progress: backupProgress
        )
        backupProgress?.finishBackup()
        return didBackUp
    }

    let groups: [CloudBackupGroup]
    do {
        groups = try await cloudBackupGroups(context: context)
    } catch is CancellationError {
        throw CancellationError()
    } catch {
#if os(iOS)
        throw error
#else
        groups = []
        utilitiesLogger.warning("Failed to prepare cloud backup: \(error)")
#endif
    }
    let linkedContext = PersistenceController.shared.container.newBackgroundContext()
    let linkedPlans: [LinkedFolderBackupPlan]
    do {
        linkedPlans = try await linkedFolderBackupPlans(context: linkedContext)
    } catch is CancellationError {
        throw CancellationError()
    } catch {
#if os(iOS)
        throw error
#else
        linkedPlans = []
        utilitiesLogger.warning("Failed to prepare linked folder backup: \(error)")
#endif
    }

    let candidates = refreshUnlocked ? await protectedCloudBackupCandidates(from: snapshotProgress) : []
    let protectedDrawings = protectedCloudBackupDrawings(in: groups, candidates: candidates)
    let drawingCount = groups.reduce(0) { $0 + $1.files.count }
        + linkedPlans.reduce(0) { $0 + $1.drawingPaths.count }
        + protectedDrawings.count
    let backupProgress = reportProgress.map { BackupProgress(drawings: drawingCount, report: $0) }

    let workingExportURL = backupsDir.appendingPathComponent(
        ".\(backupFolderName)-staging",
        conformingTo: .directory
    )
#if os(iOS)
    // A terminated process may have left a staging directory on an earlier day.
    // iOS serializes all backup writes through its app-wide coordinator.
    let abandonedBackups = try fileManager.contentsOfDirectory(at: backupsDir, includingPropertiesForKeys: nil)
    for url in abandonedBackups {
        try Task.checkCancellation()
        let name = url.deletingPathExtension().lastPathComponent
        guard url.pathExtension.isEmpty || UUID(uuidString: url.pathExtension) != nil else { continue }
        guard name.hasPrefix("."), name.hasSuffix("-staging"),
              formatter.date(from: String(name.dropFirst().dropLast("-staging".count))) != nil else { continue }
        do {
            try fileManager.removeItem(at: url)
        } catch where url.lastPathComponent != workingExportURL.lastPathComponent {
            utilitiesLogger.warning("Failed to remove abandoned backup staging directory: \(error)")
        }
    }
    let destination = workingExportURL
#else
    let destination = workingExportURL.appendingPathExtension(UUID().uuidString)
    // An interrupted app session can leave an incomplete staging directory.
    let staleStagingCutoff = Date.now.addingTimeInterval(-3600)
    let stagingCandidates = (try? fileManager.contentsOfDirectory(
        at: backupsDir,
        includingPropertiesForKeys: [.creationDateKey]
    )) ?? []
    for url in stagingCandidates {
        try Task.checkCancellation()
        let name = url.deletingPathExtension().lastPathComponent
        guard UUID(uuidString: url.pathExtension) != nil,
              name.hasPrefix("."), name.hasSuffix("-staging"),
              formatter.date(from: String(name.dropFirst().dropLast("-staging".count))) != nil,
              let created = try? url.resourceValues(forKeys: [.creationDateKey]).creationDate,
              created < staleStagingCutoff else { continue }
        try? fileManager.removeItem(at: url)
    }
#endif
    var didInstallWorkingBackup = false
    defer {
        if !didInstallWorkingBackup {
            try? fileManager.removeItem(at: destination)
        }
    }

    if existingBackupExists {
        // Keep files already backed up on unlock and publish the completed day
        // only once the rest of the backup has been written.
        try fileManager.copyItem(at: exportURL, to: destination)
        snapshotProgress?.discardMissingUnlockedDrawings(in: destination)
        try snapshotProgress?.save(to: destination)
    }

    if !protectedDrawings.isEmpty {
        try fileManager.createDirectory(at: destination, withIntermediateDirectories: true)
        do {
            _ = try await refreshProtectedCloudBackups(
                in: destination, context: context, drawings: protectedDrawings, progress: backupProgress
            )
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            utilitiesLogger.warning("Protected drawing backup completed with error: \(error)")
        }
    }

    // Cloud
    do {
        try await backupAllCloudFiles(in: destination, context: context, groups: groups, progress: backupProgress)
    } catch is CancellationError {
        throw CancellationError()
    } catch {
#if os(iOS)
        throw error
#else
        utilitiesLogger.warning("Cloud backup completed with error: \(error)")
#endif
    }
    // Local
    let localExportURL = destination.appendingPathComponent("Local", conformingTo: .directory)
    do {
        utilitiesLogger.debug("Starting local backup at \(localExportURL.path)")
        try fileManager.createDirectory(at: localExportURL, withIntermediateDirectories: true)
        try await backupLocalFolders(
            to: localExportURL, context: linkedContext, plans: linkedPlans, progress: backupProgress
        )
    } catch is CancellationError {
        throw CancellationError()
    } catch {
#if os(iOS)
        throw error
#else
        utilitiesLogger.warning("Local backup completed with error: \(error)")
#endif
    }

    try Task.checkCancellation()
    if var snapshotProgress = try BackupSnapshotProgress.load(from: destination) {
        snapshotProgress.dailyBackupCompleted = true
        try snapshotProgress.save(to: destination)
    }
#if os(iOS)
    try fileManager.setAttributes([.modificationDate: Date()], ofItemAtPath: destination.path)
#endif
    try Task.checkCancellation()
    if existingBackupExists {
        _ = try fileManager.replaceItemAt(exportURL, withItemAt: destination)
    } else {
        guard !fileManager.fileExists(atPath: exportURL.path) else { return false }
        try fileManager.moveItem(at: destination, to: exportURL)
    }
    didInstallWorkingBackup = true
    
    // clean
    let backupFolders = (try? fileManager.contentsOfDirectory(
        at: backupsDir,
        includingPropertiesForKeys: [.creationDateKey],
        options: .skipsHiddenFiles
    )) ?? []
    
    let sortedFolders = backupFolders.filter(\.hasDirectoryPath).compactMap { folder -> (URL, Date)? in
        if let date = formatter.date(from: folder.lastPathComponent) {
            return (folder, date)
        }
        return nil
    }.sorted { $0.1 > $1.1 }
    
    var foldersToKeep: [URL] = []
    var seenMonths: Set<String> = []
    var seenYears: Set<String> = []
    for (folder, date) in sortedFolders {
        let daysDifference = Calendar.current.dateComponents([.day], from: date, to: today).day ?? 0
        if daysDifference <= 7 {
            foldersToKeep.append(folder)
        } else if daysDifference <= 365 {
            let monthKey = formatter.string(from: date).prefix(7) // yyyy-MM
            if !seenMonths.contains(String(monthKey)) {
                seenMonths.insert(String(monthKey))
                foldersToKeep.append(folder)
            }
        } else {
            let yearKey = formatter.string(from: date).prefix(4) // yyyy
            if !seenYears.contains(String(yearKey)) {
                seenYears.insert(String(yearKey))
                foldersToKeep.append(folder)
            }
        }
    }
    let foldersToDelete = Set(sortedFolders.map { $0.0 }).subtracting(foldersToKeep)
    utilitiesLogger.debug("Backup retention keeps \(foldersToKeep.count) folder(s), deletes \(foldersToDelete.count)")
    for folder in foldersToDelete {
        do {
            try fileManager.removeItem(at: folder)
        } catch {
            utilitiesLogger.warning("Failed to remove old backup folder \(folder.path): \(error)")
        }
    }

    backupProgress?.finishBackup()
    return true
}

private struct LinkedFolderBackupPlan {
    let folderID: NSManagedObjectID
    let drawingPaths: [[String]]
}

private func withLinkedBackupAccess<Value>(
    to folderID: NSManagedObjectID,
    context: NSManagedObjectContext,
    _ operation: (URL) throws -> Value
) async throws -> Value? {
    let urls: (target: URL, scope: URL)
    do {
        urls = try await context.perform {
            guard let folder = try context.existingObject(with: folderID) as? LocalFolder else {
                throw CocoaError(.fileReadNoSuchFile)
            }
            return try folder.resolvedAccessURLs()
        }
    } catch {
        utilitiesLogger.debug("Skipping unavailable linked folder in backup: \(error)")
        return nil
    }
#if os(macOS)
    guard urls.scope.startAccessingSecurityScopedResource() else {
        utilitiesLogger.warning("Skipping linked folder without backup access: \(urls.target.path)")
        return nil
    }
#endif
    // The iOS document-picker bookmark starts access during resolution.
    defer { urls.scope.stopAccessingSecurityScopedResource() }
    guard LinkedFolderScanner.pendingDownload(at: urls.target) == nil,
          FileManager.default.fileExists(atPath: urls.target.path) else { return nil }
    return try operation(urls.target)
}

private func linkedFolderBackupPlans(context: NSManagedObjectContext) async throws -> [LinkedFolderBackupPlan] {
    let folderIDs = try await context.perform {
        let fetchRequest = NSFetchRequest<LocalFolder>(entityName: "LocalFolder")
        fetchRequest.predicate = NSPredicate(format: "parent = nil")
        return try context.fetch(fetchRequest).map(\.objectID)
    }
    var plans: [LinkedFolderBackupPlan] = []
    for folderID in folderIDs {
        try Task.checkCancellation()
        do {
            let drawingPaths = try await withLinkedBackupAccess(to: folderID, context: context) { root in
                let rootComponents = root.standardizedFileURL.pathComponents
                let scanned = try LinkedFolderScanner.scan(root)
                return try scanned.files.compactMap { entry -> [String]? in
                    try Task.checkCancellation()
                    let path = entry.url.pathComponents
                    guard path.starts(with: rootComponents), path.count > rootComponents.count,
                          LinkedFolderScanner.pendingDownload(at: entry.url) == nil else { return nil }
                    return Array(path.dropFirst(rootComponents.count))
                }
            }
            if let drawingPaths, !drawingPaths.isEmpty {
                plans.append(LinkedFolderBackupPlan(folderID: folderID, drawingPaths: drawingPaths))
            }
        } catch is CancellationError {
            throw CancellationError()
        } catch {
#if os(iOS)
            throw error
#else
            utilitiesLogger.warning("Failed to scan linked folder for backup: \(error)")
#endif
        }
    }
    return plans
}

private func backupLocalFolders(
    to localExportURL: URL,
    context: NSManagedObjectContext,
    plans: [LinkedFolderBackupPlan],
    progress: BackupProgress?
) async throws {
    let fileManager = FileManager.default
    for plan in plans {
        try Task.checkCancellation()
        var processed = 0
        defer { progress?.finishDrawings(plan.drawingPaths.count - processed) }
        do {
            _ = try await withLinkedBackupAccess(to: plan.folderID, context: context) { root in
                let name = root.lastPathComponent
                var destination = localExportURL.appendingPathComponent(name, conformingTo: .directory)
                var suffix = 1
                while fileManager.fileExists(atPath: destination.path) {
                    destination = localExportURL.appendingPathComponent("\(name) (\(suffix))", conformingTo: .directory)
                    suffix += 1
                }

                let resolvedRoot = root.resolvingSymlinksInPath()
                for path in plan.drawingPaths {
                    try Task.checkCancellation()
                    defer {
                        processed += 1
                        progress?.finishDrawings()
                    }
                    try autoreleasepool {
                        let sourceURL = path.reduce(root) { $0.appendingPathComponent($1) }
                        let targetURL = path.reduce(destination) { $0.appendingPathComponent($1) }
                        let expectedSource = path.reduce(resolvedRoot) { $0.appendingPathComponent($1) }
                        try copyEncryptedBackupDrawing(
                            at: sourceURL, resolvedSource: expectedSource, to: targetURL, progress: progress
                        )
                    }
                }
            }
        } catch is CancellationError {
            throw CancellationError()
        } catch {
#if os(iOS)
            throw error
#else
            utilitiesLogger.warning("Failed to back up linked folder: \(error)")
#endif
        }
    }
}

private func copyEncryptedBackupDrawing(
    at sourceURL: URL, resolvedSource: URL, to destinationURL: URL, progress: BackupProgress?
) throws {
    try Task.checkCancellation()
    guard FileManager.default.fileExists(atPath: sourceURL.path),
          LinkedFolderScanner.pendingDownload(at: sourceURL) == nil else { return }

    // Recheck the planned path under coordination in case the drawing was
    // replaced, moved, or evicted after scanning.
    var coordinationError: NSError?
    var result: Result<Void, Error>?
    NSFileCoordinator().coordinate(readingItemAt: sourceURL, options: .withoutChanges, error: &coordinationError) { url in
        result = Result {
            try Task.checkCancellation()
            guard url.resolvingSymlinksInPath().path == resolvedSource.path,
                  LinkedFolderScanner.pendingDownload(at: url) == nil else { return }
            var url = url
            url.removeAllCachedResourceValues()
            let values = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey])
            guard values.isRegularFile == true, values.isSymbolicLink != true else { return }
            try FileManager.default.createDirectory(
                at: destinationURL.deletingLastPathComponent(), withIntermediateDirectories: true
            )
            let reportBytes: ((Int64) -> Void)?
            if let progress, let size = values.fileSize {
                reportBytes = { progress.reportBytes(written: $0, totalBytes: Int64(size)) }
            } else {
                reportBytes = nil
            }
            try EncryptedBackupService.encryptFile(at: url, to: destinationURL, reportBytesWritten: reportBytes)
        }
    }
    do {
        if let coordinationError { throw coordinationError }
        guard let result else { throw CocoaError(.fileReadUnknown) }
        try result.get()
    } catch let error as CocoaError where error.code == .fileReadNoSuchFile || error.code == .fileNoSuchFile {
        utilitiesLogger.debug("Linked drawing moved or was removed during backup: \(sourceURL.path)")
    }
}

#if canImport(AppKit)
struct BackupRecoveryKeyRewrapResult: Sendable {
    let rewrappedCount: Int
    let failedCount: Int
}

struct BackupEncryptedFileDeletionResult: Sendable {
    let deletedCount: Int
    let failedCount: Int
}

struct BackupEncryptedFileValidationResult: Sendable {
    let validCount: Int
    let failedCount: Int
}

func backupsContainEncryptedExcalidrawFiles() async -> Bool {
    await Task.detached(priority: .utility) {
        do {
            return try backupDirectoryContainsEncryptedExcalidrawFiles(try getBackupsDir())
        } catch {
            utilitiesLogger.warning("Failed to scan backups for locked content: \(error)")
            return false
        }
    }.value
}

func countEncryptedBackupExcalidrawFiles() async -> Int {
    await Task.detached(priority: .utility) {
        do {
            return try countEncryptedExcalidrawFiles(in: try getBackupsDir())
        } catch {
            utilitiesLogger.warning("Failed to count encrypted backup files: \(error)")
            return 0
        }
    }.value
}

func countEncryptedBackupExcalidrawFilesStrict() async throws -> Int {
    try await Task.detached(priority: .utility) {
        try countEncryptedExcalidrawFiles(in: try getBackupsDir())
    }.value
}

func validateEncryptedBackupExcalidrawFiles(with recoveryKey: RecoveryKey) async -> BackupEncryptedFileValidationResult {
    await Task.detached(priority: .utility) {
        do {
            return try validateEncryptedExcalidrawFiles(
                in: try getBackupsDir(),
                recoveryKey: recoveryKey
            )
        } catch {
            utilitiesLogger.warning("Failed to validate encrypted backup files: \(error)")
            return BackupEncryptedFileValidationResult(validCount: 0, failedCount: 1)
        }
    }.value
}

func deleteEncryptedBackupExcalidrawFiles() async -> BackupEncryptedFileDeletionResult {
    await Task.detached(priority: .utility) {
        do {
            return try deleteEncryptedExcalidrawFiles(in: try getBackupsDir())
        } catch {
            utilitiesLogger.warning("Failed to delete encrypted backup files: \(error)")
            return BackupEncryptedFileDeletionResult(deletedCount: 0, failedCount: 1)
        }
    }.value
}

func canUnlockEncryptedBackupExcalidrawFile(with recoveryKey: RecoveryKey) async -> Bool {
    await Task.detached(priority: .utility) {
        do {
            return try canUnlockEncryptedExcalidrawFile(
                in: try getBackupsDir(),
                recoveryKey: recoveryKey
            )
        } catch {
            utilitiesLogger.warning("Failed to validate encrypted backup Recovery Key: \(error)")
            return false
        }
    }.value
}

func backupDirectoryContainsEncryptedExcalidrawFiles(_ directory: URL) throws -> Bool {
    try countEncryptedExcalidrawFiles(in: directory, stopAfterFirstMatch: true) > 0
}

private func countEncryptedExcalidrawFiles(
    in directory: URL,
    stopAfterFirstMatch: Bool = false
) throws -> Int {
    let fileManager = FileManager.default
    guard let enumerator = fileManager.enumerator(
        at: directory,
        includingPropertiesForKeys: [.isRegularFileKey],
        options: [.skipsHiddenFiles]
    ) else {
        return 0
    }

    var count = 0
    var visitedCount = 0
    while let url = enumerator.nextObject() as? URL {
        visitedCount += 1
        if visitedCount.isMultiple(of: 20) {
            try Task.checkCancellation()
        }

        guard url.pathExtension == "excalidraw" else { continue }
        let values = try? url.resourceValues(forKeys: [.isRegularFileKey])
        guard values?.isRegularFile == true else { continue }

        guard try !EncryptedBackupService.isChunkedFile(at: url) else { continue }
        let data = try Data(contentsOf: url)
        if EncryptedContentService.isEncryptedEnvelope(data) {
            count += 1
            if stopAfterFirstMatch {
                return count
            }
        }
    }

    return count
}

private func validateEncryptedExcalidrawFiles(
    in directory: URL,
    recoveryKey: RecoveryKey
) throws -> BackupEncryptedFileValidationResult {
    let fileManager = FileManager.default
    guard let enumerator = fileManager.enumerator(
        at: directory,
        includingPropertiesForKeys: [.isRegularFileKey],
        options: [.skipsHiddenFiles]
    ) else {
        return BackupEncryptedFileValidationResult(validCount: 0, failedCount: 0)
    }

    var validCount = 0
    var failedCount = 0
    var visitedCount = 0
    while let url = enumerator.nextObject() as? URL {
        visitedCount += 1
        if visitedCount.isMultiple(of: 20) {
            try Task.checkCancellation()
        }

        guard url.pathExtension == "excalidraw" else { continue }
        let values = try? url.resourceValues(forKeys: [.isRegularFileKey])
        guard values?.isRegularFile == true else { continue }

        guard try !EncryptedBackupService.isChunkedFile(at: url) else { continue }
        let data = try Data(contentsOf: url)
        guard EncryptedContentService.isEncryptedEnvelope(data) else { continue }

        do {
            _ = try EncryptedContentService.unlockContentKey(
                data,
                recoveryKey: recoveryKey
            )
            validCount += 1
        } catch {
            failedCount += 1
        }
    }

    return BackupEncryptedFileValidationResult(
        validCount: validCount,
        failedCount: failedCount
    )
}

private func deleteEncryptedExcalidrawFiles(in directory: URL) throws -> BackupEncryptedFileDeletionResult {
    let fileManager = FileManager.default
    guard let enumerator = fileManager.enumerator(
        at: directory,
        includingPropertiesForKeys: [.isRegularFileKey],
        options: [.skipsHiddenFiles]
    ) else {
        return BackupEncryptedFileDeletionResult(deletedCount: 0, failedCount: 0)
    }

    var deletedCount = 0
    var failedCount = 0
    var visitedCount = 0

    while let url = enumerator.nextObject() as? URL {
        visitedCount += 1
        if visitedCount.isMultiple(of: 20) {
            try Task.checkCancellation()
        }

        guard url.pathExtension == "excalidraw" else { continue }
        let values = try? url.resourceValues(forKeys: [.isRegularFileKey])
        guard values?.isRegularFile == true else { continue }

        do {
            guard try !EncryptedBackupService.isChunkedFile(at: url) else { continue }
            let data = try Data(contentsOf: url)
            guard EncryptedContentService.isEncryptedEnvelope(data) else { continue }
            try fileManager.removeItem(at: url)
            deletedCount += 1
        } catch {
            failedCount += 1
            utilitiesLogger.warning("Failed to delete encrypted backup file \(url.path): \(error)")
        }
    }

    return BackupEncryptedFileDeletionResult(
        deletedCount: deletedCount,
        failedCount: failedCount
    )
}

private func canUnlockEncryptedExcalidrawFile(
    in directory: URL,
    recoveryKey: RecoveryKey
) throws -> Bool {
    let fileManager = FileManager.default
    guard let enumerator = fileManager.enumerator(
        at: directory,
        includingPropertiesForKeys: [.isRegularFileKey],
        options: [.skipsHiddenFiles]
    ) else {
        return false
    }

    var visitedCount = 0
    while let url = enumerator.nextObject() as? URL {
        visitedCount += 1
        if visitedCount.isMultiple(of: 20) {
            try Task.checkCancellation()
        }

        guard url.pathExtension == "excalidraw" else { continue }
        let values = try? url.resourceValues(forKeys: [.isRegularFileKey])
        guard values?.isRegularFile == true else { continue }

        guard try !EncryptedBackupService.isChunkedFile(at: url) else { continue }
        let data = try Data(contentsOf: url)
        guard EncryptedContentService.isEncryptedEnvelope(data) else { continue }

        do {
            _ = try EncryptedContentService.unlockContentKey(
                data,
                recoveryKey: recoveryKey
            )
            return true
        } catch {
            continue
        }
    }

    return false
}

func rewrapEncryptedBackupFilesRecoveryKey(
    oldRecoveryKey: RecoveryKey,
    newRecoveryKey: RecoveryKey
) async -> BackupRecoveryKeyRewrapResult {
    let fileManager = FileManager.default
    do {
        let backupsDir = try getBackupsDir()
        guard let enumerator = fileManager.enumerator(
            at: backupsDir,
            includingPropertiesForKeys: [.isRegularFileKey],
            options: [.skipsHiddenFiles]
        ) else {
            return BackupRecoveryKeyRewrapResult(rewrappedCount: 0, failedCount: 0)
        }

        var rewrappedCount = 0
        var failedCount = 0
        var visitedCount = 0

        while let url = enumerator.nextObject() as? URL {
            try Task.checkCancellation()
            visitedCount += 1
            if visitedCount.isMultiple(of: 20) {
                await Task.yield()
            }

            guard url.pathExtension == "excalidraw" else { continue }
            let values = try? url.resourceValues(forKeys: [.isRegularFileKey])
            guard values?.isRegularFile == true else { continue }

            do {
                guard try !EncryptedBackupService.isChunkedFile(at: url) else { continue }
                let data = try Data(contentsOf: url)
                guard EncryptedContentService.isEncryptedEnvelope(data) else { continue }

                let unlockedKey = try EncryptedContentService.unlockContentKey(
                    data,
                    recoveryKey: oldRecoveryKey
                )
                let rewrapped = try EncryptedContentService.rewrapRecoveryKey(
                    existingEnvelopeData: data,
                    unlockedKey: unlockedKey,
                    newRecoveryKey: newRecoveryKey
                )
                try rewrapped.write(to: url, options: .atomic)
                rewrappedCount += 1
            } catch {
                failedCount += 1
                utilitiesLogger.warning("Failed to reset Recovery Key for backup file \(url.path): \(error)")
            }
        }

        return BackupRecoveryKeyRewrapResult(
            rewrappedCount: rewrappedCount,
            failedCount: failedCount
        )
    } catch {
        utilitiesLogger.warning("Failed to scan backups for Recovery Key reset: \(error)")
        return BackupRecoveryKeyRewrapResult(rewrappedCount: 0, failedCount: 1)
    }
}

// MARK: - Export PDF
func exportPDF<Content: View>(@ViewBuilder content: () -> Content) {
    let printInfo = NSPrintInfo.shared
    printInfo.topMargin = 0
    printInfo.bottomMargin = 0
    printInfo.leftMargin = 0
    printInfo.rightMargin = 0
    printInfo.isHorizontallyCentered = true
    printInfo.isVerticallyCentered = true
    
    let hostingView = NSHostingView(rootView: content())

    let printOperation = NSPrintOperation(
        view: hostingView,
        printInfo: printInfo
    )
    
    printOperation.printPanel.options = [
        .showsCopies,
        .showsPageRange,
        .showsPaperSize,
        .showsOrientation,
        .showsScaling,
        .showsPrintSelection,
        .showsPageSetupAccessory,
        .showsPreview
    ]

    // 展示打印面板
    printOperation.run()
}

func exportPDF(name: String, svgURL: URL) async {
    let webView = await PrinterWebView(filename: name)
    await webView.print(fileURL: svgURL)
}

func renderPDFData(from svgURL: URL, filename: String) async throws -> Data {
    let webView = await PrinterWebView(filename: filename)
    return try await webView.exportPDFData(fileURL: svgURL)
}

func exportPDF(image: NSImage, name: String? = nil) {
    let printInfo = NSPrintInfo.shared
    printInfo.topMargin = 0
    printInfo.bottomMargin = 0
    printInfo.leftMargin = 0
    printInfo.rightMargin = 0

    let printImage = image
    
    let imageView = NSImageView(image: printImage)
    imageView.frame.size.width = printInfo.paperSize.width
    imageView.frame.size.height = printInfo.paperSize.width / printImage.width * printImage.size.height
    let printOperation = NSPrintOperation(
        view: imageView,
        printInfo: printInfo
    )
    
    printOperation.printPanel.options = [
        .showsCopies,
        .showsPageRange,
        .showsPaperSize,
        .showsOrientation,
        .showsScaling,
        .showsPrintSelection,
        .showsPageSetupAccessory,
        .showsPreview
    ]

    // 展示打印面板
    printOperation.run()
}
#elseif os(iOS)
func exportPDF(name: String, svgURL: URL) async -> URL? {
    let webView = await PrinterWebView(filename: name)
    return await webView.exportPDF(fileURL: svgURL)
}

func renderPDFData(from svgURL: URL, filename: String) async throws -> Data {
    let webView = await PrinterWebView(filename: filename)
    return try await webView.exportPDFData(fileURL: svgURL)
}

func exportPDF(image: UIImage, name: String? = nil, to url: URL? = nil) throws -> URL {
    // 设置 PDF 页面大小（例如 A4）
    let pageSize = CGSize(width: 595.2, height: 841.8) // A4 尺寸，单位为点 (1 point = 1/72 inch)
    
    // 创建 PDF 渲染器
    let pdfRenderer = UIGraphicsPDFRenderer(bounds: CGRect(origin: .zero, size: pageSize))
    
    // 确定临时文件保存路径
    let pdfURL = url ?? FileManager.default.temporaryDirectory.appendingPathComponent("\(name ?? "Excalidraw").pdf")
    
    // 计算图片缩放比例
    let scale = pageSize.width / image.size.width
    let scaledImageSize = CGSize(width: image.size.width * scale, height: image.size.height * scale)
    
    // 计算需要的页数
    let pageCount = Int(ceil(scaledImageSize.height / pageSize.height))
    
    do {
        try pdfRenderer.writePDF(to: pdfURL) { context in
            for page in 0..<pageCount {
                context.beginPage()
                let isLastPage = (page == pageCount - 1)
                let visibleRect = CGRect(
                    x: 0,
                    y: CGFloat(page) * pageSize.height / scale,
                    width: image.size.width,
                    height: isLastPage ? image.size.height - CGFloat(page) * pageSize.height / scale // 剩余高度
                    : pageSize.height / scale
                )
                
                let targetRect: CGRect
                if isLastPage {
                    // 按比例调整最后一页，使其内容填满页面
                    let remainingHeight = visibleRect.height * scale
                    targetRect = CGRect(
                        x: 0,
                        y: 0,
                        width: pageSize.width,
                        height: remainingHeight
                    )
                } else {
                    // 普通页面填满整页
                    targetRect = CGRect(
                        x: 0,
                        y: 0,
                        width: pageSize.width,
                        height: pageSize.height
                    )
                }
                
                // 裁剪并绘制当前页图片内容
                if let cgImage = image.cgImage?.cropping(to: visibleRect) {
                    UIImage(cgImage: cgImage).draw(in: targetRect)
                }
            }
        }
        
        return pdfURL
    } catch {
        utilitiesLogger.warning("Failed to create PDF: \(error)")
        throw error
    }
}


#endif

// MARK: - Clipboard
func entityURL(for objectID: NSManagedObjectID) throws -> URL {
    let uri = objectID.uriRepresentation().absoluteString
    guard let encodedURI = uri.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed),
          let url = URL(string: "excalidrawz://entity?objectURI=\(encodedURI)") else {
        struct InvalidURIError: LocalizedError {
            var errorDescription: String? {
                "Invalid File"
            }
        }
        
        throw InvalidURIError()
    }

    return url
}

func copyEntityURLToClipboard(objectID: NSManagedObjectID) throws {
    let url = try entityURL(for: objectID)
    
#if canImport(AppKit)
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(url.absoluteString, forType: .string)
#elseif canImport(UIKit)
    UIPasteboard.general.setObjects([url.absoluteString])
#endif
}

func getTempDirectory() throws -> URL {
    let fileManager: FileManager = FileManager.default
    let directory: URL
    if #available(macOS 13.0, *) {
        directory = try fileManager.url(
            for: .itemReplacementDirectory,
            in: .userDomainMask,
            appropriateFor: .applicationSupportDirectory,
            create: true
        )
    } else {
        directory = fileManager.temporaryDirectory
    }
    return directory
}


func flatFiles(in directory: URL) throws -> [URL] {
    let fileManager = FileManager.default
    var isDirectory = false
    guard fileManager.fileExists(at: directory, isDirectory: &isDirectory) else {
        return []
    }
    guard isDirectory else { return [directory] }

    let contents = try FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: [])
    let files = try contents.flatMap { try flatFiles(in: $0) }
    return files
}

// MARK: - Data URL Utilities

struct DecodedDataURL {
    var mimeType: String
    var data: Data
}

/// Decode data from a data URL string.
///
/// Supports both `data:<mime>;base64,...` and valid non-base64 data URLs such
/// as `data:image/svg+xml;charset=utf-8,%3Csvg...`.
func decodeDataURL(_ dataURL: String) -> DecodedDataURL? {
    guard dataURL.hasPrefix("data:") else {
        return nil
    }

    let body = dataURL.dropFirst(5)
    guard let commaIndex = body.firstIndex(of: ",") else {
        return nil
    }

    let header = String(body[..<commaIndex])
    let payload = String(body[body.index(after: commaIndex)...])
    let headerParts = header.split(separator: ";", omittingEmptySubsequences: false)
        .map(String.init)
    let mimeType = headerParts.first?.nilIfBlank ?? "application/octet-stream"
    let isBase64 = headerParts.dropFirst().contains {
        $0.caseInsensitiveCompare("base64") == .orderedSame
    }

    let data: Data?
    if isBase64 {
        data = Data(base64Encoded: payload, options: [.ignoreUnknownCharacters])
    } else {
        data = (payload.removingPercentEncoding ?? payload).data(using: .utf8)
    }

    guard let data else { return nil }
    return DecodedDataURL(mimeType: mimeType, data: data)
}

/// Decode data from a data URL string.
///
/// Kept for older call sites that originally only accepted base64 data URLs.
func decodeBase64FromDataURL(_ dataURL: String) -> Data? {
    decodeDataURL(dataURL)?.data
}

/// Decode base64 data from a raw base64 string
/// - Parameter base64String: Pure base64 encoded string
/// - Returns: Decoded Data, or nil if decoding fails
func decodeBase64(_ base64String: String) -> Data? {
    return Data(base64Encoded: base64String, options: [.ignoreUnknownCharacters])
}

private extension String {
    var nilIfBlank: String? {
        let trimmed = trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : trimmed
    }
}
