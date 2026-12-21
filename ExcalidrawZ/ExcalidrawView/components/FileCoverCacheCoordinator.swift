//
//  FileCoverCacheCoordinator.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/6/23.
//

import Observation
import CoreData
import Foundation
import Logging
import SwiftUI
#if os(macOS)
import AppKit
#else
import UIKit
#endif

extension Notification.Name {
    static let filePreviewDidUpdate = Notification.Name("FilePreviewDidUpdate")
}

@MainActor
@Observable
final class FileCoverCacheCoordinator {
    static let shared = FileCoverCacheCoordinator()

    enum Priority: Int {
        case background = 0
        case recently = 5
        case userInitiated = 10
    }

    enum Source {
        case activeFile(FileState.ActiveFile)
        case excalidrawFile(ExcalidrawFile)
        case checkpoint(CheckpointPreviewSource)

        var id: String {
            switch self {
                case .activeFile(let file):
                    file.canonicalID
                case .excalidrawFile(let file):
                    file.id
                case .checkpoint(let checkpoint):
                    checkpoint.cacheID
            }
        }

        var isCheckpointPreview: Bool {
            if case .checkpoint = self {
                return true
            }
            return false
        }

        var thumbnailMaxPixelSize: CGFloat {
            switch self {
                case .checkpoint:
                    return 256
                case .activeFile, .excalidrawFile:
                    return 720
            }
        }
    }

    struct CheckpointPreviewSource {
        let objectID: NSManagedObjectID
        let cacheID: String
    }

    private struct Job {
        let source: Source
        let colorScheme: ColorScheme
        let forceRefresh: Bool
        let priority: Priority
        let sequence: Int
        let retryCount: Int
        let cacheGeneration: UInt64

        var cacheKey: String {
            FileItemPreviewCache.cacheKey(forID: source.id, colorScheme: colorScheme) as String
        }
    }

    private enum GenerationResult: Equatable {
        case completed
        case retry
    }

    private weak var fileState: FileState?
    private weak var lockedContentState: LockedContentStateStore?
    private weak var context: NSManagedObjectContext?

    private var queue: [Job] = []
    private var queuedKeys: Set<String> = []
    private var inFlightKeys: Set<String> = []
    private var requestedKeys: Set<String> = []
    @ObservationIgnored private var downloadFinishedDuringPreview: Set<String> = []
    private var cacheGenerations: [String: UInt64] = [:]
    private var nextSequence = 0
    @ObservationIgnored private var processingTask: Task<Void, Never>?
    @ObservationIgnored private var diskLookupTasks: [String: Task<Void, Never>] = [:]
    private var diskLookupPriorities: [String: Priority] = [:]
    @ObservationIgnored private var diskMutationTask: Task<Void, Never>?
    @ObservationIgnored private var prewarmTask: Task<Void, Never>?
    private var currentColorScheme: ColorScheme = .light
    private var lastRecentlyVisiblePrewarmKey: CoverPrewarmKey?

    private let cache = FileItemPreviewCache.shared
    private let diskCache = FileCoverDiskCache.shared
    private let logger = Logger(label: "FileCoverCacheCoordinator")
    private let maximumRetryCount = 8
    @ObservationIgnored private var cloudStorageContentObserver: NSObjectProtocol?
    @ObservationIgnored private var cloudStorageIdentityObserver: NSObjectProtocol?
    @ObservationIgnored private var cloudStorageDeletionObserver: NSObjectProtocol?

    private struct CoverPrewarmKey: Equatable {
        let colorScheme: ColorScheme
        let fileIDs: [String]
    }

    private init() {
        cloudStorageContentObserver = NotificationCenter.default.addObserver(
            forName: .cloudStorageDocumentContentDidChange,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            guard let reference = notification.object as? CloudStorageDocumentReference else {
                return
            }
            Task { @MainActor [weak self] in
                self?.refreshCoverIfTracked(
                    for: .cloudStorageFile(reference),
                    priority: .userInitiated
                )
            }
        }
        cloudStorageIdentityObserver = NotificationCenter.default.addObserver(
            forName: .cloudStorageItemIdentityDidChange,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            guard let change = notification.object as? CloudStorageItemIdentityChange else {
                return
            }
            Task { @MainActor [weak self] in
                self?.migrateCloudStorageCoverIdentities(change)
            }
        }
        cloudStorageDeletionObserver = NotificationCenter.default.addObserver(
            forName: .cloudStorageDocumentsDidDelete,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            guard let references = notification.object as? [CloudStorageDocumentReference] else {
                return
            }
            Task { @MainActor [weak self] in
                references.forEach {
                    self?.invalidatePreview(forID: $0.id)
                }
            }
        }
    }

    func register(
        fileState: FileState,
        lockedContentState: LockedContentStateStore,
        context: NSManagedObjectContext
    ) {
        self.fileState = fileState
        self.lockedContentState = lockedContentState
        self.context = context
    }

