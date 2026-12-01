//
//  SettingsViewModifier.swift
//  ExcalidrawZ
//
//  Created by Chocoford on 11/29/25.
//

import SwiftUI
import ChocofordUI
#if os(iOS)
import UIKit
#endif

struct SettingsViewButton: View {
#if os(iOS)
    @State private var isSettingsPresented = false
#endif
    
    var body: some View {
        ZStack {
#if os(macOS)
            if #available(macOS 26.0, iOS 26.0, *) {
                SettingsLink().labelStyle(.iconOnly)
            } else {
                SettingsButton(useDefaultLabel: true) {
                    Label(.localizable(.settingsName), systemSymbol: .gear)
                        .labelStyle(.iconOnly)
                }
            }
#elseif os(iOS)
            Button {
                isSettingsPresented.toggle()
            } label: {
                Label(.localizable(.settingsName), systemSymbol: .gear)
            }
            .sheet(isPresented: $isSettingsPresented) {
                SettingsSheetContent()
            }
#endif
        }
    }
}

struct SettingsSheetPresentationModifier: ViewModifier {
#if os(iOS)
    @Bindable private var router = SettingsRouter.shared
    @State private var isSettingsPresented = false
#endif

    func body(content: Content) -> some View {
#if os(iOS)
        content
            .watch(value: router.iOSSettingsPresentationRequestID) { requestID in
                guard requestID > 0 else { return }
                isSettingsPresented = true
            }
            .sheet(isPresented: $isSettingsPresented) {
                SettingsSheetContent()
            }
#else
        content
#endif
    }

}

#if os(iOS)
struct SettingsSheetContent: View {
    @Environment(\.containerHorizontalSizeClass) private var containerHorizontalSizeClass

    private var usesRegularWidth: Bool { containerHorizontalSizeClass == .regular }

    var body: some View {
        if #available(iOS 18.0, *), UIDevice.current.userInterfaceIdiom == .pad {
            settings
                .frame(idealWidth: 800, maxWidth: 800, idealHeight: 560, maxHeight: 560)
                .presentationSizing(.fitted)
        } else {
            settings
        }
    }

    private var settings: some View {
        SettingsView(usesRegularWidth: usesRegularWidth)
            .presentationContentInteraction(.scrolls)
            .swiftyAlert()
    }
}
#endif
