//
//  WebViewCoordinator.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/7/10.
//

import Observation
import SwiftUI
import WebKit
import Logging
import Combine

@Observable
class ExcalidrawCore: NSObject {
#if canImport(AppKit)
    typealias PlatformImage = NSImage
#elseif canImport(UIKit)
    typealias PlatformImage = UIImage
#endif
    
    let logger = Logger(label: "ExcalidrawCore")
    
    var parent: ExcalidrawCanvasView?
    @ObservationIgnored lazy var errorStream: AsyncStream<Error> = {
        AsyncStream { continuation in
            publishError = {
                continuation.yield($0)
            }
        }
    }()
    internal var publishError: (_ error: Error) -> Void
    @ObservationIgnored private var configuredWebView: ExcalidrawWebView?

    var webView: ExcalidrawWebView {
        if let configuredWebView { return configuredWebView }
        configWebView()
        return configuredWebView!
    }
    @ObservationIgnored lazy var webActor = ExcalidrawWebActor(coordinator: self)
    @ObservationIgnored lazy var nativeEyeDropper = ExcalidrawNativeEyeDropperCoordinator(core: self)
    @ObservationIgnored @MainActor lazy var nativePaste = ExcalidrawNativePasteCoordinator(core: self)
    @ObservationIgnored @MainActor lazy var nativePngExportBridge = NativePngExportBridge()
    
    override init() {
        self.publishError = { error in }
        super.init()
        self.documentSyncController.attach(core: self)
    }
    
    var isNavigating = true
    var isDocumentLoaded = false
    var isCollabEnabled = false
    @ObservationIgnored private var isCollaborationCanvas = false
    private var isLoadingStateConfigured = false
    var isLoading: Bool {
        isLoadingStateConfigured && (isNavigating || !isDocumentLoaded || (isCollaborationCanvas && !isCollabEnabled))
    }
    private(set) var cameraState = CameraState()
    private(set) var selectedElementIDs: [String] = []
    private(set) var contentChangeToken = 0

    @ObservationIgnored var downloadCache: [String : Data] = [:]
    var downloads: [URLRequest : URL] = [:]
    
    
    var canUndo = false
    var canRedo = false
    private(set) var aiCameraSession = AICameraSessionInfo()
    private(set) var mathImageEditRequest: MathImageEditRequest?
    var nativeFileDrop: NativeFileDropSession?
    
    let documentSyncController = ExcalidrawDocumentSyncController()
    let currentFileSaveStreamBridge = ExcalidrawCore.CurrentFileSaveStreamBridge()
    private var lastVersion: Int = 0

    var hasInjectIndexedDBData = false

    @MainActor
    func noteAcceptedContentChange() {
        contentChangeToken &+= 1
    }

    // Track loaded MediaItem IDs for re-injection detection
    private var loadedMediaItemIDs: Set<String> = []

    internal var lastTool: ExcalidrawTool?
    weak var aiCameraEventSink: (any AICameraSessionEventSink)?

#if os(iOS)
    var lastPencilToolToggleAt: Date = .distantPast
    var isHandlingPencilToolToggle = false
#endif
    
    @MainActor
    func setup(parent: ExcalidrawCanvasView) {
        self.parent = parent
        isCollaborationCanvas = parent.type == .collaboration
        isLoadingStateConfigured = true
    }
    
