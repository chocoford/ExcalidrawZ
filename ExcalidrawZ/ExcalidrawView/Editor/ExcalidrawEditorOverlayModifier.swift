//
//  ExcalidrawEditorOverlayModifier.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2022/12/27.
//

import SwiftUI
import CoreData
import SwiftyAlert

import ChocofordUI

/// Layers loading / empty / recover overlays on top of an `ExcalidrawCanvasView`.
struct ExcalidrawEditorOverlayModifier: ViewModifier {
    private struct LoadingOverlayCover {
        let fileID: String
        let colorScheme: ColorScheme
        let image: PlatformImage
    }

    private struct LoadingPresentation: Equatable {
        let fileID: String?
        let state: ExcalidrawCanvasView.LoadingState
        let keepsCoverPresented: Bool
    }

    @Environment(\.managedObjectContext) var viewContext
    @Environment(\.alertToast) var alertToast
    @Environment(\.containerHorizontalSizeClass) var containerHorizontalSizeClass
    @Environment(\.colorScheme) private var colorScheme

    @Environment(LayoutState.self) var layoutState
    @Environment(FileState.self) private var fileState

    @Binding var loadingState: ExcalidrawCanvasView.LoadingState
    var hasFile: Bool
    var fileID: String?
    var isCurrentFileLoaded: Bool
    var keepsLoadingCoverPresented: Bool = false
    var onRetry: () -> Void

    @State private var isLoadingOverlayPresented = false
    @State private var isProgressViewPresented = false
    @State private var isSelectFilePlaceholderPresented = false
    @State private var selectFilePlaceholderPresentationTask: Task<Void, Never>?
    @State private var progressPresentationTask: Task<Void, Never>?
    @State private var loadingOverlayDismissTask: Task<Void, Never>?
    @State private var loadingOverlayCover: LoadingOverlayCover?

    private var loadingPresentation: LoadingPresentation {
        // The selection changes before the parsed file and WebView catch up.
        // Hide the previous document in that first render, before onChange runs.
        let isWaitingForCurrentFile = fileID != nil && hasFile && !isCurrentFileLoaded
        let state: ExcalidrawCanvasView.LoadingState =
            isWaitingForCurrentFile && !loadingState.isError ? .loading : loadingState
        return LoadingPresentation(
            fileID: fileID,
            state: state,
            keepsCoverPresented: keepsLoadingCoverPresented
        )
    }

    private var showsLoadingOverlay: Bool {
        isLoadingOverlayPresented
            || loadingPresentation.state == .loading
            || loadingPresentation.state.isError
            || keepsLoadingCoverPresented
    }

    func body(content: Content) -> some View {
        ZStack(alignment: .center) {
            content
                // Keep WebKit drawing behind the opaque cover. Making the
                // WebView transparent can leave its previous frame visible
                // briefly when the loading cover is removed.
                .opacity(hasFile ? 1 : 0)
                .allowsHitTesting(!showsLoadingOverlay)
                .accessibilityHidden(showsLoadingOverlay || !hasFile)
                .watch(value: loadingPresentation, initial: true) { _, presentation in
                    updateProgressPresentation(for: presentation.state)
                }

            if containerHorizontalSizeClass != .compact {
                selectFilePlaceholderView()
            }

            if !hasFile, fileState.currentActiveFile == nil {
                emptyFilePlaceholderview()
            }

            if showsLoadingOverlay {
                loadingOverlayBackground

                if case .error(let error) = loadingState {
                    loadingErrorView(error)
                } else if isProgressViewPresented {
                    loadingIndicatorView
                }
            } else if case .file(let file) = fileState.currentActiveFile, file.inTrash {
                recoverOverlayView
            }
        }
        .ignoresSafeArea(.container, edges: .bottom)
        .transition(.opacity)
        .watch(value: fileState.currentActiveFile == nil, initial: true) { _, isEmpty in
            updateSelectFilePlaceholderPresentation(isEmpty)
        }
        .onReceive(
            NotificationCenter.default.publisher(for: .filePreviewDidUpdate)
        ) { notification in
            guard let fileID = notification.object as? String,
                  fileID == fileState.currentActiveFile?.id else { return }
            captureLoadingCoverIfAvailable()
        }
        .onDisappear {
            selectFilePlaceholderPresentationTask?.cancel()
            selectFilePlaceholderPresentationTask = nil
            progressPresentationTask?.cancel()
            progressPresentationTask = nil
            loadingOverlayDismissTask?.cancel()
            loadingOverlayDismissTask = nil
        }
    }

