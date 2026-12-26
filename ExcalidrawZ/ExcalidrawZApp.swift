//
//  ExcalidrawZApp.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2022/12/25.
//

import Foundation
import SwiftUI
import CoreData
import Logging
#if os(macOS)
import KeyboardShortcuts
import ServiceManagement
#endif

import SwiftyAlert
import ChocofordUI
#if os(macOS) && !APP_STORE
import Sparkle
#endif
import LLMCore
import LLMKit

extension Notification.Name {
    static let shouldHandleImport = Notification.Name("ShouldHandleImport")
    static let didImportToExcalidrawZ = Notification.Name("DidImportToExcalidrawZ")
    static let toggleWhatsNewSheet = Notification.Name("ToggleWhatsNewSheet")
    static let togglePrintModalSheet = Notification.Name("TogglePrintModalSheet")
    static let toggleSidebar = Notification.Name("ToggleSidebar")
    static let toggleInspector = Notification.Name("ToggleInspector")
    static let toggleShare = Notification.Name("ToggleShare")
    static let lockedContentDidReset = Notification.Name("LockedContentDidReset")
    static let lockedContentDidDeleteFile = Notification.Name("LockedContentDidDeleteFile")
}

extension LLMClient {
#if DEBUG
#if os(iOS)
    static let shared = LLMClient(
        authProvider: .xcode(bundleID: "com.chocoford.excalidraw-Debug"),
        uploadProvider: .none,
        uploadPolicy: .automatic,
        baseURL: URL(string: "http://192.168.31.114:8080")!,
        byokModelCredentialsProvider: { try await AIInferenceBilling.credentialsForRequest(for: $0) }
    )
#else
    static let shared = LLMClient(
        authProvider: .xcode(bundleID: "com.chocoford.excalidraw-Debug"),
        uploadProvider: .none,
        uploadPolicy: .automatic,
        byokModelCredentialsProvider: { try await AIInferenceBilling.credentialsForRequest(for: $0) }
    )
#endif
#else
    static let shared = LLMClient(
        authProvider: .appStore(
            bundleID: "com.chocoford.excalidraw",
            ascAppID: 6754812067,
            subscriptionGroupID: "21660497"
        ),
        uploadProvider: .none,
        uploadPolicy: .automatic,
        byokModelCredentialsProvider: { try await AIInferenceBilling.credentialsForRequest(for: $0) }
    )
#endif
}

@main
@MainActor
struct ExcalidrawZApp: App {
#if os(macOS)
    @FocusedValue(\.canCreateDrawings) private var canCreateDrawings
    @AppStorage(AppPreference.showMyFilesInSidebarKey) private var showsMyFiles = true

    private var drawingCommandsEnabled: Bool { canCreateDrawings ?? showsMyFiles }
#endif

    @Environment(\.managedObjectContext) private var viewContext
#if os(macOS)
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate
#elseif os(iOS)
    @UIApplicationDelegateAdaptor(AppDelegate.self) var appDelegate
    @Environment(\.scenePhase) private var scenePhase
#endif
        
#if os(macOS) && !APP_STORE
    private let updaterController: SPUStandardUpdaterController
#endif
#if os(macOS)
    @Environment(\.openWindow) private var openWindow
#endif
    init() {
        // Configure logging level
        LoggingSystem.bootstrap { label in
            var stdoutHandler = StreamLogHandler.standardOutput(label: label)
#if DEBUG
            stdoutHandler.logLevel = .debug
#else
            stdoutHandler.logLevel = .info
#endif
            return stdoutHandler
        }
        FeatureDiscoveryTips.configureIfAvailable()
        // Cloud storage synchronization follows the process lifecycle, not a
        // WindowGroup lifecycle. This also keeps queued offline work moving
        // while the app has no open windows on macOS.
        CloudStorageSyncService.shared.start()
#if os(macOS)
        _ = ExcalidrawZMCPServerController.shared
#endif

        // If you want to start the updater manually, pass false to startingUpdater and call .startUpdater() later
        // This is where you can also pass an updater delegate if you need one
#if os(macOS) && !APP_STORE
        updaterController = SPUStandardUpdaterController(
            startingUpdater: true,
            updaterDelegate: nil,
            userDriverDelegate: nil
        )
#endif
        
        // Setting Folder Structure Type
        if #available(macOS 13.0, *) {} else {
            UserDefaults.standard.set(1, forKey: "FolderStructureStyle")
        }
        
