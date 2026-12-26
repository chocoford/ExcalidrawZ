//
//  WebView+ScriptMessage.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/7/10.
//

import Foundation
import WebKit
import Logging
#if canImport(PDFKit)
import PDFKit
#endif

protocol AnyExcalidrawZMessage: Codable {
    associatedtype D = Codable
    var event: String { get set }
    var data: D { get set }
}

typealias Collaborator = ExcalidrawCore.CollaboratorsChangedMessage.Collobrator

extension ExcalidrawCore: WKScriptMessageHandler {
    @MainActor
    func userContentController(
        _ userContentController: WKUserContentController,
        didReceive message: WKScriptMessage
    ) {
        if message.name == "consoleHandler" {
            handleConsoleMessage(message.body)
            return
        }

        let eventName = scriptMessageEventName(message.body)
        if let event = NativePngExportBridge.Event(rawValue: eventName) {
            guard message.frameInfo.isMainFrame, message.webView === webView,
                  let payload = (message.body as? [String: Any])?["data"] as? [String: Any] else { return }
            nativePngExportBridge.receive(event, payload: payload)
            return
        }
        let eventType = ExcalidrawZEventType(rawValue: eventName)
        if eventType == .currentFileSaveStreamChunk {
            guard message.frameInfo.isMainFrame else { return }
            if let payload = (message.body as? [String: Any])?["data"] as? [String: Any],
               let chunk = CurrentFileSaveStreamChunkData(webPayload: payload) {
                // Each chunk already has the bridge types we need. Keep the
                // base64 string out of the main-actor JSON round trip.
                currentFileSaveStreamBridge.receiveChunk(chunk)
                return
            }
        }
        let isDirectDropPayload = eventType == .onDropExcalidrawFile || eventType == .onDropPDF
        let isFileDropPayload = isDirectDropPayload || eventType == .onLoadLibrary
        let payload = isFileDropPayload ? (message.body as? [String: Any])?["data"] as? [String: Any] : nil
        let dropID = isFileDropPayload ? payload?["dropId"] as? String : nil
        if let dropID, !isAwaitingNativeFileDropPayload(dropID) { return }
        if isDirectDropPayload || dropID != nil || eventType == .onFileDropStarted || eventType == .onFileDropFinished {
            guard message.frameInfo.isMainFrame else { return }
        }

        do {
            // These payloads already contain strings and numbers only. Avoid
            // round-tripping a whole dropped file through JSON on the main actor.
            if eventType == .onDropExcalidrawFile,
               let fileName = payload?["fileName"] as? String,
               let fileSize = payload?["fileSize"] as? Int,
               let dataString = payload?["dataString"] as? String {
                receiveDroppedDrawing(.init(fileName: fileName, fileSize: fileSize, dataString: dataString, dropId: dropID))
                return
            }
            if eventType == .onDropPDF,
               let fileName = payload?["fileName"] as? String,
               let fileSize = payload?["fileSize"] as? Double,
               let base64Data = payload?["base64Data"] as? String,
               let sceneX = payload?["sceneX"] as? Double,
               let sceneY = payload?["sceneY"] as? Double,
               sceneX.isFinite, sceneY.isFinite {
                receiveDroppedPDF(.init(
                    fileName: fileName, fileSize: fileSize, base64Data: base64Data,
                    sceneX: sceneX, sceneY: sceneY, dropId: dropID
                ))
                return
            }
            let sanitization = sanitizeScriptMessageBody(message.body)
#if DEBUG
            if !sanitization.nonFiniteNumberPaths.isEmpty {
                logger.warning("[WKScriptMessageHandler] Replaced non-finite numbers in \(scriptMessageEventName(message.body)): \(sanitization.nonFiniteNumberPaths.prefix(12).joined(separator: ", "))")
            }
#endif
            let sanitizedBody = sanitization.value
            let data = try JSONSerialization.data(withJSONObject: sanitizedBody)
            if eventType == .onLoadLibrary, let dropID {
                receiveDroppedLibrary(data, dropID: dropID)
                return
            }
            let event = try JSONDecoder().decode(ExcalidrawZMessage.self, from: data)
            
            switch event {
                case .onload:
                    Task { @MainActor in
                        _ = try? await self.webView.callAsyncJavaScript(
                            "window.__excalidrawZWatchAutosaveScene?.();",
                            arguments: [:],
                            contentWorld: .page
                        )
                        self.isDocumentLoaded = true
                        do {
                            try await self.enableNativeFileDropNotifications()
                        } catch {
                            self.logger.warning("Failed to enable native file drop notifications: \(error)")
                        }
                        do {
                            try await self.enableNativePaste()
                        } catch {
                            self.logger.warning("Failed to enable native paste: \(error)")
                        }
                        do {
                            try await self.setNativeEyeDropperEnabled(true)
                        } catch {
                            self.logger.warning("Failed to enable native eye dropper: \(error)")
                        }
                    }
                    logger.debug("onload")
                case .legacyNoop:
                    break
                case .stateChanged(let message):
                    onStateChanged(message.data)
                case .blobData(let message):
                    try self.handleBlobData(message.data)
                case .onCopy(let message):
                    try self.handleCopy(message.data)
                case .onFocus:
                    self.webView.shouldHandleInput = false
                case .onBlur:
                    self.webView.shouldHandleInput = true
                case .didSetActiveTool(let message):
                    guard !self.isLoading else { return }
                    if message.data.type == .hand {
                        self.lastTool = .hand
                        self.withActiveToolbarToolState { toolState in
                            toolState.setActiveToolFromWeb(.hand)
                        }
                    } else {
                        if let tool = ExcalidrawTool(from: message.data.type) {
                            self.lastTool = tool
                            self.withActiveToolbarToolState { toolState in
                                toolState.setActiveToolFromWeb(tool)
                            }
                        }
                    }
                case .didToggleToolLock(let message):
                    self.withActiveToolbarToolState { toolState in
                        toolState.isToolLocked = message.data
                    }
                case .onLoadLibrary(let message):
                    self.onLoadLibrary(library: message.data)
                case .addToLibrary(let message):
                    self.addToLibrary(item: message.data)
                case .historyStateChanged(let message):
                    switch message.data.type {
                        case .redo:
                            self.canRedo = !message.data.disabled
                        case .undo:
                            self.canUndo = !message.data.disabled
                    }
                case .didPenDown:
                    Task { @MainActor in
                        guard let toolState = self.parent?.toolState,
                              toolState.excalidrawWebCoordinator === self else { return }
                        toolState.inPenMode = true
                        try? await toolState.setPencilInteractionMode(toolState.pencilInteractionMode)
                        NotificationCenter.default.post(name: .didPencilConnected, object: nil)
                    }
                case .didSelectElements(let message):
                    DispatchQueue.main.async {
                        self.updateSelectedElementIDs(message.data.map(\.id))
                    }
                case .didUnselectAllElements:
                    DispatchQueue.main.async {
                        self.clearSelectedElementIDs()
                    }
                case .onElementsChanged:
                    break
                case .onCameraChanged(let message):
                    DispatchQueue.main.async {
                        self.updateCameraState(message.data)
                    }
                case .onAICameraSessionStarted(let message):
                    DispatchQueue.main.async {
                        self.updateAICameraSession(message.data)
                        self.aiCameraEventSink?.aiCameraSessionDidStart(message.data)
                    }
                case .onAICameraSessionUpdated(let message):
                    DispatchQueue.main.async {
                        self.updateAICameraSession(message.data)
                        self.aiCameraEventSink?.aiCameraSessionDidUpdate(message.data)
                    }
                case .onAICameraSessionInterrupted(let message):
                    DispatchQueue.main.async {
                        self.updateAICameraSession(message.data)
                        self.aiCameraEventSink?.aiCameraSessionDidInterrupt(message.data)
                    }
                case .onAICameraSessionSettled(let message):
                    DispatchQueue.main.async {
                        self.updateAICameraSession(message.data)
                        self.aiCameraEventSink?.aiCameraSessionDidSettle(message.data)
                    }
                case .onAICameraSessionEnded(let message):
                    DispatchQueue.main.async {
                        self.updateAICameraSession(message.data)
                        self.aiCameraEventSink?.aiCameraSessionDidEnd(message.data)
                    }
                    
                // Collab
                case .didOpenLiveCollaboration(let message):
                    DispatchQueue.main.async {
                        self.isCollabEnabled = true
                        self.parent?.file?.roomID = message.data.hash.replacingOccurrences(of: "#room=", with: "")
                    }
                case .onCollaboratorsChanged(let message):
                    DispatchQueue.main.async {
                        let collaborators = message.data.compactMap {
                            if case .collaborator(let collaborator) = $0 {
                                return collaborator
                            }
                            return nil
                        }
                        if case .collaborationFile(let currentCollaborationFile) = self.parent?.fileState.currentActiveFile {
                            self.parent?.fileState.collaborators[currentCollaborationFile] = collaborators
                        }
                    }

                case .onFileDropStarted(let message):
                    startNativeFileDrop(message.data)
                case .onFileDropFinished(let message):
                    finishNativeFileDrop(message.data)

                case .onDropExcalidrawFile(let message):
                    receiveDroppedDrawing(message.data)

                case .onDropPDF(let message):
                    receiveDroppedPDF(message.data)

                case .openPDFNatively(let message):
                    self.handleOpenPDFNatively(message.data)

                case .onUserSettingsChanged/*(let message)*/:
                    // temp leave alone
                    break
                    // self.handleUserSettingsChanged(message.data)

                case .onCanvasPreferencesChanged(let message):
                    let snapshot = message.data
                    DispatchQueue.main.async {
                        self.parent?.canvasPreferencesState.apply(snapshot)
                    }

                case .requestEditMathImage(let message):
                    DispatchQueue.main.async {
                        self.requestMathImageEdit(message.data)
                    }

                case .requestNativeEyeDropper(let message):
                    Task { @MainActor in
                        await self.nativeEyeDropper.request(message.data)
                    }

                case .requestNativePaste(let message):
                    Task { @MainActor in
                        self.nativePaste.request(message.data)
                    }

                case .currentFileSaveStreamStarted(let message):
                    currentFileSaveStreamBridge.receiveStarted(message.data)
                case .currentFileSaveStreamChunk(let message):
                    currentFileSaveStreamBridge.receiveChunk(message.data)
                case .currentFileSaveStreamFinished(let message):
                    currentFileSaveStreamBridge.receiveFinished(message.data)
                case .currentFileSaveStreamFailed(let message):
                    currentFileSaveStreamBridge.receiveFailed(message.data)

                case .log(let logMessage):
                    _ = logMessage
                    // self.onWebLog(message: logMessage)
                    break
            }
        } catch {
            if let dropID {
                logger.warning("[WKScriptMessageHandler] Invalid file drop payload for \(eventName)")
                failNativeFileDrop(dropID, error: error)
            } else if eventName == ExcalidrawZEventType.onDropExcalidrawFile.rawValue {
                logger.warning("[WKScriptMessageHandler] Invalid drawing drop message")
                publishError(DroppedDrawing.ImportError.invalidDrawing)
            } else {
                logger.error("[WKScriptMessageHandler] Decode received message failed. Raw data:\n\(String(describing: message.body))")
                publishError(error)
            }
        }
    }