    /// Restores cached pixels for the File Home image diagnostic. Cache misses
    /// never enter the generation queue or publish a cover-refresh notification.
    func loadCachedPreview(
        for file: FileState.ActiveFile,
        colorScheme: ColorScheme
    ) async -> PlatformImage? {
        let source = Source.activeFile(file)
        if case .file = file,
           let lockedContentState,
           lockedContentState.previewLockState(for: file) == nil {
            await lockedContentState.refresh(file: file)
        }
        guard !Task.isCancelled, !shouldSkipLockedSource(source) else { return nil }

        let cacheKey = FileItemPreviewCache.cacheKey(forID: file.canonicalID, colorScheme: colorScheme)
        if let image = cache.object(forKey: cacheKey) { return image }

        let generation = cacheGenerations[cacheKey as String, default: 0]
        guard let revision = await diskRevision(for: source) else { return nil }
        await diskMutationTask?.value
        guard !Task.isCancelled,
              let thumbnail = await diskCache.load(
                key: cacheKey as String,
                revision: revision,
                maxPixelSize: source.thumbnailMaxPixelSize
              ),
              await diskRevision(for: source) == revision,
              !Task.isCancelled,
              generation == cacheGenerations[cacheKey as String, default: 0],
              !shouldSkipLockedSource(source) else { return nil }

        if let image = cache.object(forKey: cacheKey) { return image }
        let image = platformImage(from: thumbnail)
        cache.setObject(image, forKey: cacheKey, cost: thumbnail.memoryCost)
        return image
    }

    func request(
        source: Source,
        colorScheme: ColorScheme,
        priority: Priority = .background,
        forceRefresh: Bool = false
    ) {
        currentColorScheme = colorScheme
        let cacheKey = FileItemPreviewCache.cacheKey(
            forID: source.id,
            colorScheme: colorScheme
        ) as String
        requestedKeys.insert(cacheKey)

        if !forceRefresh,
           cache.object(forKey: cacheKey as NSString) != nil {
            return
        }

        if forceRefresh {
            cacheGenerations[cacheKey, default: 0] &+= 1
            cancelDiskLookup(forKey: cacheKey)
            removeDiskPreview(forKey: cacheKey)
        } else if !queuedKeys.contains(cacheKey), !inFlightKeys.contains(cacheKey) {
            restorePersistedPreview(
                source: source, colorScheme: colorScheme,
                priority: priority, cacheKey: cacheKey
            )
            return
        }

        requestGeneration(
            source: source, colorScheme: colorScheme, priority: priority,
            forceRefresh: forceRefresh, cacheKey: cacheKey
        )
    }

    private func requestGeneration(
        source: Source,
        colorScheme: ColorScheme,
        priority: Priority,
        forceRefresh: Bool,
        cacheKey: String
    ) {
        if let existingJob = queue.first(where: { $0.cacheKey == cacheKey }) {
            let shouldReplace = forceRefresh || priority.rawValue > existingJob.priority.rawValue
            guard shouldReplace else { return }
            queue.removeAll { $0.cacheKey == cacheKey }
            queuedKeys.remove(cacheKey)
        }

        if inFlightKeys.contains(cacheKey) {
            guard forceRefresh, !queuedKeys.contains(cacheKey) else { return }
            enqueue(
                source: source,
                colorScheme: colorScheme,
                forceRefresh: true,
                priority: priority,
                cacheKey: cacheKey,
                retryCount: 0
            )
            return
        }
        guard !shouldSkipLockedSource(source) else { return }

        enqueue(
            source: source,
            colorScheme: colorScheme,
            forceRefresh: forceRefresh,
            priority: priority,
            cacheKey: cacheKey,
            retryCount: 0
        )
    }

    private func restorePersistedPreview(
        source: Source, colorScheme: ColorScheme, priority: Priority, cacheKey: String
    ) {
        if diskLookupTasks[cacheKey] != nil {
            if priority.rawValue > diskLookupPriorities[cacheKey, default: .background].rawValue {
                diskLookupPriorities[cacheKey] = priority
            }
            return
        }
        let generation = cacheGenerations[cacheKey, default: 0]
        diskLookupPriorities[cacheKey] = priority
        diskLookupTasks[cacheKey] = Task { @MainActor [weak self] in
            guard let self else { return }
            // Cache reads run independently of the JS queue and its readiness wait.
            if case .activeFile(let file) = source, case .file = file,
               let lockedContentState, lockedContentState.previewLockState(for: file) == nil {
                await lockedContentState.refresh(file: file)
            }
            let revision = await diskRevision(for: source)
            await diskMutationTask?.value
            let thumbnail: FileCoverThumbnail?
            if let revision {
                thumbnail = await diskCache.load(
                    key: cacheKey, revision: revision,
                    maxPixelSize: source.thumbnailMaxPixelSize
                )
            } else {
                thumbnail = nil
            }
            let currentRevision = thumbnail == nil ? nil : await diskRevision(for: source)
            guard !Task.isCancelled,
                  generation == cacheGenerations[cacheKey, default: 0] else { return }
            let resolvedPriority = diskLookupPriorities.removeValue(forKey: cacheKey) ?? priority
            diskLookupTasks[cacheKey] = nil
            guard !shouldSkipLockedSource(source) else { return }

            if let thumbnail, currentRevision == revision {
                publish(thumbnail, forID: source.id, cacheKey: cacheKey)
                logger.debug("Restored persisted preview for \(source.id)")
            } else {
                requestGeneration(
                    source: source, colorScheme: colorScheme, priority: resolvedPriority,
                    forceRefresh: false, cacheKey: cacheKey
                )
            }
        }
    }

