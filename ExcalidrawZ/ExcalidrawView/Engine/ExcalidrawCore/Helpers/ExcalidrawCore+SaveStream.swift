//
//  ExcalidrawCore+SaveStream.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/06/23.
//

import Foundation
import CryptoKit

extension ExcalidrawCore {
    static let autosaveInputGuard = """
    if (deferWhileDrawing) {
        const api = window.excalidrawZHelper?._api;
        if (window.__excalidrawZAutosaveInputIsBusy?.() ||
            (api && !api.isDestroyed && api.getAppState?.()?.cursorButton === "down")) {
            return { deferredForCanvasInput: true };
        }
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
        case unexpectedByteCount(expected: Int, actual: Int)
        case checksumMismatch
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
                case .unexpectedByteCount(let expected, let actual):
                    return "Save stream byte count mismatch. Expected \(expected), got \(actual)."
                case .checksumMismatch:
                    return "Save stream checksum mismatch."
                case .failed(let message):
                    return message
                case .timedOut:
                    return "Timed out waiting for save stream."
            }
        }
    }

    final class CurrentFileSaveStreamBridge {
        private enum StreamEvent: Sendable {
            case started(CurrentFileSaveStreamStartedData)
            case chunk(CurrentFileSaveStreamChunkData)
            case finished(CurrentFileSaveStreamFinishedData)
            case failed(CurrentFileSaveStreamFailedData)
        }

        private struct AutomaticRequest {
            let streamID: String
            var sentToWebView = false
        }

        private let sessionStore: CurrentFileSaveStreamSessionStore
        private let events: AsyncStream<StreamEvent>.Continuation
        @MainActor private var automaticRequest: AutomaticRequest?

        init() {
            let sessionStore = CurrentFileSaveStreamSessionStore()
            let (stream, continuation) = AsyncStream.makeStream(of: StreamEvent.self)
            self.sessionStore = sessionStore
            self.events = continuation

            // WebKit delivers the stream messages in order. A single consumer
            // preserves that order while decoding chunks off the main actor.
            Task {
                for await event in stream {
                    switch event {
                        case .started(let payload):
                            await sessionStore.receiveStarted(payload)
                        case .chunk(let payload):
                            await sessionStore.receiveChunk(payload)
                        case .finished(let payload):
                            await sessionStore.receiveFinished(payload)
                        case .failed(let payload):
                            await sessionStore.receiveFailed(payload)
                    }
                }
            }
        }

        deinit {
            events.finish()
        }

        /// Requests the Web editor to stream the current file snapshot back
        /// through `window.webkit.messageHandlers.excalidrawZ.postMessage`.
        ///
        /// Web-side contract:
        /// - implement `window.excalidrawZHelper.requestCurrentFileSaveStream(options)`
        /// - accept `{ streamId, chunkSize, includeFiles, deferWhileDrawing }`
        /// - return `{ supported: true }` after starting the stream
        /// - post `{ event: "currentFileSaveStreamStarted", data: { streamId, revision, elementCount, fileCount, totalBytes? } }`
        /// - post `{ event: "currentFileSaveStreamChunk", data: { streamId, index, base64 } }` in ascending index order
        /// - post `{ event: "currentFileSaveStreamFinished", data: { streamId, revision?, elementCount?, fileCount?, totalBytes?, sha256? } }`
        /// - on failure, post `{ event: "currentFileSaveStreamFailed", data: { streamId, message?, code? } }`
        /// - a deferred automatic request uses failure code `autosaveDeferred`
        /// - optionally support `cancelCurrentFileSaveStream(streamId)`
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
            if deferWhileDrawing {
                automaticRequest = AutomaticRequest(streamID: streamID)
            }
            defer {
                if automaticRequest?.streamID == streamID {
                    automaticRequest = nil
                }
            }
            try await sessionStore.register(streamID: streamID, deferWhileDrawing: deferWhileDrawing)

            do {
                if deferWhileDrawing {
                    guard automaticRequest?.streamID == streamID else { throw CancellationError() }
                    automaticRequest?.sentToWebView = true
                }
                let ack = try await webView.callAsyncJavaScript(
                    Self.requestScript(for: request),
                    arguments: ["deferWhileDrawing": deferWhileDrawing],
                    contentWorld: .page
                )
                if ExcalidrawCore.wasDeferredForCanvasInput(ack) {
                    throw CurrentFileSaveStreamError.deferredForCanvasInput
                }
                guard Self.acknowledgesSupport(ack) else {
                    throw CurrentFileSaveStreamError.unsupported
                }
                let result = try await sessionStore.wait(
                    streamID: streamID,
                    timeoutNanoseconds: timeoutNanoseconds
                )
                if deferWhileDrawing, automaticRequest?.streamID != streamID {
                    throw CancellationError()
                }
                return result
            } catch {
                await sessionStore.cancel(streamID: streamID)
                if deferWhileDrawing, automaticRequest?.streamID != streamID {
                    throw CancellationError()
                }
                throw error
            }
        }

        @MainActor
        func cancelAutomaticRequest(webView: @autoclosure () -> ExcalidrawWebView) async {
            guard let request = automaticRequest else { return }
            if request.sentToWebView {
                let webView = webView()
                guard !webView.isLoading else { return }
                let cancelled = try? await webView.callAsyncJavaScript(
                    """
                    const helper = window.excalidrawZHelper;
                    if (typeof helper?.cancelCurrentFileSaveStream !== "function") {
                        return false;
                    }
                    const result = await helper.cancelCurrentFileSaveStream(streamId);
                    return result?.cancelled === true;
                    """,
                    arguments: ["streamId": request.streamID],
                    contentWorld: .page
                )
                guard cancelled as? Bool == true,
                      automaticRequest?.streamID == request.streamID else { return }
            }
            automaticRequest = nil
            await sessionStore.cancel(streamID: request.streamID)
        }

        func receiveStarted(_ payload: CurrentFileSaveStreamStartedData) {
            events.yield(.started(payload))
        }

        func receiveChunk(_ payload: CurrentFileSaveStreamChunkData) {
            events.yield(.chunk(payload))
        }

        func receiveFinished(_ payload: CurrentFileSaveStreamFinishedData) {
            events.yield(.finished(payload))
        }

        func receiveFailed(_ payload: CurrentFileSaveStreamFailedData) {
            events.yield(.failed(payload))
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
            return await helper.requestCurrentFileSaveStream({
                ...\(optionsJSON),
                deferWhileDrawing
            });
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

        func register(streamID: String, deferWhileDrawing: Bool) throws {
            guard sessions[streamID] == nil else {
                throw CurrentFileSaveStreamError.duplicateStream(streamID)
            }
            sessions[streamID] = Session(deferWhileDrawing: deferWhileDrawing)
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
            session.totalBytes = payload.totalBytes
            sessions[streamID] = session
        }

        func receiveChunk(_ payload: CurrentFileSaveStreamChunkData) {
            guard let streamID = payload.resolvedStreamID,
                  sessions[streamID]?.completion == nil,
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

            guard let session = sessions[streamID], session.completion == nil else {
                return
            }
            if let expectedBytes = payload.totalBytes ?? session.totalBytes,
               expectedBytes != session.data.count {
                finish(
                    streamID: streamID,
                    result: .failure(CurrentFileSaveStreamError.unexpectedByteCount(
                        expected: expectedBytes,
                        actual: session.data.count
                    ))
                )
                return
            }
            if let expectedChecksum = payload.sha256 {
                let checksum = SHA256.hash(data: session.data)
                    .map { String(format: "%02x", $0) }
                    .joined()
                guard checksum == expectedChecksum.lowercased() else {
                    finish(streamID: streamID, result: .failure(CurrentFileSaveStreamError.checksumMismatch))
                    return
                }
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
            guard let streamID = payload.resolvedStreamID,
                  let session = sessions[streamID] else { return }
            let error: CurrentFileSaveStreamError = if session.deferWhileDrawing && payload.code == "autosaveDeferred" {
                .deferredForCanvasInput
            } else {
                .failed(payload.message ?? payload.error ?? "Save stream failed.")
            }
            finish(streamID: streamID, result: .failure(error))
        }

        private func finish(
            streamID: String,
            result: Result<CurrentFileSaveStreamResult, Error>
        ) {
            guard var session = sessions[streamID], session.completion == nil else {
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
            let deferWhileDrawing: Bool
            var data = Data()
            var nextChunkIndex = 0
            var revision: Int?
            var elementCount: Int?
            var fileCount: Int?
            var totalBytes: Int?
            var continuation: CheckedContinuation<CurrentFileSaveStreamResult, Error>?
            var completion: Result<CurrentFileSaveStreamResult, Error>?
        }
    }
}
