//
//  ExcalidrawCanvasView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2022/12/25.
//

import Foundation
import SwiftUI
import ChocofordUI
import Logging
import UniformTypeIdentifiers


struct ExcalidrawCanvasView: View {
    @AppStorage("addedFontsData") private var addedFontsData: Data = Data()

    @Environment(\.colorScheme) var colorScheme
    @Environment(\.scenePhase) var scenePhase
    @Environment(AppPreference.self) var appPreference
    @Environment(FileState.self) var fileState
    @Environment(ExportState.self) var exportState
    @Environment(ToolState.self) var toolState
    @Environment(CanvasPreferencesState.self) var canvasPreferencesState
    @Environment(\.excalidrawNativeViewportInsets) private var nativeViewportInsets
#if os(iOS)
    @Environment(\.containerHorizontalSizeClass) private var containerHorizontalSizeClass
#endif

    let logger = Logger(label: "ExcalidrawCanvasView")
    
    typealias Coordinator = ExcalidrawCore
    
    enum LoadingState: Equatable {
        case idle
        case loading
        case loaded
        case error(Error)

        var isError: Bool {
            if case .error = self { return true }
            return false
        }
        
        static func == (lhs: LoadingState, rhs: LoadingState) -> Bool {
            if case .idle = lhs, case .idle = rhs {
                return true
            }
            if case .loading = lhs, case .loading = rhs {
                return true
            }
            if case .loaded = lhs, case .loaded = rhs {
                return true
            }
            if case .error = lhs, case .error = rhs {
                return true
            }
            return false
        }
    }
    
    enum ExcalidrawType {
        case normal
        case collaboration
    }
    
    var type: ExcalidrawType
    var roomIDBinding: Binding<String>?
    @Binding var file: ExcalidrawFile?
    @Binding var loadingState: LoadingState
    var savingType: UTType
    var onDocumentLoadFinished: (String) -> Void
    var canReplaceDroppedDrawing: Bool
    var onReplaceDroppedDrawing: (@MainActor (DroppedDrawing) async throws -> Void)?
    var onError: (Error) -> Void
    var interactionEnabled: Bool
    
    
    // MARK: - State
    
    @State private var excalidrawCore = ExcalidrawCore()
    @State private var hasSetupCore = false
    @State private var pendingErrorEvent: IdentifiableError?
    
    // MARK: - Computed Properties
    
    private var addedFonts: [String] {
        (try? JSONDecoder().decode([String].self, from: addedFontsData)) ?? []
    }
    
    // MARK: - Init
    
    init(
        type: ExcalidrawType = .normal,
        file: Binding<ExcalidrawFile?>,
        savingType: UTType = .excalidrawFile,
        loadingState: Binding<LoadingState>,
        interactionEnabled: Bool = true,
        onDocumentLoadFinished: @escaping (String) -> Void = { _ in },
        canReplaceDroppedDrawing: Bool = false,
        onReplaceDroppedDrawing: (@MainActor (DroppedDrawing) async throws -> Void)? = nil,
        onError: @escaping (Error) -> Void
    ) {
        self.type = type
        self._file = file
        self.savingType = savingType
        self._loadingState = loadingState
        self.interactionEnabled = interactionEnabled
        self.onDocumentLoadFinished = onDocumentLoadFinished
        self.canReplaceDroppedDrawing = canReplaceDroppedDrawing
        self.onReplaceDroppedDrawing = onReplaceDroppedDrawing
        self.onError = onError
    }
    
    // MARK: - Body
    
