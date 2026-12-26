//
//  ShareView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/8/7.
//

import SwiftUI
import CoreData
import WebKit

import ChocofordUI
import SwiftyAlert
import SFSafeSymbols

struct ShareFileModifier: ViewModifier {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass
    @Environment(ShareFileState.self) private var shareFileState
    
    func body(content: Content) -> some View {
        content
            .sheet(item: Bindable(shareFileState).currentSharedFile) { sharedFile in
#if os(macOS)
                self.content(sharedFile)
#else
                switch shareFileState.shareTarget {
                    case .image:
                        ExportImageView(file: sharedFile.file, context: shareFileState.imageExportContext)
                    case .file:
                        ExportFileView(sharedFile: sharedFile)
                    case .none:
                        EmptyView()
                }
#endif
            }
    }
    
    @ViewBuilder
    private func content(_ sharedFile: SharedFile) -> some View {
        ZStack {
            if #available(macOS 13.0, iOS 16.0, *) {
                ShareView(
                    sharedFile: sharedFile,
                    containerSizeClass: horizontalSizeClass,
                    imageExportContext: shareFileState.imageExportContext
                )
                    .swiftyAlert()
            } else {
                ShareViewLagacy(sharedFile: sharedFile, imageExportContext: shareFileState.imageExportContext)
                    .swiftyAlert()
            }
        }
    }
}

@available(macOS 13.0, iOS 16.0, *)
struct ShareView: View {
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass
    @Environment(\.containerVerticalSizeClass) private var containerVerticalSizeClass
    
    @Environment(\.dismiss) var dismiss
    @Environment(\.alertToast) var alertToast
    
    @Environment(ExportState.self) var exportState
    
#if canImport(AppKit)
    @State private var window: NSWindow?
#endif
    
    var sharedFile: SharedFile
    var containerSizeClass: UserInterfaceSizeClass?
    var imageExportContext: ImageExportContext
    
    init(
        sharedFile: SharedFile,
        containerSizeClass: UserInterfaceSizeClass?,
        imageExportContext: ImageExportContext = .init()
    ) {
        self.sharedFile = sharedFile
        self.containerSizeClass = containerSizeClass
        self.imageExportContext = imageExportContext
    }
    
    enum Route: Hashable {
        case exportImage
        case exportFile
#if os(macOS)
        case archive
#endif
#if DEBUG
        case svgPreview(URL)
#endif

#if os(macOS)
        static let rootSheetHeight: CGFloat = 300

        var preferredSheetHeight: CGFloat {
            switch self {
                case .exportImage:
                    return 530
                case .exportFile:
                    return 250
                case .archive:
                    return ArchiveFilesView.preferredSheetHeight
#if DEBUG
                case .svgPreview:
                    return Self.rootSheetHeight
#endif
            }
        }
#endif
    }
    
    @State private var route: [Route] = []
    @State private var activeRoute: Route?
    
#if os(iOS)
    @State private var exportedPDFURL: URL?
#endif

    private var preferredSheetHeight: CGFloat {
        #if os(macOS)
        activeRoute?.preferredSheetHeight ?? Route.rootSheetHeight
        #else
        return 0
        #endif
    }

#if os(macOS)
    private func resizeSheetWindow(animated: Bool) {
        guard let window else { return }

        let currentContentRect = window.contentRect(forFrameRect: window.frame)
        let targetContentRect = NSRect(
            x: currentContentRect.origin.x,
            y: currentContentRect.origin.y,
            width: currentContentRect.width,
            height: preferredSheetHeight
        )

        let targetFrameRect = window.frameRect(forContentRect: targetContentRect)
        let heightDelta = targetFrameRect.height - window.frame.height

        var nextFrame = window.frame
        nextFrame.origin.y -= heightDelta
        nextFrame.size.height = targetFrameRect.height

        if animated {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.25
                context.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
                window.animator().setFrame(nextFrame, display: true)
            }
        } else {
            window.setFrame(nextFrame, display: true)
        }
    }
