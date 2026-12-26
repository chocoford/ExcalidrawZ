import Foundation
#if os(iOS)
import UIKit
#endif
import Logging

/// Owns the platform-specific access lifetime for documents opened in place.
/// FileState supplies the URLs still owned by workspaces and editor sessions;
/// this store handles document sessions, security-scope leases, and cleanup.
@MainActor
final class OpenInPlaceAccessStore {
    private let logger = Logger(label: "OpenInPlaceAccessStore")
    private var closeTasks: [URL: Task<Void, Never>] = [:]
    private var retainedURLs: Set<URL> = []

#if os(iOS)
    private var sessions: [URL: OpenInPlaceDocumentSession] = [:]
    private var openingSessions: [URL: Task<Void, Error>] = [:]
#else
    private var leases: [URL: SecurityScopedResourceLease] = [:]
#endif

    nonisolated init() {}

    func prepareAccess(to url: URL) async throws {
        let key = url.standardizedFileURL
        retainAccess(to: key)
#if os(iOS)
        guard sessions[key] == nil else { return }
        if let openingSession = openingSessions[key] {
            try await openingSession.value
            return
        }

        let openingSession = Task {
            defer { openingSessions[key] = nil }
            do {
                sessions[key] = try await OpenInPlaceDocumentSession.open(url: url)
                logger.debug("Opened external document session: \(url.lastPathComponent)")
                if !retainedURLs.contains(key) {
                    releaseAccess(to: key)
                }
            } catch {
                retainedURLs.remove(key)
                throw error
            }
        }
        openingSessions[key] = openingSession
        try await openingSession.value
#else
        guard leases[key] == nil else { return }
        guard let lease = SecurityScopedResourceLease(url: url) else {
            retainedURLs.remove(key)
            logger.warning("Failed to retain open-in-place access: \(url.lastPathComponent)")
            throw AppError.urlError(.startAccessingSecurityScopedResourceFailed)
        }
        leases[key] = lease
        logger.debug("Retained open-in-place access: \(url.lastPathComponent)")
#endif
    }

    func retainAccess(to url: URL) {
        let key = url.standardizedFileURL
        retainedURLs.insert(key)
        if let closeTask = closeTasks.removeValue(forKey: key) {
            closeTask.cancel()
            logger.debug("Cancelled open-in-place access release: \(key.lastPathComponent)")
        }
    }

    func content(for url: URL) -> Data? {
#if os(iOS)
        sessions[url.standardizedFileURL]?.content
#else
        nil
#endif
    }

    func needsSaveRetry(for url: URL) -> Bool {
#if os(iOS)
        sessions[url.standardizedFileURL]?.needsSaveRetry == true
#else
        false
#endif
    }

    func save(_ content: Data, to url: URL) async throws -> Bool {
#if os(iOS)
        guard let session = sessions[url.standardizedFileURL] else { return false }
        try await session.save(content: content)
        return true
#else
        return false
#endif
    }

    func releaseAccess(to url: URL) {
        let key = url.standardizedFileURL
#if os(iOS)
        retainedURLs.remove(key)
        guard sessions[key] != nil, closeTasks[key] == nil else { return }
        logger.debug("Scheduled external document session close: \(key.lastPathComponent)")
        closeTasks[key] = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 5_000_000_000)
            guard !Task.isCancelled, let self else { return }

            self.closeTasks[key] = nil
            guard !self.retainedURLs.contains(key),
                  let session = self.sessions.removeValue(forKey: key) else {
                return
            }
            await session.close()
            self.logger.debug("Closed external document session: \(key.lastPathComponent)")
        }
#else
        retainedURLs.remove(key)
        guard leases[key] != nil, closeTasks[key] == nil else { return }
        logger.debug("Scheduled open-in-place access release: \(key.lastPathComponent)")
        closeTasks[key] = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 5_000_000_000)
            guard !Task.isCancelled, let self else { return }

            self.closeTasks[key] = nil
            guard !self.retainedURLs.contains(key) else { return }
            self.leases[key] = nil
            self.logger.debug("Released open-in-place access: \(key.lastPathComponent)")
        }
#endif
    }
}

#if os(iOS)

/// Keeps an external document open for the lifetime of a Temporary workspace.
/// `UIDocument` owns the security-scoped URL and acts as its file presenter.
@MainActor
final class OpenInPlaceDocumentSession {
    let url: URL
    private(set) var needsSaveRetry = false

    private let document: OpenInPlaceDataDocument
    private var pendingSave: Task<Void, Error>?

    private init(url: URL, document: OpenInPlaceDataDocument) {
        self.url = url
        self.document = document
    }

    static func open(url: URL) async throws -> OpenInPlaceDocumentSession {
        let document = OpenInPlaceDataDocument(fileURL: url)
        let didOpen = await withCheckedContinuation { continuation in
            document.open { success in
                continuation.resume(returning: success)
            }
        }

        guard didOpen else {
            throw CocoaError(.fileReadNoPermission, userInfo: [NSURLErrorKey: url])
        }

        return OpenInPlaceDocumentSession(url: url, document: document)
    }

    var content: Data {
        document.content
    }

    func save(content: Data) async throws {
        let previousSave = pendingSave
        let save = Task {
            // UIDocument reads its contents asynchronously. Keep each payload
            // in place until that save completes, even when it fails.
            _ = await previousSave?.result
            try await saveToDocument(content)
        }
        pendingSave = save
        try await save.value
    }

    private func saveToDocument(_ content: Data) async throws {
        if document.content != content {
            document.replaceContent(with: content)
        }
        let didSave = await withCheckedContinuation { continuation in
            document.save(to: url, for: .forOverwriting) { success in
                continuation.resume(returning: success)
            }
        }
        needsSaveRetry = !didSave
        guard didSave else {
            throw CocoaError(.fileWriteUnknown, userInfo: [NSURLErrorKey: url])
        }
    }

    func close() async {
        _ = await pendingSave?.result
        guard document.documentState.contains(.closed) == false else { return }
        await withCheckedContinuation { continuation in
            document.close { _ in
                continuation.resume()
            }
        }
    }
}

private final class OpenInPlaceDataDocument: UIDocument {
    private(set) var content = Data()

    func replaceContent(with content: Data) {
        self.content = content
        updateChangeCount(.done)
    }

    override func load(fromContents contents: Any, ofType typeName: String?) throws {
        if let data = contents as? Data {
            content = data
        } else if let fileWrapper = contents as? FileWrapper,
                  let data = fileWrapper.regularFileContents {
            content = data
        } else {
            throw CocoaError(.fileReadCorruptFile)
        }
    }

    override func contents(forType typeName: String) throws -> Any {
        content
    }
}
#else
private final class SecurityScopedResourceLease {
    let url: URL

    init?(url: URL) {
        guard url.startAccessingSecurityScopedResource() else { return nil }
        self.url = url
    }

    deinit {
        url.stopAccessingSecurityScopedResource()
    }
}
#endif