    var body: some View {
        canvasWithSettings
            .onChange(of: fileState.currentActiveFile?.id) { _, fileID in
                if let session = excalidrawCore.nativeFileDrop, session.targetFileID != fileID {
                    excalidrawCore.dismissNativeFileDrop(session)
                }
            }
            .sheet(item: nativeFileDropBinding) { session in
                NativeFileDropSheet(
                    session: session,
                    coordinator: excalidrawCore,
                    replacementTargetName: replacementTargetName(for:),
                    onReplace: onReplaceDroppedDrawing
                )
            }
            .watch(value: scenePhase) { scenePhase in
#if os(iOS)
                if scenePhase == .active {
                    applyColorMode(scenePhase: scenePhase)
                }
#endif
                if scenePhase == .background {
                    Task {
                        await excalidrawCore.documentSyncController
                            .flushPendingDirtySnapshot(reason: "sceneBackground", force: true)
                    }
                }
            }
            .watch(value: pendingErrorEvent) { event in
                guard let event else { return }
                onError(event.error)
            }
            .task {
                await listenToLoadingState()
            }
            .task {
                await listenToDocumentLoadEvents()
            }
            .task {
                await listenToErrors()
            }
#if os(macOS)
            .watch(value: fileState.currentActiveFile?.id) { _ in
                guard type == .normal else { return }
                ViewerMirrorController.shared.editorDocumentDidChange(excalidrawCore)
            }
#endif
            .onAppear {
                handleAppear()
            }
            .onDisappear {
                handleDisappear()
            }
    }

    private var nativeFileDropBinding: Binding<NativeFileDropSession?> {
        let session = excalidrawCore.nativeFileDrop
        return Binding {
            excalidrawCore.nativeFileDrop
        } set: { value in
            if value == nil, let session {
                excalidrawCore.dismissNativeFileDrop(session)
            }
        }
    }

    private func replacementTargetName(for drawing: DroppedDrawing) -> String? {
        guard canReplaceDroppedDrawing,
              let target = fileState.currentActiveFile,
              target.id == drawing.targetFileID else { return nil }
        return target.name ?? String(localizable: .generalUntitled)
    }

    private var canvasContent: some View {
        ExcalidrawViewRepresentable(nativeInteractionEnabled: interactionEnabled)
#if os(macOS)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
#endif
            .modifier(MediaItemSyncModifier())
            .modifier(MathImageEditSheetViewModifier(coordinator: excalidrawCore, onError: onError))
            .environment(excalidrawCore)
#if os(macOS)
            .onWindowEvent(.didBecomeKey) { _ in
                applyColorMode()
            }
#endif
    }

    private var canvasWithDocumentUpdates: some View {
        canvasContent
            .onReceive(
                NotificationCenter.default.publisher(for: .forceReloadExcalidrawFile)
            ) { notification in
                guard let targetFileID = notification.object as? String,
                      file?.id == targetFileID else { return }
                let targetFile = file
                Task {
                    await excalidrawCore.documentSyncController.load(targetFile, force: true)
                }
            }
            .onReceive(
                NotificationCenter.default.publisher(for: .captureCurrentDrawingSettings)
            ) { _ in
                Task {
                    await captureCurrentDrawingSettings()
                }
            }
            .watch(value: interactionEnabled) { enabled in
                updateToolStateCoordinatorBinding(isEnabled: enabled)
                Task {
                    try? await excalidrawCore.toggleWebPointerEvents(enabled: enabled)
                }
            }
            .watch(value: file?.id) { _ in
                handleFileChange(file)
            }
    }

    private var canvasWithSettings: some View {
        let freehandAutoCloseEnabled = excalidrawCore.isDocumentLoaded ? appPreference.freehandAutoCloseEnabled : nil

        return canvasWithDocumentUpdates
            .watch(value: colorScheme) { newValue in
                applyColorMode(colorScheme: newValue)
            }
            .watch(value: appPreference.excalidrawAppearance) { _ in
                applyColorMode()
            }
            .watch(value: addedFontsData) { _ in
                applyFonts()
            }
            .watch(value: nativeViewportInsets, initial: true) { _, _ in
                applyNativeViewportInsets()
            }
            .task(id: freehandAutoCloseEnabled) {
                guard let freehandAutoCloseEnabled, !Task.isCancelled else { return }
                do {
                    try await excalidrawCore.setFreehandAutoCloseEnabled(freehandAutoCloseEnabled)
                } catch {
                    logger.warning("Failed to apply freehand stroke closing preference: \(error)")
                }
            }
            .watch(value: loadingState) { state in
                if state == .loaded {
                    applyAllSettings()
                    applyNativeViewportInsets()
                }
            }
    }

