//
//  AISettingsView+Information.swift
//  ExcalidrawZ
//
//  Created by Codex on 5/26/26.
//

import SwiftUI
import SFSafeSymbols

extension AISettingsView {
    private var informationHeading: (title: String.Localizable, subtitle: String.Localizable) {
        switch displayedServiceSettings {
            case .byok: (.aiServiceBYOK, .settingsAIInformationTitle)
            case .mcp: (.settingsAIMCPTitle, .settingsAIInformationTitle)
            case .off, .excalidrawZ: (.settingsAIInformationTitle, .settingsAIInformationSubtitle)
        }
    }

    @ViewBuilder
    var informationHeader: some View {
        settingsTabHeader {
            HStack(alignment: .top, spacing: 16) {
                Image(systemSymbol: .infoCircle)
                    .font(.title2)
                    .foregroundStyle(Color.accentColor)

                VStack(alignment: .leading, spacing: 6) {
                    Text(localizable: informationHeading.title)
                        .font(.title2.weight(.semibold))
                        .foregroundStyle(.primary)

                    Text(localizable: informationHeading.subtitle)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }

    @ViewBuilder
    var aiInformationRows: some View {
        switch displayedServiceSettings {
            case .off, .excalidrawZ: platformInformationRows
            case .byok: byokInformationRows
            case .mcp: mcpInformationRows
        }

        aiInformationPolicyLinksRow
    }

    @ViewBuilder
    private var platformInformationRows: some View {
        aiInformationRow(
            icon: .cloud,
            title: .settingsAIInformationCloudTitle,
            message: .settingsAIInformationCloudMessage
        )

        aiInformationRow(
            icon: .arrowUpDoc,
            title: .settingsAIInformationDataTitle,
            message: .settingsAIInformationDataMessage
        )

        aiInformationRow(
            icon: .docTextMagnifyingglass,
            title: .settingsAIInformationFilesTitle,
            message: .settingsAIInformationFilesMessage
        )

        aiInformationRow(
            icon: .gearshape,
            title: .settingsAIInformationProvidersTitle,
            message: .settingsAIInformationProvidersMessage
        )

        aiInformationRow(
            icon: .sliderHorizontal3,
            title: .settingsAIInformationControlsTitle,
            message: .settingsAIInformationControlsMessage
        )

        aiInformationRow(
            icon: .desktopcomputer,
            title: .settingsAIInformationLocalModelsTitle,
            message: .settingsAIInformationLocalModelsMessage
        )
    }

    @ViewBuilder
    private var byokInformationRows: some View {
        let usesManagedConnection = AIChatAvailability.supportsManagedInference && inferenceBilling.integrationMode == .optimized

        aiInformationRow(
            icon: .key,
            title: .aiBYOKKeyPlaceholder,
            message: usesManagedConnection ? .aiBYOKConsentKeyMessage : .aIDirectConsentKey
        )

        aiInformationRow(
            icon: .arrowUpDoc,
            title: .settingsAIInformationDataTitle,
            message: usesManagedConnection ? .aiBYOKConsentDataMessage : .settingsAIInformationBYOKDirectDataMessage
        )

        aiInformationRow(
            icon: .lock,
            title: .settingsAIInformationProvidersTitle,
            message: .aiBYOKConsentProviderMessage
        )
    }

    @ViewBuilder
    private var mcpInformationRows: some View {
        aiInformationRow(
            icon: .serverRack,
            title: .settingsAIMCPServerToggleTitle,
            message: ExcalidrawZMCPServerController.isAvailable ? .mcpConsentLocalConnection : .settingsAIMCPMacOnlyMessage
        )

        aiInformationRow(
            icon: .docTextMagnifyingglass,
            title: .settingsAIInformationFilesTitle,
            message: .settingsAIInformationMCPFileAccessMessage
        )

        aiInformationRow(
            icon: .cloud,
            title: .settingsAIInformationProvidersTitle,
            message: .mcpConsentClientData
        )
    }

    @MainActor
    private func aiInformationRow(
        icon: SFSymbol,
        title: String.Localizable,
        message: String.Localizable
    ) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemSymbol: icon)
                .font(.body.weight(.semibold))
                .foregroundStyle(.secondary)
                .frame(width: 22)

            VStack(alignment: .leading, spacing: 4) {
                Text(localizable: title)
                    .font(.body.weight(.semibold))

                Text(localizable: message)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(.vertical, 3)
    }

    @MainActor
    private var aiInformationPolicyLinksRow: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemSymbol: .docTextMagnifyingglass)
                .font(.body.weight(.semibold))
                .foregroundStyle(.secondary)
                .frame(width: 22)

            VStack(alignment: .leading, spacing: 8) {
                Text(localizable: .settingsAIInformationPoliciesTitle)
                    .font(.body.weight(.semibold))

                Text(localizable: .settingsAIInformationPoliciesMessage)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)

                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 14) {
                        aiInformationPolicyLinks
                    }

                    VStack(alignment: .leading, spacing: 8) {
                        aiInformationPolicyLinks
                    }
                }
                .font(.callout.weight(.semibold))
            }
        }
        .padding(.vertical, 3)
    }

    @MainActor
    @ViewBuilder
    private var aiInformationPolicyLinks: some View {
        Link(
            .localizable(.generalButtonPrivacyPolicy),
            destination: URL(string: "https://excalidrawz.chocoford.com/privacy/")!
        )

        Link(
            .localizable(.generalButtonTermsOfUse),
            destination: URL(string: "https://excalidrawz.chocoford.com/terms/")!
        )
    }
}
