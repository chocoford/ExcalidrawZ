//
//  ExportImageView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/4/3.
//

import SwiftUI
import SwiftyAlert
import ChocofordUI
import Logging
import UniformTypeIdentifiers

struct ExportImageView: View {
#if canImport(AppKit)
    typealias PlatformImage = NSImage
    private let macOSContentWidth: CGFloat = 340
    private let macOSPreviewSectionHeight: CGFloat = 160
    private let macOSActionsSectionHeight: CGFloat = 36
#elseif canImport(UIKit)
    typealias PlatformImage = UIImage
#endif
    @Environment(\.dismiss) var mordenDismiss
    @Environment(\.horizontalSizeClass) var horizontalSizeClass
    @Environment(\.containerHorizontalSizeClass) var containerHorizontalSizeClass
    @Environment(\.alertToast) var alertToast
    
    @Environment(ExportState.self) var exportState
    
    private let allContent: ExportImageContent
    private let selectedContent: ExportImageContent
    private let exportCoordinator: ExcalidrawCore?
    private let baseFileName: String
    private let viewBackgroundColor: String?
    
    private var _dismissAction: (() -> Void)?
    init(
        file: ExcalidrawFile,
        context: ImageExportContext = .init(),
        dismissAction: (() -> Void)? = nil
    ) {
        let baseName = (file.name?.isEmpty == false)
        ? (file.name ?? String(localizable: .generalUntitled))
        : String(localizable: .generalUntitled)
        self.allContent = ExportImageContent(file: file)
        self.selectedContent = ExportImageContent(file: file, selectedElementIDs: context.selectedElementIDs)
        self.exportCoordinator = context.coordinator
        self.baseFileName = baseName
        self.viewBackgroundColor = file.appState.viewBackgroundColor
        self._fileName = State(initialValue: baseName)
        if let dismissAction {
            self._dismissAction = dismissAction
        }
    }
    
    func dismiss() {
        if let _dismissAction {
            _dismissAction()
        } else {
            mordenDismiss()
        }
    }
    
    @State private var exportedImage: ExportedImageFile?
    @State private var image: PlatformImage?
    @State private var isLoadingPreview = true
    @State private var hasPreviewError = false
    @State private var isVisible = false
    @State private var exportTask: Task<Void, Never>?
    @State private var pngProgress: NativePngExportBridge.Progress?
    @State private var showFileExporter = false
#if os(macOS)
    @State private var showShare: Bool = false
#else
    @State private var sharedImageURL: URL?
#endif
    @State private var fileName: String
    @State private var copied: Bool = false
    @State private var renderedOptions: RenderOptions?
    @State private var pngMeasurements: [PNGSizeRequest: PNGMeasurement] = [:]
    @State private var failedPNGSizeRequest: PNGSizeRequest?

    @State private var exportScope: ExportImageScope = .all
    @State private var keepEditable = false
    @State private var exportWithBackground = true
    @State private var imageType: Int = 0
    @State private var exportColorScheme: ColorScheme = .light
    @State private var exportScale: Int = 1

    private struct PreviewOptions: Hashable {
        let scope: ExportImageScope
        let withBackground: Bool
        let colorScheme: ColorScheme
    }

    private struct RenderOptions: Equatable {
        let preview: PreviewOptions
        let imageType: Int
        let keepEditable: Bool
        let scale: Int
    }

    private struct PNGSizeRequest: Hashable {
        let scope: ExportImageScope
        let scale: Int
    }

    private struct PNGMeasurement {
        let size: NativePngExportSize?
    }

    private var previewOptions: PreviewOptions {
        PreviewOptions(
            scope: exportScope,
            withBackground: exportWithBackground,
            colorScheme: imageType == 0 ? exportColorScheme : .light
        )
    }

    private var renderOptions: RenderOptions {
        RenderOptions(
            preview: previewOptions,
            imageType: imageType,
            keepEditable: keepEditable,
            scale: imageType == 0 ? exportScale : 1
        )
    }