    private func withActiveToolbarToolState(_ update: @escaping (ToolState) -> Void) {
        DispatchQueue.main.async { [weak self] in
            guard let self,
                  let toolState = self.parent?.toolState,
                  toolState.excalidrawWebCoordinator === self else {
                return
            }
            update(toolState)
        }
    }

    private func handleConsoleMessage(_ body: Any) {
        guard let dictionary = body as? [String: Any] else { return }
        let method = dictionary["method"] as? String ?? "log"
        let args = dictionary["args"] as? [Any] ?? []
        let message = args.compactMap { arg -> String? in
            if let string = arg as? String {
                return string
            }
            return String(describing: arg)
        }
        .joined(separator: " ")

        switch method {
            case "warn":
                logger.warning("Receive warning from web:\n\(message)")
            case "error":
                logger.error("Receive error from web:\n\(message)")
            default:
                break
        }
    }

    private func sanitizeScriptMessageBody(_ value: Any) -> SanitizedScriptMessageBody {
        sanitizeScriptMessageValue(value, path: "$")
    }

    private func scriptMessageEventName(_ value: Any) -> String {
        guard let dictionary = value as? [String: Any],
              let event = dictionary["event"] as? String else {
            return "unknown event"
        }
        return event
    }

    private func sanitizeScriptMessageValue(_ value: Any, path: String) -> SanitizedScriptMessageBody {
        switch value {
            case let dictionary as [String: Any]:
                var paths: [String] = []
                var sanitized: [String: Any] = [:]
                for (key, child) in dictionary {
                    let result = sanitizeScriptMessageValue(child, path: "\(path).\(key)")
                    paths.append(contentsOf: result.nonFiniteNumberPaths)
                    sanitized[key] = result.value
                }
                return SanitizedScriptMessageBody(value: sanitized, nonFiniteNumberPaths: paths)
            case let array as [Any]:
                var paths: [String] = []
                let sanitized = array.enumerated().map { index, child in
                    let result = sanitizeScriptMessageValue(child, path: "\(path)[\(index)]")
                    paths.append(contentsOf: result.nonFiniteNumberPaths)
                    return result.value
                }
                return SanitizedScriptMessageBody(value: sanitized, nonFiniteNumberPaths: paths)
            case let number as NSNumber:
                if CFGetTypeID(number) == CFBooleanGetTypeID() {
                    return SanitizedScriptMessageBody(value: number, nonFiniteNumberPaths: [])
                }
                let double = number.doubleValue
                return double.isFinite
                    ? SanitizedScriptMessageBody(value: number, nonFiniteNumberPaths: [])
                    : SanitizedScriptMessageBody(value: NSNull(), nonFiniteNumberPaths: [path])
            case let double as Double:
                return double.isFinite
                    ? SanitizedScriptMessageBody(value: double, nonFiniteNumberPaths: [])
                    : SanitizedScriptMessageBody(value: NSNull(), nonFiniteNumberPaths: [path])
            case let float as Float:
                return float.isFinite
                    ? SanitizedScriptMessageBody(value: float, nonFiniteNumberPaths: [])
                    : SanitizedScriptMessageBody(value: NSNull(), nonFiniteNumberPaths: [path])
            default:
                return SanitizedScriptMessageBody(value: value, nonFiniteNumberPaths: [])
        }
    }

