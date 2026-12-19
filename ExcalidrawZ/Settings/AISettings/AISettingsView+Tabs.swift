//
//  AISettingsView+Tabs.swift
//  ExcalidrawZ
//
//  Created by Codex on 5/13/26.
//

import SwiftUI

extension AISettingsView {
    private var visibleTabs: [SettingsTab] {
        switch displayedServiceSettings {
            case .excalidrawZ: SettingsTab.allCases
            case .off, .byok, .mcp: [.settings, .information]
        }
    }

    private var displayedTab: SettingsTab {
        visibleTabs.contains(selectedTab) ? selectedTab : .settings
    }

    @ViewBuilder
    func settingsTabHeader<Leading: View, Accessory: View>(
        @ViewBuilder leading: () -> Leading,
        @ViewBuilder accessory: () -> Accessory
    ) -> some View {
#if os(macOS)
        HStack(alignment: .top, spacing: 22) {
            leading()

            Spacer(minLength: 0)

            VStack(alignment: .trailing, spacing: 12) {
                tabPicker
                if prefs.isAIEnabled {
                    accessory()
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
#else
        if usesCompactSettingsLayout {
            VStack(alignment: .leading, spacing: 12) {
                leading()

                if prefs.isAIEnabled {
                    accessory()
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        } else {
            ViewThatFits(in: .horizontal) {
                HStack(alignment: .top, spacing: 22) {
                    leading()

                    Spacer(minLength: 0)

                    if prefs.isAIEnabled {
                        VStack(alignment: .trailing, spacing: 12) {
                            if !usesToolbarSettingsTabs {
                                tabPicker
                            }
                            accessory()
                        }
                    }
                }
                .fixedSize(horizontal: true, vertical: false)

                VStack(alignment: .leading, spacing: 12) {
                    leading()

                    if prefs.isAIEnabled {
                        ViewThatFits(in: .horizontal) {
                            HStack(alignment: .center, spacing: 12) {
                                if !usesToolbarSettingsTabs {
                                    tabPicker
                                }
                                accessory()
                            }

                            VStack(alignment: .leading, spacing: 10) {
                                if !usesToolbarSettingsTabs {
                                    tabPicker
                                }
                                accessory()
                            }
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
#endif
    }

    @ViewBuilder
    func settingsTabHeader<Leading: View>(
        @ViewBuilder leading: () -> Leading
    ) -> some View {
        settingsTabHeader(leading: leading) {
            EmptyView()
        }
    }

#if os(iOS)
    @ViewBuilder
    var bottomTabBar: some View {
        ForEach(visibleTabs) { tab in
            toolbarTabButton(tab)
        }
    }

    @ViewBuilder
    var toolbarTabBar: some View {
        ForEach(visibleTabs) { tab in
            toolbarTabButton(tab)
        }
    }

    private func toolbarTabButton(_ tab: SettingsTab) -> some View {
        Button {
            withAnimation(.easeInOut(duration: 0.18)) {
                selectedTab = tab
            }
        } label: {
            Label(tab.title, systemSymbol: tab.iconSymbol)
        }
        .labelStyle(.iconOnly)
        .foregroundStyle(displayedTab == tab ? Color.accentColor : Color.primary)
        .tint(displayedTab == tab ? Color.accentColor : Color.primary)
        .help(tab.title)
    }
#endif

    @ViewBuilder
    var tabPicker: some View {
        if !visibleTabs.isEmpty {
            if #available(macOS 26.0, iOS 26.0, *) {
                GlassEffectContainer(spacing: 8) {
                    tabButtons
                }
            } else {
                tabButtons
            }
        }
    }

    @ViewBuilder
    var tabButtons: some View {
        HStack(spacing: 2) {
            ForEach(visibleTabs) { tab in
                Button {
                    withAnimation(.easeInOut(duration: 0.18)) {
                        selectedTab = tab
                    }
                } label: {
                    ZStack {
                        Text(tab.title)
                            .font(.caption.weight(.semibold))
                    }
                    .frame(width: 72, height: 26)
                    .foregroundStyle(
                        displayedTab == tab ? Color.primary : Color.secondary
                    )
                    .background {
                        Capsule()
                            .fill(displayedTab == tab ? Color.accentColor.opacity(0.16) : Color.clear)
                    }
                    .contentShape(Capsule())
                }
                .buttonStyle(.plain)
            }
        }
        .fixedSize(horizontal: true, vertical: false)
        .padding(3)
        .background {
            Capsule()
                .fill(Color.secondary.opacity(0.08))
        }
    }

    @ViewBuilder
    var selectedTabContent: some View {
        switch displayedTab {
            case .usage:
                Section {
                    if AIChatAvailability.usesDirectInference {
                        Text(.localizable(.aIDirectNoCredits))
                    } else {
                        activityBody
                    }
                } header: {
                    VStack(spacing: 10) {
                        usageHeader
                            .textCase(nil)

                        if !AIChatAvailability.usesDirectInference {
                            activityHeader
                        }
                    }
                }
            case .settings:
                settingsSections
            case .information:
                informationSection
        }
    }

    @ViewBuilder
    var settingsSections: some View {
        Section {
            aiServiceModePicker

            switch displayedServiceSettings {
                case .excalidrawZ:
                    defaultModelPicker
                case .byok:
                    if AIChatAvailability.supportsManagedInference { byokIntegrationModeRow }
                    byokConnectionsRow
                    basicWebSearchRow
                case .off, .mcp:
                    EmptyView()
            }
        } header: {
            settingsHeader
                .textCase(nil)
        } footer: {
            if displayedServiceSettings != .mcp {
                aiServiceSettingsFooter
            }
            switch displayedServiceSettings {
                case .excalidrawZ:
                    platformModelStatusFooter
                case .byok:
                    byokConnectionsFooter
                case .off, .mcp:
                    EmptyView()
            }
        }

        switch displayedServiceSettings {
            case .excalidrawZ:
                aiAccountSettingsSection
            case .byok where inferenceBilling.integrationMode == .optimized:
                aiAccountSettingsSection
            case .mcp:
                MCPSettingsSection()
            case .off, .byok:
                EmptyView()
        }
    }

    @ViewBuilder
    var aiAccountSettingsSection: some View {
        Section {
            aiAccountRows
        } header: {
            aiAccountHeader
                .textCase(nil)
        }
    }

    @ViewBuilder
    var informationSection: some View {
        Section {
            aiInformationRows
        } header: {
            informationHeader
                .textCase(nil)
        }
    }
}
