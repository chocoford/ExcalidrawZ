//
//  SidebarSectionAddIcon.swift
//  ExcalidrawZ
//

import SwiftUI

struct SidebarSectionAddIcon: View {
    @Environment(\.usesTouchSidebarLayout) private var usesTouchSidebarLayout

    let accessibilityLabel: Text

    var body: some View {
        Image(systemName: "plus.circle.fill")
            .font(.callout.weight(.semibold))
            .tint(usesTouchSidebarLayout ? Color.accentColor : .secondary)
            .frame(width: usesTouchSidebarLayout ? 44 : 18, height: usesTouchSidebarLayout ? 44 : 18)
            .contentShape(Rectangle())
            .accessibilityLabel(accessibilityLabel)
    }
}