    private struct SanitizedScriptMessageBody {
        var value: Any
        var nonFiniteNumberPaths: [String]
    }
}

extension ExcalidrawCore {
    func onStateChanged(_ data: StateChangedMessageData) {
        let documentSyncController = documentSyncController
        Task {
            await documentSyncController.save(data)
        }
    }
    
    func handleBlobData(_ data: Data) throws {
        _ = try JSONSerialization.jsonObject(with: data)
    }
    
    func handleCopy(_ data: [WebClipboardItem]) throws {
#if canImport(AppKit)
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        for item in data {
            let string = item.data
            switch item.type {
                case "text":
                    /*let success = */pasteboard.setString(string, forType: .string)
                case "application/json", "application/vnd.excalidraw+json", "application/vnd.excalidrawlib+json":
                    pasteboard.setString(string, forType: .string)
                case "image/svg+xml":
                    pasteboard.setString(string, forType: .html)
                case "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/x-icon", "image/avif", "image/jfif":
                    if let data = Data(
                        base64Encoded: String(string.suffix(
                            string.count - string.distance(
                                from: string.startIndex,
                                to: (string.firstIndex(of: ",") ?? .init(utf16Offset: 0, in: ""))
                            )
                        )),
                        options: [.ignoreUnknownCharacters]
                    ) {
                        pasteboard.setData(data, forType: .png)
                    } else {
                        pasteboard.setString(string, forType: .png)
                    }
                case "application/octet-stream":
                    pasteboard.setString(string, forType: .fileContents)
                default:
                    break
            }
        }
#elseif canImport(UIKit)
        let pasteboard = UIPasteboard.general
        for item in data {
            let string = item.data
            switch item.type {
                case "text":
                    pasteboard.string = string
                case "application/json", "application/vnd.excalidraw+json", "application/vnd.excalidrawlib+json":
                    pasteboard.string = string
                case "image/svg+xml":
                    pasteboard.setValue(string, forPasteboardType: "public.html")
                case "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/x-icon", "image/avif", "image/jfif":
                    if let data = Data(
                        base64Encoded: String(string.suffix(
                            string.count - string.distance(
                                from: string.startIndex,
                                to: (string.firstIndex(of: ",") ?? string.startIndex)
                            )
                        )),
                        options: [.ignoreUnknownCharacters]
                    ) {
                        pasteboard.setData(data, forPasteboardType: "public.png")
                    } else {
                        pasteboard.setValue(string, forPasteboardType: "public.png")
                    }
                case "application/octet-stream":
                    pasteboard.setValue(string, forPasteboardType: "public.data")
                default:
                    break
            }
        }
#endif
    }
    
    func onWebLog(message: LogMessage) {
        let method = message.method
        let message = message.args.map{
            if let arg = $0 {
                let maxLength = 100
                if arg.count > maxLength {
                    return arg.prefix(maxLength - 3) + "..."
                } else {
                    return arg
                }
            } else {
                return "null"
            }
        }.joined(separator: " ")
        switch method {
            case "log":
                self.logger.log(level: .debug, "Receive log from web:\n\(message)")
                break
            case "warn":
                self.logger.warning("Receive warning from web:\n\(message)")
            case "error":
                self.logger.error("Receive warning from error:\n\(message)")
            case "debug":
                self.logger.debug("Receive warning from debug:\n\(message)")
            case "info":
                self.logger.info("Receive info from web:\n\(message)")
                break
            case "trace":
                self.logger.trace("Receive warning from trace:\n\(message)")
            default:
                self.logger.debug("Unhandled log: \(message)")
        }
    }

    func handleOpenPDFNatively(_ data: OpenPDFNativelyMessage.OpenPDFNativelyMessageData) {
        // Open viewer immediately, then decode PDF in background.
        let placeholderInfo = PDFViewerInfo(
            fileId: data.fileId,
            pdfData: nil,
            mimeType: data.mimeType
        )
        DispatchQueue.main.async {
            NotificationCenter.default.post(
                name: .openPDFViewer,
                object: placeholderInfo
            )
        }

        Task.detached(priority: .userInitiated) {
            let start = Date()
            guard let pdfData = decodeBase64FromDataURL(data.dataURL) else {
                self.logger.error("Failed to decode base64 PDF data from dataURL")
                return
            }
            self.logger.info("handleOpenPDFNatively decode PDF time: \(Date().timeIntervalSince(start).formatted())")

#if canImport(PDFKit)
            if PDFDocument(data: pdfData) == nil {
                self.logger.error("Invalid PDF Data")
                return
            }
#endif

            let pdfInfo = PDFViewerInfo(
                fileId: data.fileId,
                pdfData: pdfData,
                mimeType: data.mimeType
            )
            await MainActor.run {
                NotificationCenter.default.post(
                    name: .openPDFViewer,
                    object: pdfInfo
                )
            }
        }

        logger.info("PDF native viewer requested for file: \(data.fileId)")
    }

    func handleUserSettingsChanged(_ settings: UserDrawingSettings) {
        // Save settings to AppPreference on main thread
        DispatchQueue.main.async { [weak self] in
            self?.parent?.appPreference.customDrawingSettings = settings
        }

        logger.info("User drawing settings updated and saved")
    }

