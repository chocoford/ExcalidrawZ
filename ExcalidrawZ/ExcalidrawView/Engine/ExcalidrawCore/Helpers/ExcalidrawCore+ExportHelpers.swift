//
//  ExcalidrawCore+ExportHelpers.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/06/18.
//

import Foundation
import SwiftUI

enum ExcalidrawPreviewExportError: LocalizedError {
    case notReady(String)
    case timedOut(String, TimeInterval)

    var errorDescription: String? {
        switch self {
            case .notReady(let label):
                return "Preview export is not ready: \(label)"
            case .timedOut(let label, let timeout):
                return "Preview export timed out: \(label), timeout=\(String(format: "%.1f", timeout))s"
        }
    }
}

extension ExcalidrawCore {
    struct PNGExportResult {
        let data: Data
        let reducedScale: Double?
    }

    struct ViewportImageExportResult {
        let data: Data
        let width: Double?
        let height: Double?
        let actualScale: Double?
        let scaleClamped: Bool?
        let elementCount: Int?
        let fileCount: Int?
        let mimeType: String?
    }

    @MainActor
    func exportPNG() async throws {
        _ = try await webView.callAsyncJavaScript(
            "window.excalidrawZHelper.exportImage();",
            arguments: [:],
            contentWorld: .page
        )
    }

    func exportPNGData() async throws -> Data? {
        guard let file = await self.parent?.file else {
            return nil
        }
        let imageData = try await self.exportElementsToPNGData(
            elements: file.elements,
            files: file.files,
            colorScheme: .light
        )
        return imageData
    }

    func exportPDFData(
        withBackground: Bool = true,
        colorScheme: ColorScheme = .light
    ) async throws -> Data? {
        guard let file = await self.parent?.file else {
            return nil
        }
        return try await exportElementsToPDFData(
            elements: file.elements,
            files: file.files,
            withBackground: withBackground,
            colorScheme: colorScheme
        )
    }

    func exportElementsToPNGData(
        elements: [ExcalidrawElement],
        exportingFrame: ExcalidrawFrameLikeElement? = nil,
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        embedScene: Bool = false,
        withBackground: Bool = true,
        colorScheme: ColorScheme,
        exportScale: Int = 1
    ) async throws -> Data {
        try await renderElementsPNG(
            elements: elements,
            exportingFrame: exportingFrame,
            files: files,
            embedScene: embedScene,
            withBackground: withBackground,
            colorScheme: colorScheme,
            exportScale: exportScale
        ).data
    }

    func renderElementsPNG(
        elements: [ExcalidrawElement],
        exportingFrame: ExcalidrawFrameLikeElement? = nil,
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        embedScene: Bool = false,
        withBackground: Bool = true,
        colorScheme: ColorScheme,
        exportScale: Int = 1,
        previewMaxDimension: Int? = nil,
        viewBackgroundColor: String? = nil
    ) async throws -> PNGExportResult {
        var options: [String: Any] = [
            "exportEmbedScene": embedScene,
            "withBackground": withBackground,
            "exportWithDarkMode": colorScheme == .dark,
            "mimeType": "image/png",
            "exportScale": exportScale,
        ]
        options["viewBackgroundColor"] = viewBackgroundColor
        let raw = try await webView.callAsyncJavaScript(
            """
            const helper = window.excalidrawZHelper;
            const elements = JSON.parse(elementsJSON);
            if (previewMaxDimension !== null) {
                const visible = elements.filter(element => !element.isDeleted);
                const bounds = helper._getCommonBounds?.(visible);
                if (!bounds) throw new Error("Cannot measure the export preview.");
                const longestEdge = Math.max(bounds[2] - bounds[0], bounds[3] - bounds[1]);
                if (!Number.isFinite(longestEdge)) throw new Error("Invalid export bounds.");
                // Leave room for scene export padding at the requested preview size.
                options.exportScale = Math.min(1, previewMaxDimension / (longestEdge + 32));
            }
            return await helper.exportElementsToBlob(elements, JSON.parse(filesJSON), {
                ...options,
                exportingFrame: JSON.parse(exportingFrameJSON),
            });
            """,
            arguments: [
                "elementsJSON": try elements.jsonStringified(),
                "filesJSON": try files?.jsonStringified() ?? "null",
                "exportingFrameJSON": try exportingFrame?.jsonStringified() ?? "null",
                "previewMaxDimension": previewMaxDimension as Any? ?? NSNull(),
                "options": options,
            ],
            contentWorld: .page
        )
        guard let result = raw as? [String: Any] else { throw InvalidJavaScriptResult() }
        let wasClamped = Self.boolValue(fromJavaScript: result["scaleClamped"]) == true
        return PNGExportResult(
            data: try decodeImageBlob(result),
            reducedScale: wasClamped ? Self.doubleValue(fromJavaScript: result["actualScale"]) : nil
        )
    }

