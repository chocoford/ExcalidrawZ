//
//  ContentViewModern.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 4/1/25.
//

import SwiftUI
import CoreData
import SwiftyAlert
import ChocofordUI
import SFSafeSymbols
#if os(iOS)
import UIKit

private struct DesktopToolbarActionsKey: EnvironmentKey {
    static let defaultValue = false
}

extension EnvironmentValues {
    var usesDesktopToolbarActions: Bool {
        get { self[DesktopToolbarActionsKey.self] }
        set { self[DesktopToolbarActionsKey.self] = newValue }
    }
}
#endif

@available(macOS 13.0, *)
struct ContentViewModern: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass
    @Environment(\.alertToast) var alertToast
    @Environment(FileState.self) var fileState
    @Environment(AppPreference.self) var appPreference
    @Environment(LayoutState.self) var layoutState
        
    @State private var columnVisibility: NavigationSplitViewVisibility = .automatic
    @State private var isSettingsPresented = false
    
    var body: some View {
        ZStack {
            content()
        }
        .watch(value: columnVisibility) { newValue in
            layoutState.isSidebarPresented = newValue != .detailOnly
        }
        .watch(value: layoutState.isSidebarPresented) { newValue in
            if newValue {
                withAnimation {
                    columnVisibility = .all
                }
            } else {
                withAnimation {
                    columnVisibility = .detailOnly
                }
            }
        }
    }
    
    @ViewBuilder
    private func content() -> some View {
        if #available(iOS 26.0, *), horizontalSizeClass == .compact {
#if os(iOS)
            CompactExcalidrawHomeView()
                .modifier(FileHomeItemTransitionModifier())
#endif
        } else {
            navigationView()
        }
    }
    
    
    @ViewBuilder
    private func navigationView() -> some View {
        // Known issue: Cause `Unable to simultaneously satisfy constraints.` in iOS
        NavigationSplitView(columnVisibility: $columnVisibility) {
            SidebarView()
                .toolbar(content: sidebarToolbar)
        } detail: {
             ContentViewDetail(isSettingsPresented: $isSettingsPresented)
        }
#if os(iOS)
        .environment(\.usesDesktopToolbarActions, usesDesktopToolbarActions)
#endif
    }
    
    
#if os(iOS)
    private var usesDesktopToolbarActions: Bool {
        UIDevice.current.userInterfaceIdiom == .pad && horizontalSizeClass == .regular
    }
#endif

    private var showsSidebarNewFileButton: Bool {
#if os(iOS)
        if usesDesktopToolbarActions { return fileState.currentActiveFile != nil }
        guard !layoutState.isSidebarPresented, fileState.currentActiveFile == nil else { return true }

        switch fileState.currentActiveGroup {
            case .group(let group):
                return group.groupType == .trash
            case .localFolder, .cloudStorageFolder:
                return false
            default:
                return true
        }
#else
        fileState.currentActiveFile != nil
#endif
    }

    @ToolbarContentBuilder
    private func sidebarToolbar() -> some ToolbarContent {
        if showsSidebarNewFileButton {
            ToolbarItem(placement: .primaryAction) {
                NewFileButton(
                    usesFileHomeOpenTransition: fileState.currentActiveFile == nil && fileState.currentActiveGroup != nil
                )
            }
        }
    }
}