    func addToLibrary(item: ExcalidrawLibrary.Item) {
        let context = PersistenceController.shared.container.newBackgroundContext()
        let onError = self.publishError
        Task.detached {
            do {
                try await context.perform {
                    let library = try Library.getPersonalLibrary(context: context)
                    
                    let libraryItem = LibraryItem(context: context)
                    libraryItem.id = item.id
                    libraryItem.status = item.status.rawValue
                    libraryItem.name = item.name
                    libraryItem.createdAt = item.createdAt
                    libraryItem.elements = try JSONEncoder().encode(item.elements)
                    libraryItem.library = library
                    
                    try context.save()
                }
            } catch {
                onError(error)
            }
        }
    }
    
    func onLoadLibrary(library: ExcalidrawLibrary) {
        NotificationCenter.default.post(name: .addLibrary, object: [library])
    }
}

extension ExcalidrawCore {
    enum ExcalidrawZEventType: String, Codable {
        case onload

        case onStateChanged
        case blobData
        case copy
        case onFocus
        case onBlur
        case didSetActiveTool
        case didToggleToolLock
        case onLoadLibrary
        case addToLibrary
        case historyStateChanged
        case didPenDown
        case didSelectElements
        case didUnselectAllElements
        case onElementsChanged
        case onCameraChanged
        case onAICameraSessionStarted
        case onAICameraSessionUpdated
        case onAICameraSessionInterrupted
        case onAICameraSessionSettled
        case onAICameraSessionEnded

        // Collab
        case didOpenLiveCollaboration
        case onCollaboratorsChanged

        case onFileDropStarted
        case onFileDropFinished
        case onDropExcalidrawFile

        // PDF
        case onDropPDF
        case openPDFNatively

        // User Settings
        case onUserSettingsChanged

        // Canvas Preferences
        case onCanvasPreferencesChanged

        // Math
        case requestEditMathImage

        // Native eye dropper
        case requestNativeEyeDropper

        // Native image paste
        case requestNativePaste

        // Current file save stream
        case currentFileSaveStreamStarted
        case currentFileSaveStreamChunk
        case currentFileSaveStreamFinished
        case currentFileSaveStreamFailed

        case log
    }
    
    enum ExcalidrawZMessage: Codable {
        case onload
        case legacyNoop(String)
        case stateChanged(StateChangedMessage)
        case blobData(BlobDataMessage)
        case onCopy(CopyMessage)
        case onFocus
        case onBlur
        case didSetActiveTool(SetActiveToolMessage)
        case didToggleToolLock(DidtoggleToolLockMessage)
        case onLoadLibrary(OnAddLibraryMessage)
        case addToLibrary(AddToLibraryMessage)
        case historyStateChanged(HistoryStateChangedMessage)
        case didPenDown
        case didSelectElements(DidSelectElementsMessage)
        case didUnselectAllElements
        case onElementsChanged(ElementsChangedMessage)
        case onCameraChanged(CameraChangedMessage)
        case onAICameraSessionStarted(AICameraSessionMessage)
        case onAICameraSessionUpdated(AICameraSessionMessage)
        case onAICameraSessionInterrupted(AICameraSessionMessage)
        case onAICameraSessionSettled(AICameraSessionMessage)
        case onAICameraSessionEnded(AICameraSessionMessage)

        // Collab
        case didOpenLiveCollaboration(DidOpenLiveCollaborationMessage)
        case onCollaboratorsChanged(CollaboratorsChangedMessage)

        case onFileDropStarted(OnFileDropStartedMessage)
        case onFileDropFinished(OnFileDropFinishedMessage)
        case onDropExcalidrawFile(OnDropExcalidrawFileMessage)

        // PDF
        case onDropPDF(OnDropPDFMessage)
        case openPDFNatively(OpenPDFNativelyMessage)

        // User Settings
        case onUserSettingsChanged(UserSettingsChangedMessage)

        // Canvas Preferences
        case onCanvasPreferencesChanged(CanvasPreferencesChangedMessage)

        // Math
        case requestEditMathImage(RequestEditMathImageMessage)

        // Native eye dropper
        case requestNativeEyeDropper(RequestNativeEyeDropperMessage)

        // Native image paste
        case requestNativePaste(RequestNativePasteMessage)

        // Current file save stream
        case currentFileSaveStreamStarted(CurrentFileSaveStreamStartedMessage)
        case currentFileSaveStreamChunk(CurrentFileSaveStreamChunkMessage)
        case currentFileSaveStreamFinished(CurrentFileSaveStreamFinishedMessage)
        case currentFileSaveStreamFailed(CurrentFileSaveStreamFailedMessage)

        case log(LogMessage)
        
        enum CodingKeys: String, CodingKey {
            case eventType = "event"
        }

        private static let legacyNoopEventNames: Set<String> = [
            "blobData",
            "getAllMedias",
            "getElementsBlob",
            "getElementsSVG",
            "saveFileDone",
        ]

        public init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            let eventName = try container.decode(String.self, forKey: .eventType)
            if Self.legacyNoopEventNames.contains(eventName) {
                self = .legacyNoop(eventName)
                return
            }
            guard let eventType = ExcalidrawZEventType(rawValue: eventName) else {
                throw DecodingError.dataCorruptedError(
                    forKey: .eventType,
                    in: container,
                    debugDescription: "Unknown ExcalidrawZ event: \(eventName)"
                )
            }

