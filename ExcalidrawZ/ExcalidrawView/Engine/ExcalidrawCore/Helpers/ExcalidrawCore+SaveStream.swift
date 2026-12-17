//
//  ExcalidrawCore+SaveStream.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/06/23.
//

import Foundation

extension ExcalidrawCore {
    static let autosaveInputGuard = """
    if (deferWhileDrawing && window.__excalidrawZAutosaveInputIsBusy?.()) {
        return { deferredForCanvasInput: true };
    }
    """

    static func wasDeferredForCanvasInput(_ result: Any?) -> Bool {
        (result as? [String: Any])?["deferredForCanvasInput"] as? Bool == true
    }

    struct CurrentFileSaveStreamRequest: Sendable {
        var streamID: String
        var includeFiles: Bool
        var chunkSize: Int
    }

    struct CurrentFileSaveStreamResult: Sendable {
        var streamID: String
        var revision: Int?
        var elementCount: Int
        var fileCount: Int
        var documentData: Data
    }

    enum CurrentFileSaveStreamError: LocalizedError, Sendable {
        case unsupported
        case deferredForCanvasInput
        case missingStreamID
        case unknownStream(String)
        case duplicateStream(String)
        case unexpectedChunkIndex(expected: Int, actual: Int)
        case invalidBase64Chunk(index: Int)
        case failed(String)
        case timedOut

        var errorDescription: String? {
            switch self {
                case .unsupported:
                    return "The Web editor does not support chunked save streams."
                case .deferredForCanvasInput:
                    return "Automatic canvas snapshot deferred during drawing."
                case .missingStreamID:
                    return "Save stream message is missing stream id."
                case .unknownStream(let streamID):
                    return "Unknown save stream: \(streamID)."
                case .duplicateStream(let streamID):
                    return "Duplicate save stream: \(streamID)."
                case .unexpectedChunkIndex(let expected, let actual):
                    return "Unexpected save stream chunk index. Expected \(expected), got \(actual)."
                case .invalidBase64Chunk(let index):
                    return "Save stream chunk \(index) is not valid base64."
                case .failed(let message):
                    return message
                case .timedOut:
                    return "Timed out waiting for save stream."
            }
        }
    }

    final class CurrentFileSaveStreamBridge {
        private let sessionStore = CurrentFileSaveStreamSessionStore()

        /// Requests the Web editor to stream the current file snapshot back
        /// through `window.webkit.messageHandlers.excalidrawZ.postMessage`.
        ///
        /// Web-side contract:
        /// - implement `window.excalidrawZHelper.requestCurrentFileSaveStream(options)`
        /// - accept `{ streamId, chunkSize, includeFiles }`
        /// - return `{ supported: true }` after starting the stream
        /// - post `{ event: "currentFileSaveStreamStarted", data: { streamId, revision, elementCount, fileCount, totalBytes? } }`
        /// - post `{ event: "currentFileSaveStreamChunk", data: { streamId, index, base64 } }` in ascending index order
        /// - post `{ event: "currentFileSaveStreamFinished", data: { streamId, revision?, elementCount?, fileCount?, totalBytes?, sha256? } }`
        /// - on failure, post `{ event: "currentFileSaveStreamFailed", data: { streamId, message } }`
        ///
        /// The streamed bytes should be the same JSON document shape returned
        /// by direct snapshots: `{ elements, appState, files? }`.
        @MainActor
        func request(
            webView: ExcalidrawWebView,
            includeFiles: Bool,
            deferWhileDrawing: Bool,
            chunkSize: Int = 65_536,
            timeoutNanoseconds: UInt64 = 30_000_000_000
        ) async throws -> CurrentFileSaveStreamResult {
            guard !webView.isLoading else {
                throw InvalidJavaScriptResult()
            }

            let streamID = UUID().uuidString
            let request = CurrentFileSaveStreamRequest(
                streamID: streamID,
                includeFiles: includeFiles,
                chunkSize: chunkSize
            )
            try await sessionStore.register(streamID: streamID)

            do {
                let ack = try await webView.callAsyncJavaScript(
                    Self.requestScript(for: request),
                    arguments: ["deferWhileDrawing": deferWhileDrawing],
                    contentWorld: .page
                )
                if ExcalidrawCore.wasDeferredForCanvasInput(ack) {
                    throw CurrentFileSaveStreamError.deferredForCanvasInput
                }
                guard Self.acknowledgesSupport(ack) else {
                    await sessionStore.cancel(streamID: streamID)
                    throw CurrentFileSaveStreamError.unsupported
                }
                return try await sessionStore.wait(
                    streamID: streamID,
                    timeoutNanoseconds: timeoutNanoseconds
                )
            } catch {
                await sessionStore.cancel(streamID: streamID)
                throw error
            }
        }

        func receiveStarted(_ payload: CurrentFileSaveStreamStartedData) {
            Task {
                await sessionStore.receiveStarted(payload)
            }
        }

        func receiveChunk(_ payload: CurrentFileSaveStreamChunkData) {
            Task {
                await sessionStore.receiveChunk(payload)
            }
        }

        func receiveFinished(_ payload: CurrentFileSaveStreamFinishedData) {
            Task {
                await sessionStore.receiveFinished(payload)
            }
        }

        func receiveFailed(_ payload: CurrentFileSaveStreamFailedData) {
            Task {
                await sessionStore.receiveFailed(payload)
            }
        }