    private var exportName: String {
        fileName.isEmpty ? baseFileName : fileName
    }

    private var exportCoordinatorForFile: ExcalidrawCore? {
        exportCoordinator ?? exportState.excalidrawWebCoordinator
    }

    private var isExporting: Bool {
        exportTask != nil
    }

    private var pngSizeRequest: PNGSizeRequest? {
        guard imageType == 0 else { return nil }
        return PNGSizeRequest(scope: exportScope, scale: exportScale)
    }

    private var pngSize: NativePngExportSize? {
        guard let pngSizeRequest else { return nil }
        return pngMeasurements[pngSizeRequest]?.size
    }

    private var isMeasuringPNGSize: Bool {
        guard let pngSizeRequest else { return false }
        return pngMeasurements[pngSizeRequest] == nil && failedPNGSizeRequest != pngSizeRequest
    }

    private var canStartExport: Bool {
        !isExporting && !isLoadingPreview && !isMeasuringPNGSize && pngSize?.canExport != false
    }
    
    var exportType: UTType {
        switch imageType {
            case 0:
                return keepEditable ? .excalidrawPNG : .png
            case 1:
                return keepEditable ? .excalidrawSVG : .svg
            default:
                return .image
        }
    }
    
    var body: some View {
        ShareSubViewContainer(dismiss: dismiss) {
            if #available(macOS 26.0, iOS 26.0, *) {
                GlassEffectContainer(spacing: 4) {
                    platformContent
                }
            } else {
                platformContent
            }
        }
        .task(id: previewOptions) {
            await loadPreview(options: previewOptions)
        }
        .task(id: pngSizeRequest) { [request = pngSizeRequest] in
            if let request { await measurePNGSize(request) }
        }
        .onAppear { isVisible = true }
        .onDisappear {
            isVisible = false
            exportTask?.cancel()
            exportedImage?.removeTemporaryFile()
            exportedImage = nil
            renderedOptions = nil
            pngMeasurements.removeAll()
            failedPNGSizeRequest = nil
        }
        .fileExporter(
            isPresented: $showFileExporter,
            document: exportedImage,
            contentType: exportedImage?.contentType ?? exportType,
            defaultFilename: exportedImage?.name
        ) { result in
            if case .failure(let error) = result { alertToast(error) }
        }
#if os(iOS)
        .activitySheet(item: $sharedImageURL)
#endif
    }

    @ViewBuilder
    private var platformContent: some View {
#if os(macOS)
        Center {
            content
        }
#else
        iOSContent()
#endif
    }
    
    @ViewBuilder
    private var content: some View {
        VStack(spacing: 16) {
            previewWithInfo
            fileInfoView
                .disabled(isExporting)

            actionsView
        }
#if os(macOS)
        .frame(width: macOSContentWidth)
#endif
    }
    
    
#if os(iOS)
    @ViewBuilder
    private func iOSContent() -> some View {
        NavigationStack {
            Form {
                Section {
                    exportImageSettingItems()
                        .disabled(isExporting)
                } header: {
                    VStack {
                        previewWithInfo
                            .padding(.vertical)
                        imageNameField()
                            .disabled(isExporting)
                    }
                } footer: {
                    actionsFooterView
                }
            }
            .formStyle(.grouped)
            .navigationTitle(.localizable(.tipsShareDetailExportImageTitle))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    Button {
                        dismiss()
                    } label: {
                        Image(systemSymbol: .xmark)
                    }
                }
            }
        }
//        .toolbar {
//            ToolbarItemGroup(placement: .bottomBar) {
//
//            }
//        }
    }
