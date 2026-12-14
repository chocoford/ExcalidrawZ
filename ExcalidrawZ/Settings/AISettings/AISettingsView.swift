//
//  AISettingsView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/20/25.
//

import SwiftUI
import ChocofordUI
import LLMKit
import LLMCore

struct AISettingsView: View {
    @Environment(\.containerHorizontalSizeClass) var containerHorizontalSizeClass
    @EnvironmentObject var llmState: LLMStateObject
    @Environment(Store.self) var store
    @Bindable var prefs = AIChatPreferences.shared
    @Bindable var inferenceBilling = AIInferenceBillingState.shared
    @Bindable var aiServiceConsent = AIServiceConsentState.shared
    @Bindable var router = SettingsRouter.shared
    @Bindable var mcpServerController = ExcalidrawZMCPServerController.shared
    var onUpgrade: (@MainActor (Store.ReachPaywallReason) -> Void)?
    
    @State var selectedTab: SettingsTab = .usage
    @State var activityGrouping: ActivityGrouping = .recent
    @State var transactions: [CreditsTransaction] = []
    @State var totalTransactionCount: Int = 0
    @State var loadedPage: Int = 0
    @State var isLoadingTransactions: Bool = false
    @State var transactionLoadError: Error?
    @State var allTransactions: [CreditsTransaction] = []
    @State var allTransactionCount: Int = 0
    @State var isLoadingAllTransactions: Bool = false
    @State var allTransactionLoadError: Error?
    @State var aiUserInfo: AuthUserInfo?
    @State var isLoadingAIUserInfo: Bool = false
    @State var aiUserInfoLoadError: String?
    @State var didCopyAIAccountID: Bool = false
    @State var isPresentingMCPConnectionGuide: Bool = false
    @State var isPresentingMCPServiceModeHelp: Bool = false
    @State var isPresentingMCPBasicReadMeEditor: Bool = false
    @State var selectedMCPConnectionGuideTab: MCPConnectionGuideTab = .claude
    @State var mcpServiceModePickerID = UUID()
    @State var pendingAIServiceMode: AIServiceMode?
    @State var preferredSettingsSection: SettingsSection = .general
    @State var byokStatusMessage: String?
    @State var byokStatusIsError = false
    @State var byokConnectionSheet: AIInferenceConnectionSheet?
    @State var byokIntegrationHelpMode: AIInferenceIntegrationMode?
    @State var byokIntegrationPickerID = UUID()

    @Bindable var schemeCatalog = AIChatSchemeCatalog.shared
    @Bindable var routing = AIChatRoutingState.shared

    let pageSize: Int = 20
    let aggregatePageSize: Int = 100
    let agentID = "excalidraw-canvas"
    
    var usesCompactSettingsLayout: Bool {
#if os(iOS)
        containerHorizontalSizeClass == .compact
#else
        false
#endif
    }

    var usesToolbarSettingsTabs: Bool {
#if os(iOS)
        !usesCompactSettingsLayout
#else
        false
#endif
    }

    var canRunMCPServer: Bool {
        ExcalidrawZMCPServerController.isAvailable
    }

    @MainActor
    func presentPaywall(reason: Store.ReachPaywallReason) {
        if let onUpgrade {
            onUpgrade(reason)
        } else {
            store.togglePaywall(reason: reason)
        }
    }
    
    var body: some View {
        SwiftUI.Group {
            if #available(macOS 14.0, iOS 17.0, *) {
                Form {
                    selectedTabContent
                }
                .formStyle(.grouped)
                .task { await loadAISettingsDataIfEnabled() }
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 16) {
                        selectedTabContent
                    }
                    .padding()
                }
                .task { await loadAISettingsDataIfEnabled() }
            }
        }
#if os(iOS)
        .toolbar {
            if prefs.isAIEnabled {
                if usesCompactSettingsLayout {
                    ToolbarItemGroup(placement: .bottomBar) {
                        bottomTabBar
                    }
                } else {
                    ToolbarItemGroup(placement: .automatic) {
                        toolbarTabBar
                    }
                }
            }
        }
#endif
        .sheet(item: $pendingAIServiceMode) { mode in
            AIEnableConsentSheet(mode: mode.billingMode ?? .platform) {
                guard let billingMode = mode.billingMode else { return }
                aiServiceConsent.accept(billingMode)
                applyAIServiceMode(mode)
            }
        }
        // Present from the settings root, not from a row inside the lazy Form:
        // a rebuilt row recreates the sheet and resets the editor's @State draft.
        .sheet(item: $byokConnectionSheet) { sheet in
            let editor = AIInferenceConnectionEditor(billing: inferenceBilling, profileID: sheet.profileID)
#if os(iOS)
            if #available(iOS 18.0, *), UIDevice.current.userInterfaceIdiom == .pad {
                editor.presentationSizing(
                    .form
                        .fitted(horizontal: false, vertical: true)
                        .sticky(horizontal: false, vertical: false)
                )
            } else {
                editor
            }
#else
            editor
#endif
        }
        .sheet(isPresented: $isPresentingMCPConnectionGuide) {
            mcpConnectionGuideSheet
        }
        .sheet(isPresented: $isPresentingMCPServiceModeHelp) {
            mcpServiceModeHelpSheet
        }
        .sheet(isPresented: $isPresentingMCPBasicReadMeEditor) {
            mcpBasicReadMeEditorSheet
        }
        .watch(value: router.pendingAISettingsRoute) {
            consumePendingAISettingsRoute()
        }
        .watch(value: prefs.isAIEnabled) { _, isEnabled in
            guard isEnabled else { return }
            Task {
                await loadAISettingsDataIfEnabled()
            }
        }
        .watch(value: inferenceBilling.mode) {
            Task { await loadAISettingsDataIfEnabled() }
        }
        .watch(value: inferenceBilling.integrationMode) {
            Task { await loadAISettingsDataIfEnabled() }
        }
        .task {
            consumePendingAISettingsRoute()
        }
    }
    
    @MainActor
    private func consumePendingAISettingsRoute() {
        guard let route = router.pendingAISettingsRoute else { return }
        switch route {
            case .usage:
                selectedTab = .usage
            case .settings:
                preferredSettingsSection = .general
                selectedTab = .settings
            case .mcp:
                preferredSettingsSection = .mcp
                selectedTab = .settings
        }
        router.pendingAISettingsRoute = nil
    }
    
    @MainActor
    private func loadAISettingsDataIfEnabled() async {
        guard AIChatAvailability.canUseAI, !AIChatAvailability.usesDirectInference else { return }
        await LLMServiceActivationCoordinator.shared.restoreIfAIEnabled(reason: .aiSettingsAppear)
        await loadAvailableModelsIfNeeded()
        await loadInitialTransactions()
        await loadAllTransactionsIfNeeded()
        await LLMCreditsRefreshCoordinator.shared.refreshCredits(reason: .aiSettingsAppear)
        await loadAIAccountInfoIfNeeded()
    }
    
}