            switch eventType {
                case .onload:
                    self = .onload
                case .onStateChanged:
                    self = .stateChanged(try StateChangedMessage(from: decoder))
                case .blobData:
                    self = .blobData(try BlobDataMessage(from: decoder))
                case .copy:
                    self = .onCopy(try CopyMessage(from: decoder))
                case .onFocus:
                    self = .onFocus
                case .onBlur:
                    self = .onBlur
                case .didSetActiveTool:
                    self = .didSetActiveTool(try SetActiveToolMessage(from: decoder))
                case .didToggleToolLock:
                    self = .didToggleToolLock(try DidtoggleToolLockMessage(from: decoder))
                case .onLoadLibrary:
                    self = .onLoadLibrary(try OnAddLibraryMessage(from: decoder))
                case .addToLibrary:
                    self = .addToLibrary(try AddToLibraryMessage(from: decoder))
                case .historyStateChanged:
                    self = .historyStateChanged(try HistoryStateChangedMessage(from: decoder))
                case .didPenDown:
                    self = .didPenDown
                case .didSelectElements:
                    self = .didSelectElements(try DidSelectElementsMessage(from: decoder))
                case .didUnselectAllElements:
                    self = .didUnselectAllElements
                case .onElementsChanged:
                    self = .onElementsChanged(try ElementsChangedMessage(from: decoder))
                case .onCameraChanged:
                    self = .onCameraChanged(try CameraChangedMessage(from: decoder))
                case .onAICameraSessionStarted:
                    self = .onAICameraSessionStarted(try AICameraSessionMessage(from: decoder))
                case .onAICameraSessionUpdated:
                    self = .onAICameraSessionUpdated(try AICameraSessionMessage(from: decoder))
                case .onAICameraSessionInterrupted:
                    self = .onAICameraSessionInterrupted(try AICameraSessionMessage(from: decoder))
                case .onAICameraSessionSettled:
                    self = .onAICameraSessionSettled(try AICameraSessionMessage(from: decoder))
                case .onAICameraSessionEnded:
                    self = .onAICameraSessionEnded(try AICameraSessionMessage(from: decoder))
                    
                // Collab
                case .didOpenLiveCollaboration:
                    self = .didOpenLiveCollaboration(try DidOpenLiveCollaborationMessage(from: decoder))
                case .onCollaboratorsChanged:
                    self = .onCollaboratorsChanged(try CollaboratorsChangedMessage(from: decoder))

                case .onFileDropStarted:
                    self = .onFileDropStarted(try OnFileDropStartedMessage(from: decoder))
                case .onFileDropFinished:
                    self = .onFileDropFinished(try OnFileDropFinishedMessage(from: decoder))
                case .onDropExcalidrawFile:
                    self = .onDropExcalidrawFile(try OnDropExcalidrawFileMessage(from: decoder))

                // PDF
                case .onDropPDF:
                    self = .onDropPDF(try OnDropPDFMessage(from: decoder))
                case .openPDFNatively:
                    self = .openPDFNatively(try OpenPDFNativelyMessage(from: decoder))

                // User Settings
                case .onUserSettingsChanged:
                    self = .onUserSettingsChanged(try UserSettingsChangedMessage(from: decoder))

                // Canvas Preferences
                case .onCanvasPreferencesChanged:
                    self = .onCanvasPreferencesChanged(try CanvasPreferencesChangedMessage(from: decoder))

                // Math
                case .requestEditMathImage:
                    self = .requestEditMathImage(try RequestEditMathImageMessage(from: decoder))

                // Native eye dropper
                case .requestNativeEyeDropper:
                    self = .requestNativeEyeDropper(try RequestNativeEyeDropperMessage(from: decoder))

                case .requestNativePaste:
                    self = .requestNativePaste(try RequestNativePasteMessage(from: decoder))

                // Current file save stream
                case .currentFileSaveStreamStarted:
                    self = .currentFileSaveStreamStarted(try CurrentFileSaveStreamStartedMessage(from: decoder))
                case .currentFileSaveStreamChunk:
                    self = .currentFileSaveStreamChunk(try CurrentFileSaveStreamChunkMessage(from: decoder))
                case .currentFileSaveStreamFinished:
                    self = .currentFileSaveStreamFinished(try CurrentFileSaveStreamFinishedMessage(from: decoder))
                case .currentFileSaveStreamFailed:
                    self = .currentFileSaveStreamFailed(try CurrentFileSaveStreamFailedMessage(from: decoder))

                case .log:
                    self = .log(try LogMessage(from: decoder))
            }
            
        }
        