        // refresh spotlight index if expired, or after changing the indexer implementation
        let lastIndexedMyFiles = UserDefaults.standard.object(
            forKey: SpotlightIndexingService.indexedMyFilesDefaultsKey
        ) as? Bool ?? true
        var shouldRefreshSpotlightIndex = lastIndexedMyFiles != AppPreference.showsMyFiles
        let storedSpotlightIndexImplementationVersion = UserDefaults.standard.integer(
            forKey: SpotlightIndexingService.implementationVersionDefaultsKey
        )
        if storedSpotlightIndexImplementationVersion < SpotlightIndexingService.implementationVersion {
            shouldRefreshSpotlightIndex = true
        }
        let dateString = UserDefaults.standard.string(
            forKey: SpotlightIndexingService.lastRefreshDefaultsKey
        )
        if let dateString,
           let date = try? Date(dateString, strategy: .iso8601),
           date < Date.now - SpotlightIndexingService.periodicRebuildInterval {
            shouldRefreshSpotlightIndex = true
        } else if dateString == nil {
            shouldRefreshSpotlightIndex = true
        }
        if shouldRefreshSpotlightIndex {
            let startupLogger = Logging.Logger(label: "ExcalidrawApp")
            Task {
                do {
                    try await PersistenceController.shared.refreshIndices()
                } catch {
                    startupLogger.error("Failed to refresh Spotlight index: \(error)")
                }
            }
        }
        
        // Configure LLMKit
        let llmPersistenceProvider = LLMPersistenceProvider()

        // Setup tool registry with basic tools. The list is pulled out
        // so we can mirror it into `ToolDisplayNameCache` synchronously
        // — UI code (ToolCallCard, etc.) can't `await` into the actor
        // to look up a tool's `displayName`, so the cache snapshot is
        // populated up-front on the same array.
        let toolRegistry = ToolRegistry()
        let tools: [Tool] = [
            WebSearchTool(client: .shared),
            WebFetchTool(),
            CalculatorTool(),
            DateTimeTool(),
            ReadBasicDrawingGuideTool(),
            FileAccessStatusTool(),
            GetCurrentFileTool(),
            ReadFileTool(),
            ReadCanvasImageTool(),
            ExportTool(),
            InsertMathTool(),
            AdjustElementsTool(),
            NavigateCanvasTool(),
            SetCanvasPreferencesTool(),
            RenameFileTool(),
            ListGroupsTool(),
            ListAllFilesTool(),
            ListLocalFoldersTool(),
            ListLocalFilesTool(),
            QueryFileHistoryTool(),
            RestoreFileHistoryTool(),
            ListLibrariesTool(),
            ListLibraryItemsTool(),
            QueryLibraryItemTool(),
            AddLibraryItemToCanvasTool(),
            FinalAnswerTool()
        ].map(LockedContentProtectedTool.init)
        ToolDisplayNameCache.register(tools)
        Task {
            await toolRegistry.register(tools)
        }

        let llmState = LLMStateObject(
            llmClient: .shared,
            toolRegistry: toolRegistry,
            persistenceProvider: llmPersistenceProvider,
            streamPublishStrategy: .throttled(0.33),
            schemeCredentialsProvider: { connectionID, model in
                try await AIInferenceBillingState.shared.credentials(connectionID: connectionID, model: model)
            }
        )
        self._llmState = StateObject(wrappedValue: llmState)
        AIChatInferenceSessions.shared.configure(serverState: llmState)
        AIChatSchemeCatalog.shared.observeAuthentication(in: llmState)

        if AIChatPreferences.shared.isAIEnabled {
            Task {
                await LLMServiceActivationCoordinator.shared.restoreIfAIEnabled(reason: .appLaunch)
            }
        }

