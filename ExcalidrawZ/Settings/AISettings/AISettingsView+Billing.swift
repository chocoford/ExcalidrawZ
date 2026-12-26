import SwiftUI
import LLMKit
import LLMCore
import ChocofordUI

extension AISettingsView {
    enum ServiceConsent: Hashable, Identifiable {
        case inference(AIInferenceBillingMode)
        case mcp(includesOptimizedAccess: Bool)

        var id: Self { self }
    }

    enum AIServiceMode: CaseIterable, Hashable, Identifiable {
        case off
        case excalidrawZ
        case byok
        case mcp

        var id: Self { self }

        var title: LocalizedStringKey {
            switch self {
                case .off: .localizable(.aiServiceNone)
                case .excalidrawZ: .localizable(.aiServiceExcalidrawZ)
                case .byok: .localizable(.aiServiceBYOK)
                case .mcp: .localizable(.settingsAIMCPTitle)
            }
        }

        var billingMode: AIInferenceBillingMode? {
            switch self {
                case .off, .mcp: nil
                case .excalidrawZ: .platform
                case .byok: .byok
            }
        }
    }

    private var activeInferenceMode: AIServiceMode {
        guard prefs.isAIEnabled, !inferenceBilling.requiresBillingSelection else { return .off }
        if inferenceBilling.usesBYOK { return .byok }
        return AIChatAvailability.supportsManagedInference ? .excalidrawZ : .off
    }

    private var selectedService: AIServiceMode {
        mcpServerController.isEnabled ? .mcp : activeInferenceMode
    }

    var displayedServiceSettings: AIServiceMode {
        showsMCPSettings ? .mcp : selectedService
    }

    var aiServiceModePicker: some View {
        Picker(.localizable(.aiServiceTitle), selection: Binding(
            get: { selectedService },
            set: { selectAIServiceMode($0) }
        )) {
            Text(AIServiceMode.off.title)
                .tag(AIServiceMode.off)

            Divider()

            ForEach(AIServiceMode.allCases.filter { $0 != .off }) { service in
                if service != .excalidrawZ || AIChatAvailability.supportsManagedInference {
                    Text(service.title)
                        .tag(service)
                        .disabled(service.billingMode != nil && inferenceBilling.isBusy && activeInferenceMode != service)
                }
            }
        }
        .pickerStyle(.menu)
    }

    @ViewBuilder
    var aiServiceSettingsFooter: some View {
        if inferenceBilling.requiresBillingSelection {
            Text(.localizable(.aiBYOKBillingSelectionRequired))
                .foregroundStyle(.red)
        }
        if inferenceBilling.isBusy {
            Text(.localizable(.aiBYOKSettingsBusy))
        }
        if let byokStatusMessage, !prefs.isAIEnabled || !inferenceBilling.usesBYOK {
            Text(byokStatusMessage)
                .foregroundStyle(byokStatusIsError ? Color.red : Color.secondary)
        }
    }

    @MainActor
    func selectAIServiceMode(_ mode: AIServiceMode) {
        switch mode {
            case .mcp:
                requestMCPServer()
            case .off:
                showsMCPSettings = false
                byokStatusMessage = nil
                prefs.isAIEnabled = false
                mcpServerController.setEnabled(false)
            case .excalidrawZ, .byok:
                guard let billingMode = mode.billingMode else { return }
                guard aiServiceConsent.hasAccepted(billingMode) else {
                    pendingAIServiceConsent = .inference(billingMode)
                    return
                }
                applyAIServiceMode(billingMode)
        }
    }

    @MainActor
    func applyAIServiceMode(_ mode: AIInferenceBillingMode) {
        guard aiServiceConsent.hasAccepted(mode) else { return }
        showsMCPSettings = false
        updateInferenceBilling {
            // Set credentials before enabling account refresh or any model request.
            try inferenceBilling.setMode(mode)
            mcpServerController.setEnabled(false)
            if !prefs.isAIEnabled {
                prefs.isAIEnabled = true
            }
            selectedTab = .settings
        }
    }

    @MainActor
    private func requestMCPServer() {
        guard ExcalidrawZMCPServerController.isAvailable else {
            showsMCPSettings = true
            return
        }
        guard !mcpServerController.isEnabled else { return }

        let includesOptimizedAccess = mcpServerController.serviceMode == .optimized
        let consentVersion = MCPConsent.version
        if mcpServerConsentVersion != consentVersion ||
            (includesOptimizedAccess && mcpOptimizedConsentVersion != consentVersion) {
            pendingAIServiceConsent = .mcp(includesOptimizedAccess: includesOptimizedAccess)
            return
        }

        enableMCPServer()
    }

    @MainActor
    func enableMCPServer() {
        showsMCPSettings = false
        prefs.isAIEnabled = false
        mcpServerController.setEnabled(true)
        selectedTab = .settings
    }

    @ViewBuilder
    var byokConnectionsRow: some View {
        VStack(alignment: .leading, spacing: 12) {
            byokConnectionsHeaderRow

            ForEach(inferenceBilling.profiles) { profile in
                byokConnectionRow(profile)
            }
            if inferenceBilling.profiles.isEmpty {
                Text(.localizable(.aiBYOKSelectConnection))
                    .foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var byokConnectionsHeaderRow: some View {
        HStack {
            Text(.localizable(.aiBYOKConnectionsTitle))
            Spacer(minLength: 8)
            Button {
                byokConnectionSheet = .add
            } label: {
                Label(.localizable(.aiBYOKAddConnection), systemImage: "plus")
                    .labelStyle(.iconOnly)
            }
            .buttonStyle(.borderless)
            .disabled(inferenceBilling.isBusy)
        }
        .frame(maxWidth: .infinity)
    }

    private func byokConnectionRow(_ profile: AIInferenceConnectionProfile) -> some View {
        let isSelected = inferenceBilling.selectedProfileID == profile.id

        return HStack(spacing: 12) {
            Button {
                updateInferenceBilling { try inferenceBilling.selectConnection(profile.id) }
            } label: {
                HStack(spacing: 12) {
                    Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                        .foregroundStyle(isSelected ? Color.accentColor : Color.secondary)
                    VStack(alignment: .leading, spacing: 3) {
                        Text(profile.displayName)
                        Text(profile.configuration?.baseURL.host ?? profile.provider.title)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityAddTraits(isSelected ? [.isSelected] : [])

            Button {
                byokConnectionSheet = .edit(profile.id)
            } label: {
                Label(.localizable(.aiBYOKEditConnection), systemImage: "info.circle")
                    .labelStyle(.iconOnly)
            }
            .buttonStyle(.borderless)
        }
        .disabled(inferenceBilling.isBusy)
    }

    var byokConnectionsFooter: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(.localizable(.aiBYOKConnectionsHelp))
            if let configuration = inferenceBilling.configuration, configuration.modelDiscovery == nil {
                Text(.localizable(.aiBYOKModelListDisabled))
            }
            if inferenceBilling.configurationLoadFailed {
                Text(.localizable(.aiBYOKInvalidConfiguration)).foregroundStyle(.red)
            }
            if let byokStatusMessage {
                Text(byokStatusMessage)
                    .foregroundStyle(byokStatusIsError ? Color.red : Color.secondary)
            }
        }
    }

    func updateInferenceBilling(_ update: () throws -> Void) {
        do {
            try update()
            byokStatusMessage = nil
            byokStatusIsError = false
        } catch {
            byokStatusMessage = (AIInferenceErrorMessage.localizedError(for: error) ?? error).localizedDescription
            byokStatusIsError = true
        }
    }
}