    private func cancelDiskLookup(forKey key: String) {
        diskLookupTasks.removeValue(forKey: key)?.cancel()
        diskLookupPriorities.removeValue(forKey: key)
    }

    private func removeDiskPreview(forKey key: String) {
        let previousMutation = diskMutationTask
        let diskCache = diskCache
        // Keep invalidation and later writes in request order, including refresh races.
        diskMutationTask = Task {
            await previousMutation?.value
            await diskCache.remove(key: key)
        }
    }

    private func persist(
        _ thumbnail: FileCoverThumbnail, source: Source,
        cacheKey: String, revision: String?, generation: UInt64
    ) {
        guard let revision else { return }
        let previousMutation = diskMutationTask
        diskMutationTask = Task { @MainActor [weak self] in
            await previousMutation?.value
            guard let self, generation == cacheGenerations[cacheKey, default: 0],
                  allowsDiskPersistence(for: source) else { return }
            if !(await diskCache.store(thumbnail, key: cacheKey, revision: revision)) {
                logger.debug("Could not persist preview for \(source.id)")
            }
        }
    }

    private func publish(_ thumbnail: FileCoverThumbnail, forID id: String, cacheKey: String) {
        let image = platformImage(from: thumbnail)
        cache.setObject(image, forKey: cacheKey as NSString, cost: thumbnail.memoryCost)
        NotificationCenter.default.post(name: .filePreviewDidUpdate, object: id)
    }

    private func platformImage(from thumbnail: FileCoverThumbnail) -> PlatformImage {
#if os(macOS)
        NSImage(
            cgImage: thumbnail.image,
            size: CGSize(width: CGFloat(thumbnail.image.width), height: CGFloat(thumbnail.image.height))
        )
#else
        UIImage(cgImage: thumbnail.image)
#endif
    }

    private func allowsDiskPersistence(for source: Source) -> Bool {
        // In-memory decrypted scenes and checkpoint previews have no durable
        // source revision. Protected library files must never leave plaintext PNGs.
        guard case .activeFile(let file) = source else { return false }
        if case .file = file {
            return lockedContentState?.previewLockState(for: file) == .plaintext
        }
        return true
    }

    private func diskRevision(for source: Source) async -> String? {
        guard allowsDiskPersistence(for: source), case .activeFile(let activeFile) = source else {
            return nil
        }
        let contentRevision: String
        switch activeFile {
            case .file(let file):
                let updatedAt = file.updatedAt?.timeIntervalSince1970 ?? 0
                var storageRevision = "coreData"
                if let path = file.filePath,
                   let url = try? await FileStorageManager.shared.getFileURL(relativePath: path) {
                    storageRevision = await diskCache.fileRevision(at: url) ?? "unavailable"
                }
                contentRevision = "library:\(updatedAt):\(storageRevision)"
            case .localFile(let url):
                let diskCache = diskCache
                let revision = try? await LocalFolder.withSecurityScopedAccessToContainingFolder(for: url) {
                    await diskCache.fileRevision(at: url)
                }
                guard let revision else { return nil }
                contentRevision = "local:\(revision)"
            case .temporaryFile(let url):
                guard let revision = await diskCache.fileRevision(at: url) else { return nil }
                contentRevision = "temporary:\(revision)"
            case .collaborationFile(let file):
                contentRevision = "collaboration:\(file.updatedAt?.timeIntervalSince1970 ?? 0)"
            case .cloudStorageFile(let reference):
                guard let revision = await CloudStorageDocumentStore.shared.previewContentRevision(for: reference) else {
                    return nil
                }
                contentRevision = "cloud:\(revision)"
        }
        let viewportRevision = activeFile.usesLocalViewportSidecar
            ? await ExcalidrawViewportStateStore.shared.previewRevision(fileID: activeFile.id)
            : "embedded"
        return "\(contentRevision):viewport:\(viewportRevision)"
    }

    private func removePersistedPreviews(forID id: String) {
        for scheme in [ColorScheme.light, .dark] {
            let key = FileItemPreviewCache.cacheKey(forID: id, colorScheme: scheme) as String
            cacheGenerations[key, default: 0] &+= 1
            cancelDiskLookup(forKey: key)
            removeDiskPreview(forKey: key)
        }
    }

    private func invalidateOtherAppearance(forID id: String, colorScheme: ColorScheme) {
        let otherScheme: ColorScheme = colorScheme == .light ? .dark : .light
        let key = FileItemPreviewCache.cacheKey(forID: id, colorScheme: otherScheme) as String
        cache.removeObject(forKey: key as NSString)
        cacheGenerations[key, default: 0] &+= 1
        cancelDiskLookup(forKey: key)
        removeDiskPreview(forKey: key)
    }