    private static let autosaveInputScript = """
    (() => {
        const canvasPointers = new Set();
        const pointerIdleDelay = 300;
        const editIdleDelay = 1000;
        let lastPointerEnd = -Infinity;
        let lastCanvasEdit = -Infinity;
        let composingText = null;
        let watchedAPI;
        let stopWatchingScene;
        let sceneRevision = 0;
        let savedSceneRevision = 0;

        const noteCanvasEdit = () => {
            lastCanvasEdit = performance.now();
        };
        window.__excalidrawZWatchAutosaveScene = () => {
            const api = window.excalidrawZHelper?._api;
            if (api === watchedAPI) return;
            stopWatchingScene?.();
            watchedAPI = api;
            // Watch live mutations before the bridge coalesces dirty metadata.
            stopWatchingScene = api?._excalidrawZ?.onSceneUpdate?.(() => {
                noteCanvasEdit();
                sceneRevision += 1;
            });
        };
        window.__excalidrawZUnsavedCanvasSceneRevision = () =>
            sceneRevision > savedSceneRevision ? sceneRevision : null;
        window.__excalidrawZMarkCanvasSceneSaved = (revision) => {
            savedSceneRevision = Math.max(savedSceneRevision, revision ?? sceneRevision);
        };

        const endPointer = (event) => {
            if (canvasPointers.delete(event.pointerId)) {
                lastPointerEnd = performance.now();
            }
        };
        const isCanvasTextInput = (event) => event.target instanceof Element &&
            event.target.matches("textarea.excalidraw-wysiwyg");
        const noteTextInput = (event) => {
            if (isCanvasTextInput(event)) {
                noteCanvasEdit();
            }
        };
        const endTextComposition = () => {
            if (composingText !== null) {
                composingText = null;
                noteCanvasEdit();
            }
        };
        const finishTextComposition = (event) => {
            if (event.target === composingText) {
                endTextComposition();
            }
        };
        const clearInput = () => {
            if (canvasPointers.size > 0) {
                canvasPointers.clear();
                lastPointerEnd = performance.now();
            }
            endTextComposition();
        };

        window.addEventListener("pointerdown", (event) => {
            if (event.button === 0 && event.target instanceof Element &&
                event.target.matches("canvas.excalidraw__canvas.interactive")) {
                canvasPointers.add(event.pointerId);
            }
        }, true);
        window.addEventListener("pointerup", endPointer, true);
        window.addEventListener("pointercancel", endPointer, true);
        window.addEventListener("beforeinput", noteTextInput, true);
        window.addEventListener("input", noteTextInput, true);
        window.addEventListener("compositionstart", (event) => {
            if (isCanvasTextInput(event)) {
                composingText = event.target;
            }
        }, true);
        window.addEventListener("compositionend", finishTextComposition, true);
        window.addEventListener("focusout", finishTextComposition, true);
        window.addEventListener("blur", clearInput);
        document.addEventListener("visibilitychange", () => {
            if (document.hidden) {
                clearInput();
            }
        });

        window.__excalidrawZAutosaveInputIsBusy = () => {
            window.__excalidrawZWatchAutosaveScene();
            const now = performance.now();
            return canvasPointers.size > 0 || now - lastPointerEnd < pointerIdleDelay ||
                composingText?.isConnected === true || now - lastCanvasEdit < editIdleDelay;
        };
    })();
    """

    func configWebView() {
        logger.info("Configure Web View...")
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        
        let userContentController = WKUserContentController()
        userContentController.add(self, name: "excalidrawZ")
        userContentController.addUserScript(WKUserScript(
            source: "window.__excalidrawZNativeSceneStorage = true;",
            injectionTime: .atDocumentStart,
            forMainFrameOnly: true
        ))
        userContentController.addUserScript(WKUserScript(
            source: Self.autosaveInputScript,
            injectionTime: .atDocumentStart,
            forMainFrameOnly: true
        ))
        
        do {
            let consoleHandlerScript = try WKUserScript(
                source: String(
                    contentsOf: Bundle.main.url(forResource: "overwrite_console", withExtension: "js")!,
                    encoding: .utf8
                ),
                injectionTime: .atDocumentStart,
                forMainFrameOnly: false
            )
            userContentController.addUserScript(consoleHandlerScript)
            userContentController.add(self, name: "consoleHandler") // it is necessary
            logger.info("Enable console handler.")
        } catch {
            logger.error("Config consoleHandler failed: \(error)")
        }
        
        config.userContentController = userContentController
        
        self.configuredWebView = ExcalidrawWebView(
            frame: .zero,
            configuration: config
        ) { key in
            switch key {
                case .number(let int):
                    Task { @MainActor in
                        let toolOrder = self.parent?.appPreference.toolbarToolOrder
                            ?? ExcalidrawToolbarToolOrder()
                        if let tool = toolOrder.tool(forShortcutNumber: int) {
                            guard let toolState = self.parent?.toolState,
                                  toolState.excalidrawWebCoordinator === self else {
                                return
                            }
                            try? await toolState.toggleTool(tool)
                        } else if self.parent == nil {
                            try? await self.toggleToolbarAction(key: int)
                        }
                    }
                case .char(let character):
                    Task { @MainActor in
                        guard self.parent?.toolState.excalidrawWebCoordinator === self else { return }
                        try? await self.toggleToolbarAction(key: character)
                    }
                case .space:
                    Task { @MainActor in
                        guard self.parent?.toolState.excalidrawWebCoordinator === self else { return }
                        try? await self.toggleToolbarAction(key: " ")
                    }
                case .escape:
                    Task { @MainActor in
                        guard self.parent?.toolState.excalidrawWebCoordinator === self else { return }
                        try? await self.toggleToolbarAction(key: "\u{1B}")
                    }
            }
        }
#if DEBUG
        if #available(macOS 13.3, iOS 16.4, *) {
            self.webView.isInspectable = true
        } else {
        }
#endif
        self.webView.navigationDelegate = self
        self.webView.uiDelegate = self
        
#if os(iOS)
        let pencilInteraction = UIPencilInteraction()
        pencilInteraction.delegate = self
        self.webView.addInteraction(pencilInteraction)
#endif
        