    // MARK: - Lifecycle Methods

    private func handleAppear() {
        setupCore()
#if os(macOS)
        if type == .normal {
            ViewerMirrorController.shared.register(editor: excalidrawCore)
        }
#endif
        updateToolStateCoordinatorBinding(isEnabled: interactionEnabled)
    }

    private func handleDisappear() {
        if let session = excalidrawCore.nativeFileDrop {
            excalidrawCore.dismissNativeFileDrop(session)
        }
        clearToolStateCoordinatorBindingIfNeeded()
#if os(macOS)
        ViewerMirrorController.shared.unregister(editor: excalidrawCore)
#endif
    }
    
    // MARK: - Setup Methods
    
    private func setupCore() {
        guard !hasSetupCore else { return }
        hasSetupCore = true
        excalidrawCore.setup(parent: self)
        setupCoordinators()
    }
    
    private func setupCoordinators() {
        switch type {
            case .normal:
                exportState.excalidrawWebCoordinator = excalidrawCore
                fileState.excalidrawWebCoordinator = excalidrawCore
                canvasPreferencesState.coordinator = excalidrawCore
            case .collaboration:
                exportState.excalidrawCollaborationWebCoordinator = excalidrawCore
                fileState.excalidrawCollaborationWebCoordinator = excalidrawCore
        }
        updateToolStateCoordinatorBinding(isEnabled: interactionEnabled)
    }

    @MainActor
    private func updateToolStateCoordinatorBinding(isEnabled: Bool) {
        if isEnabled {
            toolState.excalidrawWebCoordinator = excalidrawCore
            if type == .collaboration {
                exportState.excalidrawCollaborationWebCoordinator = excalidrawCore
                fileState.excalidrawCollaborationWebCoordinator = excalidrawCore
            }
        } else {
            clearToolStateCoordinatorBindingIfNeeded()
        }
    }

    @MainActor
    private func clearToolStateCoordinatorBindingIfNeeded() {
        if toolState.excalidrawWebCoordinator === excalidrawCore {
            toolState.excalidrawWebCoordinator = nil
        }
    }
    
    // MARK: - Async Listeners

    @MainActor
    private var isWaitingForCurrentDocument: Bool {
        guard type == .normal,
              let activeFileID = fileState.currentActiveFile?.id else { return false }
        return file?.id != activeFileID
            || excalidrawCore.documentSyncController.currentLoadedFileID != activeFileID
            || excalidrawCore.documentSyncController.hasPendingFileLoad
    }
    
    private func listenToLoadingState() async {
        var previousIsLoading: Bool?

        for await isLoading in observedValues({ excalidrawCore.isLoading }) {
            if isLoading, previousIsLoading != true {
                excalidrawCore.documentSyncController.resetFileLoadState()
            }

            let hasPendingFileLoad = excalidrawCore.documentSyncController.hasPendingFileLoad
            let preservesDocumentLoadError = await MainActor.run {
                !isLoading && !hasPendingFileLoad && loadingState.isError
            }
            if !preservesDocumentLoadError {
                await MainActor.run {
                    loadingState = (isLoading || hasPendingFileLoad || isWaitingForCurrentDocument)
                        ? .loading : .loaded
                }
            }

            if !isLoading,
               previousIsLoading != false,
               !hasPendingFileLoad,
               !preservesDocumentLoadError,
               type == .normal {
                await MainActor.run {
                    handleFileChange(file)
                }
            }

#if os(iOS)
            if !isLoading, !hasPendingFileLoad {
                await applyPencilInteractionModeAfterLoadIfNeeded()
                await enterCompactDragModeAfterLoadIfNeeded()
            }
#endif

            previousIsLoading = isLoading
        }
    }