    private func enqueue(
        source: Source,
        colorScheme: ColorScheme,
        forceRefresh: Bool,
        priority: Priority,
        cacheKey: String,
        retryCount: Int
    ) {
        queuedKeys.insert(cacheKey)
        queue.append(Job(
            source: source,
            colorScheme: colorScheme,
            forceRefresh: forceRefresh,
            priority: priority,
            sequence: nextSequence,
            retryCount: retryCount,
            cacheGeneration: cacheGenerations[cacheKey, default: 0]
        ))
        nextSequence += 1
        sortQueue()
        startProcessingIfNeeded()
    }

    func request(
        activeFile: FileState.ActiveFile,
        colorScheme: ColorScheme,
        priority: Priority = .background,
        forceRefresh: Bool = false
    ) {
        request(
            source: .activeFile(activeFile),
            colorScheme: colorScheme,
            priority: priority,
            forceRefresh: forceRefresh
        )
    }

    func refreshCover(
        for activeFile: FileState.ActiveFile,
        priority: Priority = .userInitiated
    ) {
        invalidateOtherAppearance(forID: activeFile.canonicalID, colorScheme: currentColorScheme)
        request(
            activeFile: activeFile,
            colorScheme: currentColorScheme,
            priority: priority,
            forceRefresh: true
        )
    }

    func refreshCoverIfTracked(
        for activeFile: FileState.ActiveFile,
        priority: Priority
    ) {
        let cacheKey = FileItemPreviewCache.cacheKey(
            forID: activeFile.canonicalID,
            colorScheme: currentColorScheme
        ) as String
        guard requestedKeys.contains(cacheKey) else { return }
        if case .localFile = activeFile, inFlightKeys.contains(cacheKey) {
            // The current job can finish with the downloaded file. Keep the event for a failed job.
            downloadFinishedDuringPreview.insert(cacheKey)
            return
        }
        refreshCover(for: activeFile, priority: priority)
    }

    func request<Checkpoint: FileCheckpointRepresentable>(
        checkpoint: Checkpoint,
        colorScheme: ColorScheme,
        priority: Priority = .background,
        forceRefresh: Bool = false
    ) {
        request(
            source: .checkpoint(.init(
                objectID: checkpoint.objectID,
                cacheID: Self.checkpointPreviewID(for: checkpoint)
            )),
            colorScheme: colorScheme,
            priority: priority,
            forceRefresh: forceRefresh
        )
    }

    static func checkpointPreviewID<Checkpoint: FileCheckpointRepresentable>(for checkpoint: Checkpoint) -> String {
        let contentVersion = checkpoint.updatedAt?.timeIntervalSinceReferenceDate ?? 0
        if let fileCheckpoint = checkpoint as? FileCheckpoint,
           let id = fileCheckpoint.id?.uuidString {
            return "checkpoint:\(id):\(contentVersion)"
        }

        if let localFileCheckpoint = checkpoint as? LocalFileCheckpoint,
           let id = localFileCheckpoint.id?.uuidString {
            return "checkpoint:\(id):\(contentVersion)"
        }

        return "checkpoint:\(checkpoint.objectID.uriRepresentation().absoluteString):\(contentVersion)"
    }

    func isLoadingPreview(forID id: String, colorScheme: ColorScheme) -> Bool {
        let cacheKey = FileItemPreviewCache.cacheKey(forID: id, colorScheme: colorScheme) as String
        return diskLookupPriorities[cacheKey] != nil
            || queuedKeys.contains(cacheKey)
            || inFlightKeys.contains(cacheKey)
    }

    func prioritizeRecentlyVisibleFiles(
        _ files: [FileState.ActiveFile],
        colorScheme: ColorScheme,
        limit: Int = 20
    ) {
        currentColorScheme = colorScheme
        let files = Array(files.prefix(limit))
        let prewarmKey = CoverPrewarmKey(
            colorScheme: colorScheme,
            fileIDs: files.map(\.id)
        )
        guard prewarmKey != lastRecentlyVisiblePrewarmKey else { return }
        lastRecentlyVisiblePrewarmKey = prewarmKey

        for file in files {
            request(
                activeFile: file,
                colorScheme: colorScheme,
                priority: .recently
            )
        }
    }

