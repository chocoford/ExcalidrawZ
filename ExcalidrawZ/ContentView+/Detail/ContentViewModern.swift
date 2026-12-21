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
#if os(iOS)
                .toolbar(content: sidebarToolbar)
#endif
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

    private var showsSidebarNewFileButton: Bool {
        guard !usesDesktopToolbarActions else { return false }
        guard !layoutState.isSidebarPresented, fileState.currentActiveFile == nil else { return true }

        switch fileState.currentActiveGroup {
            case .group(let group):
                return group.groupType == .trash
            case .localFolder, .cloudStorageFolder:
                return false
            default:
                return true
        }
    }
    @ToolbarContentBuilder
    private func sidebarToolbar() -> some ToolbarContent {
        ToolbarItemGroup(placement: .primaryAction) {
            if showsSidebarNewFileButton {
                NewFileButton(usesFileHomeOpenTransition: fileState.currentActiveGroup != nil)
            }
        }
    }
#endif
}
