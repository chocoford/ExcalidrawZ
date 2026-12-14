//
//  SidebarView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/7/30.
//

import SwiftUI
import SwiftyAlert
import CoreData

import ChocofordUI

struct SidebarView: View {
    @Environment(\.containerHorizontalSizeClass) private var containerHorizontalSizeClass
    @Environment(\.alertToast) private var alertToast
    @Environment(\.searchExcalidrawAction) private var searchExcalidraw
    
    @Environment(AppPreference.self) var appPreference
    @Environment(FileState.self) var fileState
    @Environment(ItemDragState.self) var dragState

    private var usesTouchSidebarLayout: Bool {
#if os(iOS)
        containerHorizontalSizeClass == .regular
#else
        false
#endif
    }

    var body: some View {
        if usesTouchSidebarLayout {
            oneColumnSidebar()
                .navigationSplitViewColumnWidth(min: 280, ideal: 300, max: 340)
        } else if #available(macOS 26.0, iOS 26.0, *) {
            oneColumnSidebar()
                .navigationSplitViewColumnWidth(min: 280, ideal: 280, max: 340)
        } else if #available(macOS 13.0, iOS 16.0, *) {
            oneColumnSidebar()
                .navigationSplitViewColumnWidth(min: 260, ideal: 240, max: 340)
        } else {
            oneColumnSidebar()
                .frame(width: 210)
        }
    }
    
    @ViewBuilder
    private func oneColumnSidebar() -> some View {
        GroupListView(sortField: fileState.sortField)
            .environment(\.usesTouchSidebarLayout, usesTouchSidebarLayout)
            .apply { sidebar in
                if usesTouchSidebarLayout {
                    sidebar
                } else {
                    sidebar.border(.top, color: .separatorColor)
                }
            }
#if os(iOS)
            .background {
                List(selection: fileState.activeFileBinding) {}
            }
#endif
            // Not working
            .background {
                Color.clear.contentShape(Rectangle())
                    .simultaneousGesture(TapGesture().onEnded {
                        dragState.reset()
                        fileState.resetSelections()
                    })
            }
    }
}

#Preview {
    SidebarView()
}