    func scheduleRecentCoverPrewarm(
        colorScheme: ColorScheme,
        delay: UInt64 = 1_500_000_000
    ) {
        currentColorScheme = colorScheme
        prewarmTask?.cancel()
        prewarmTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: delay)
            guard !Task.isCancelled else { return }
            enqueueRecentlyUsedCovers(colorScheme: colorScheme)
        }
    }

    func cancelPrewarm() {
        prewarmTask?.cancel()
        prewarmTask = nil
    }

    func refreshLibraryCoversForLockStateChange(colorScheme: ColorScheme) {
        currentColorScheme = colorScheme
        guard let context,
              let lockedContentState else {
            return
        }

        let fetchRequest = NSFetchRequest<File>(entityName: "File")
        fetchRequest.predicate = NSPredicate(format: "inTrash == NO")
        fetchRequest.sortDescriptors = [
            NSSortDescriptor(key: "visitedAt", ascending: false),
            NSSortDescriptor(key: "updatedAt", ascending: false),
            NSSortDescriptor(key: "createdAt", ascending: false)
        ]

        do {
            let files = try context.fetch(fetchRequest)
            for file in files {
                let activeFile = FileState.ActiveFile.file(file)
                switch lockedContentState.previewLockState(for: activeFile) {
                    case .locked:
                        removePersistedPreviews(forID: activeFile.canonicalID)
                        continue

                    case .temporarilyUnlocked:
                        removePersistedPreviews(forID: activeFile.canonicalID)
                        request(
                            activeFile: activeFile,
                            colorScheme: colorScheme,
                            priority: .recently,
                            forceRefresh: false
                        )

                    case .plaintext:
                        request(
                            activeFile: activeFile,
                            colorScheme: colorScheme,
                            priority: .background
                        )

                    case .none:
                        continue
                }
            }
        } catch {
            logger.warning("Failed to refresh library covers for lock state change: \(error)")
        }
    }

    func cacheCurrentViewportPreview(for activeFile: FileState.ActiveFile) async {
        let source = Source.activeFile(activeFile)
        let colorScheme = currentColorScheme
        let cacheKey = FileItemPreviewCache.cacheKey(forID: source.id, colorScheme: colorScheme) as String
        let coordinator: ExcalidrawCanvasView.Coordinator? = {
            if case .collaborationFile = activeFile {
                return fileState?.excalidrawCollaborationWebCoordinator
            }
            return fileState?.excalidrawWebCoordinator
        }()
        let requiresLoadedFileMatch: Bool = {
            if case .collaborationFile = activeFile {
                return false
            }
            return true
        }()
        guard !shouldSkipLockedSource(source),
              let coordinator,
              !coordinator.isLoading,
              (!requiresLoadedFileMatch || coordinator.documentSyncController.currentLoadedFileID == activeFile.id) else {
            return
        }

        do {
            cacheGenerations[cacheKey, default: 0] &+= 1
            let generation = cacheGenerations[cacheKey, default: 0]
            cancelDiskLookup(forKey: cacheKey)
            let result = try await coordinator.exportCurrentViewportToPNGData()
            let revision = await diskRevision(for: source)
            guard let thumbnail = await diskCache.thumbnail(
                from: result.data,
                maxPixelSize: source.thumbnailMaxPixelSize
            ) else {
                logger.warning("Failed to downsample current viewport preview for \(activeFile.canonicalID)")
                return
            }
            guard generation == cacheGenerations[cacheKey, default: 0],
                  !shouldSkipLockedSource(source),
                  (!requiresLoadedFileMatch || coordinator.documentSyncController.currentLoadedFileID == activeFile.id) else {
                return
            }
            publish(thumbnail, forID: source.id, cacheKey: cacheKey)
            invalidateOtherAppearance(forID: source.id, colorScheme: colorScheme)
            persist(thumbnail, source: source, cacheKey: cacheKey, revision: revision, generation: generation)
            logger.debug("Cached current viewport preview for \(activeFile.canonicalID)")
        } catch {
            logger.debug("Failed to cache current viewport preview for \(activeFile.canonicalID): \(error)")
        }
    }

    private func sortQueue() {
        queue.sort {
            if $0.priority.rawValue != $1.priority.rawValue {
                return $0.priority.rawValue > $1.priority.rawValue
            }
            return $0.sequence < $1.sequence
        }
    }

    private func startProcessingIfNeeded() {
        guard processingTask == nil else { return }
        processingTask = Task { @MainActor in
            await processQueue()
        }
    }

    private func processQueue() async {
        defer {
            processingTask = nil
            if !queue.isEmpty {
                startProcessingIfNeeded()
            }
        }

        while !Task.isCancelled, !queue.isEmpty {
            guard let jobIndex = queue.firstIndex(where: { !shouldDeferForActiveFile($0) }) else {
                try? await Task.sleep(nanoseconds: 750_000_000)
                continue
            }

            let job = queue.remove(at: jobIndex)
            queuedKeys.remove(job.cacheKey)

            guard job.cacheGeneration == cacheGenerations[job.cacheKey, default: 0] else {
                continue
            }

            if !job.forceRefresh,
               cache.object(forKey: job.cacheKey as NSString) != nil {
                continue
            }

            inFlightKeys.insert(job.cacheKey)
            let result = await generate(job)
            if result == .retry {
                try? await Task.sleep(nanoseconds: 750_000_000)
            }
            inFlightKeys.remove(job.cacheKey)
            let downloadFinished = downloadFinishedDuringPreview.remove(job.cacheKey) != nil

            guard !Task.isCancelled else { return }
            if result == .retry || (downloadFinished && cache.object(forKey: job.cacheKey as NSString) == nil) {
                requeue(job)
            }
        }
    }

    private func shouldDeferForActiveFile(_ job: Job) -> Bool {
        !job.source.isCheckpointPreview
        && job.priority.rawValue < Priority.userInitiated.rawValue
        && fileState?.currentActiveFile != nil
    }

    private func requeue(_ job: Job) {
        guard job.retryCount < maximumRetryCount else {
            logger.warning("Dropped preview generation after retries for \(job.source.id)")
            return
        }

        guard (job.forceRefresh || cache.object(forKey: job.cacheKey as NSString) == nil),
              job.cacheGeneration == cacheGenerations[job.cacheKey, default: 0],
              !queuedKeys.contains(job.cacheKey),
              !inFlightKeys.contains(job.cacheKey) else {
            return
        }

        queuedKeys.insert(job.cacheKey)
        queue.append(Job(
            source: job.source,
            colorScheme: job.colorScheme,
            forceRefresh: job.forceRefresh,
            priority: job.priority,
            sequence: nextSequence,
            retryCount: job.retryCount + 1,
            cacheGeneration: job.cacheGeneration
        ))
        nextSequence += 1
        sortQueue()
    }

    private func enqueueRecentlyUsedCovers(colorScheme: ColorScheme) {
        guard let context else { return }

        let fileRequest = NSFetchRequest<File>(entityName: "File")
        fileRequest.predicate = NSPredicate(format: "inTrash == NO")
        fileRequest.sortDescriptors = [
            NSSortDescriptor(key: "visitedAt", ascending: false),
            NSSortDescriptor(key: "updatedAt", ascending: false),
            NSSortDescriptor(key: "createdAt", ascending: false)
        ]
        fileRequest.fetchLimit = 20

        let collaborationRequest = NSFetchRequest<CollaborationFile>(entityName: "CollaborationFile")
        collaborationRequest.predicate = NSPredicate(format: "inTrash == NO")
        collaborationRequest.sortDescriptors = [
            NSSortDescriptor(key: "visitedAt", ascending: false),
            NSSortDescriptor(key: "updatedAt", ascending: false),
            NSSortDescriptor(key: "createdAt", ascending: false)
        ]
        collaborationRequest.fetchLimit = 20

        do {
            let files = try context.fetch(fileRequest)
            let collaborationFiles = try context.fetch(collaborationRequest)
            let recentFiles: [FileState.ActiveFile] = files.map { .file($0) }
                + collaborationFiles.map { .collaborationFile($0) }

            for file in recentFiles.sorted(by: { lhs, rhs in
                recentDate(for: lhs) > recentDate(for: rhs)
            }).prefix(20) {
                request(
                    activeFile: file,
                    colorScheme: colorScheme,
                    priority: .recently
                )
            }
        } catch {
            logger.warning("Failed to enqueue recently used cover prewarm: \(error)")
        }
    }

    private func shouldSkipLockedSource(_ source: Source) -> Bool {
        guard case .activeFile(let activeFile) = source,
              case .file = activeFile,
              let lockState = lockedContentState?.previewLockState(for: activeFile) else {
            return false
        }

        return lockState == .locked
    }

    private func recentDate(for file: FileState.ActiveFile) -> Date {
        switch file {
            case .file(let file):
                return file.visitedAt ?? file.updatedAt ?? file.createdAt ?? .distantPast
            case .collaborationFile(let file):
                return file.visitedAt ?? file.updatedAt ?? file.createdAt ?? .distantPast
            case .localFile(let url), .temporaryFile(let url):
                let resourceValues = try? url.resourceValues(forKeys: [
                    .contentModificationDateKey,
                    .creationDateKey
                ])
                return max(
                    resourceValues?.contentModificationDate ?? .distantPast,
                    resourceValues?.creationDate ?? .distantPast
                )
            case .cloudStorageFile:
                return .distantPast
        }
    }

    private func generate(_ job: Job) async -> GenerationResult {
        guard let coordinator = await waitForPreviewExporter() else {
            logger.debug("Preview export coordinator unavailable for \(job.source.id), retry=\(job.retryCount)")
            return .retry
        }

        do {
            let excalidrawFile: ExcalidrawFile
            let mediaHydrationFileObjectID: NSManagedObjectID?

            switch job.source {
                case .activeFile(let activeFile):
                    switch activeFile {
                        case .file(let file):
                            mediaHydrationFileObjectID = file.objectID
                            if let lockedContentState {
                                await lockedContentState.refresh(
                                    fileObjectID: file.objectID,
                                    fileID: activeFile.id
                                )
                                if lockedContentState.previewLockState(for: activeFile) == .locked {
                                    return .completed
                                }
                            }
                            let content = try await file.loadContent(applyingLocalViewport: true)
                            excalidrawFile = try ExcalidrawFile(data: content, id: activeFile.id)

                        case .localFile(let url):
                            mediaHydrationFileObjectID = nil
                            excalidrawFile = try await loadLocalFileForPreview(at: url)

                        case .temporaryFile(let url):
                            mediaHydrationFileObjectID = nil
                            guard let fileState else { return .retry }
                            let content = try await fileState.readTemporaryFileContent(at: url)
                            excalidrawFile = try ExcalidrawFile(
                                data: content,
                                id: activeFile.id
                            )

                        case .collaborationFile(let collaborationFile):
                            mediaHydrationFileObjectID = nil
                            let content = try await collaborationFile.loadContent()
                            excalidrawFile = try ExcalidrawFile(
                                data: content,
                                id: collaborationFile.id?.uuidString
                            )

                        case .cloudStorageFile(let reference):
                            mediaHydrationFileObjectID = nil
                            let documentStore = CloudStorageDocumentStore.shared
                            guard let content = try await documentStore.cachedContent(for: reference) else {
                                return .completed
                            }
                            let contentWithViewport = try await ExcalidrawViewportStateStore.shared
                                .contentDataByApplyingStoredViewport(
                                    to: content,
                                    fileID: activeFile.id
                                )
                            excalidrawFile = try ExcalidrawFile(
                                data: contentWithViewport,
                                id: activeFile.id
                            )
                    }

                case .excalidrawFile(let file):
                    mediaHydrationFileObjectID = nil
                    excalidrawFile = file

                case .checkpoint(let checkpointSource):
                    guard let context else {
                        return .retry
                    }

                    let object = try context.existingObject(with: checkpointSource.objectID)
                    context.refresh(object, mergeChanges: true)
                    if let checkpoint = object as? FileCheckpoint {
                        mediaHydrationFileObjectID = checkpoint.file?.objectID
                        let content = try await checkpoint.loadContent()
                        excalidrawFile = try await FileCheckpointContentDecoder.shared.decode(
                            content,
                            id: checkpointSource.cacheID
                        )
                    } else if let checkpoint = object as? LocalFileCheckpoint,
                              let content = checkpoint.content {
                        mediaHydrationFileObjectID = nil
                        excalidrawFile = try await FileCheckpointContentDecoder.shared.decode(
                            content,
                            id: checkpointSource.cacheID
                        )
                    } else {
                        return .completed
                    }
            }

            let previewFile = await hydrateMediaForPreview(
                excalidrawFile,
                fileObjectID: mediaHydrationFileObjectID
            )

            guard !Task.isCancelled else { return .completed }

            let revision = await diskRevision(for: job.source)
            let png: Data
            do {
                let sceneData: Data
                if job.source.isCheckpointPreview,
                   previewFile.files.count == excalidrawFile.files.count,
                   let content = excalidrawFile.content {
                    // Checkpoints already contain their embedded files. Only
                    // rewrite them if library media had to be added above.
                    sceneData = content
                } else {
                    sceneData = try await prepareViewportPreviewScene(for: previewFile)
                }
                try Task.checkCancellation()
                png = try await coordinator.exportViewportPreviewPNGData(
                    sceneData: sceneData,
                    colorScheme: job.colorScheme
                )
            } catch {
                guard !Task.isCancelled else { return .completed }
                logger.debug("Failed to export viewport preview for \(job.source.id): \(error), retry=\(job.retryCount)")
                return .retry
            }

            guard !Task.isCancelled,
                  job.cacheGeneration == cacheGenerations[job.cacheKey, default: 0] else {
                return .completed
            }

            let thumbnail = await diskCache.thumbnail(
                from: png,
                maxPixelSize: job.source.thumbnailMaxPixelSize
            )
            guard let thumbnail else {
                logger.warning("Failed to downsample preview image for \(job.source.id)")
                return .completed
            }

            guard !Task.isCancelled,
                  job.cacheGeneration == cacheGenerations[job.cacheKey, default: 0],
                  !shouldSkipLockedSource(job.source) else { return .completed }
            publish(thumbnail, forID: job.source.id, cacheKey: job.cacheKey)
            if await diskRevision(for: job.source) == revision {
                persist(thumbnail, source: job.source, cacheKey: job.cacheKey,
                        revision: revision, generation: job.cacheGeneration)
            }
            logger.debug("Cached generated preview for \(job.source.id)")
            return .completed
        } catch {
            guard !Task.isCancelled else { return .completed }
            logger.debug("Failed to generate preview for \(job.source.id): \(error)")
#if os(iOS)
            // File Provider may deny the first read while a linked folder is becoming available.
            if case .activeFile(.localFile) = job.source,
               LocalFolder.isReadPermissionDenied(error) {
                return .retry
            }
#endif
            return .completed
        }
    }

    private func migrateCloudStorageCoverIdentities(
        _ change: CloudStorageItemIdentityChange
    ) {
        for (oldItemID, newItem) in change.replacements where newItem.kind == .file {
            let oldReference = CloudStorageDocumentReference(
                locationID: change.location.id,
                providerID: change.location.providerID,
                accountID: change.location.accountID,
                itemID: oldItemID,
                lastKnownName: newItem.name
            )
            let newReference = CloudStorageDocumentReference(
                locationID: change.location.id,
                providerID: change.location.providerID,
                accountID: change.location.accountID,
                itemID: newItem.id,
                lastKnownName: newItem.name,
                lastKnownModifiedAt: newItem.modifiedAt
            )
            migratePreview(
                fromID: oldReference.id,
                to: .cloudStorageFile(newReference)
            )
        }
    }

    private func migratePreview(
        fromID oldID: String,
        to activeFile: FileState.ActiveFile
    ) {
        let newID = activeFile.canonicalID
        guard oldID != newID else { return }

        let colorSchemes: [ColorScheme] = [.light, .dark]
        let migratedImages = Dictionary(uniqueKeysWithValues: colorSchemes.compactMap { scheme in
            cache.getPreviewCache(forID: oldID, colorScheme: scheme).map {
                (scheme, $0)
            }
        })
        let wasTracked = colorSchemes.contains { scheme in
            requestedKeys.contains(
                FileItemPreviewCache.cacheKey(forID: oldID, colorScheme: scheme) as String
            ) || requestedKeys.contains(
                FileItemPreviewCache.cacheKey(forID: newID, colorScheme: scheme) as String
            )
        }

        invalidatePreview(forID: oldID)
        invalidatePreview(forID: newID)
        for (scheme, image) in migratedImages {
            cache.setObject(
                image,
                forKey: FileItemPreviewCache.cacheKey(forID: newID, colorScheme: scheme)
            )
        }

        NotificationCenter.default.post(
            name: .filePreviewDidUpdate,
            object: newID
        )
        if wasTracked {
            request(
                activeFile: activeFile,
                colorScheme: currentColorScheme,
                priority: .userInitiated,
                forceRefresh: true
            )
        }
    }

    private func invalidatePreview(forID fileID: String) {
        for colorScheme in [ColorScheme.light, .dark] {
            let cacheKey = FileItemPreviewCache.cacheKey(
                forID: fileID,
                colorScheme: colorScheme
            ) as String
            cacheGenerations[cacheKey, default: 0] &+= 1
            cancelDiskLookup(forKey: cacheKey)
            removeDiskPreview(forKey: cacheKey)
            queue.removeAll { $0.cacheKey == cacheKey }
            queuedKeys.remove(cacheKey)
            requestedKeys.remove(cacheKey)
            downloadFinishedDuringPreview.remove(cacheKey)
            cache.removeObject(forKey: cacheKey as NSString)
        }
    }

    private func prepareViewportPreviewScene(
        for excalidrawFile: ExcalidrawFile
    ) async throws -> Data {
        try await Task.detached(priority: Task.currentPriority) {
            var exportFile = excalidrawFile
            if exportFile.content != nil {
                try exportFile.updateContentFilesFromFiles()
            }
            return try exportFile.content ?? JSONEncoder().encode(exportFile)
        }.value
    }

    private func waitForPreviewExporter() async -> ExcalidrawCanvasView.Coordinator? {
        var lastReadinessSummary = "coordinator=nil"
        for _ in 0..<20 {
            guard !Task.isCancelled else { return nil }

            if let coordinator = fileState?.excalidrawWebCoordinator {
                lastReadinessSummary = coordinator.previewExportReadinessSummary
                if coordinator.isReadyForPreviewExport {
                    return coordinator
                }
            } else {
                lastReadinessSummary = "coordinator=nil"
            }

            try? await Task.sleep(nanoseconds: 250_000_000)
        }

        logger.debug("Preview export coordinator unavailable: \(lastReadinessSummary)")
        return nil
    }

    private func loadLocalFileForPreview(at url: URL) async throws -> ExcalidrawFile {
        try await FileSyncCoordinator.shared.readFile(url, reportsReadFailure: false) { coordinatedURL in
            try ExcalidrawFile(contentsOf: coordinatedURL)
        }
    }

    private func hydrateMediaForPreview(
        _ excalidrawFile: ExcalidrawFile,
        fileObjectID: NSManagedObjectID?
    ) async -> ExcalidrawFile {
        guard let fileObjectID,
              excalidrawFile.files.isEmpty,
              excalidrawFile.elements.contains(where: \.isImageElement) else {
            return excalidrawFile
        }

        do {
            let resources = try await PersistenceController.shared
                .mediaItemRepository
                .getResourceFiles(forFile: fileObjectID)
            guard !resources.isEmpty else { return excalidrawFile }

            var hydratedFile = excalidrawFile
            let resourceFiles = Dictionary(
                resources.map { ($0.id, $0) },
                uniquingKeysWith: { existing, _ in existing }
            )
            hydratedFile.files = resourceFiles.merging(hydratedFile.files) { _, fileResource in
                fileResource
            }
            return hydratedFile
        } catch {
            logger.warning("Failed to hydrate media for preview \(excalidrawFile.id): \(error)")
            return excalidrawFile
        }
    }
}

private extension ExcalidrawElement {
    var isImageElement: Bool {
        if case .image = self {
            return true
        }
        return false
    }
}