    func exportViewportToPNGData(
        sceneData: Data,
        colorScheme: ColorScheme? = nil
    ) async throws -> ViewportImageExportResult {
        var scene = try makeViewportExportScene(from: sceneData)
        if let colorScheme {
            scene.appState["theme"] = colorScheme == .dark ? "dark" : "light"
        }
        let raw = try await webView.callAsyncJavaScript(
            """
            return await window.excalidrawZHelper.exportViewportToBlob({
                elements,
                appState,
                files,
            });
            """,
            arguments: [
                "elements": scene.elements,
                "appState": scene.appState,
                "files": scene.files
            ],
            contentWorld: .page
        )
        return try decodeViewportImageExportResult(raw)
    }

    func exportCurrentViewportToPNGData() async throws -> ViewportImageExportResult {
        let raw = try await webView.callAsyncJavaScript(
            "return await window.excalidrawZHelper.exportViewportToBlob();",
            arguments: [:],
            contentWorld: .page
        )
        return try decodeViewportImageExportResult(raw)
    }

    func exportCurrentViewportToPNG() async throws -> PlatformImage {
        let result = try await exportCurrentViewportToPNGData()
        guard let image = PlatformImage(data: result.data) else {
            throw InvalidJavaScriptResult()
        }
        return image
    }

    private func decodeViewportImageExportResult(_ raw: Any?) throws -> ViewportImageExportResult {
        guard let dict = raw as? [String: Any] else { throw InvalidJavaScriptResult() }

        return ViewportImageExportResult(
            data: try decodeImageBlob(dict),
            width: Self.doubleValue(fromJavaScript: dict["width"]),
            height: Self.doubleValue(fromJavaScript: dict["height"]),
            actualScale: Self.doubleValue(fromJavaScript: dict["actualScale"]),
            scaleClamped: Self.boolValue(fromJavaScript: dict["scaleClamped"]),
            elementCount: Self.intValue(fromJavaScript: dict["elementCount"]),
            fileCount: Self.intValue(fromJavaScript: dict["fileCount"]),
            mimeType: dict["mimeType"] as? String
        )
    }

    private func decodeImageBlob(_ result: [String: Any]) throws -> Data {
        guard let base64 = result["blobData"] as? String,
              let data = Data(base64Encoded: base64), !data.isEmpty else {
            throw InvalidJavaScriptResult()
        }
        return data
    }

    func exportViewportToPNG(
        sceneData: Data,
        colorScheme: ColorScheme? = nil
    ) async throws -> PlatformImage {
        let result = try await exportViewportToPNGData(
            sceneData: sceneData,
            colorScheme: colorScheme
        )
        guard let image = PlatformImage(data: result.data) else {
            throw InvalidJavaScriptResult()
        }
        return image
    }

    func exportElementsToPNG(
        elements: [ExcalidrawElement],
        embedScene: Bool = false,
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        withBackground: Bool = true,
        colorScheme: ColorScheme,
        exportScale: Int = 1
    ) async throws -> PlatformImage {
        let data = try await self.exportElementsToPNGData(
            elements: elements,
            files: files,
            embedScene: embedScene,
            withBackground: withBackground,
            colorScheme: colorScheme,
            exportScale: exportScale
        )
        guard let image = PlatformImage(data: data) else {
            struct DecodeImageFailed: Error {}
            throw DecodeImageFailed()
        }
        return image
    }

