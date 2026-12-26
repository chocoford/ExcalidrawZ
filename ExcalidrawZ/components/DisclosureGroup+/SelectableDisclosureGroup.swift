//
//  SelectableDisclosureGroup.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/2/25.
//

import SwiftUI

import ChocofordUI

@available(macOS 13.0, *)
struct SelectableDisclosureGroup: View {
    @Environment(\.disclosureGroupExpandFlagKey) private var expandFlag
    @Environment(\.diclosureGroupDepth) private var depth
    @Environment(\.disclosureGroupIndicatorVisibility) private var indicatorVisibility
    @Environment(\.usesTouchSidebarLayout) private var usesTouchSidebarLayout

    @Binding var isSelected: Bool
    var content: AnyView
    var label: AnyView
    
    private let optionalIsExpanded: Binding<Bool>?
    @State private var localIsExpanded: Bool = false

    var isExpanded: Binding<Bool> {
        optionalIsExpanded ?? $localIsExpanded
    }
    
    var config: Config = Config()

    init<Content: View, Label: View>(
        isSelected: Binding<Bool>,
        isExpanded: Binding<Bool>,
        @ViewBuilder content: () -> Content,
        @ViewBuilder label: () -> Label
    ) {
        self._isSelected = isSelected
        self.optionalIsExpanded = isExpanded
        self.content = AnyView(content())
        self.label = AnyView(label())
    }

    init<Content: View, Label: View>(
        isSelected: Binding<Bool>,
        @ViewBuilder content: () -> Content,
        @ViewBuilder label: () -> Label
    ) {
        self._isSelected = isSelected
        self.optionalIsExpanded = nil
        self.content = AnyView(content())
        self.label = AnyView(label())
    }
    
    @State private var expandSubGroupsFlag = false
    
    var depthPaddingBase: CGFloat { 12 }

    var body: some View {
        DisclosureGroup(isExpanded: isExpanded) {
            content
                .environment(\.diclosureGroupDepth, depth + 1)
                .environment(\.disclosureGroupExpandFlagKey, expandSubGroupsFlag)
        } label: {
            if let extraLabelStyle = config.extraLabelStyle {
                extraLabelStyle(AnyView(labelView()))
            } else {
                labelView()
            }
        }
        .disclosureGroupStyle(.selectable)
        .onAppear {
            expandSubGroupsFlag = expandFlag
            if expandFlag == true {
                withAnimation(.smooth(duration: 0.2)) {
                    isExpanded.wrappedValue = true
                }
            }
        }
        .onDisappear {
            expandSubGroupsFlag = false
        }
    }
    
    @ViewBuilder
    private func labelView() -> some View {
        if usesTouchSidebarLayout {
            touchLabel
        } else {
            desktopLabel
        }
    }

    private var touchLabel: some View {
        HStack(spacing: 0) {
            Button {
                isSelected = true
            } label: {
                label
                    .padding(.leading, CGFloat(depth) * depthPaddingBase)
                    .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityAddTraits(isSelected ? [.isSelected] : [])

            if indicatorVisibility == .visible {
                Button {
                    withAnimation(.smooth(duration: 0.2)) {
                        isExpanded.wrappedValue.toggle()
                    }
                } label: {
                    Image(systemSymbol: isExpanded.wrappedValue ? .chevronDown : .chevronForward)
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(.secondary)
                        .frame(width: 44, height: 44)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(
                    Text(.localizable(isExpanded.wrappedValue ? .sidebarFolderCollapse : .sidebarFolderExpand))
                )
            }
        }
        .modifier(ExcalidrawZSidebarRowModifier(isSelected: isSelected, isMultiSelected: false))
        .foregroundStyle(config.labelForegroundStyle)
    }

    private var desktopLabel: some View {
        Button {
            isSelected = true
        } label: {
            HStack(spacing: 0) {
                Color.clear
                    .frame(width: CGFloat(depth) * depthPaddingBase, height: 1)
                
                // Placeholder for chevron
                Color.clear.frame(width: 6, height: 1)

                Color.clear.frame(width: 4, height: 1)

                label
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.excalidrawSidebarRow(isSelected: isSelected, isMultiSelected: false))
        .overlay(alignment: .leading) {
            if indicatorVisibility == .visible {
                HStack(spacing: 0) {
                    Color.clear
                        .frame(width: CGFloat(depth) * depthPaddingBase, height: 1)
                    
                    Image(systemSymbol: .chevronRight)
                        .font(.footnote)
                        .rotationEffect(.degrees(isExpanded.wrappedValue ? 90 : 0))
                        .padding(4)
                        .contentShape(Rectangle())
                        .simultaneousGesture(
                            TapGesture().onEnded {
                                let workItem = DispatchWorkItem(flags: .noQoS) {
                                    withAnimation(.smooth(duration: 0.2)) {
                                        isExpanded.wrappedValue.toggle()
                                    }
                                }
#if canImport(AppKit)
                                if NSEvent.modifierFlags.contains(.option) {
                                    expandSubGroupsFlag = !isExpanded.wrappedValue
                                    DispatchQueue.main.asyncAfter(deadline: .now() + 0.1, execute: workItem)
                                } else {
                                    workItem.perform()
                                }
#else
                                workItem.perform()
#endif
                            },
                            including: .gesture
                        )
                }
            }
        }
        .foregroundStyle(config.labelForegroundStyle)
    }
}

@available(macOS 13.0, *)
extension SelectableDisclosureGroup {
    class Config {
        var isIndicatorVisibility: DisclosureGroupIndicatorVisibility = .visible
        var extraLabelStyle: ((AnyView) -> AnyView)?
        var labelForegroundStyle: AnyShapeStyle = AnyShapeStyle(HierarchicalShapeStyle.primary)
    }
    
//    public func diclosureGroupIndicatorVisibility(
//        _ visibility: DisclosureGroupIndicatorVisibility
//    ) -> Self {
//        self.config.isIndicatorVisibility = visibility
//        return self
//    }
    
    public func extraLabelStyle<Content: View>(
        @ViewBuilder _ style: @escaping (AnyView) -> Content
    ) -> Self {
        self.config.extraLabelStyle = { AnyView(style($0)) }
        return self
    }
    
    public func labelForegroundStyle<S: ShapeStyle>(_ style: S) -> Self {
        self.config.labelForegroundStyle = AnyShapeStyle(style)
        return self
    }
}

@available(macOS 13.0, *)
struct SelectableDisclosureGroupStyle: DisclosureGroupStyle {
    @Environment(\.diclosureGroupDepth) private var depth
    
    @State private var localExpandFlag = false

    func makeBody(configuration: Configuration) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            configuration.label
            
            if configuration.isExpanded {
                configuration.content
                    .environment(\.disclosureGroupExpandFlagKey, localExpandFlag)
            }
        }
    }
}

@available(macOS 13.0, *)
extension DisclosureGroupStyle where Self == SelectableDisclosureGroupStyle {
    static var selectable: SelectableDisclosureGroupStyle {
        SelectableDisclosureGroupStyle()
    }
}

@available(macOS 13.0, *)
private struct SelectableDisclosureGroupPreviewView: View {
    @State private var isSelected = false
    
    var body: some View {
        SelectableDisclosureGroup(
            isSelected: $isSelected
        ) {
            Text("Content")
        } label: {
            Text("Label")
        }

    }
}
#Preview {
    if #available(macOS 13.0, *) {
        SelectableDisclosureGroupPreviewView()
    }
}