        private static func requestScript(
            for request: CurrentFileSaveStreamRequest
        ) throws -> String {
            let options: [String: Any] = [
                "streamId": request.streamID,
                "chunkSize": request.chunkSize,
                "includeFiles": request.includeFiles
            ]
            let optionsData = try JSONSerialization.data(withJSONObject: options)
            guard let optionsJSON = String(data: optionsData, encoding: .utf8) else {
                throw JSONEncodingFailed()
            }
            return """
            \(ExcalidrawCore.autosaveInputGuard)
            const helper = window.excalidrawZHelper;
            if (!helper || typeof helper.requestCurrentFileSaveStream !== "function") {
              return { supported: false };
            }
            return await helper.requestCurrentFileSaveStream(\(optionsJSON));
            """
        }

        private static func acknowledgesSupport(_ rawValue: Any?) -> Bool {
            guard let dictionary = rawValue as? [String: Any] else {
                return true
            }
            if let supported = dictionary["supported"] as? Bool {
                return supported
            }
            if let ok = dictionary["ok"] as? Bool {
                return ok
            }
            return true
        }
    }

    private actor CurrentFileSaveStreamSessionStore {
        private var sessions: [String: Session] = [:]

        func register(streamID: String) throws {
            guard sessions[streamID] == nil else {
                throw CurrentFileSaveStreamError.duplicateStream(streamID)
            }
            sessions[streamID] = Session()
        }

        func cancel(streamID: String) {
            let session = sessions.removeValue(forKey: streamID)
            session?.continuation?.resume(throwing: CancellationError())
        }

        func wait(
            streamID: String,
            timeoutNanoseconds: UInt64
        ) async throws -> CurrentFileSaveStreamResult {
            let timeoutTask = Task { [weak self] in
                do {
                    try await Task.sleep(nanoseconds: timeoutNanoseconds)
                    await self?.finish(
                        streamID: streamID,
                        result: .failure(CurrentFileSaveStreamError.timedOut)
                    )
                } catch {
                    return
                }
            }

            defer { timeoutTask.cancel() }

            return try await withTaskCancellationHandler {
                try await withCheckedThrowingContinuation { continuation in
                    guard var session = sessions[streamID] else {
                        continuation.resume(throwing: CurrentFileSaveStreamError.unknownStream(streamID))
                        return
                    }
                    if let completion = session.completion {
                        sessions.removeValue(forKey: streamID)
                        continuation.resume(with: completion)
                        return
                    }
                    session.continuation = continuation
                    sessions[streamID] = session
                }
            } onCancel: {
                Task {
                    await self.cancel(streamID: streamID)
                }
            }
        }

        func receiveStarted(_ payload: CurrentFileSaveStreamStartedData) {
            guard let streamID = payload.resolvedStreamID else { return }
            guard var session = sessions[streamID] else {
                return
            }
            session.revision = payload.revision
            session.elementCount = payload.elementCount
            session.fileCount = payload.fileCount
            sessions[streamID] = session
        }

        func receiveChunk(_ payload: CurrentFileSaveStreamChunkData) {
            guard let streamID = payload.resolvedStreamID,
                  let expectedIndex = sessions[streamID]?.nextChunkIndex else {
                return
            }
            guard payload.index == expectedIndex else {
                finish(
                    streamID: streamID,
                    result: .failure(CurrentFileSaveStreamError.unexpectedChunkIndex(
                        expected: expectedIndex,
                        actual: payload.index
                    ))
                )
                return
            }
            guard let chunk = Data(base64Encoded: payload.base64) else {
                finish(
                    streamID: streamID,
                    result: .failure(CurrentFileSaveStreamError.invalidBase64Chunk(index: payload.index))
                )
                return
            }

            // Mutate the stored buffer directly so appending a chunk does not
            // copy all the bytes already in the dictionary.
            sessions[streamID]?.data.append(chunk)
            sessions[streamID]?.nextChunkIndex += 1
        }

        func receiveFinished(_ payload: CurrentFileSaveStreamFinishedData) {
            guard let streamID = payload.resolvedStreamID else { return }

            guard let session = sessions[streamID] else {
                return
            }
            let result = CurrentFileSaveStreamResult(
                streamID: streamID,
                revision: payload.revision ?? session.revision,
                elementCount: payload.elementCount ?? session.elementCount ?? 0,
                fileCount: payload.fileCount ?? session.fileCount ?? 0,
                documentData: session.data
            )

            finish(streamID: streamID, result: .success(result))
        }

        func receiveFailed(_ payload: CurrentFileSaveStreamFailedData) {
            guard let streamID = payload.resolvedStreamID else { return }
            finish(
                streamID: streamID,
                result: .failure(
                    CurrentFileSaveStreamError.failed(payload.message ?? payload.error ?? "Save stream failed.")
                )
            )
        }

        private func finish(
            streamID: String,
            result: Result<CurrentFileSaveStreamResult, Error>
        ) {
            guard var session = sessions[streamID] else {
                return
            }
            if let continuation = session.continuation {
                sessions.removeValue(forKey: streamID)
                continuation.resume(with: result)
            } else {
                session.completion = result
                sessions[streamID] = session
            }
        }

        private struct Session {
            var data = Data()
            var nextChunkIndex = 0
            var revision: Int?
            var elementCount: Int?
            var fileCount: Int?
            var continuation: CheckedContinuation<CurrentFileSaveStreamResult, Error>?
            var completion: Result<CurrentFileSaveStreamResult, Error>?
        }
    }
}