        func encode(to encoder: Encoder) throws {
            
        }

    }
    
    struct StateChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: StateChangedMessageData
    }
    struct CameraChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: CameraState
    }
    struct AICameraSessionMessage: AnyExcalidrawZMessage {
        var event: String
        var data: AICameraSessionInfo
    }

    struct RequestNativeEyeDropperMessage: AnyExcalidrawZMessage {
        var event: String
        var data: NativeEyeDropperRequest
    }

    struct RequestNativePasteMessage: AnyExcalidrawZMessage {
        var event: String
        var data: NativePasteRequest
    }

    struct CurrentFileSaveStreamStartedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: CurrentFileSaveStreamStartedData
    }

    struct CurrentFileSaveStreamChunkMessage: AnyExcalidrawZMessage {
        var event: String
        var data: CurrentFileSaveStreamChunkData
    }

    struct CurrentFileSaveStreamFinishedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: CurrentFileSaveStreamFinishedData
    }

    struct CurrentFileSaveStreamFailedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: CurrentFileSaveStreamFailedData
    }

    struct CurrentFileSaveStreamStartedData: Codable, Sendable {
        var streamID: String?
        var revision: Int?
        var totalBytes: Int?
        var elementCount: Int?
        var fileCount: Int?

        var resolvedStreamID: String? { streamID }

        enum CodingKeys: String, CodingKey {
            case streamID
            case streamId
            case saveId
            case id
            case revision
            case totalBytes
            case elementCount
            case fileCount
        }

        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            streamID = try container.decodeIfPresent(String.self, forKey: .streamID)
                ?? container.decodeIfPresent(String.self, forKey: .streamId)
                ?? container.decodeIfPresent(String.self, forKey: .saveId)
                ?? container.decodeIfPresent(String.self, forKey: .id)
            revision = try container.decodeIfPresent(Int.self, forKey: .revision)
            totalBytes = try container.decodeIfPresent(Int.self, forKey: .totalBytes)
            elementCount = try container.decodeIfPresent(Int.self, forKey: .elementCount)
            fileCount = try container.decodeIfPresent(Int.self, forKey: .fileCount)
        }

        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            try container.encodeIfPresent(streamID, forKey: .streamID)
            try container.encodeIfPresent(revision, forKey: .revision)
            try container.encodeIfPresent(totalBytes, forKey: .totalBytes)
            try container.encodeIfPresent(elementCount, forKey: .elementCount)
            try container.encodeIfPresent(fileCount, forKey: .fileCount)
        }
    }

    struct CurrentFileSaveStreamChunkData: Codable, Sendable {
        var streamID: String?
        var index: Int
        var base64: String

        var resolvedStreamID: String? { streamID }

        init?(webPayload: [String: Any]) {
            guard let streamID = webPayload["streamId"] as? String,
                  let number = webPayload["index"] as? NSNumber,
                  CFGetTypeID(number) != CFBooleanGetTypeID(),
                  let index = number as? Int,
                  let base64 = webPayload["base64"] as? String else {
                return nil
            }
            self.streamID = streamID
            self.index = index
            self.base64 = base64
        }

        enum CodingKeys: String, CodingKey {
            case streamID
            case streamId
            case saveId
            case id
            case index
            case base64
        }

        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            streamID = try container.decodeIfPresent(String.self, forKey: .streamID)
                ?? container.decodeIfPresent(String.self, forKey: .streamId)
                ?? container.decodeIfPresent(String.self, forKey: .saveId)
                ?? container.decodeIfPresent(String.self, forKey: .id)
            index = try container.decode(Int.self, forKey: .index)
            base64 = try container.decode(String.self, forKey: .base64)
        }

        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            try container.encodeIfPresent(streamID, forKey: .streamID)
            try container.encode(index, forKey: .index)
            try container.encode(base64, forKey: .base64)
        }
    }

    struct CurrentFileSaveStreamFinishedData: Codable, Sendable {
        var streamID: String?
        var revision: Int?
        var totalBytes: Int?
        var elementCount: Int?
        var fileCount: Int?
        var sha256: String?

        var resolvedStreamID: String? { streamID }

        enum CodingKeys: String, CodingKey {
            case streamID
            case streamId
            case saveId
            case id
            case revision
            case totalBytes
            case elementCount
            case fileCount
            case sha256
        }

        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            streamID = try container.decodeIfPresent(String.self, forKey: .streamID)
                ?? container.decodeIfPresent(String.self, forKey: .streamId)
                ?? container.decodeIfPresent(String.self, forKey: .saveId)
                ?? container.decodeIfPresent(String.self, forKey: .id)
            revision = try container.decodeIfPresent(Int.self, forKey: .revision)
            totalBytes = try container.decodeIfPresent(Int.self, forKey: .totalBytes)
            elementCount = try container.decodeIfPresent(Int.self, forKey: .elementCount)
            fileCount = try container.decodeIfPresent(Int.self, forKey: .fileCount)
            sha256 = try container.decodeIfPresent(String.self, forKey: .sha256)
        }

        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            try container.encodeIfPresent(streamID, forKey: .streamID)
            try container.encodeIfPresent(revision, forKey: .revision)
            try container.encodeIfPresent(totalBytes, forKey: .totalBytes)
            try container.encodeIfPresent(elementCount, forKey: .elementCount)
            try container.encodeIfPresent(fileCount, forKey: .fileCount)
            try container.encodeIfPresent(sha256, forKey: .sha256)
        }
    }

    struct CurrentFileSaveStreamFailedData: Codable, Sendable {
        var streamID: String?
        var message: String?
        var error: String?
        var code: String?

        var resolvedStreamID: String? { streamID }

        enum CodingKeys: String, CodingKey {
            case streamID
            case streamId
            case saveId
            case id
            case message
            case error
            case code
        }

        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            streamID = try container.decodeIfPresent(String.self, forKey: .streamID)
                ?? container.decodeIfPresent(String.self, forKey: .streamId)
                ?? container.decodeIfPresent(String.self, forKey: .saveId)
                ?? container.decodeIfPresent(String.self, forKey: .id)
            message = try container.decodeIfPresent(String.self, forKey: .message)
            error = try container.decodeIfPresent(String.self, forKey: .error)
            code = try container.decodeIfPresent(String.self, forKey: .code)
        }

        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            try container.encodeIfPresent(streamID, forKey: .streamID)
            try container.encodeIfPresent(message, forKey: .message)
            try container.encodeIfPresent(error, forKey: .error)
            try container.encodeIfPresent(code, forKey: .code)
        }
    }

    struct StateChangedMessageData: Codable {
        var state: ExcalidrawState?
        var fileData: ExcalidrawFileData?
        var metadata: StateChangedMetadata?

        enum CodingKeys: String, CodingKey {
            case state, data
        }

        init(
            state: ExcalidrawState?,
            fileData: ExcalidrawFileData?,
            metadata: StateChangedMetadata?
        ) {
            self.state = state
            self.fileData = fileData
            self.metadata = metadata
        }

        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            self.state = try container.decodeIfPresent(ExcalidrawState.self, forKey: .state)
            if let fileData = try? container.decode(ExcalidrawFileData.self, forKey: .data) {
                self.fileData = fileData
                self.metadata = nil
            } else {
                self.fileData = nil
                self.metadata = try container.decodeIfPresent(StateChangedMetadata.self, forKey: .data)
            }
        }

        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            try container.encodeIfPresent(state, forKey: .state)
            if let fileData {
                try container.encode(fileData, forKey: .data)
            } else {
                try container.encodeIfPresent(metadata, forKey: .data)
            }
        }
    }

    struct StateChangedMetadata: Codable, Hashable {
        var revision: Int?
        var changedAt: Double?
        var dirty: Bool?
        var contentDirty: Bool?
        var appStateDirty: Bool?
        var appState: JSONValue?
        var elementCount: Int?
        var deletedElementCount: Int?
        var fileElementCount: Int?
        var appStateKeyCount: Int?
        var appStateChars: Int?
        var currentFileId: String?

        var hasDirtySplitFields: Bool {
            contentDirty != nil || appStateDirty != nil
        }

        var hasAnyDirtyChanges: Bool {
            if hasDirtySplitFields {
                return contentDirty == true || appStateDirty == true
            }
            return dirty ?? true
        }

        /// Old Web builds only sent `dirty`. Treat those as content-dirty only
        /// when none of the new dirty-split fields are present.
        var shouldPullContentSnapshot: Bool {
            if let contentDirty {
                return contentDirty
            }
            if hasDirtySplitFields || appState != nil || appStateChars != nil {
                return false
            }
            return dirty ?? true
        }
    }

    struct ExcalidrawState: Codable {
        let showWelcomeScreen: Bool
        let theme, currentItemBackgroundColor, currentItemEndArrowhead: String
        let currentItemFillStyle: String
        let currentItemFontFamily: FontFamily
        let currentItemFontSize, currentItemOpacity, currentItemRoughness: Int
//        let currentItemStartArrowhead: JSONNull?
        let currentItemStrokeColor, currentItemRoundness, currentItemStrokeStyle: String
        let currentItemStrokeWidthKey: String?
        let currentItemStrokeVariability: String?
        let currentItemTextAlign, cursorButton: String
//        let editingGroupID: JSONNull?
        let activeTool: ActiveTool
        let penMode, penDetected, exportBackground: Bool
        let exportScale: Int
        let exportEmbedScene, exportWithDarkMode: Bool
//        let gridSize: JSONNull?
        let defaultSidebarDockedPreference: Bool?
        let lastPointerDownWith: String
        let name: String?
//        let openMenu, openSidebar: JSONNull?
        let previousSelectedElementIDS: IDS
        let scrolledOutside: Bool
        let scrollX, scrollY: Double
        let selectedElementIDS, selectedGroupIDS: IDS
        let shouldCacheIgnoreZoom: Bool
        let viewBackgroundColor: String
        let zenModeEnabled: Bool
        let zoom: Zoom
//        let selectedLinearElement: JSONNull?

        enum CodingKeys: String, CodingKey {
            case showWelcomeScreen, theme, currentItemBackgroundColor, currentItemEndArrowhead, currentItemFillStyle, currentItemFontFamily, currentItemFontSize, currentItemOpacity, currentItemRoughness, currentItemStrokeColor, currentItemRoundness, currentItemStrokeStyle, currentItemStrokeWidthKey, currentItemStrokeVariability, currentItemTextAlign, cursorButton
            
            case activeTool, penMode, penDetected, exportBackground, exportScale, exportEmbedScene, exportWithDarkMode, defaultSidebarDockedPreference, lastPointerDownWith, name
            case previousSelectedElementIDS = "previousSelectedElementIds"
            case scrolledOutside, scrollX, scrollY
            case selectedElementIDS = "selectedElementIds"
            case selectedGroupIDS = "selectedGroupIds"
            case shouldCacheIgnoreZoom, viewBackgroundColor, zenModeEnabled, zoom
            
//            case currentItemStartArrowhead, gridSize, openMenu, openSidebar, selectedLinearElement
//            case editingGroupID = "editingGroupId"
        }
        
        
        // MARK: - ActiveTool
        struct ActiveTool: Codable {
            let type: String
    //        let customType: JSONNull?
            let locked: Bool
    //        let lastActiveTool: JSONNull?
        }

        // MARK: - IDS
        struct IDS: Codable {
        }

        // MARK: - Zoom
        struct Zoom: Codable {
            let value: Double
        }
    }

    struct ExcalidrawFileData: Codable, Hashable, Sendable {
        /// UTF-8 document payload produced by the Web editor. Keep this as
        /// `Data` once it crosses the WebKit bridge so Swift-side persistence
        /// does not treat the Excalidraw document shape as a native model.
        var documentData: Data
        var elements: [ExcalidrawElement]?
        var files: [String : ExcalidrawFile.ResourceFile]

        enum CodingKeys: String, CodingKey {
            case dataString
            case elements
            case appState
            case files
        }

        init(
            documentData: Data,
            elements: [ExcalidrawElement]?,
            files: [String : ExcalidrawFile.ResourceFile]
        ) {
            self.documentData = documentData
            self.elements = elements
            self.files = files
        }

        init(from decoder: any Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            if let dataString = try container.decodeIfPresent(String.self, forKey: .dataString) {
                guard let documentData = dataString.data(using: .utf8) else {
                    throw JSONEncodingFailed()
                }
                self.documentData = documentData
            } else {
                guard let rawElements = try container.decodeIfPresent([JSONValue].self, forKey: .elements) else {
                    throw DecodingError.keyNotFound(
                        CodingKeys.elements,
                        .init(
                            codingPath: decoder.codingPath,
                            debugDescription: "File data payload requires either dataString or elements."
                        )
                    )
                }
                let rawAppState = try container.decodeIfPresent(JSONValue.self, forKey: .appState) ?? .object([:])
                let rawFiles = try container.decodeIfPresent([String : JSONValue].self, forKey: .files)
                let payload: [String: Any] = [
                    "elements": rawElements.map(\.foundationObject),
                    "appState": rawAppState.foundationObject,
                    "files": rawFiles?.mapValues(\.foundationObject) ?? [:]
                ]
                self.documentData = try JSONSerialization.data(withJSONObject: payload)
            }
            self.elements = try container.decodeIfPresent([ExcalidrawElement].self, forKey: .elements)
            self.files = try container.decodeIfPresent([String : ExcalidrawFile.ResourceFile].self, forKey: .files) ?? [:]
        }

        func encode(to encoder: any Encoder) throws {
            var container = encoder.container(keyedBy: CodingKeys.self)
            guard let dataString = String(data: documentData, encoding: .utf8) else {
                throw JSONEncodingFailed()
            }
            try container.encode(dataString, forKey: .dataString)
            try container.encodeIfPresent(elements, forKey: .elements)
            try container.encode(files, forKey: .files)
        }
    }

    struct BlobDataMessage: AnyExcalidrawZMessage {
        var event: String
        var data: Data
    }

    struct CopyMessage: AnyExcalidrawZMessage {
        var event: String
        var data: [WebClipboardItem]
    }

    struct WebClipboardItem: Codable {
        var type: String
        var data: String // string or base64
    }

    struct SetActiveToolMessage: AnyExcalidrawZMessage {
        var event: String
        var data: SetActiveToolMessageData
        
        struct SetActiveToolMessageData: Codable {
            var type: Tool
            
            enum Tool: String, Codable {
                case selection
                case rectangle
                case diamond
                case ellipse
                case arrow
                case line
                case freedraw
                case text
                case image
                case eraser
                case laser
                
                case hand
                
                case frame
                case webEmbed = "embeddable"
                case magicFrame = "magicframe"
                case lasso
            }
        }
    }
    
    struct DidtoggleToolLockMessage: AnyExcalidrawZMessage {
        var event: String
        var data: Bool
    }
    
    struct OnAddLibraryMessage: AnyExcalidrawZMessage {
        var event: String
        var data: ExcalidrawLibrary
    }

    struct AddToLibraryMessage: AnyExcalidrawZMessage {
        var event: String
        var data: ExcalidrawLibrary.Item
    }

    struct HistoryStateChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: HistoryStateChangedData
     
        struct HistoryStateChangedData: Codable {
            var type: HistoryStateChangeType
            var disabled: Bool
            
            enum HistoryStateChangeType: String, Codable {
                case undo, redo
            }
        }
    }
    
    struct DidSelectElementsMessage: AnyExcalidrawZMessage {
        var event: String
        var data: [ExcalidrawElement]
    }

    struct ElementsChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: ElementsChangedMessageData
    }

    struct ElementsChangedMessageData: Codable {
        var count: Int
    }

    struct OnFileDropStartedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: NativeFileDropStarted
    }

    struct OnFileDropFinishedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: NativeFileDropFinished
    }

    struct OnDropExcalidrawFileMessage: AnyExcalidrawZMessage {
        var event: String
        var data: Payload

        struct Payload: Codable, Sendable {
            let fileName: String
            let fileSize: Int
            let dataString: String
            let dropId: String?
        }
    }

    struct OnDropPDFMessage: AnyExcalidrawZMessage {
        var event: String
        var data: OnDropPDFMessageData

        struct OnDropPDFMessageData: Codable, Sendable {
            var fileName: String
            var fileSize: Double
            var base64Data: String
            var sceneX: Double
            var sceneY: Double
            var dropId: String?
        }
    }

    struct OpenPDFNativelyMessage: AnyExcalidrawZMessage {
        var event: String
        var data: OpenPDFNativelyMessageData

        struct OpenPDFNativelyMessageData: Codable {
            var fileId: String
            var dataURL: String
            var mimeType: String
        }
    }

    struct UserSettingsChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: UserDrawingSettings
    }

    struct CanvasPreferencesChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: CanvasPreferencesSnapshot
    }

    struct RequestEditMathImageMessage: AnyExcalidrawZMessage {
        var event: String
        var data: MathImageEditRequest
    }

    struct DidOpenLiveCollaborationMessage: AnyExcalidrawZMessage {
        var event: String
        var data: DidOpenLiveCollaborationMessageData
        
        struct DidOpenLiveCollaborationMessageData: Codable {
            var hash: String
            var href: String
        }
    }
    
    struct CollaboratorsChangedMessage: AnyExcalidrawZMessage {
        var event: String
        var data: [CollaboratorsChangedMessageData]
        
        enum CollaboratorsChangedMessageData: Codable {
            enum CodingKeys: String, CodingKey {
                case isCurrentUser
            }
            
            case currentUser
            case collaborator(Collobrator)
            case invalid(PartialCollobrator)
            
            init(from decoder: any Decoder) throws {
                let container = try decoder.container(keyedBy: CodingKeys.self)
                let isCurrentUser = try container.decode(Bool.self, forKey: .isCurrentUser)
                do {
                    if isCurrentUser {
                        self = .currentUser
                    } else {
                        self = try .collaborator(Collobrator(from: decoder))
                    }
                } catch {
                    self = try .invalid(PartialCollobrator(from: decoder))
                }
            }
            
            func encode(to encoder: any Encoder) throws {
                switch self {
                    case .currentUser:
                        struct CurrentUserPayload: Codable {
                            var isCurrentUser: Bool
                        }
                        try CurrentUserPayload(isCurrentUser: true).encode(to: encoder)
                    case .collaborator(let collobrator):
                        try collobrator.encode(to: encoder)
                    case .invalid(let partialCollaborator):
                        try partialCollaborator.encode(to: encoder)
                }
            }
        }
        
            
        struct Collobrator: Codable, Hashable {
            enum UserState: String, Codable {
                case active, away, idle
            }
            
            enum CodingKeys: String, CodingKey {
                case isCurrentUser
                case socketID = "socketId"
                case userState
                case username
            }
            
            var isCurrentUser: Bool
             var socketID: String
            var userState: UserState
            var username: String
        }
        
        struct PartialCollobrator: Codable {
            enum UserState: String, Codable {
                case active, away, idle
            }
            
            enum CodingKeys: String, CodingKey {
                case isCurrentUser
                case socketID = "socketId"
                case userState
                case username
            }
            
            var isCurrentUser: Bool?
            var socketID: String?
            var userState: UserState?
            var username: String?
        }
    }
    
    // Log
    struct LogMessage: Codable {
        var event: String
        var method: String
        var args: [String?]
    }
}