#endif

    private var previewWithInfo: some View {
        VStack(spacing: 4) {
            previewSection
#if os(iOS)
                .frame(height: 200)
#endif

            PNGExportInfo(
                size: pngSize,
                isMeasuring: isMeasuringPNGSize && !isLoadingPreview,
                reducedScale: renderedOptions == renderOptions ? exportedImage?.reducedScale : nil
            )
        }
        .multilineTextAlignment(.center)
    }

    @ViewBuilder
    private func thumbnailView(_ image: PlatformImage, showsProgress: Bool) -> some View {
#if os(macOS)
        let thumbnail = Image(nsImage: image)
#else
        let thumbnail = Image(uiImage: image)
#endif
        let thumbnailShape = RoundedRectangle(cornerRadius: 8, style: .continuous)
        thumbnail
            .resizable()
            .scaledToFit()
            .overlay {
                if showsProgress {
                    Rectangle().fill(.regularMaterial.opacity(0.85))
                }
            }
            .clipShape(thumbnailShape)
            .shadow(color: .black.opacity(0.18), radius: 8, y: 3)
#if os(macOS)
            .contentShape(thumbnailShape)
            .onDrag(makeDragProvider)
            .hoverCursor(canStartExport ? .grabIdle : .default)
            .allowsHitTesting(canStartExport)
            .frame(width: 200, height: 120)
#endif
    }

    @ViewBuilder
    private var previewSection: some View {
        let showsProgress = isLoadingPreview || isExporting
        ZStack {
            if let image {
                thumbnailView(image, showsProgress: showsProgress)
            }

            if showsProgress {
                VStack(spacing: 8) {
                    if case .encoding(let progress)? = pngProgress {
                        ProgressView(value: progress)
                            .frame(width: 136)
                    } else {
                        ProgressView()
                    }
                    Text(localizable: isExporting ? .archiveFilesExportingMessage : .generalLoading)
                        .foregroundStyle(.secondary)
                    if pngProgress != nil {
                        Button(.localizable(.generalButtonCancel)) { exportTask?.cancel() }
                            .buttonStyle(.bordered)
                            .controlSize(.small)
                    }
                }
            } else if hasPreviewError {
                Text(localizable: .exportImageLoadingError)
                    .foregroundStyle(.secondary)
            }
        }
#if os(macOS)
        .frame(height: macOSPreviewSectionHeight)
#endif
    }

    @ViewBuilder
    private var fileInfoView: some View {
        VStack(spacing: 12) {
            imageNameField()
            
            exportImageSettingItems()
                .controlSize(horizontalSizeClass == .compact ? .mini : .regular)
        }
        .font(horizontalSizeClass == .compact ? .footnote : .body)
        .animation(.default, value: keepEditable)
    }
    
    
    @ViewBuilder
    private func imageNameField() -> some View {
        HStack(alignment: .center, spacing: 8) {
            fileNameTextField

            if keepEditable {
                Text(".excalidraw")
                    .lineLimit(1)
                    .fixedSize()
            }

            Picker(selection: $imageType) {
                Text(".png").tag(0)
                Text(".svg").tag(1)
            } label: {
                EmptyView()
            }
            .labelsHidden()
            .pickerStyle(.menu)
            .menuIndicator(.visible)
            .modernButtonStyle(style: .glass, size: .regular, shape: .capsule)
            .fixedSize()
        }
    }

    @ViewBuilder
    private var fileNameTextField: some View {
        if #available(macOS 26.0, iOS 26.0, *) {
            TextField("", text: $fileName)
                .textFieldStyle(.plain)
                .padding(.horizontal, 12)
                .frame(height: 30)
                .glassEffect(.regular.interactive(), in: RoundedRectangle(cornerRadius: 10))
        } else {
            TextField("", text: $fileName)
                .textFieldStyle(.roundedBorder)
                .frame(height: 30)
        }
    }
    
    @ViewBuilder
    private func exportImageSettingItems() -> some View {
#if os(iOS)
        exportScopeSettingRow
        exportColorSchemeSettingRow
        exportWithBackgroundSettingRow
        exportEditableSettingRow
        exportScaleSettingRow
#else
        if #available(macOS 26.0, *) {
            macOSSettingsGrid
                .buttonSizing(.flexible)
        } else {
            macOSSettingsGrid
        }
#endif
    }