        // AI chat attachment GC. Kicked off in the background after a
        // long delay so it doesn't fight with cold-start work, and so
        // any in-flight CloudKit hydrate of the messages table can land
        // first — otherwise we'd see freshly-synced rows as orphaned
        // (their attachments arrive with the row but the GC runs before
        // the row is locally visible) and delete legitimate files.
        Task.detached(priority: .background) {
            try? await Task.sleep(for: .seconds(15))
            await Self.runAttachmentGC()
        }

    }

    /// Walk every persisted message's `filesData` JSON, harvest the
    /// fileIDs that are still referenced, and ask the attachment repo
    /// to delete on-disk files that aren't in that set. Runs at most
    /// once per launch — anything written / deleted after this point
    /// is handled by the live insert / delete paths and doesn't need
    /// GC. Best-effort: failures inside log and swallow.
    private static func runAttachmentGC() async {
        do {
            let blobs = try await PersistenceController.shared.aiConversationRepository.fetchAllFilesDataBlobs()
            let referenced = blobs.flatMap { blob -> [PersistedFile] in
                (try? JSONDecoder().decode([PersistedFile].self, from: blob)) ?? []
            }
            let referencedIDs = Set(referenced.compactMap { record -> String? in
                guard record.kind == .local else { return nil }
                return record.fileID
            })
            await PersistenceController.shared.aiChatAttachmentRepository.garbageCollect(
                referencedFileIDs: referencedIDs
            )
        } catch {
            // Swallowed: GC is best-effort and a transient fetch failure
            // shouldn't be surfaced to the user.
        }
    }
    // Can not run agent in a sandboxed app.
    // let service = SMAppService.agent(plistName: "com.chocoford.excalidraw.ExcalidrawServer.agent.plist")
    
    @State private var appPrefernece = AppPreference()
    @State private var store = Store.shared
#if os(macOS) && !APP_STORE
    @State private var updateChecker = UpdateChecker()
