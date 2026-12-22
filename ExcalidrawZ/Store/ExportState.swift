//
//  AppStore.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/7/25.
//

import Observation
import SwiftUI
import WebKit
import Combine
import Logging
import UniformTypeIdentifiers

import ChocofordUI

struct ExportedImageFile {
    let name: String
    let url: URL
    let contentType: UTType
    let temporaryDirectory: URL
    let reducedScale: Double?

    static func sanitizedName(_ name: String) -> String {
        let cleanName = name.trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "/", with: "-")
            .replacingOccurrences(of: "\0", with: "-")
        return cleanName.isEmpty ? String(localizable: .generalUntitled) : cleanName
    }

    static func makeTemporaryDirectory() throws -> URL {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        return directory
    }

    func renamed(to requestedName: String) throws -> ExportedImageFile {
        let filename = Self.sanitizedName(requestedName)
        guard filename != name else { return self }

        let directory = try Self.makeTemporaryDirectory()
        let destination = directory.appendingPathComponent(filename, conformingTo: contentType)
        do {
            try FileManager.default.moveItem(at: url, to: destination)
        } catch {
            try? FileManager.default.removeItem(at: directory)
            throw error
        }
        removeTemporaryFile()
        return ExportedImageFile(
            name: filename, url: destination, contentType: contentType, temporaryDirectory: directory, reducedScale: reducedScale
        )
    }

    func readData() throws -> Data {
        try Data(contentsOf: url, options: .mappedIfSafe)
    }

    func removeTemporaryFile() {
        try? FileManager.default.removeItem(at: temporaryDirectory)
    }
}

extension ExportedImageFile: FileDocument {
    static var readableContentTypes: [UTType] { [] }
    static var writableContentTypes: [UTType] { [.excalidrawPNG, .png, .excalidrawSVG, .svg] }

    init(configuration: ReadConfiguration) throws {
        throw CocoaError(.fileReadUnknown)
    }

    func fileWrapper(configuration: WriteConfiguration) throws -> FileWrapper {
        let filename = url.lastPathComponent
        guard !filename.isEmpty else { throw CocoaError(.fileWriteInvalidFileName) }
        let wrapper = try FileWrapper(regularFileWithContents: readData())
        wrapper.preferredFilename = filename
        return wrapper
    }
}

@Observable
final class ExportState {
    let logger = Logger(label: "ExportState")
    enum Status {
        case notRequested
        case loading
        case finish
    }
    
    var excalidrawWebCoordinator: ExcalidrawCanvasView.Coordinator?
    var excalidrawCollaborationWebCoordinator: ExcalidrawCanvasView.Coordinator?
    
    var status: Status = .notRequested
    var download: WKDownload?
    var url: URL?
    
    enum ExportType {
        case image, file
    }
    
    func requestExport(type: ExportType) async throws {
        guard let excalidrawWebCoordinator else {
            struct WebCoordinatorNotReadyError: Error {}
            throw WebCoordinatorNotReadyError()
        }
        switch type {
            case .image:
                  try await excalidrawWebCoordinator.exportPNG()
            case .file:
                break
        }
    }
    
    func beginExport(url: URL, download: WKDownload) {
        self.logger.info("Begin export <url: \(url)>")
        self.status = .loading
        self.url = url
        self.download = download
    }
    
    func finishExport(download: WKDownload) {
        if download == self.download {
            self.logger.info("Finish export")
            self.status = .finish
        }
    }
    
    enum ImageType {
        case png
        case svg
    }
    
    func exportCurrentFileToImage(
        type: ImageType,
        embedScene: Bool,
        withBackground: Bool,
        colorScheme: ColorScheme,
        exportScale: Int = 1
    ) async throws -> ExportedImageFile {
        let dbFile = await self.excalidrawWebCoordinator?.parent?.file
        let collaborationFile = await self.excalidrawCollaborationWebCoordinator?.parent?.file
        
        guard let file = dbFile ?? collaborationFile else {
            struct NoFileError: LocalizedError {
                var errorDescription: String? {
                    "Miss current file"
                }
            }
            throw NoFileError()
        }
        return try await exportExcalidrawElementsToImage(
            elements: file.elements,
            type: type,
            name: file.name ?? String(localizable: .generalUntitled),
            embedScene: embedScene,
            withBackground: withBackground,
            colorScheme: colorScheme,
            exportScale: exportScale
        )
    }
    
    func exportExcalidrawElementsToImage(
        elements: [ExcalidrawElement],
        files: [String: ExcalidrawFile.ResourceFile]? = nil,
        coordinator: ExcalidrawCore? = nil,
        type: ImageType,
        name: String,
        embedScene: Bool,
        withBackground: Bool,
        colorScheme: ColorScheme,
        exportScale: Int = 1,
        viewBackgroundColor: String? = nil,
        allowLargeScene: Bool = false,
        nativePNGProgress: NativePngExportBridge.ProgressHandler? = nil
    ) async throws -> ExportedImageFile {
        guard let coordinator = coordinator ?? excalidrawWebCoordinator else {
            struct NoWebCoordinatorError: LocalizedError {
                var errorDescription: String? {
                    "Miss web coordinator"
                }
            }
            throw NoWebCoordinatorError()
        }
        
        try Task.checkCancellation()
        let contentType: UTType = switch type {
            case .png: embedScene ? .excalidrawPNG : .png
            case .svg: embedScene ? .excalidrawSVG : .svg
        }
        let directory = try ExportedImageFile.makeTemporaryDirectory()
        let filename = ExportedImageFile.sanitizedName(name)
        let url = directory.appendingPathComponent(filename, conformingTo: contentType)

        do {
            if case .png = type, let nativePNGProgress,
               try await coordinator.exportNativePngIfSupported(
                   elements: elements, files: files, embedScene: embedScene, withBackground: withBackground,
                   viewBackgroundColor: viewBackgroundColor, colorScheme: colorScheme, scale: exportScale,
                   allowLargeScene: allowLargeScene,
                   to: url, onProgress: nativePNGProgress
               ) {
                return ExportedImageFile(
                    name: filename, url: url, contentType: contentType, temporaryDirectory: directory, reducedScale: nil
                )
            }

            let imageData: Data
            let reducedScale: Double?
            switch type {
                case .png:
                    let result = try await coordinator.renderElementsPNG(
                        elements: elements, files: files, embedScene: embedScene, withBackground: withBackground,
                        colorScheme: colorScheme, exportScale: exportScale, viewBackgroundColor: viewBackgroundColor
                    )
                    imageData = result.data
                    reducedScale = result.reducedScale
                case .svg:
                    imageData = try await coordinator.exportElementsToSVGData(
                        elements: elements, files: files, embedScene: embedScene, withBackground: withBackground,
                        colorScheme: colorScheme
                    )
                    reducedScale = nil
            }
            try Task.checkCancellation()
            try imageData.write(to: url)
            return ExportedImageFile(
                name: filename, url: url, contentType: contentType, temporaryDirectory: directory, reducedScale: reducedScale
            )
        } catch {
            try? FileManager.default.removeItem(at: directory)
            throw error
        }
    }
}