// MARK: - PDF Drop Info

struct PDFDropInfo: Identifiable, Hashable, Sendable {
    let id = UUID()
    let pdfData: Data
    let fileName: String
    let sceneX: Double
    let sceneY: Double
}

// MARK: - PDF Viewer Info

struct PDFViewerInfo: Identifiable {
    let id: String  // Use fileId as the identifier
    let fileId: String
    let pdfData: Data?
    let mimeType: String

    init(fileId: String, pdfData: Data?, mimeType: String) {
        self.id = fileId
        self.fileId = fileId
        self.pdfData = pdfData
        self.mimeType = mimeType
    }
}

extension ExcalidrawFile {
    struct PreparedCanvasDataUpdate: Sendable {
        var content: Data
        var elements: [ExcalidrawElement]
        var files: [String: ResourceFile]
    }

    mutating func update(data: ExcalidrawCanvasView.Coordinator.ExcalidrawFileData) throws {
        guard let content = self.content else {
            struct EmptyContentError: LocalizedError {
                var errorDescription: String? { "Invalid excalidraw file." }
            }
            throw EmptyContentError()
        }

        apply(try Self.prepareCanvasDataUpdate(existingContent: content, data: data))
    }

    mutating func apply(_ preparedUpdate: PreparedCanvasDataUpdate) {
        self.content = preparedUpdate.content
        self.elements = preparedUpdate.elements
        self.files = preparedUpdate.files
    }

