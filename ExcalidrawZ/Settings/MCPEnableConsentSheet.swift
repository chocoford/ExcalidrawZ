import ChocofordUI
import SFSafeSymbols
import SwiftUI

@MainActor
struct MCPEnableConsentSheet: View {
    @Environment(\.dismiss) private var dismiss
    @State private var hasAccepted = false

    let isEnablingServer: Bool
    let includesOptimizedAccess: Bool
    let onEnable: () -> Void

    private var title: LocalizedStringKey {
        .localizable(isEnablingServer ? .mcpConsentEnableServer : .mcpConsentEnableOptimized)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            VStack(alignment: .leading, spacing: 10) {
                Image(systemSymbol: .serverRack)
                    .font(.title2.weight(.semibold))
                    .foregroundStyle(Color.accentColor)
                    .frame(width: 48, height: 48)
                    .background(Color.accentColor.opacity(0.10), in: RoundedRectangle(cornerRadius: 12))

                Text(title)
                    .font(.title2.weight(.semibold))
            }

            VStack(alignment: .leading, spacing: 12) {
                Text(.localizable(.mcpConsentLocalConnection))
                if isEnablingServer {
                    Text(.localizable(.mcpConsentSwitchMode))
                }
                if includesOptimizedAccess {
                    Text(.localizable(.mcpConsentOptimizedAccess))
                }
                Text(.localizable(.mcpConsentClientData))
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)

            Toggle(isOn: $hasAccepted) {
                Text(.localizable(.mcpConsentAgreement))
                    .font(.callout.weight(.medium))
                    .fixedSize(horizontal: false, vertical: true)
            }
#if os(macOS)
            .toggleStyle(.checkbox)
#endif

            HStack {
                Spacer()
                if #available(macOS 26.0, iOS 26.0, *) {
                    GlassEffectContainer(spacing: 10) {
                        buttons
                    }
                } else {
                    buttons
                }
            }
        }
        .padding(24)
#if os(macOS)
        .frame(width: 540)
#endif
    }

    private var buttons: some View {
        HStack(spacing: 10) {
            Button(.localizable(.generalButtonCancel)) {
                dismiss()
            }
            .keyboardShortcut(.cancelAction)
            .modernButtonStyle(style: .glass, size: .large, shape: .capsule)

            Button(title) {
                onEnable()
                dismiss()
            }
            .keyboardShortcut(.defaultAction)
            .modernButtonStyle(style: .glassProminent, size: .large, shape: .capsule)
            .disabled(!hasAccepted)
        }
    }
}