    @MainActor
    var isReadyForPreviewExport: Bool {
        !isLoading && !isNavigating && isDocumentLoaded && !webView.isLoading
    }

    @MainActor
    var previewExportReadinessSummary: String {
        "isLoading=\(isLoading), isNavigating=\(isNavigating), isDocumentLoaded=\(isDocumentLoaded), webView.isLoading=\(webView.isLoading)"
    }

    @MainActor
    func exportElementsPreviewToPNG(
        elements: [ExcalidrawElement],
        exportingFrame: ExcalidrawFrameLikeElement? = nil,
        embedScene: Bool = false,
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        withBackground: Bool = true,
        colorScheme: ColorScheme,
        exportScale: Int = 1,
        timeoutNanoseconds: UInt64 = 8_000_000_000
    ) async throws -> PlatformImage {
        let data = try await withSerializedPreviewExport(
            label: "elements",
            timeoutNanoseconds: timeoutNanoseconds
        ) {
            try await self.exportElementsToPNGData(
                elements: elements,
                exportingFrame: exportingFrame,
                files: files,
                embedScene: embedScene,
                withBackground: withBackground,
                colorScheme: colorScheme,
                exportScale: exportScale
            )
        }
        guard let image = PlatformImage(data: data) else {
            struct DecodeImageFailed: Error {}
            throw DecodeImageFailed()
        }
        return image
    }

    struct DrawingPreview {
        let drawing: PlatformImage?
        let background: PlatformImage
    }

    /// Export the drawing and its themed canvas color separately so the
    /// preview can extend the background without compositing it twice.
    @MainActor
    func exportDrawingPreview(sceneData: Data, colorScheme: ColorScheme) async throws -> DrawingPreview {
        try await withSerializedPreviewExport(
            label: "drawing",
            timeoutNanoseconds: 8_000_000_000
        ) {
            let raw = try await self.webView.callAsyncJavaScript(
                """
                const { elements, appState, files } = JSON.parse(sceneJSON);
                const visible = elements.filter(element => !element.isDeleted);
                const viewBackgroundColor = appState?.viewBackgroundColor || "#ffffff";
                const helper = window.excalidrawZHelper;
                const background = await helper.exportViewportToBlob({
                    elements: [],
                    files: {},
                    appState: {
                        width: 1, height: 1, scrollX: 0, scrollY: 0, zoom: { value: 1 },
                        theme: darkMode ? "dark" : "light",
                        viewBackgroundColor,
                    },
                });
                if (visible.length === 0) {
                    return { background };
                }
                const bounds = helper._getCommonBounds?.(visible);
                const longestEdge = bounds
                    ? Math.max(bounds[2] - bounds[0], bounds[3] - bounds[1])
                    : 0;
                const exportScale = Number.isFinite(longestEdge) && longestEdge > 1024
                    ? 1024 / longestEdge
                    : 1;
                const drawing = await helper.exportElementsToBlob(visible, files ?? {}, {
                    withBackground: false,
                    exportWithDarkMode: darkMode,
                    viewBackgroundColor,
                    mimeType: "image/png",
                    exportScale,
                });
                return { drawing, background };
                """,
                arguments: [
                    "sceneJSON": String(decoding: sceneData, as: UTF8.self),
                    "darkMode": colorScheme == .dark,
                ],
                contentWorld: .page
            )
            guard let result = raw as? [String: Any],
                  let background = PlatformImage(
                      data: try self.decodeViewportImageExportResult(result["background"]).data
                  ) else {
                throw InvalidJavaScriptResult()
            }
            let drawing = try result["drawing"].map {
                guard let image = PlatformImage(data: try self.decodeViewportImageExportResult($0).data) else {
                    throw InvalidJavaScriptResult()
                }
                return image
            }
            return DrawingPreview(drawing: drawing, background: background)
        }
    }

