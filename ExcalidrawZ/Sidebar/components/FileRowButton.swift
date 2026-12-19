//
//  FileRowButton.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/26/25.
//

import SwiftUI

import ChocofordUI

struct FileRowButton: View {
    @Environment(\.usesTouchSidebarLayout) private var usesTouchSidebarLayout
    @Environment(FileState.self) private var fileState

    var isSelected: Bool
    var isMultiSelected: Bool
    var label: AnyView
    var onTap: () -> Void
    
    init(
        name: String,
        updatedAt: Date?,
        isInTrash: Bool = false,
        isSelected: Bool,
        isMultiSelected: Bool,
        onTap: @escaping () -> Void,
        
    ) {
        self.isSelected = isSelected
        self.isMultiSelected = isMultiSelected
        self.label = AnyView(
            FileRowLabel(
                name: name,
                updatedAt: updatedAt ?? .distantPast,
                isInTrash: isInTrash
            )
        )
        self.onTap = onTap
    }
    
    init<Label: View>(
        isSelected: Bool,
        isMultiSelected: Bool,
        onTap: @escaping () -> Void,
        @ViewBuilder label: () -> Label
    ) {
        self.isSelected = isSelected
        self.isMultiSelected = isMultiSelected
        self.label = AnyView(label())
        self.onTap = onTap
    }
    
    var body: some View {
        let isDisabled = fileState.showsActiveFileSaveProgress && !isSelected
        row
            .disabled(isDisabled)
            .opacity(isDisabled ? 0.55 : 1)
    }

    @ViewBuilder
    private var row: some View {
        if usesTouchSidebarLayout {
            Button(action: handleTap) {
                label
            }
            .buttonStyle(.excalidrawSidebarRow(isSelected: isSelected, isMultiSelected: isMultiSelected))
            .accessibilityAddTraits(isSelected || isMultiSelected ? [.isSelected] : [])
            .animation(.easeOut(duration: 0.1), value: isMultiSelected)
        } else {
            label
                .modifier(
                    ExcalidrawZSidebarRowModifier(
                        isSelected: isSelected,
                        isMultiSelected: isMultiSelected
                    )
                )
                .animation(.easeOut(duration: 0.1), value: isMultiSelected)
                .simultaneousGesture(
                    TapGesture().onEnded { handleTap() }
                )
        }
    }

    private func handleTap() {
        guard !fileState.isLeavingActiveFile else { return }
        onTap()
    }
}