        DispatchQueue.main.async {
            self.refresh()
        }
    }
    
    public func refresh() {
        self.logger.info("refreshing...")
        let request: URLRequest
        switch self.parent?.type {
            case .normal:
#if DEBUG
                request = URLRequest(url: URL(string: "http://127.0.0.1:8486/index.html")!)
#else
                request = URLRequest(url: URL(string: "http://127.0.0.1:8487/index.html")!)
#endif
                self.webView.load(request)
            case .collaboration:
                var url = Secrets.shared.collabURL
                if let roomID = self.parent?.file?.roomID,
                   !roomID.isEmpty {
                    var components = URLComponents(url: url, resolvingAgainstBaseURL: false)
                    components?.fragment = "room=\(roomID)"
                    if let newURL = components?.url {
                        url = newURL
                    }
                    self.isCollabEnabled = true
                }
                request = URLRequest(url: url)
                self.logger.info("navigate to \(url), roomID: \(String(describing: self.parent?.file?.roomID))")
                self.webView.load(request)
            case nil:
                break
        }
    }
}

extension ExcalidrawCore {
    func updateCameraState(_ camera: CameraState) {
        cameraState = camera
    }

    func updateSelectedElementIDs(_ ids: [String]) {
        selectedElementIDs = ids
    }

    func clearSelectedElementIDs() {
        selectedElementIDs = []
    }

    func updateAICameraSession(_ session: AICameraSessionInfo) {
        aiCameraSession = session
    }

    func updateLoadedMediaItemIDs(_ ids: Set<String>) {
        loadedMediaItemIDs = ids
    }

    func loadedMediaItemIDSnapshot() -> Set<String> {
        loadedMediaItemIDs
    }

    func requestMathImageEdit(_ request: MathImageEditRequest) {
        mathImageEditRequest = request
    }

    func clearMathImageEditRequest() {
        mathImageEditRequest = nil
    }

    /// Loads a file into the web view and returns once Excalidraw has actually applied
    /// the new scene (the JS helper is async). Callers can chain follow-up work like
    /// re-syncing canvas preferences without resorting to a delay.
    /// The optional `LoadFileResult` exposes JS-side telemetry (element count, duration)
    /// — currently unused, but typed so we don't have to touch this signature again.
    @discardableResult
    func loadFile(from file: ExcalidrawFile?, force: Bool = false) async -> LoadFileResult? {
        guard let file = file,
              let data = file.content else {
            logFileLoad(logger, "File load skipped: missing file or content", level: .warning)
            return nil
        }
        let outcome = await documentSyncController.load(
            fileID: file.id,
            data: data,
            force: force,
            validateCurrentParentFile: false
        )
        if case .loaded(let result) = outcome {
            return result
        }
        return nil
    }

    func waitUntilReadyForFileLoad(
        fileID: String,
        timeout: TimeInterval = 5
    ) async -> Bool {
        let deadline = Date().addingTimeInterval(timeout)
        var didLogWait = false

        while true {
            // Collaboration keeps `isLoading` true until the room opens. A new room,
            // however, must load its initial document before `openCollabMode()` runs.
            // Document readiness therefore depends only on WebView navigation and the
            // JS onload signal, not on the broader loading state used by the UI.
            let documentLoading = self.isNavigating || !self.isDocumentLoaded
            let webLoading = await self.webView.isLoading
            // The document load pipeline awaits media hydration after this gate;
            // it must not depend on the startup injection having run on time.
            if !documentLoading && !webLoading {
                return true
            }

            if Task.isCancelled {
                return false
            }

            if Date() >= deadline {
                logger.warning(
                    "Timed out waiting to load file \(fileID). documentLoading=\(documentLoading) webLoading=\(webLoading)"
                )
                return false
            }

            if !didLogWait {
                logger.info(
                    "Waiting for Excalidraw readiness before loading file \(fileID)"
                )
                didLogWait = true
            }
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
    }
}
