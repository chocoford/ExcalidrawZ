import Foundation
import SwiftUI
import WebKit

struct NativePngExportSize: Sendable {
    let width: Int
    let height: Int
    let isLarge: Bool
    let canExport: Bool

    var allowsLargeScene: Bool { isLarge && canExport }
}

extension ExcalidrawCore {
    func measureNativePngExport(
        elements: [ExcalidrawElement],
        scale: Int
    ) async throws -> NativePngExportSize? {
        try Task.checkCancellation()
        let raw = try await webView.callAsyncJavaScript(
            """
            const helper = window.excalidrawZHelper;
            if (typeof helper?.measureNativePngExport !== 'function') return false;
            return await helper.measureNativePngExport({
                elements: JSON.parse(elementsJSON),
                options: { exportScale },
            });
            """,
            arguments: ["elementsJSON": try elements.jsonStringified(), "exportScale": scale],
            contentWorld: .page
        )
        if raw as? Bool == false { return nil }
        guard let result = raw as? [String: Any],
              let width = result["width"] as? Int, width > 0,
              let height = result["height"] as? Int, height > 0,
              let isLarge = result["isLarge"] as? Bool,
              let canExport = result["canExport"] as? Bool else {
            throw InvalidJavaScriptResult()
        }
        return NativePngExportSize(width: width, height: height, isLarge: isLarge, canExport: canExport)
    }

    func exportNativePngIfSupported(
        elements: [ExcalidrawElement],
        files: [String: ExcalidrawFile.ResourceFile]?,
        embedScene: Bool,
        withBackground: Bool,
        viewBackgroundColor: String?,
        colorScheme: ColorScheme,
        scale: Int,
        allowLargeScene: Bool,
        to url: URL,
        onProgress: @escaping NativePngExportBridge.ProgressHandler
    ) async throws -> Bool {
        let webView = webView
        let supported = try await webView.callAsyncJavaScript(
            "return typeof window.excalidrawZHelper?.startNativePngExport === 'function';",
            arguments: [:],
            contentWorld: .page
        )
        guard supported as? Bool == true else { return false }
        try Task.checkCancellation()

        var options: [String: Any] = [
            "exportEmbedScene": embedScene,
            "withBackground": withBackground,
            "exportWithDarkMode": colorScheme == .dark,
            "exportScale": scale,
            "allowLargeScene": allowLargeScene,
        ]
        options["viewBackgroundColor"] = viewBackgroundColor
        try await nativePngExportBridge.export(
            webView: webView,
            elementsJSON: elements.jsonStringified(),
            filesJSON: files?.jsonStringified() ?? "null",
            options: options,
            to: url,
            onProgress: onProgress
        )
        return true
    }
}

@MainActor
final class NativePngExportBridge {
    enum Progress {
        case encoding(Double)
        case transferring
    }

    typealias ProgressHandler = @MainActor (Progress) -> Void

    enum Event: String {
        case progress = "nativePngExportProgress"
        case finished = "nativePngExportFinished"
        case failed = "nativePngExportFailed"
        case cancelled = "nativePngExportCancelled"
    }

    enum ExportError: LocalizedError {
        case invalidResponse
        case webViewReloaded
        case tooLarge(width: Int, height: Int)
        case rejected(String)

        var errorDescription: String? {
            switch self {
                case .invalidResponse:
                    String(localized: "Excalidraw returned an incomplete PNG export.")
                case .webViewReloaded:
                    String(localized: "PNG export was interrupted because the editor reloaded. Try again.")
                case .tooLarge(let width, let height):
                    String(
                        localized: "exportImagePNGTooLarge",
                        defaultValue: "A PNG of \(width.formatted()) × \(height.formatted()) pixels exceeds the export limit. Try a lower scale or a smaller selection."
                    )
                case .rejected(let message):
                    message
            }
        }
    }

    private struct Output: Sendable {
        let totalBytes: Int
        let maxChunkBytes: Int

        init(_ payload: [String: Any]) throws {
            guard let totalBytes = payload["totalBytes"] as? Int, totalBytes > 0,
                  let maxChunkBytes = payload["maxChunkBytes"] as? Int, maxChunkBytes > 0,
                  let width = payload["width"] as? Int, width > 0,
                  let height = payload["height"] as? Int, height > 0,
                  payload["mimeType"] as? String == "image/png" else {
                throw ExportError.invalidResponse
            }
            self.totalBytes = totalBytes
            self.maxChunkBytes = min(maxChunkBytes, 256 * 1024)
        }
    }

    private struct Chunk: Sendable {
        let exportID: String
        let offset: Int
        let length: Int
        let base64: String

        init(_ raw: Any?) throws {
            guard let payload = raw as? [String: Any],
                  let exportID = payload["exportID"] as? String,
                  let offset = payload["offset"] as? Int,
                  let length = payload["length"] as? Int,
                  let base64 = payload["base64"] as? String else {
                throw ExportError.invalidResponse
            }
            self.exportID = exportID
            self.offset = offset
            self.length = length
            self.base64 = base64
        }
    }

    private struct Request {
        let completion: AsyncThrowingStream<Output, Error>.Continuation
        let onProgress: ProgressHandler
    }

    private var pending: [String: Request] = [:]

