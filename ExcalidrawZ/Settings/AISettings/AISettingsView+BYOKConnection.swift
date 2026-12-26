import SwiftUI
import LLMCore
import LLMKit
import ChocofordUI

enum AIInferenceConnectionSheet: Identifiable {
    case add
    case edit(String)

    var id: String {
        switch self {
            case .add: "add"
            case .edit(let id): id
        }
    }

    var profileID: String? {
        if case .edit(let id) = self { id } else { nil }
    }
}

@MainActor
struct AIInferenceConnectionEditor: View {
    @Environment(\.dismiss) private var dismiss
    @Bindable var billing: AIInferenceBillingState
    let profileID: String?

    @State private var provider: AIInferenceConnection = .openAI
    @State private var name = ""
    @State private var baseURL = ""
    @State private var key = ""
    @State private var keyEndpoint = ""
    @State private var discoveryEnabled = true
    @State private var discoveryPath = ""
    @State private var searchAdapterID = ""
    @State private var showsAdvanced = false
    @State private var statusMessage: String?
    @State private var modelListTimedOut = false
    @State private var isSaving = false
    @State private var saveTask: Task<Void, Never>?
    @State private var isConfirmingRemoval = false
    @State private var didLoad = false
#if os(iOS)
    @State private var formHeight: CGFloat?
#endif

    private var isNewConnection: Bool { profileID == nil }
    private var profile: AIInferenceConnectionProfile? {
        billing.profiles.first { $0.id == profileID }
    }
    private var preset: LLMBYOKConfiguration? { provider.presetConfiguration }
    private var showsCustomURL: Bool {
        guard let preset else { return true }
        // Keep existing endpoint overrides visible when editing older connections.
        guard let savedURL = profile?.configuration?.baseURL else { return false }
        return savedURL != preset.baseURL
    }
    private var effectiveURL: String {
        let address = baseURL.trimmingCharacters(in: .whitespacesAndNewlines)
        return address.isEmpty ? preset?.baseURL.absoluteString ?? "" : address
    }
    private var hasModelDiscovery: Bool {
        provider == .custom ? discoveryEnabled : (profile?.configuration ?? preset)?.modelDiscovery != nil
    }
    private var connectionIntegrationMode: AIInferenceIntegrationMode {
        URL(string: effectiveURL).map { billing.integrationMode(for: $0) } ?? billing.integrationMode
    }

    var body: some View {
        VStack(spacing: 12) {
            editorForm
            actionBar
        }
        .padding(20)
        .textFieldStyle(.plain)
        .confirmationDialog(String(localizable: .aiBYOKRemoveConnection), isPresented: $isConfirmingRemoval) {
            Button(.localizable(.aiBYOKRemoveConnection), role: .destructive) {
                guard let profileID else { return }
                do {
                    try billing.removeConnection(profileID)
                    dismiss()
                } catch { showError(error) }
            }
        }
#if os(macOS)
        .frame(width: 520)
        .fixedSize(horizontal: false, vertical: true)
#endif
        .interactiveDismissDisabled(isSaving)
        .onAppear(perform: load)
        .onDisappear {
            saveTask?.cancel()
            key = ""
        }
    }

    @ViewBuilder
    private var editorForm: some View {
#if os(iOS)
        if UIDevice.current.userInterfaceIdiom == .pad {
            ScrollView {
                formContent
                    .onGeometryChange(for: CGFloat.self) { proxy in
                        proxy.size.height
                    } action: { height in
                        formHeight = height
                    }
            }
            .scrollBounceBehavior(.basedOnSize)
            .scrollDismissesKeyboard(.never)
            // Give the fitted sheet a natural height while letting the keyboard reduce the viewport.
            .frame(idealHeight: formHeight, maxHeight: formHeight)
        } else {
            ScrollView {
                formContent
            }
            .scrollBounceBehavior(.basedOnSize)
        }
#else
        formContent
#endif
    }

    private var formContent: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(.localizable(isNewConnection ? .aiBYOKAddConnection : .aiBYOKEditConnection))
                .font(.headline)

            connectionFields