#endif
    
    var body: some View {
        NavigationStack(path: $route) {
            VStack(spacing: horizontalSizeClass == .compact ? 10 : 20) {
#if os(macOS)
                Text(.localizable(.exportSheetHeadline))
                    .font(containerSizeClass == .compact ? .headline : .title)
#endif
                Spacer()
                exportActionButtons()

                Color.clear.frame(height: 40)
            }
            .watch(value: route) { newValue in
                activeRoute = newValue.last
            }
            .navigationDestination(for: Route.self) { route in
                ZStack {
                    switch route {
                        case .exportImage:
                            ExportImageView(file: sharedFile.file, context: imageExportContext)
                        case .exportFile:
                            ExportFileView(sharedFile: sharedFile)
#if os(macOS)
                        case .archive:
                            ArchiveFilesView {
                                if !self.route.isEmpty {
                                    self.route.removeLast()
                                }
                            }
#endif
#if DEBUG
                        case .svgPreview(let url):
                            svgPreviewView(url: url)
#endif
                    }
                }
            }
            .padding(40)
#if os(macOS)
            .bindWindow($window)
            .frame(height: preferredSheetHeight)
            .onAppear {
                resizeSheetWindow(animated: false)
            }
            .watch(value: preferredSheetHeight) { _ in
                resizeSheetWindow(animated: true)
            }
            .overlay(alignment: .topLeading) {
                Button {
                    dismiss()
                } label: {
                    Label(.localizable(.generalButtonClose), systemSymbol: .xmark)
                        .labelStyle(.iconOnly)
                }
                .modernButtonStyle(style: .glass, size: .large, shape: .modernCircle)
                .padding(24)
            }
            .toolbar(.hidden, for: .windowToolbar)
#else
            .navigationTitle(.localizable(.exportSheetHeadline))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem {
                    Button {
                        dismiss()
                    } label: {
                        Image(systemSymbol: .xmark)
                    }
                }
            }
#endif
        }
    }

    @ViewBuilder
    private func exportActionButtons() -> some View {
        exportActionButtonGroup()
    }

    @ViewBuilder
    private func exportActionButtonGroup() -> some View {
        HStack(spacing: 10) {
            SquareButton(title: .localizable(.exportSheetButtonImage), icon: .photo) {
                activeRoute = .exportImage
                route.append(.exportImage)
            }
            .disabled(sharedFile.file.elements.isEmpty != false)

            SquareButton(title: .localizable(.exportSheetButtonFile), icon: .doc) {
                activeRoute = .exportFile
                route.append(.exportFile)
            }

            SquareButton(title: .localizable(.exportSheetButtonPDF), icon: .docRichtext, priority: .background) {
                do {
                    let imageData = try await exportState.exportCurrentFileToImage(
                        type: .svg,
                        embedScene: false,
                        withBackground: true,
                        colorScheme: .light
                    )
#if os(macOS)
                    await exportPDF(name: imageData.name, svgURL: imageData.url)
#elseif os(iOS)
                    exportedPDFURL = await exportPDF(name: imageData.name, svgURL: imageData.url)
                    //                            route.append(Route.svgPreview(imageData.url))
#endif
                } catch {
                    alertToast(error)
                }
            }
#if os(iOS)
            .activitySheet(item: $exportedPDFURL)
#endif
            if let roomID = self.sharedFile.file.roomID {
                SquareButton(title: .localizable(.exportActionInvite), icon: .link) {
                    copyRoomShareLink(roomID: roomID, filename: sharedFile.file.name)
                    alertToast(.init(displayMode: .hud, type: .complete(.green), title: String(localizable: .exportActionCopied)))
                }
            } else {
#if os(macOS)
                SquareButton(
                    title: .localizable(.exportSheetButtonArchive),
                    icon: .archivebox
                ) {
                    activeRoute = .archive
                    route.append(.archive)
                }
#endif
            }
        }
    }
    
#if DEBUG
    @ViewBuilder
    private func svgPreviewView(url: URL) -> some View {
        SVGPreviewView(svgURL: url)
    }
#endif
    
    @ViewBuilder
    private func closeButton(block: Bool) -> some View {
        Button {
            dismiss()
        } label: {
            HStack {
                if block {
                    Spacer()
                }
                Text(.localizable(.exportSheetButtonDismiss))
                if block {
                    Spacer()
                }
            }
        }
        .controlSize(.large)
    }
}

struct ShareViewLagacy: View {
    @Environment(\.managedObjectContext) var viewContext
    @Environment(\.dismiss) var dismiss
    
    @Environment(\.alertToast) var alertToast
    @Environment(ExportState.self) var exportState
    
    var sharedFile: SharedFile
    var imageExportContext = ImageExportContext()
    
    enum Route: Hashable {
        case exportImage
        case exportFile
    }
    
    @State private var route: [Route] = []
    
    var body: some View {
        ZStack {
            if route.last == .exportImage {
                ExportImageView(file: sharedFile.file, context: imageExportContext) {
                    route.removeLast()
                }
                .transition(.opacity)
            } else if route.last == .exportFile {
                ExportFileView(sharedFile: sharedFile) {
                    route.removeLast()
                }
                .transition(.opacity)
            } else {
                homepage()
                    .transition(.identity)
            }
        }
        .animation(.default, value: route.last)
        .padding(.horizontal, 40)
        .frame(width: 460, height: 300)
    }
    
#if os(iOS)
    @State private var exportedPDFURL: URL?
#endif
    