    func export(
        webView: WKWebView,
        elementsJSON: String,
        filesJSON: String,
        options: [String: Any],
        to url: URL,
        onProgress: @escaping ProgressHandler
    ) async throws {
        try Task.checkCancellation()
        let exportID = UUID().uuidString
        let (events, completion) = AsyncThrowingStream<Output, Error>.makeStream(bufferingPolicy: .bufferingNewest(1))
        pending[exportID] = Request(completion: completion, onProgress: onProgress)
        defer { pending.removeValue(forKey: exportID)?.completion.finish() }
        onProgress(.encoding(0))

        var needsCleanup = true
        do {
            let raw = try await webView.callAsyncJavaScript(
                """
                return window.excalidrawZHelper.startNativePngExport({
                    exportID, elements: JSON.parse(elementsJSON), files: JSON.parse(filesJSON), options,
                });
                """,
                arguments: ["exportID": exportID, "elementsJSON": elementsJSON, "filesJSON": filesJSON, "options": options],
                contentWorld: .page
            )
            guard let response = raw as? [String: Any],
                  response["exportID"] as? String == exportID,
                  let accepted = response["accepted"] as? Bool else {
                throw ExportError.invalidResponse
            }
            guard accepted else {
                needsCleanup = false
                throw ExportError.rejected(response["code"] as? String ?? "PNG export request was rejected.")
            }

            try Task.checkCancellation()
            var iterator = events.makeAsyncIterator()
            guard let output = try await iterator.next() else { throw CancellationError() }
            try Task.checkCancellation()
            onProgress(.transferring)
            try await Self.writeChunks(to: url, exportID: exportID, output: output) { offset, length in
                let raw = try await webView.callAsyncJavaScript(
                    "return await window.excalidrawZHelper.readNativePngExportChunk(exportID, offset, length);",
                    arguments: ["exportID": exportID, "offset": offset, "length": length],
                    contentWorld: .page
                )
                return try Chunk(raw)
            }
        } catch {
            if needsCleanup {
                // Finished can win the race against cancelling, so also release any completed Blob.
                await endExport(webView: webView, exportID: exportID, cancelEncoding: true)
            }
            if Task.isCancelled { throw CancellationError() }
            throw error
        }
        await endExport(webView: webView, exportID: exportID, cancelEncoding: false)
        try Task.checkCancellation()
    }

    func receive(_ event: Event, payload: [String: Any]) {
        guard let id = payload["exportID"] as? String, let request = pending[id] else { return }
        if event == .progress {
            if let fraction = payload["progress"] as? Double, (0...1).contains(fraction) {
                request.onProgress(.encoding(fraction))
            }
            return
        }

        pending.removeValue(forKey: id)
        switch event {
            case .finished:
                do {
                    request.completion.yield(try Output(payload))
                    request.completion.finish()
                } catch {
                    request.completion.finish(throwing: error)
                }
            case .failed:
                if payload["code"] as? String == "PNG_TOO_LARGE",
                   let width = payload["width"] as? Int, let height = payload["height"] as? Int {
                    request.completion.finish(throwing: ExportError.tooLarge(width: width, height: height))
                } else {
                    request.completion.finish(throwing: ExportError.rejected(payload["message"] as? String ?? "PNG export failed."))
                }
            case .cancelled:
                request.completion.finish(throwing: CancellationError())
            case .progress:
                break
        }
    }

    func pageDidChange() {
        for request in pending.values {
            request.completion.finish(throwing: ExportError.webViewReloaded)
        }
        pending.removeAll()
    }

    private func endExport(webView: WKWebView, exportID: String, cancelEncoding: Bool) async {
        // Cleanup must still run when the initiating Swift task was cancelled.
        await Task { @MainActor in
            _ = try? await webView.callAsyncJavaScript(
                """
                const helper = window.excalidrawZHelper;
                try {
                    if (cancelEncoding) helper?.cancelNativePngExport?.(exportID);
                } finally {
                    helper?.releaseNativePngExport?.(exportID);
                }
                """,
                arguments: ["exportID": exportID, "cancelEncoding": cancelEncoding],
                contentWorld: .page
            )
        }.value
    }

    private nonisolated static func writeChunks(
        to url: URL,
        exportID: String,
        output: Output,
        read: @MainActor (_ offset: Int, _ length: Int) async throws -> Chunk
    ) async throws {
        guard FileManager.default.createFile(atPath: url.path, contents: nil) else {
            throw CocoaError(.fileWriteUnknown)
        }
        let handle = try FileHandle(forWritingTo: url)

        do {
            var offset = 0
            while offset < output.totalBytes {
                try Task.checkCancellation()
                let length = min(output.totalBytes - offset, output.maxChunkBytes)
                let chunk = try await read(offset, length)
                try Task.checkCancellation()
                guard chunk.exportID == exportID, chunk.offset == offset, chunk.length == length,
                      chunk.base64.utf8.count == 4 * ((length + 2) / 3),
                      let bytes = Data(base64Encoded: chunk.base64), bytes.count == length else {
                    throw ExportError.invalidResponse
                }
                try handle.write(contentsOf: bytes)
                offset += bytes.count
            }
        } catch {
            try? handle.close()
            throw error
        }
        try handle.close()
    }
}