    private func listenToDocumentLoadEvents() async {
        guard type == .normal else { return }

        for await event in excalidrawCore.documentSyncController.loadEvents {
            // Reuse the existing stream consumer; adding another would consume
            // events needed by the canvas loading state.
#if os(macOS)
            await MainActor.run {
                ViewerMirrorController.shared.editorDocumentDidChange(excalidrawCore)
            }
#endif
            switch event {
                case .started(let fileID):
                    await MainActor.run {
                        guard file?.id == fileID,
                              fileState.currentActiveFile?.id == fileID else { return }
                        loadingState = .loading
                    }

                case .finished(let fileID, let completion):
                    let isCurrent = await MainActor.run {
                        file?.id == fileID && fileState.currentActiveFile?.id == fileID
                    }
                    guard isCurrent else { continue }

                    switch completion {
                        case .succeeded:
                            guard await finishLoadedDocumentPresentation(fileID: fileID) else { continue }

#if os(iOS)
                            await enterCompactDragModeAfterLoadIfNeeded()
#endif

                        case .failed(let error):
                            await MainActor.run {
                                guard file?.id == fileID,
                                      fileState.currentActiveFile?.id == fileID else { return }
                                loadingState = .error(error)
                            }

                        case .superseded:
                            break
                    }

                case .reset:
                    await MainActor.run {
                        loadingState = (excalidrawCore.isLoading || isWaitingForCurrentDocument)
                            ? .loading : .loaded
                    }
            }
        }
    }

    @MainActor
    private func isCurrentDocumentLoaded(_ fileID: String) -> Bool {
        !Task.isCancelled
            && file?.id == fileID
            && fileState.currentActiveFile?.id == fileID
            && !isWaitingForCurrentDocument
    }

    @MainActor
    private func finishLoadedDocumentPresentation(fileID: String) async -> Bool {
        guard isCurrentDocumentLoaded(fileID) else { return false }
        await applyLoadedFilePresentationSettings()
        guard isCurrentDocumentLoaded(fileID) else { return false }
        loadingState = .loaded
        onDocumentLoadFinished(fileID)
        return true
    }

#if os(iOS)
    @MainActor
    private func applyPencilInteractionModeAfterLoadIfNeeded() async {
        guard toolState.inPenMode else { return }
        do {
            try await toolState.setPencilInteractionMode(toolState.pencilInteractionMode)
        } catch {
            logger.warning("Failed to apply Apple Pencil interaction mode after load: \(error)")
        }
    }

    @MainActor
    private func enterCompactDragModeAfterLoadIfNeeded() async {
        guard containerHorizontalSizeClass == .compact,
              type == .normal,
              file != nil,
              !toolState.inPenMode else {
            return
        }
        try? await Task.sleep(nanoseconds: 500_000_000)
        guard containerHorizontalSizeClass == .compact,
              type == .normal,
              file != nil,
              !toolState.inPenMode else {
            return
        }
        do {
            try await excalidrawCore.activateHandTool()
            toolState.setActivedTool(.hand)
        } catch {
            logger.warning("Failed to enter compact drag mode after load: \(error)")
        }
    }
#endif

    /// Pull the active file's canvas preferences and reconcile our Swift mirror.
    /// Called after each canvas load so a file switch can't leave stale prefs in the UI.
    private func syncCanvasPrefsFromWeb() async {
        guard let snapshot = try? await excalidrawCore.fetchCanvasPreferences() else {
            return
        }
        canvasPreferencesState.apply(snapshot)
    }

    /// Drawing prefs come from the file's own JSON appState — not from a web read.
    /// Excalidraw's `restoreAppState` carries `currentItem*` values forward from the
    /// previous file as defaults, so reading live state would surface stale values.
    ///
    /// Two writes happen here:
    ///   - **mirror** gets just the file's values (pristine; the inspector's
    ///     `matches()` does its own cascade for comparison).
    ///   - **web** gets the *effective* state (file → global → ui-defaults) so
    ///     actual drawing uses the right colors even for fields the file doesn't
    ///     explicitly set, and any `restoreAppState` contamination is overwritten.
    @MainActor
    private func syncCanvasDrawingSettingsFromFile() {
        let fileSettings = file?.content.map(UserDrawingSettings.from(fileContent:))
            ?? UserDrawingSettings()
        canvasPreferencesState.drawingSettings.apply(fileSettings)

        let effective = fileSettings
            .filling(defaults: appPreference.customDrawingSettings)
            .filling(defaults: .uiDefaults)
        Task {
            try? await excalidrawCore.applyUserSettings(effective)
        }
    }
    