#if os(macOS)
    private var macOSSettingsGrid: some View {
        Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 8) {
            GridRow {
                Text(localizable: .exportImageScopeLabel)
                    .frame(maxWidth: .infinity, alignment: .leading)
                exportScopePicker
                    .gridColumnAlignment(.trailing)
            }
            GridRow {
                Text(localizable: .exportImagePickerColorSchemeLabel)
                exportColorSchemePicker
                    .labelsHidden()
            }
            GridRow {
                Text(localizable: .exportImageToggleWithBackground)
                exportWithBackgroundToggle
                    .labelsHidden()
            }
            GridRow {
                Text(localizable: .exportImageToggleEditable)
                exportEditableToggle
                    .labelsHidden()
            }
            GridRow {
                Text(localizable: .exportImageScaleTitle)
                exportScalePicker
            }
        }
    }
#endif

    @ViewBuilder
    private var exportScopeSettingRow: some View {
        HStack {
            Text(localizable: .exportImageScopeLabel)
            Spacer(minLength: 0)
            exportScopePicker
        }
    }

    private var exportScopePicker: some View {
        Picker(.localizable(.exportImageScopeLabel), selection: $exportScope) {
            Text(.localizable(.exportImageScopeAll)).tag(ExportImageScope.all)
            Text(.localizable(.exportImageScopeSelected)).tag(ExportImageScope.selected)
        }
        .labelsHidden()
        .pickerStyle(.segmented)
        .modernButtonStyle(style: .glass, size: .regular, shape: .capsule)
        .disabled(selectedContent.elements.isEmpty)
        .frame(width: 180, alignment: .leading)
    }

    @ViewBuilder
    private var exportColorSchemeSettingRow: some View {
        HStack {
            Text(localizable: .exportImagePickerColorSchemeLabel)

            Spacer(minLength: 0)

            exportColorSchemePicker
                .labelsHidden()
                .fixedSize()
        }
    }

    @ViewBuilder
    private var exportWithBackgroundSettingRow: some View {
        exportWithBackgroundToggle
    }

    @ViewBuilder
    private var exportEditableSettingRow: some View {
        exportEditableToggle
    }

    @ViewBuilder
    private var exportColorSchemePicker: some View {
        Picker(.localizable(.exportImagePickerColorSchemeLabel), selection: $exportColorScheme) {
            Text(.localizable(.generalColorSchemeLight)).tag(ColorScheme.light)
            Text(.localizable(.generalColorSchemeDark)).tag(ColorScheme.dark)
        }
#if os(macOS)
        .pickerStyle(.segmented)
        .frame(width: 180)
#else
        .pickerStyle(.menu)
#endif
        .modernButtonStyle(style: .glass, size: .regular, shape: .capsule)
        .disabled(imageType != 0)
    }

    @ViewBuilder
    private var exportWithBackgroundToggle: some View {
#if os(macOS)
        Toggle(.localizable(.exportImageToggleWithBackground), isOn: $exportWithBackground)
            .toggleStyle(.switch)
            .controlSize(.small)
#elseif os(iOS)
        Toggle(.localizable(.exportImageToggleWithBackground), isOn: $exportWithBackground)
            .toggleStyle(.switch)
#endif
    }

    @ViewBuilder
    private var exportEditableToggle: some View {
#if os(macOS)
        Toggle(.localizable(.exportImageToggleEditable), isOn: $keepEditable)
            .toggleStyle(.switch)
            .controlSize(.small)
#elseif os(iOS)
        Toggle(.localizable(.exportImageToggleEditable), isOn: $keepEditable)
            .toggleStyle(.switch)
#endif
    }

    @ViewBuilder
    private var exportScaleSettingRow: some View {
        HStack {
            Text(localizable: .exportImageScaleTitle)

            Spacer(minLength: 0)

            exportScalePicker
        }
    }

    private var exportScalePicker: some View {
        Picker(.localizable(.exportImageScaleTitle), selection: $exportScale) {
            Text("1x").tag(1)
            Text("2x").tag(2)
            Text("3x").tag(3)
        }
        .labelsHidden()
        .pickerStyle(.segmented)
        .modernButtonStyle(style: .glass, size: .regular, shape: .capsule)
        .frame(width: 180, alignment: .leading)
        .disabled(imageType != 0)
    }
    
    @ViewBuilder
    private var actionsView: some View {
        HStack {
            actionItems
        }
        .modernButtonStyle(style: .glass, size: .regular, shape: .capsule)
        .disabled(!canStartExport)
#if os(macOS)
        .frame(height: macOSActionsSectionHeight)
#endif
    }

    private var actionItemMaxWidth: CGFloat? {
#if os(macOS)
        .infinity
#else
        containerHorizontalSizeClass == .compact ? .infinity : nil
#endif
    }

    @ViewBuilder
    private var actionsFooterView: some View {
        if containerHorizontalSizeClass == .compact {
            VStack {
                actionItems
            }
            .modernButtonStyle(style: .glass)
            .disabled(!canStartExport)
        } else {
            HStack {
                Spacer()
                HStack {
                    actionItems
                }
                .modernButtonStyle(style: .glass)
                .disabled(!canStartExport)
            }
        }
    }

    private enum ExportAction {
        case copy, save, share
    }

    private var actionItems: some View {
        SwiftUI.Group {
            Button {
                performExport(.copy)
            } label: {
                Label(
                    .localizable(copied ? .exportActionCopied : .exportActionCopy),
                    systemSymbol: copied ? .checkmark : .clipboard
                )
                .padding(.horizontal, 6)
                .frame(maxWidth: actionItemMaxWidth)
            }
            .disabled(copied)

            Button {
                performExport(.save)
            } label: {
                Label(.localizable(.exportActionSave), systemSymbol: .squareAndArrowDown)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 1)
                    .frame(maxWidth: actionItemMaxWidth)
            }

            Button {
                performExport(.share)
            } label: {
                Label(.localizable(.exportActionShare), systemSymbol: .squareAndArrowUp)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 1)
                    .frame(maxWidth: actionItemMaxWidth)
            }