    static func prepareCanvasDataUpdate(
        existingContent: Data,
        data: ExcalidrawCanvasView.Coordinator.ExcalidrawFileData
    ) throws -> PreparedCanvasDataUpdate {
        guard var contentObject = try JSONSerialization.jsonObject(with: existingContent) as? [String: Any],
              let snapshot = try JSONSerialization.jsonObject(with: data.documentData) as? [String: Any],
              let snapshotElements = snapshot["elements"] as? [Any],
              var snapshotFiles = snapshot["files"] as? [String: Any],
              let appState = snapshot["appState"] as? [String: Any] else {
            struct InvalidPayloadError: LocalizedError {
                var errorDescription: String? {
                    "Invalid update payload."
                }
            }
            throw InvalidPayloadError()
        }
        if let storedFiles = contentObject["files"] as? [String: Any], !storedFiles.isEmpty {
            for case let element as [String: Any] in snapshotElements {
                if let fileID = element["fileId"] as? String, snapshotFiles[fileID] == nil {
                    snapshotFiles[fileID] = storedFiles[fileID]
                }
            }
        }
        contentObject["elements"] = snapshotElements
        contentObject["files"] = snapshotFiles
        contentObject["appState"] = appState
        let content = try JSONSerialization.data(withJSONObject: contentObject)
        let elements: [ExcalidrawElement]
        if let dataElements = data.elements {
            elements = dataElements
        } else {
            elements = try decodeJSONValue(snapshotElements, as: [ExcalidrawElement].self)
        }
        let files = try decodeJSONValue(snapshotFiles, as: [String: ResourceFile].self)

        return .init(content: content, elements: elements, files: files)
    }

    private static func decodeJSONValue<T: Decodable>(
        _ value: Any,
        as type: T.Type
    ) throws -> T {
        let data = try JSONSerialization.data(withJSONObject: value)
        return try JSONDecoder().decode(type, from: data)
    }
}
 