    private var loadingIndicatorView: some View {
        FileStatusProvider(file: fileState.currentActiveFile) { status in
            let isDownloading = if case .localFile = fileState.currentActiveFile,
                                   case .downloading = status?.iCloudStatus {
                true
            } else {
                false
            }
            VStack(spacing: 8) {
                ProgressView()
                    .progressViewStyle(.circular)
                Text(.localizable(isDownloading ? .cloudStorageStatusDownloading : .webViewLoadingText))
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 14)
        .background {
            if #available(macOS 26.0, iOS 26.0, *) {
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(.clear)
                    .glassEffect(.clear, in: .rect(cornerRadius: 16))
            } else {
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(.regularMaterial)
            }
        }
    }

    private func loadingErrorView(_ error: Error) -> some View {
        VStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.title2)
                .foregroundStyle(.orange)

            Text(error.localizedDescription)
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .lineLimit(3)

            Button(action: onRetry) {
                Label(.localizable(.generalButtonRetry), systemSymbol: .arrowClockwise)
            }
            .modernButtonStyle(style: .glassProminent, shape: .capsule)
        }
        .frame(maxWidth: 320)
        .padding(.horizontal, 20)
        .padding(.vertical, 16)
        .background {
            if #available(macOS 26.0, iOS 26.0, *) {
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(.clear)
                    .glassEffect(.clear, in: .rect(cornerRadius: 16))
            } else {
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(.regularMaterial)
            }
        }
    }

    @ViewBuilder
    private var loadingOverlayBackground: some View {
        GeometryReader { geometry in
            let rect = adjustedLoadingOverlayBackgroundRect(in: geometry)

            loadingOverlayBackgroundContent
                .frame(width: rect.width, height: rect.height)
                .clipped()
                .offset(x: rect.minX, y: rect.minY)
        }
    }

    @ViewBuilder
    private var loadingOverlayBackgroundContent: some View {
        ZStack {
            fallbackLoadingOverlayBackground

            if let image = effectiveLoadingOverlayCoverImage {
                Image(platformImage: image)
                    .resizable()
                    .scaledToFill()
            }
        }
    }

    private func adjustedLoadingOverlayBackgroundRect(in geometry: GeometryProxy) -> CGRect {
        let rect = CGRect(origin: .zero, size: geometry.size)
#if os(macOS)
        let topInset = max(
            geometry.safeAreaInsets.top,
            geometry.frame(in: .global).minY
        )
        guard topInset > 0 else { return rect }
        return CGRect(
            x: rect.minX,
            y: rect.minY - topInset,
            width: rect.width,
            height: rect.height + topInset
        )
#elseif os(iOS)
        return FileHomeCoverTransitionGeometry.rectClosestToImageAspect(
            rect,
            alternate: FileHomeCoverTransitionGeometry.rectIncludingIgnoredSafeArea(
                rect,
                in: geometry
            ),
            image: effectiveLoadingOverlayCoverImage
        )
#else
        return rect
#endif
    }

    private var effectiveLoadingOverlayCoverImage: PlatformImage? {
        if let loadingOverlayCover,
           loadingOverlayCover.fileID == fileState.currentActiveFile?.id,
           loadingOverlayCover.colorScheme == colorScheme {
            return loadingOverlayCover.image
        }
        return loadingCoverImage
    }

    private var loadingCoverImage: PlatformImage? {
        guard let activeFile = fileState.currentActiveFile else {
            return nil
        }
        guard activeFile.id == fileID else { return nil }
        return FileItemPreviewCache.shared.getPreviewCache(
            forID: activeFile.id,
            colorScheme: colorScheme
        )
    }

    @ViewBuilder
    private var fallbackLoadingOverlayBackground: some View {
        if #available(macOS 14.0, iOS 17.0, *) {
            Rectangle()
                .fill(.windowBackground)
        } else {
            Rectangle()
                .fill(Color.windowBackgroundColor)
        }
    }

    private func updateProgressPresentation(for loadingState: ExcalidrawCanvasView.LoadingState) {
        progressPresentationTask?.cancel()
        progressPresentationTask = nil
        loadingOverlayDismissTask?.cancel()
        loadingOverlayDismissTask = nil
        let presentationFileID = fileID
        if loadingOverlayCover?.fileID != presentationFileID {
            loadingOverlayCover = nil
        }

        if keepsLoadingCoverPresented {
            if !isLoadingOverlayPresented {
                captureLoadingCoverIfAvailable()
            }
            isProgressViewPresented = false
            isLoadingOverlayPresented = true
            return
        }

        if case .error = loadingState {
            if !isLoadingOverlayPresented {
                captureLoadingCoverIfAvailable()
            }
            isProgressViewPresented = false
            isLoadingOverlayPresented = true
            return
        }

        guard loadingState == .loading else {
            if isProgressViewPresented {
                loadingOverlayDismissTask = Task { @MainActor in
                    try? await Task.sleep(nanoseconds: 100_000_000)
                    guard !Task.isCancelled,
                          fileState.currentActiveFile?.id == presentationFileID else { return }
                    isProgressViewPresented = false
                    isLoadingOverlayPresented = false
                    loadingOverlayCover = nil
                    loadingOverlayDismissTask = nil
                }
            } else {
                isLoadingOverlayPresented = false
                loadingOverlayCover = nil
            }
            return
        }

        if !isLoadingOverlayPresented {
            captureLoadingCoverIfAvailable()
        }
        isLoadingOverlayPresented = true
        progressPresentationTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 150_000_000)
            guard !Task.isCancelled,
                  fileState.currentActiveFile?.id == presentationFileID else { return }
            isProgressViewPresented = true
            progressPresentationTask = nil
        }
    }

    private func captureLoadingCoverIfAvailable() {
        guard showsLoadingOverlay,
              let fileID,
              fileState.currentActiveFile?.id == fileID,
              let image = loadingCoverImage else { return }
        loadingOverlayCover = LoadingOverlayCover(
            fileID: fileID,
            colorScheme: colorScheme,
            image: image
        )
    }

    @ViewBuilder
    private var recoverOverlayView: some View {
        Rectangle()
            .opacity(0)
            .contentShape(Rectangle())
            .onTapGesture {
                layoutState.isResotreAlertIsPresented.toggle()
            }
            .alert(
                String(localizable: .deletedFileRecoverAlertTitle),
                isPresented: Bindable(layoutState).isResotreAlertIsPresented
            ) {
                Button(role: .cancel) {
                    layoutState.isResotreAlertIsPresented.toggle()
                } label: {
                    Text(.localizable(.deletedFileRecoverAlertButtonCancel))
                }

                Button(role: {
                    if #available(iOS 26.0, macOS 26.0, *) {
                        return .confirm
                    } else {
                        return .none
                    }
                }()) {
                    if case .file(let currentFile) = fileState.currentActiveFile {
                        Task {
                            let context = viewContext
                            do {
                                try await fileState
                                    .recoverFile(fileID: currentFile.objectID, context: context)
                            } catch {
                                alertToast(error)
                            }
                        }
                    }
                } label: {
                    Text(.localizable(.deletedFileRecoverAlertButtonRecover))
                }
                .modernButtonStyle(style: .glassProminent)
            } message: {
                Text(.localizable(.deletedFileRecoverAlertMessage))
            }
    }

    @ViewBuilder
    private func selectFilePlaceholderView() -> some View {
        ZStack {
            if isSelectFilePlaceholderPresented,
               fileState.currentActiveFile == nil {
                if #available(macOS 14.0, iOS 17.0, *) {
                    Rectangle()
                        .fill(.windowBackground)
                } else {
                    Rectangle()
                        .fill(Color.windowBackgroundColor)
                }
                ProgressView()
            }
        }
    }

    @ViewBuilder
    private func emptyFilePlaceholderview() -> some View {
        ZStack {
            if isSelectFilePlaceholderPresented {
                ZStack {
                    if #available(macOS 14.0, iOS 17.0, *) {
                        Rectangle()
                            .fill(.windowBackground)
                    } else {
                        Rectangle()
                            .fill(Color.windowBackgroundColor)
                    }

                    Text(.localizable(.excalidrawWebViewPlaceholderSelectFile))
                        .font(.title)
                        .foregroundStyle(.secondary)
                }
                .transition(
                    .asymmetric(
                        insertion: .identity,
                        removal: .opacity.animation(.smooth.delay(0.2))
                    )
                )
            }
        }
        .animation(.default, value: isSelectFilePlaceholderPresented)
        .contentShape(Rectangle())
    }

    private func updateSelectFilePlaceholderPresentation(_ isEmpty: Bool) {
        selectFilePlaceholderPresentationTask?.cancel()
        selectFilePlaceholderPresentationTask = nil

        guard isEmpty else {
            isSelectFilePlaceholderPresented = false
            return
        }

        selectFilePlaceholderPresentationTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 100_000_000)
            guard !Task.isCancelled,
                  fileState.currentActiveFile == nil else { return }
            isSelectFilePlaceholderPresented = true
            selectFilePlaceholderPresentationTask = nil
        }
    }
}

extension View {
    /// Adds the editor's loading / empty / recover overlays around an `ExcalidrawCanvasView`.
    func excalidrawEditorOverlays(
        loadingState: Binding<ExcalidrawCanvasView.LoadingState>,
        hasFile: Bool,
        fileID: String?,
        isCurrentFileLoaded: Bool,
        keepsLoadingCoverPresented: Bool = false,
        onRetry: @escaping () -> Void
    ) -> some View {
        modifier(ExcalidrawEditorOverlayModifier(
            loadingState: loadingState,
            hasFile: hasFile,
            fileID: fileID,
            isCurrentFileLoaded: isCurrentFileLoaded,
            keepsLoadingCoverPresented: keepsLoadingCoverPresented,
            onRetry: onRetry
        ))
    }
}