#if os(macOS)
            .background {
                SharingsPicker(isPresented: $showShare, sharingItems: exportedImage.map { [$0.url] } ?? [])
            }
#endif
        }
    }

    @MainActor
    private func measurePNGSize(_ request: PNGSizeRequest) async {
        guard !Task.isCancelled, request == pngSizeRequest else { return }
        failedPNGSizeRequest = nil
        guard pngMeasurements[request] == nil else { return }
        let content = request.scope == .all ? allContent : selectedContent
        let coordinator = exportCoordinatorForFile
        do {
            let size = try await coordinator?.measureNativePngExport(elements: content.elements, scale: request.scale)
            guard !Task.isCancelled, request == pngSizeRequest else { return }
            pngMeasurements[request] = PNGMeasurement(size: size)
        } catch {
            guard !Task.isCancelled, request == pngSizeRequest else { return }
            coordinator?.logger.debug("PNG size preflight failed: \(error)")
            failedPNGSizeRequest = request
        }
    }

    @MainActor
    private func loadPreview(options: PreviewOptions) async {
        guard !Task.isCancelled else { return }
        if isPreview {
            image = .init(named: "Layout-Inspector-Floating")
            isLoadingPreview = false
            return
        }

        isLoadingPreview = true
        hasPreviewError = false

        do {
            guard let coordinator = exportCoordinatorForFile else {
                throw CocoaError(.fileReadUnknown)
            }
            let content = options.scope == .all ? allContent : selectedContent
            let output = try await coordinator.renderElementsPNG(
                elements: content.elements,
                files: content.files,
                withBackground: options.withBackground,
                colorScheme: options.colorScheme,
                previewMaxDimension: 512,
                viewBackgroundColor: viewBackgroundColor
            )
            try Task.checkCancellation()
            guard let preview = PlatformImage(data: output.data) else {
                throw CocoaError(.coderReadCorrupt)
            }
            image = preview
            isLoadingPreview = false
        } catch {
            guard !Task.isCancelled else { return }
            image = nil
            isLoadingPreview = false
            hasPreviewError = true
        }
    }

    @MainActor
    private func performExport(_ action: ExportAction) {
        let options = renderOptions
        startExport(options: options, name: exportName) { result in
            do {
                let output = try result.get()
                switch action {
                    case .copy:
                        try copyImage(output.readData(), isPNG: options.imageType == 0)
                    case .save:
                        showFileExporter = true
                    case .share:
#if os(macOS)
                        showShare = true
#else
                        sharedImageURL = output.url
#endif
                }
            } catch is CancellationError {
                return
            } catch {
                alertToast(error)
            }
        }
    }

    @MainActor
    @discardableResult
    private func startExport(
        options: RenderOptions,
        name: String,
        completion: @escaping @MainActor (Result<ExportedImageFile, Error>) -> Void
    ) -> Task<Void, Never>? {
        guard isVisible, canStartExport, options == renderOptions, name == exportName else {
            completion(.failure(CancellationError()))
            return nil
        }
        let allowLargeScene = pngSize?.allowsLargeScene == true
        let task = Task { @MainActor in
            let result: Result<ExportedImageFile, Error>
            do {
                result = .success(try await prepareOutput(options: options, name: name, allowLargeScene: allowLargeScene))
            } catch {
                result = .failure(Task.isCancelled ? CancellationError() : error)
            }
            pngProgress = nil
            exportTask = nil
            completion(result)
        }
        exportTask = task
        return task
    }

    @MainActor
    private func prepareOutput(options: RenderOptions, name: String, allowLargeScene: Bool) async throws -> ExportedImageFile {
        try Task.checkCancellation()
        if let exportedImage, renderedOptions == options {
            let renamed = try exportedImage.renamed(to: name)
            self.exportedImage = renamed
            return renamed
        }

        let content = options.preview.scope == .all ? allContent : selectedContent
        let output = try await exportState.exportExcalidrawElementsToImage(
            elements: content.elements,
            files: content.files,
            coordinator: exportCoordinatorForFile,
            type: options.imageType == 0 ? .png : .svg,
            name: name,
            embedScene: options.keepEditable,
            withBackground: options.preview.withBackground,
            colorScheme: options.preview.colorScheme,
            exportScale: options.scale,
            viewBackgroundColor: viewBackgroundColor,
            allowLargeScene: allowLargeScene,
            nativePNGProgress: { pngProgress = $0 }
        )
        guard !Task.isCancelled else {
            output.removeTemporaryFile()
            throw CancellationError()
        }
        exportedImage?.removeTemporaryFile()
        exportedImage = output
        renderedOptions = options
        return output
    }

    @MainActor
    private func copyImage(_ data: Data, isPNG: Bool) throws {
        if isPNG {
#if os(macOS)
            let pasteboard = NSPasteboard.general
            pasteboard.clearContents()
            guard pasteboard.setData(data, forType: .png) else {
                throw CocoaError(.fileWriteUnknown)
            }
#else
            UIPasteboard.general.setData(data, forPasteboardType: UTType.png.identifier)
#endif
        } else {
            guard let svg = String(data: data, encoding: .utf8) else {
                throw CocoaError(.coderReadCorrupt)
            }
#if os(macOS)
            let pasteboard = NSPasteboard.general
            pasteboard.clearContents()
            guard pasteboard.writeObjects([svg as NSString]) else {
                throw CocoaError(.fileWriteUnknown)
            }
#else
            UIPasteboard.general.setObjects([svg as NSString])
#endif
        }

        withAnimation {
            copied = true
        }
        Timer.scheduledTimer(withTimeInterval: 2, repeats: false) { _ in
            withAnimation {
                copied = false
            }
        }
    }

