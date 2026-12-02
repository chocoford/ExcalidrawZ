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
            if #available(macOS 14.0, iOS 17.0, *) {
#if os(macOS)
                SidebarView()
                     .toolbar(content: sidebarToolbar)
#elseif os(iOS)
                if horizontalSizeClass == .compact {
                    SidebarView()
                        .toolbar(content: sidebarToolbar)
                } else {
                    SidebarView()
                        .toolbar(content: sidebarToolbar)
                }
#endif
            } else {
                SidebarView()
                    .toolbar(content: sidebarToolbar)
            }
        } detail: {
             ContentViewDetail(isSettingsPresented: $isSettingsPresented)
        }
    }
    
    
#if os(iOS)
    private var showsSidebarNewFileButton: Bool {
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
#endif

    @ToolbarContentBuilder
    private func sidebarToolbar() -> some ToolbarContent {
        ToolbarItemGroup(placement: .primaryAction) {
#if os(iOS)
            if showsSidebarNewFileButton {
                NewFileButton(usesFileHomeOpenTransition: fileState.currentActiveGroup != nil)
            }
#else
            NewFileButton(usesFileHomeOpenTransition: fileState.currentActiveGroup != nil)
#endif
        }
        
#if os(macOS)
        // in macOS 14.*, the horizontalSizeClass is not `.regular`
        // if horizontalSizeClass == .regular {
//            ToolbarItemGroup(placement: .destructiveAction) {
////                SidebarToggle(columnVisibility: $columnVisibility)
//                if #available(macOS 26.0, iOS 26.0, *) {} else {
//                    Color.clear.frame(width: 4, height: 4)
//                }
////                NewFileButton()
//            }
        // }
#endif
//        ToolbarItemGroup(placement: .confirmationAction) {
//            Color.blue.frame(width: 4, height: 4)
//        }
//        ToolbarItemGroup(placement: .status) {
//            Color.yellow.frame(width: 4, height: 4)
//        }
//        ToolbarItemGroup(placement: .principal) {
//            Color.green.frame(width: 4, height: 4)
//        }
//
//        ToolbarItemGroup(placement: .cancellationAction) {
//            // Color.red.frame(width: 4, height: 4)
//            if #available(macOS 15.0, *) {
//                Color.clear.frame(height: 1)
//            }
//        }

#if os(macOS)
        /// It is neccessary for macOS to `space-between` the new button and sidebar toggle.
        /// In the latest macOS 26.0, this is not needed anymore. Otherwise, there will be a blank background.
        ToolbarItemGroup(placement: .secondaryAction) {
            if #available(macOS 26.0, iOS 26.0, *) { } else {
                Color.clear
            }
        }
#endif
    }
}