    @MainActor
    func exportViewportPreviewToPNG(
        sceneData: Data,
        colorScheme: ColorScheme? = nil,
        timeoutNanoseconds: UInt64 = 8_000_000_000
    ) async throws -> PlatformImage {
        let data = try await exportViewportPreviewPNGData(
            sceneData: sceneData, colorScheme: colorScheme,
            timeoutNanoseconds: timeoutNanoseconds
        )
        guard let image = PlatformImage(data: data) else { throw InvalidJavaScriptResult() }
        return image
    }

    @MainActor
    func exportViewportPreviewPNGData(
        sceneData: Data,
        colorScheme: ColorScheme? = nil,
        timeoutNanoseconds: UInt64 = 8_000_000_000
    ) async throws -> Data {
        let result = try await withSerializedPreviewExport(
            label: "viewport",
            timeoutNanoseconds: timeoutNanoseconds
        ) {
            try await self.exportViewportToPNGData(
                sceneData: sceneData,
                colorScheme: colorScheme
            )
        }
        return result.data
    }

    func exportElementsToSVGData(
        elements: [ExcalidrawElement],
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        embedScene: Bool = false,
        withBackground: Bool = true,
        colorScheme: ColorScheme
    ) async throws -> Data {
        let elementsJSON = try elements.jsonStringified()
        let filesJSON = try files?.jsonStringified() ?? "undefined"
        let script = """
        return await window.excalidrawZHelper.exportElementsToSvg(
            \(elementsJSON), \(filesJSON),
            \(embedScene), \(withBackground), \(colorScheme == .dark)
        );
        """
        let raw = try await webView.callAsyncJavaScript(
            script,
            arguments: [:],
            contentWorld: .page
        )
        guard let dict = raw as? [String: Any],
              let svg = dict["svg"] as? String else {
            struct ExportSVGFailed: Error {}
            throw ExportSVGFailed()
        }
        let minisizedSvg = removeWidthAndHeight(from: svg).trimmingCharacters(in: .whitespacesAndNewlines)
        guard let data = minisizedSvg.data(using: .utf8) else {
            struct DecodeImageFailed: Error {}
            throw DecodeImageFailed()
        }
        return data
    }

    func exportElementsToPDFData(
        elements: [ExcalidrawElement],
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        embedScene: Bool = false,
        withBackground: Bool = true,
        colorScheme: ColorScheme
    ) async throws -> Data {
        let name = await parent?.file?.name ?? String(localizable: .generalUntitled)
        let svgData = try await exportElementsToSVGData(
            elements: elements,
            files: files,
            embedScene: embedScene,
            withBackground: withBackground,
            colorScheme: colorScheme
        )
        let svgURL = try getTempDirectory()
            .appendingPathComponent("\(UUID().uuidString).svg")
        try svgData.write(to: svgURL)
        return try await renderPDFData(from: svgURL, filename: name)
    }

    func exportElementsToSVG(
        elements: [ExcalidrawElement],
        files: [String : ExcalidrawFile.ResourceFile]? = nil,
        embedScene: Bool = false,
        withBackground: Bool = true,
        colorScheme: ColorScheme
    ) async throws -> PlatformImage {
        let data = try await exportElementsToSVGData(
            elements: elements,
            files: files,
            embedScene: embedScene,
            withBackground: withBackground,
            colorScheme: colorScheme
        )
        guard let image = PlatformImage(data: data) else {
            struct DecodeImageFailed: Error {}
            throw DecodeImageFailed()
        }
        return image
    }

    private func removeWidthAndHeight(from svgContent: String) -> String {
        let regexPattern = #"<svg([^>]*)\s+(width="[^"]*")\s*([^>]*)>"#

        do {
            let regex = try NSRegularExpression(pattern: regexPattern, options: [])
            let tempResult = regex.stringByReplacingMatches(
                in: svgContent,
                options: [],
                range: NSRange(location: 0, length: svgContent.utf16.count),
                withTemplate: "<svg$1 $3>"
            )

            let finalRegexPattern = #"<svg([^>]*)\s+(height="[^"]*")\s*([^>]*)>"#
            return try NSRegularExpression(pattern: finalRegexPattern, options: []).stringByReplacingMatches(
                in: tempResult,
                options: [],
                range: NSRange(location: 0, length: tempResult.utf16.count),
                withTemplate: "<svg$1 $3>"
            )
        } catch {
            logger.warning("Failed to rewrite SVG dimensions: \(error)")
            return svgContent
        }
    }