    @ViewBuilder
    private func homepage() -> some View {
        VStack(spacing: 20) {
            Text(.localizable(.exportSheetHeadline))
                .font(.largeTitle)
            
            HStack(spacing: 14) {
                SquareButton(title: .localizable(.exportSheetButtonImage), icon: .photo) {
                    route.append(Route.exportImage)
                }
                
                SquareButton(title: .localizable(.exportSheetButtonFile), icon: .doc) {
                    route.append(Route.exportFile)
                }
                SquareButton(title: .localizable(.exportSheetButtonPDF), icon: .docRichtext, priority: .background) {
                    do {
#if os(macOS)
                        let imageData = try await exportState.exportCurrentFileToImage(
                            type: .png,
                            embedScene: false,
                            withBackground: true,
                            colorScheme: .light
                        ).readData()
                        if let image = NSImage(dataIgnoringOrientation: imageData) {
                            exportPDF(image: image, name: sharedFile.file.name)
                        }
#elseif os(iOS)
                        let imageData = try await exportState.exportCurrentFileToImage(
                            type: .png,
                            embedScene: false,
                            withBackground: true,
                            colorScheme: .light
                        ).readData()
                        if let image = UIImage(data: imageData) {
                            self.exportedPDFURL = try exportPDF(image: image, name: sharedFile.file.name)
                        }
#endif
                    } catch {
                        alertToast(error)
                    }
                }
#if os(iOS)
                .activitySheet(item: $exportedPDFURL)
#endif
#if os(macOS)
                SquareButton(title: .localizable(.exportSheetButtonArchive), icon: .archivebox) {
                    Task {
                        do {
                            try await archiveAllFiles(context: viewContext)
                        } catch {
                            await MainActor.run {
                                alertToast(error)
                            }
                        }
                    }
                }
#endif
            }
            
        }
        .overlay(alignment: .topLeading) {
            Button {
                dismiss()
            } label: {
                Label(.localizable(.generalButtonClose), systemSymbol: .xmark)
                    .labelStyle(.iconOnly)
            }
            .modernButtonStyle(style: .glass, size: .large, shape: .modernCircle)
        }
    }
    
}

fileprivate struct SquareButton: View {
    @Environment(\.isEnabled) var isEnabled
    
    var title: LocalizedStringKey
    var icon: SFSymbol
    var action: () async -> Void
    var priority: TaskPriority?
    var loading: Bool
    
    init(
        title: LocalizedStringKey,
        icon: SFSymbol,
        priority: TaskPriority? = nil,
        loading: Bool = false,
        action: @escaping () async -> Void
    ) {
        self.title = title
        self.icon = icon
        self.action = action
        self.priority = priority
        self.loading = loading
    }
    
    @State private var isLoading = false
    
    private var showLoading: Bool {
        isLoading || loading
    }
    
    var body: some View {
        Button {
            Task.detached(priority: priority) {
                await MainActor.run {
                    isLoading = true
                }
                await action()
                await MainActor.run {
                    isLoading = false
                }
            }
        } label: {
            Self
                .label(title, icon: icon)
                .opacity(showLoading ? 0 : 1)
                .overlay {
                    if showLoading {
                        ProgressView()
                    }
                }
                .animation(.default, value: showLoading)
        }
        .buttonStyle(ExportButtonStyle())
    }
    
    @ViewBuilder
    static func label(_ title: LocalizedStringKey, icon: SFSymbol) -> some View {
        VStack {
            Image(systemSymbol: icon)
                .resizable()
                .scaledToFit()
                .padding(.horizontal, 10)
            Text(title)
        }
    }
}


#if DEBUG
struct SharePreviewView: View {
    @State private var fileState = FileState()
    @State private var shareFileState = ShareFileState()
    
    var body: some View {
        VStack {
            Text("Hello Share View")
            Button {
                let file = ExcalidrawFile(
                    source: "",
                    files: [:],
                    version: 2,
                    elements: [],
                    appState: .init(),
                    type: ""
                )
                shareFileState.currentSharedFile = SharedFile(file: file, myFilesMediaID: nil)
            } label: {
                Text("Toggle Sheet")
            }
        }
        .modifier(ShareFileModifier())
        .environment(ExportState())
        .environment(shareFileState)
        .environment(fileState)
    }
}


#Preview {
    SharePreviewView()
}
#endif