#if os(macOS)
    @MainActor
    private func makeDragProvider() -> NSItemProvider {
        let options = renderOptions
        let name = exportName
        let provider = NSItemProvider()
        provider.suggestedName = name
        provider.registerFileRepresentation(
            forTypeIdentifier: exportType.identifier,
            fileOptions: [],
            visibility: .all
        ) { completion in
            let progress = Progress(totalUnitCount: 1)
            Task { @MainActor in
                guard !progress.isCancelled else {
                    completion(nil, false, CancellationError())
                    return
                }
                let task = startExport(options: options, name: name) { result in
                    switch result {
                        case .success(let output):
                            progress.completedUnitCount = 1
                            completion(output.url, false, nil)
                        case .failure(let error):
                            completion(nil, false, error)
                    }
                }
                progress.cancellationHandler = { task?.cancel() }
                if progress.isCancelled { task?.cancel() }
            }
            return progress
        }
        return provider
    }
#endif
}

private struct PNGExportInfo: View {
    let size: NativePngExportSize?
    let isMeasuring: Bool
    let reducedScale: Double?

    var body: some View {
        VStack(spacing: 2) {
            Text(verbatim: " ")
                .lineLimit(1, reservesSpace: true)
                .hidden()
                .accessibilityHidden(true)
                .frame(maxWidth: .infinity)
                .overlay {
                    if let size {
                        HStack(spacing: 6) {
                            Text(verbatim: "\(size.width.formatted()) × \(size.height.formatted()) px")
                                .monospacedDigit()
                                .foregroundStyle(.secondary)
                            if size.isLarge {
                                Text(String(localized: "exportImageLargePNG", defaultValue: "Large PNG"))
                                    .foregroundStyle(.orange)
                            }
                        }
                        .lineLimit(1)
                    } else if isMeasuring {
                        ProgressView()
                            .controlSize(.small)
                            .accessibilityLabel(Text(localizable: .generalLoading))
                    }
                }

            if size?.canExport == false {
                Text(String(
                    localized: "exportImagePNGSizeLimitHint",
                    defaultValue: "PNG exceeds the size limit. Try a lower scale or a smaller selection."
                ))
                .foregroundStyle(.orange)
                .fixedSize(horizontal: false, vertical: true)
            } else if let reducedScale {
                let formattedScale = reducedScale.formatted(.number.precision(.fractionLength(0...3)))
                Text(String(
                    localized: "exportImageReducedPNGScale",
                    defaultValue: "PNG was exported at \(formattedScale)× to fit the image size limit."
                ))
                .foregroundStyle(.secondary)
                .monospacedDigit()
                .fixedSize(horizontal: false, vertical: true)
            }
        }
        .font(.footnote)
    }
}