    private struct ViewportExportScene {
        let elements: Any
        var appState: [String: Any]
        let files: Any
    }

    private func makeViewportExportScene(from data: Data) throws -> ViewportExportScene {
        guard let object = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw InvalidJavaScriptResult()
        }

        return ViewportExportScene(
            elements: object["elements"] as? [Any] ?? [],
            appState: object["appState"] as? [String: Any] ?? [:],
            files: object["files"] as? [String: Any] ?? [:]
        )
    }

    private static func doubleValue(fromJavaScript value: Any?) -> Double? {
        switch value {
            case let value as Double:
                return value
            case let value as Int:
                return Double(value)
            case let value as NSNumber:
                return value.doubleValue
            default:
                return nil
        }
    }

    private static func intValue(fromJavaScript value: Any?) -> Int? {
        switch value {
            case let value as Int:
                return value
            case let value as Double:
                return Int(value)
            case let value as NSNumber:
                return value.intValue
            default:
                return nil
        }
    }

    private static func boolValue(fromJavaScript value: Any?) -> Bool? {
        switch value {
            case let value as Bool:
                return value
            case let value as NSNumber:
                return value.boolValue
            default:
                return nil
        }
    }
}

private final class PreviewExportContinuationBox<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Value, Error>?

    init(_ continuation: CheckedContinuation<Value, Error>) {
        self.continuation = continuation
    }

    func resume(with result: Result<Value, Error>) {
        let continuation: CheckedContinuation<Value, Error>?
        lock.lock()
        continuation = self.continuation
        self.continuation = nil
        lock.unlock()
        continuation?.resume(with: result)
    }
}

private actor PreviewExportSerialQueue {
    static let shared = PreviewExportSerialQueue()

    private var isRunning = false
    private var waiters: [CheckedContinuation<Void, Never>] = []

    func acquire() async {
        if !isRunning {
            isRunning = true
            return
        }

        await withCheckedContinuation { continuation in
            waiters.append(continuation)
        }
    }

    func release() {
        if waiters.isEmpty {
            isRunning = false
        } else {
            waiters.removeFirst().resume()
        }
    }
}

private extension ExcalidrawCore {
    @MainActor
    func withSerializedPreviewExport<Value>(
        label: String,
        timeoutNanoseconds: UInt64,
        operation: @escaping @MainActor () async throws -> Value
    ) async throws -> Value {
        guard isReadyForPreviewExport else {
            throw ExcalidrawPreviewExportError.notReady(previewExportReadinessSummary)
        }
        try Task.checkCancellation()
        await PreviewExportSerialQueue.shared.acquire()
        defer {
            Task { await PreviewExportSerialQueue.shared.release() }
        }
        try Task.checkCancellation()
        return try await withPreviewExportTimeout(
            label: label,
            timeoutNanoseconds: timeoutNanoseconds,
            operation: operation
        )
    }

    @MainActor
    func withPreviewExportTimeout<Value>(
        label: String,
        timeoutNanoseconds: UInt64,
        operation: @escaping @MainActor () async throws -> Value
    ) async throws -> Value {
        try await withCheckedThrowingContinuation { continuation in
            let box = PreviewExportContinuationBox<Value>(continuation)
            let operationTask = Task { @MainActor in
                do {
                    let value = try await operation()
                    box.resume(with: .success(value))
                } catch {
                    box.resume(with: .failure(error))
                }
            }

            Task {
                do {
                    try await Task.sleep(nanoseconds: timeoutNanoseconds)
                    operationTask.cancel()
                    let timeout = TimeInterval(timeoutNanoseconds) / 1_000_000_000
                    box.resume(with: .failure(ExcalidrawPreviewExportError.timedOut(label, timeout)))
                } catch {
                    return
                }
            }
        }
    }
}
