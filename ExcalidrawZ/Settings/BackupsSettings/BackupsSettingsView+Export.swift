//
//  BackupsSettingsView+Export.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/06/01.
//

import CoreData
import Foundation

#if os(macOS)
func backupContainsEncryptedExcalidrawFiles(_ backup: URL) throws -> Bool {
    try backupDirectoryContainsEncryptedExcalidrawFiles(backup)
}

func exportBackupRecord(
    from backup: URL,
    to targetURL: URL,
    context: NSManagedObjectContext,
    recoveryKey: RecoveryKey?
) async throws {
    let fileManager = FileManager.default
    let replacementDirectory = try fileManager.url(
        for: .itemReplacementDirectory,
        in: .userDomainMask,
        appropriateFor: targetURL.deletingLastPathComponent(),
        create: true
    )
    defer {
        try? fileManager.removeItem(at: replacementDirectory)
    }

    let stagingURL = replacementDirectory.appendingPathComponent(targetURL.lastPathComponent, conformingTo: .directory)
    try await writeExportedBackupRecord(
        from: backup,
        to: stagingURL,
        context: context,
        recoveryKey: recoveryKey
    )

    if fileManager.fileExists(atPath: targetURL.path) {
        try fileManager.removeItem(at: targetURL)
    }
    try fileManager.copyItem(at: stagingURL, to: targetURL)
}
#endif

func writeExportedBackupRecord(
    from backup: URL,
    to targetURL: URL,
    context: NSManagedObjectContext,
    recoveryKey: RecoveryKey?,
    preservesLockedFiles: Bool = false
) async throws {
    let fileManager = FileManager.default
    try fileManager.createDirectory(at: targetURL, withIntermediateDirectories: false)

    var enumerationError: Error?
    guard let enumerator = fileManager.enumerator(
        at: backup,
        includingPropertiesForKeys: [.isDirectoryKey],
        options: [.skipsHiddenFiles],
        errorHandler: { _, error in
            enumerationError = error
            return false
        }
    ) else {
        throw CocoaError(.fileReadUnknown)
    }

    while let sourceURL = enumerator.nextObject() as? URL {
        try Task.checkCancellation()
        let destinationURL = exportedBackupDestinationURL(
            sourceURL: sourceURL,
            backupRoot: backup,
            exportRoot: targetURL
        )
        let isDirectory = (try? sourceURL.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true

        if isDirectory {
            try fileManager.createDirectory(at: destinationURL, withIntermediateDirectories: true)
            continue
        }

        try fileManager.createDirectory(
            at: destinationURL.deletingLastPathComponent(),
            withIntermediateDirectories: true
        )

        let unlocksDrawing = sourceURL.pathExtension == "excalidraw" && !preservesLockedFiles
        if try EncryptedBackupService.isChunkedFile(at: sourceURL) {
            try EncryptedBackupService.decryptFile(at: sourceURL, to: destinationURL)
            if unlocksDrawing {
                let storedData = try Data(contentsOf: destinationURL, options: .mappedIfSafe)
                if EncryptedContentService.isEncryptedEnvelope(storedData) {
                    let data = try await exportedBackupExcalidrawFileData(
                        from: storedData, sourceURL: sourceURL, context: context, recoveryKey: recoveryKey
                    )
                    try data.write(to: destinationURL, options: .atomic)
                }
            }
            continue
        }

        let storedData = try EncryptedBackupService.readFile(at: sourceURL)
        let data: Data
        if unlocksDrawing {
            data = try await exportedBackupExcalidrawFileData(
                from: storedData,
                sourceURL: sourceURL,
                context: context,
                recoveryKey: recoveryKey
            )
        } else {
            data = storedData
        }
        try data.write(to: destinationURL, options: .atomic)
    }
    if let enumerationError { throw enumerationError }
}

private func exportedBackupDestinationURL(
    sourceURL: URL,
    backupRoot: URL,
    exportRoot: URL
) -> URL {
    let backupComponents = backupRoot.standardizedFileURL.pathComponents
    let sourceComponents = sourceURL.standardizedFileURL.pathComponents
    let relativeComponents = sourceComponents.dropFirst(backupComponents.count)

    return relativeComponents.reduce(exportRoot) { partialResult, component in
        partialResult.appendingPathComponent(component)
    }
}

private func exportedBackupExcalidrawFileData(
    from storedData: Data,
    sourceURL: URL,
    context: NSManagedObjectContext,
    recoveryKey: RecoveryKey?
) async throws -> Data {
    guard EncryptedContentService.isEncryptedEnvelope(storedData) else {
        return storedData
    }

    guard let recoveryKey else {
        throw LockedContentSystemUnlockError.noSavedRecoveryKey
    }

    let excalidrawFile = try await backupExcalidrawFile(
        from: storedData,
        sourceURL: sourceURL,
        context: context,
        recoveryKey: recoveryKey
    )
    return excalidrawFile.content ?? storedData
}

func loadBackupDrawingPreview(
    from sourceURL: URL,
    context: NSManagedObjectContext,
    recoveryKey: RecoveryKey?
) async throws -> ExcalidrawFile {
    try Task.checkCancellation()
    let storedData = try EncryptedBackupService.readFile(at: sourceURL)
    try Task.checkCancellation()
    let embeddedDrawing: ExcalidrawFile?
    switch sourceURL.pathExtension {
        case "png": embeddedDrawing = ExcalidrawPNGDecoder().decode(from: storedData)
        case "svg": embeddedDrawing = ExcalidrawSVGDecoder().decode(from: storedData)
        default: embeddedDrawing = nil
    }
    if var embeddedDrawing {
        embeddedDrawing.name = BackupFolderItem.drawingName(for: sourceURL)
        embeddedDrawing.content = nil
        return embeddedDrawing
    }
    return try await backupExcalidrawFile(
        from: storedData, sourceURL: sourceURL, context: context, recoveryKey: recoveryKey, preparesPreview: true
    )
}

private func backupExcalidrawFile(
    from storedData: Data,
    sourceURL: URL,
    context: NSManagedObjectContext,
    recoveryKey: RecoveryKey?,
    preparesPreview: Bool = false
) async throws -> ExcalidrawFile {
    var excalidrawFile: ExcalidrawFile
    if EncryptedContentService.isEncryptedEnvelope(storedData) {
        guard let recoveryKey else {
            throw LockedContentSystemUnlockError.noSavedRecoveryKey
        }
        let envelope = try EncryptedContentService.decodeEnvelope(storedData)
        let plaintext = try EncryptedContentService.decrypt(storedData, recoveryKey: recoveryKey)
        let fileID = envelope.contentType == "file" ? envelope.contentID : nil
        excalidrawFile = try ExcalidrawFile(data: plaintext, id: fileID)
    } else {
        excalidrawFile = try ExcalidrawFile(data: storedData)
    }

    if excalidrawFile.name == nil {
        excalidrawFile.name = BackupFolderItem.drawingName(for: sourceURL)
    }
    try Task.checkCancellation()
    if !preparesPreview || hasMissingPreviewImages(excalidrawFile) {
        try await excalidrawFile.syncFiles(context: context)
    }
    if preparesPreview {
        excalidrawFile.content = nil
    }
    return excalidrawFile
}

private func hasMissingPreviewImages(_ file: ExcalidrawFile) -> Bool {
    file.elements.contains { element in
        guard !element.isDeleted, case .image(let image) = element, let id = image.fileId else { return false }
        return file.files[id] == nil
    }
}