    private func listenToErrors() async {
        for await error in excalidrawCore.errorStream {
            await MainActor.run {
                pendingErrorEvent = IdentifiableError(error)
            }
        }
    }
    
    // MARK: - Event Handlers
    
    private func handleFileChange(_ newFile: ExcalidrawFile?) {
        if type == .collaboration {
            if newFile?.roomID?.isEmpty == false {
                // has roomID
            }
            return
        }

        guard let newFile else {
            excalidrawCore.documentSyncController.resetFileLoadState()
            return
        }
        guard fileState.currentActiveFile?.id == newFile.id else {
            return
        }

        guard excalidrawCore.documentSyncController.currentLoadedFileID != newFile.id else {
            return
        }

        // Only reload the scene when switching to a different file.
        //
        // Commit the loaded file id only after the JS side reports that this file
        // is loaded. If the first open races WebView readiness, keeping this nil
        // lets the ready callback or the retry loop re-attempt the load.
        // Switching files within the same WebView session doesn't toggle the
        // WebView-level `isLoading`, so the sync hooked to that signal won't
        // fire. Now that `loadFile` properly awaits Excalidraw's scene
        // application, we can chain the re-sync directly.
        loadingState = .loading
        Task {
            await excalidrawCore.documentSyncController.load(newFile)
        }
    }
    
    // MARK: - Settings Application
    
    private func applyAllSettings() {
        applyFonts()
        applyColorMode()
    }

    private func applyNativeViewportInsets() {
        let insets = nativeViewportInsets
        Task {
            try? await excalidrawCore.setNativeViewportInsets(insets)
        }
    }

    private func applyLoadedFilePresentationSettings() async {
        await applyColorModeAsync()

        guard type == .normal else { return }
        await syncCanvasPrefsFromWeb()
        await MainActor.run {
            syncCanvasDrawingSettingsFromFile()
        }
    }
    
    private func applyFonts() {
        guard loadingState == .loaded else { return }

        Task {
            do {
                try await excalidrawCore.setAvailableFonts(fontFamilies: addedFonts)
            } catch {
                onError(error)
            }
        }
    }
    
    private func applyColorMode(
        colorScheme scheme: ColorScheme? = nil,
        scenePhase phase: ScenePhase? = nil
    ) {
        Task {
            await applyColorModeAsync(colorScheme: scheme, scenePhase: phase)
        }
    }

    private func applyColorModeAsync(
        colorScheme scheme: ColorScheme? = nil,
        scenePhase phase: ScenePhase? = nil
    ) async {
        let colorScheme = scheme ?? colorScheme
        let scenePhase = phase ?? scenePhase
        guard loadingState == .loaded, scenePhase == .active else { return }

        do {
            let isDark: Bool
            if appPreference.excalidrawAppearance == .auto {
                isDark = colorScheme == .dark
            } else {
                isDark = (appPreference.excalidrawAppearance.colorScheme ?? colorScheme) == .dark
            }
            self.logger.debug("Apply color mode: \(isDark ? "dark" : "light")")
            try await excalidrawCore.changeColorMode(dark: isDark)
        } catch {
            onError(error)
        }
    }

    /// Capture current drawing settings from Excalidraw and save to preferences
    @MainActor
    private func captureCurrentDrawingSettings() async {
        guard loadingState == .loaded else {
            logger.warning("Cannot capture settings: Excalidraw not loaded")
            return
        }

        do {
            let settings = try await excalidrawCore.fetchCurrentUserSettings()
            appPreference.customDrawingSettings = settings
            logger.info("Successfully captured current drawing settings")
        } catch {
            logger.error("Failed to capture drawing settings: \(error)")
            onError(error)
        }
    }
}