            if showsCustomURL {
                Text(.localizable(.aiBYOKCustomEndpointHelp))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            if provider == .custom || showsCustomURL {
                DisclosureGroup(isExpanded: $showsAdvanced) {
                    VStack(alignment: .leading, spacing: 12) {
                        if provider == .custom { modelDiscoveryFields }
                        webSearchCompatibilityFields
                    }
                    .padding(.top, 8)
                } label: {
                    Text(.localizable(.aiBYOKAdvancedOptions))
                }
            }

            if !hasModelDiscovery {
                Text(.localizable(.aiBYOKManualConnectionHelp))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Text(.localizable(connectionIntegrationMode == .basic ? .aiBYOKBasicDescription : .aiBYOKSettingsFooter))
                .font(.footnote)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            if let statusMessage {
                Text(statusMessage)
                    .font(.footnote)
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
                if modelListTimedOut {
                    Button(.localizable(.aiBYOKSaveWithoutModelListCheck)) {
                        saveConnection(skipModelListCheck: true)
                    }
                    .buttonStyle(.borderless)
                }
            }
        }
        .disabled(billing.isBusy || isSaving)
    }

    private var connectionFields: some View {
        VStack(spacing: 0) {
            if isNewConnection {
                fieldRow(.aiBYOKProvider) {
                    Picker(.localizable(.aiBYOKProvider), selection: Binding(
                        get: { provider }, set: { selectProvider($0) }
                    )) {
                        ForEach(AIInferenceConnection.allCases) { provider in
                            Text(provider.title).tag(provider)
                        }
                    }
                    .pickerStyle(.menu)
                    .buttonStyle(.borderless)
                    .fixedSize()
                }
                rowDivider
            }
            fieldRow(.aiBYOKConnectionName) {
                TextField(.localizable(.aiBYOKConnectionName), text: $name, prompt: Text(provider.title))
            }
            if showsCustomURL {
                rowDivider
                fieldRow(.aiBYOKBaseURL) {
                    TextField(.localizable(.aiBYOKBaseURL), text: Binding(
                        get: { baseURL }, set: { updateBaseURL($0) }
                    ), prompt: Text(preset?.baseURL.absoluteString ?? "https://api.example.com/v1/"))
#if os(iOS)
                        .keyboardType(.URL)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
#endif
                }
            }
            rowDivider
            fieldRow(.aiBYOKKeyPlaceholder) {
                SecureField(.localizable(.aiBYOKKeyPlaceholder), text: Binding(
                    get: { key }, set: {
                        key = $0
                        keyEndpoint = effectiveURL
                        statusMessage = nil
                    }
                ), prompt: Text(.localizable(.aiBYOKRequiredKey)))
#if os(iOS)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
#endif
            }
        }
        .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 12))
    }

    private var modelDiscoveryFields: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(.localizable(.aiBYOKModelDiscovery))
                .font(.subheadline)
                .foregroundStyle(.secondary)
            VStack(spacing: 0) {
                fieldRow(.aiBYOKModelDiscoveryEnabled) {
                    Toggle(.localizable(.aiBYOKModelDiscoveryEnabled), isOn: Binding(
                        get: { discoveryEnabled }, set: {
                            discoveryEnabled = $0
                            statusMessage = nil
                        }
                    ))
                        .toggleStyle(.switch)
                        .fixedSize()
                }
                if discoveryEnabled { rowDivider }
                if discoveryEnabled {
                    fieldRow(.aiBYOKModelDiscoveryPath) {
                        TextField(.localizable(.aiBYOKModelDiscoveryPath), text: Binding(
                            get: { discoveryPath }, set: {
                                discoveryPath = $0
                                statusMessage = nil
                            }
                        ), prompt: Text("models"))
#if os(iOS)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
#endif
                    }
                }
            }
            .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 12))
        }
    }

    private var webSearchCompatibilityFields: some View {
        VStack(alignment: .leading, spacing: 8) {
            fieldRow(Text(.localizable(.aIWebSearchCompatibility))) {
                Picker(.localizable(.aIWebSearchCompatibility), selection: $searchAdapterID) {
                    Text(.localizable(.aIWebSearchNoAdapter)).tag("")
                    Text("OpenRouter").tag(LLMBYOKWebSearch.Adapter.openRouter.rawValue)
                    Text("OpenAI").tag(LLMBYOKWebSearch.Adapter.openAI.rawValue)
                    Text("DashScope").tag(LLMBYOKWebSearch.Adapter.dashScope.rawValue)
                    Text("Groq").tag(LLMBYOKWebSearch.Adapter.groq.rawValue)
                }
                .pickerStyle(.menu)
                .buttonStyle(.borderless)
                .fixedSize()
            }
            .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 12))
            Text(.localizable(.aIWebSearchCustomDescription))
                .font(.footnote).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }

    private func fieldRow<Content: View>(
        _ title: String.Localizable,
        @ViewBuilder content: () -> Content
    ) -> some View {
        fieldRow(Text(.localizable(title)), content: content)
    }

    private func fieldRow<Content: View>(
        _ title: Text,
        @ViewBuilder content: () -> Content
    ) -> some View {
        HStack(alignment: .center, spacing: 16) {
            title
                .layoutPriority(1)
            content()
                .labelsHidden()
                .multilineTextAlignment(.trailing)
                .frame(maxWidth: .infinity, alignment: .trailing)
        }
        .frame(minHeight: 36)
        .padding(.horizontal, 12)
        .padding(.vertical, 2)
    }

    private var rowDivider: some View {
        Divider().padding(.horizontal, 12)
    }

    @ViewBuilder
    private var actionBar: some View {
        if #available(macOS 26.0, iOS 26.0, *) {
            GlassEffectContainer(spacing: 8) {
                actionBarContent
            }
        } else {
            actionBarContent
        }
    }

    private var actionBarContent: some View {
        HStack(spacing: 8) {
            if !isNewConnection {
                Button(.localizable(.aiBYOKRemoveConnection), role: .destructive) {
                    isConfirmingRemoval = true
                }
                .modernButtonStyle(style: .glass, size: .regular, shape: .modern)
                .tint(.red)
                .disabled(billing.isBusy || isSaving)
            }
            Spacer(minLength: 12)
            if isSaving { ProgressView().controlSize(.small) }
            Button(.localizable(.generalButtonCancel)) {
                if isSaving {
                    saveTask?.cancel()
                } else {
                    dismiss()
                }
            }
            .keyboardShortcut(.cancelAction)
            .modernButtonStyle(style: .glass, size: .regular, shape: .modern)
            Button(.localizable(.generalButtonSave)) { saveConnection() }
                .modernButtonStyle(style: .glassProminent, size: .regular, shape: .modern)
                .keyboardShortcut(.defaultAction)
                .disabled(billing.isBusy || isSaving)
        }
    }

    private func selectProvider(_ provider: AIInferenceConnection) {
        self.provider = provider
        baseURL = ""
        key = ""
        keyEndpoint = effectiveURL
        discoveryEnabled = true
        discoveryPath = ""
        searchAdapterID = ""
        statusMessage = nil
    }

    private func updateBaseURL(_ value: String) {
        baseURL = value
        if effectiveURL != keyEndpoint {
            key = ""
            keyEndpoint = effectiveURL
        }
        statusMessage = nil
    }

    private func load() {
        guard !didLoad else { return }
        didLoad = true
        guard let profile else {
            keyEndpoint = effectiveURL
            return
        }
        provider = profile.provider
        name = profile.name
        let configuration = profile.configuration
        baseURL = configuration?.baseURL == preset?.baseURL ? "" : configuration?.baseURL.absoluteString ?? ""
        keyEndpoint = effectiveURL
        discoveryEnabled = configuration.map { $0.modelDiscovery != nil } ?? true
        discoveryPath = configuration?.modelDiscovery?.path == "models" ? "" : configuration?.modelDiscovery?.path ?? ""
        searchAdapterID = configuration?.webSearch?.adapter.rawValue ?? ""
        do { key = try billing.keyForEditing(profileID: profileID) }
        catch { showError(error) }
    }

    private func makeConfiguration() throws -> LLMBYOKConfiguration {
        guard let url = URL(string: effectiveURL) else {
            throw LLMBYOKConfigurationValidationError.invalidEndpoint
        }
        var configuration = profile?.configuration ?? preset ?? LLMBYOKConfiguration(baseURL: url)
        configuration.baseURL = url
        configuration.defaultModel = nil
        configuration.options.auxiliaryModel = nil
        if provider == .custom {
            let path = discoveryPath.trimmingCharacters(in: .whitespacesAndNewlines)
            configuration.modelDiscovery = discoveryEnabled ? .init(path: path.isEmpty ? "models" : path) : nil
        }
        if provider == .custom || showsCustomURL {
            if let adapter = LLMBYOKWebSearch.Adapter(rawValue: searchAdapterID) {
                configuration.webSearch = .init(adapter: adapter,
                    isEnabled: profile?.configuration?.baseURL == url
                        && configuration.webSearch?.adapter == adapter && configuration.webSearch?.isEnabled == true)
            } else { configuration.webSearch = nil }
        }
        configuration = provider.configurationWithWebSearchSupport(configuration)
        try billing.validateConfiguration(configuration, for: billing.integrationMode(for: url))
        return configuration
    }

    private func saveConnection(skipModelListCheck: Bool = false) {
        guard !billing.isBusy, !isSaving else { return }
        statusMessage = nil
        modelListTimedOut = false
        do {
            let revision = billing.modelCatalogRevision
            let configuration = try makeConfiguration()
            let integrationMode = billing.integrationMode(for: configuration.baseURL)
            guard !key.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                statusMessage = String(localizable: .aiBYOKConnectionKeyRequired)
                return
            }
            let key = try AIInferenceBillingState.validatedKey(key)
            let connectionProvider = LLMBYOKProvider(configuration: configuration, apiKeyProvider: { key })
            let provider = provider
            let name = name
            isSaving = true
            saveTask = Task { @MainActor in
                defer { isSaving = false; saveTask = nil }
                do {
                    var configuration = configuration
                    if !skipModelListCheck, configuration.modelDiscovery != nil {
                        do {
                            _ = try await AIInferenceModelCatalog.withModelListDeadline {
                                try await AIInferenceModelCatalog.fetchModels(connectionProvider, integrationMode)
                            }
                        } catch {
                            try Task.checkCancellation()
                            guard let manualConfiguration = Self.manualModelConfiguration(
                                after: error, configuration: configuration, provider: provider
                            ) else {
                                showError(error, duringModelDiscovery: true)
                                return
                            }
                            configuration = manualConfiguration
                        }
                    }
                    try Task.checkCancellation()
                    try billing.validateSelection(expectedRevision: revision)
                    if let profileID {
                        try billing.updateConnection(profileID, name: name, configuration: configuration, apiKey: key)
                    } else {
                        try billing.addConnection(provider, name: name, configuration: configuration, apiKey: key)
                    }
                    dismiss()
                } catch {
                    guard !Task.isCancelled else { return }
                    showError(error)
                }
            }
        } catch { showError(error) }
    }

    static func manualModelConfiguration(
        after error: any Error, configuration: LLMBYOKConfiguration, provider: AIInferenceConnection
    ) -> LLMBYOKConfiguration? {
        guard provider == .custom,
              configuration.modelDiscovery == LLMBYOKConfiguration.ModelDiscovery() else { return nil }
        switch error {
            case LLMBYOKConfigurationError.modelDiscoveryUnsupported,
                 LLMError.server(statusCode: 501, message: "This BYOK connection does not support model discovery. You can still enter a model ID manually."):
                var configuration = configuration
                configuration.modelDiscovery = nil
                return configuration
            default:
                return nil
        }
    }

    private func showError(_ error: Error, duringModelDiscovery: Bool = false) {
        modelListTimedOut = duringModelDiscovery && error is AIInferenceModelListError
        let detail: String
        if case LLMBYOKConfigurationValidationError.invalidEndpoint = error, !duringModelDiscovery {
            detail = String(localizable: .aiBYOKConnectionInvalidBaseURL)
        } else {
            detail = (AIInferenceErrorMessage.localizedError(for: error) ?? error).localizedDescription
        }
        if duringModelDiscovery {
            let prefix = String(localizable: .aiBYOKConnectionModelListCheckFailed)
            let recovery = provider == .custom && !modelListTimedOut ? String(localizable: .aiBYOKConnectionModelListFallback) : nil
            statusMessage = [prefix, detail, recovery].compactMap { $0 }.joined(separator: " ")
        } else {
            statusMessage = detail
        }
    }
}