#endif
    @StateObject private var llmState: LLMStateObject
    @Bindable private var inferenceBilling = AIInferenceBillingState.shared
    private var defaultAISession: AIChatInferenceSessions.Session { AIChatInferenceSessions.shared.session(for: nil) }
    @State private var aiChatState = AIChatState()
    @State private var lockedContentState = LockedContentStateStore()

    @State private var isArchiveFilesExporterPresented = false
    @State private var didScheduleAIConversationCacheWarmup = false


    let server = ExcalidrawServer()
    let logger = Logging.Logger(label: "ExcalidrawApp")
    
    var body: some Scene {
        WindowGroup {
            RootView()
                .preferredColorScheme(appPrefernece.appearance.colorScheme)
                .archiveFilesExporter(
                    isPresented: $isArchiveFilesExporterPresented,
                    context: PersistenceController.shared.container.viewContext,
                ) { _ in }
                .environment(\.managedObjectContext, PersistenceController.shared.container.viewContext)
                .environment(appPrefernece)
                .environment(store)
                .environment(aiChatState)
                .environment(lockedContentState)
                .environment(\.filePreviewLockStateStore, lockedContentState)
                .llmProvider(state: defaultAISession.state, client: defaultAISession.client)
                .lockedContentAutoRelock(lockedContentState: lockedContentState)
                .onAppear {
#if os(macOS)
                    // Initialize after the SwiftUI scene to avoid shortcut event
                    // monitoring affecting the initial accent color environment.
                    _ = ScreenAnnotationController.shared
#endif
#if os(macOS) && !APP_STORE
                    updateChecker.assignUpdater(updater: updaterController.updater)
#endif
                    scheduleAIConversationCacheWarmupIfNeeded()
                }
        }
        // prevent window being open by urls.
        .handlesExternalEvents(matching: ["*"])
#if os(iOS)
        .onChange(of: scenePhase, initial: true) { _, phase in
            IOSBackupCoordinator.shared.scenePhaseChanged(phase)
        }
#endif
#if os(macOS) && !APP_STORE
        .commands {
            CommandGroup(after: .appInfo) {
                CheckForUpdatesView(checkForUpdatesViewModel: updateChecker)
            }
        }
#endif
#if os(macOS)
        .defaultSizeIfAvailable(CGSize(width: 1200, height: 700))
        .commands {
            CommandGroup(replacing: .newItem) {
                Button {
                    NotificationCenter.default.post(
                        name: .shouldHandleNewDraw,
                        object: nil
                    )
                } label: {
                    Text(.localizable(.generalButtonCreateNewFile))
                }
                .keyboardShortcut("N", modifiers: .command)
                .disabled(!drawingCommandsEnabled)
                
                Button {
                    NotificationCenter.default.post(
                        name: .shouldHandleNewDrawFromClipboard,
                        object: nil
                    )
                } label: {
                    Text(.localizable(.whatsNewNewDrawFromClipboardTitle))
                }
                .keyboardShortcut("N", modifiers: [.command, .option, .shift])
                .disabled(!drawingCommandsEnabled)
                
//                Divider()
                
//                Button("New Window") {
//                    // openWindow(id: "Some ID")
//                }
//                .keyboardShortcut("N", modifiers: [.command, .shift])
            }
            
            CommandGroup(after: .printItem) {
                Button {
                    NotificationCenter.default.post(name: .togglePrintModalSheet, object: nil)
                } label: {
                    Text(.localizable(.menubarButtonPrint))
                }
                .keyboardShortcut("p", modifiers: .command)
            }
            
            CommandGroup(after: .importExport) {
                Button {
                    let panel = ExcalidrawOpenPanel.importPanel
                    if !showsMyFiles {
                        panel.canChooseDirectories = false
                    }
                    if panel.runModal() == .OK {
                        NotificationCenter.default.post(name: .shouldHandleImport, object: panel.urls)
                    }
                } label: {
                    Label(.localizable(.menubarButtonImport), systemSymbol: .squareAndArrowDown)
                }
                .disabled(!drawingCommandsEnabled)
                Button {
                    // MUST USE THIS INSTEAD OF VIEWCONTEXT
//                    Task {
//                        try? await archiveAllFiles(context: PersistenceController.shared.container.viewContext)
//                    }
                    isArchiveFilesExporterPresented.toggle()
                } label: {
                    Label(.localizable(.menubarButtonExportAll), systemSymbol: .squareAndArrowUp)
                }
                
                
            }
            
            // MARK: View
            CommandGroup(before: .sidebar) {
                Button {
                    NotificationCenter.default.post(name: .toggleSidebar, object: nil)
                } label: {
                    Text(.localizable(.menubarToggleSidebar))
                }
                .keyboardShortcut("0", modifiers: [.command])
                
                Button {
                    NotificationCenter.default.post(name: .toggleInspector, object: nil)
                } label: {
                    Text(.localizable(.menubarToggleLibrary))
                }
                .keyboardShortcut("0", modifiers: [.command, .option])
                
                Button {
                    NotificationCenter.default.post(name: .toggleShare, object: nil)
                } label: {
                    Text(.localizable(.menubarToggleShare))
                }
                .keyboardShortcut("S", modifiers: [.command, .shift])

                Button {
                    ViewerMirrorController.shared.prepareForOpeningViewer()
                    openWindow(id: ViewerMirrorController.windowID)
                } label: {
                    Text(.localizable(.menubarOpenViewerWindow))
                }
                .keyboardShortcut("V", modifiers: [.command, .shift])
            }

            CommandGroup(after: .help) {
                Button {
                    NotificationCenter.default.post(name: .toggleWhatsNewSheet, object: nil)
                } label: {
                    Text(.localizable(.whatsNewTitle))
                }
            }

            CommandMenu("Tools") {
                Button {
                    ScreenAnnotationController.shared.toggle()
                } label: {
                    Text(.localizable(.screenAnnotationTitle))
                }
                .globalKeyboardShortcut(.toggleScreenAnnotation)
            }
        }
#endif
        
#if os(macOS)
        // documentGroup()

        // Read-only mirror of the editor canvas for a second display.
        Window(Text(.localizable(.viewerWindowTitle)), id: ViewerMirrorController.windowID) {
            ViewerWindowView()
                .preferredColorScheme(appPrefernece.appearance.colorScheme)
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 960, height: 600)

        Settings {
            SettingsView()
                .modifier(PaywallModifier())
                .swiftyAlert(logs: true)
                .containerSizeClassInjection()
                .preferredColorScheme(appPrefernece.appearance.colorScheme)
                .environment(\.managedObjectContext, PersistenceController.shared.container.viewContext)
                .environment(appPrefernece)
                .environment(store)
                .environment(lockedContentState)
                .environment(\.filePreviewLockStateStore, lockedContentState)
                .llmProvider(state: defaultAISession.state, client: defaultAISession.client)
#if !APP_STORE
                .environment(updateChecker)
#endif
        }
#endif
    }

    @MainActor
    private func scheduleAIConversationCacheWarmupIfNeeded() {
        guard !didScheduleAIConversationCacheWarmup else { return }
        didScheduleAIConversationCacheWarmup = true

        Task { @MainActor in
            try? await Task.sleep(for: .seconds(3))
            guard AIChatAvailability.canUseAI else { return }
            guard case .loaded = llmState.conversations else {
                await llmState.refreshConversations()
                return
            }
        }
    }
}

fileprivate extension Scene {
    func defaultSizeIfAvailable(_ size: CGSize) -> some Scene {
        if #available(macOS 13.0, iOS 17.0, *) {
            return self.defaultSize(size)
        }
        else {
            return self
        }
    }
}