// no permission
class ExcalidrawFileWrapper: FileWrapper {
    var isImage: Bool
    
    init(url: URL, isImage: Bool, options: FileWrapper.ReadingOptions = []) throws {
        self.isImage = isImage
        try super.init(url: url, options: options)
    }
    
    required init?(coder inCoder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }
    
    override func write(to url: URL, options: FileWrapper.WritingOptions = [], originalContentsURL: URL?) throws {
        var lastComponent = url.lastPathComponent
        let pattern = "(\\.excalidraw)(?=.*\\.excalidraw)"
        if let regex = try? NSRegularExpression(pattern: pattern) {
            let range = NSRange(location: 0, length: lastComponent.utf16.count)
            // 替换掉中间的 ".excalidraw"
            lastComponent = regex.stringByReplacingMatches(in: lastComponent, options: [], range: range, withTemplate: "")
        }
        let newURL = url.deletingLastPathComponent().appendingPathComponent(lastComponent, conformingTo: .fileURL)
        try super.write(
            to: newURL,
            options: options,
            originalContentsURL: originalContentsURL
        )
    }
}

#if DEBUG
private struct ExportImagePreviewView: View {
    var body: some View {
        ZStack {
            Text("Hello Export Image View")
        }
        .sheet(isPresented: .constant(true)) {
            if #available(macOS 13.0, *) {
                NavigationStack {
                    ExportImageView(file: .preview)
                        .environment(ExportState())
                }
            }
        }
    }
}


#Preview {
    ExportImagePreviewView()
}
#endif
