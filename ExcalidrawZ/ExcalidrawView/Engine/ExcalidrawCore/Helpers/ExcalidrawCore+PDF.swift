//
//  ExcalidrawCore+PDF.swift
//  ExcalidrawZ
//
//  Created by Claude on 2025/11/17.
//

import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers
import WebKit

#if canImport(PDFKit)
import PDFKit
#endif

extension ExcalidrawCore {
    private enum PDFImportError: LocalizedError {
        case invalidDocument
        case pageRenderingFailed
        case tiledImagesTooLarge

        var errorDescription: String? {
            switch self {
                case .invalidDocument:
                    String(localized: "The PDF could not be opened.")
                case .pageRenderingFailed:
                    String(localized: "A page of the PDF could not be rendered.")
                case .tiledImagesTooLarge:
                    String(localized: "The PDF is too large to insert as page images. Try PDF Viewer mode or split the PDF into smaller files.")
            }
        }
    }

    @MainActor
    func insertPDF(
        _ pdfData: Data,
        mode: PDFInsertMode,
        direction: String,
        itemsPerLine: Int?,
        sceneX: Double,
        sceneY: Double
    ) async throws {
        switch mode {
            case .viewer:
                _ = try await loadPDF(pdfData: pdfData, x: sceneX, y: sceneY)
            case .tiled:
                _ = try await loadPDFAsTiledImages(
                    pdfData: pdfData, direction: direction, itemsPerLine: itemsPerLine
                )
        }
    }

    /// Load PDF file into Excalidraw canvas
    /// - Parameters:
    ///   - pdfData: PDF file data (will be converted to ArrayBuffer)
    ///   - x: X position on canvas (default: 0)
    ///   - y: Y position on canvas (default: 0)
    ///   - width: PDF viewer width (default: 600)
    ///   - height: PDF viewer height (default: 800)
    ///   - totalPages: Total page count (optional, will auto-detect from PDF if not provided)
    /// - Returns: File ID of the inserted PDF
    @MainActor
    func loadPDF(
        pdfData: Data,
        x: Double = 0,
        y: Double = 0,
        width: Double = 600,
        height: Double = 800,
        totalPages: Int? = nil
    ) async throws -> String {
        // Get page count from PDF if not provided
        let pageCount: Int
        if let providedPages = totalPages {
            pageCount = providedPages
        } else {
            #if canImport(PDFKit)
            if let pdfDocument = PDFDocument(data: pdfData) {
                pageCount = pdfDocument.pageCount
            } else {
                pageCount = 1 // Fallback if PDF parsing fails
            }
            #else
            pageCount = 1 // Fallback for platforms without PDFKit
            #endif
        }

        let result = try await webView.callAsyncJavaScript(
            """
            const binary = atob(pdfBase64);
            const bytes = new Uint8Array(binary.length);
            for (let i = 0; i < bytes.length; i++) {
                bytes[i] = binary.charCodeAt(i);
            }
            return await window.excalidrawZHelper.loadPDFViewer(bytes.buffer, options);
            """,
            arguments: [
                "pdfBase64": pdfData.base64EncodedString(),
                "options": ["x": x, "y": y, "width": width, "height": height, "totalPages": pageCount]
            ],
            contentWorld: .page
        )
        return result as? String ?? ""
    }

    /// Load PDF as tiled images on Excalidraw canvas
    /// - Parameters:
    ///   - pdfData: PDF file data
    ///   - imageWidth: Width of each page image (default: 400)
    ///   - direction: Layout direction - "vertical" or "horizontal" (default: "vertical")
    ///   - itemsPerLine: Number of items per row/column before wrapping (default: nil for unlimited)
    /// - Returns: Array of image file IDs
    @MainActor
    func loadPDFAsTiledImages(
        pdfData: Data,
        imageWidth: Double = 400,
        direction: String = "vertical",
        itemsPerLine: Int? = nil
    ) async throws -> [String] {
        #if canImport(PDFKit)
        guard let pdfDocument = PDFDocument(data: pdfData), pdfDocument.pageCount > 0 else {
            throw PDFImportError.invalidDocument
        }

        // The Web helper inserts all pages together and retains their contents
        // in the scene. Bound the payload before sending it to either process.
        #if os(iOS)
        let byteLimit = 64 * 1024 * 1024
        #else
        let byteLimit = 128 * 1024 * 1024
        #endif
        var remainingBytes = byteLimit
        var pages: [[String: Any]] = []
        for pageIndex in 0..<pdfDocument.pageCount {
            try Task.checkCancellation()
            let pageData: [String: Any] = try autoreleasepool {
                guard let page = pdfDocument.page(at: pageIndex) else {
                    throw PDFImportError.pageRenderingFailed
                }
                let (png, height) = try renderPDFPage(page, imageWidth: imageWidth)
                let encodedBytes = ((png.count + 2) / 3) * 4
                guard encodedBytes <= remainingBytes else {
                    throw PDFImportError.tiledImagesTooLarge
                }
                remainingBytes -= encodedBytes
                return [
                    "imageData": png.base64EncodedString(),
                    "width": imageWidth,
                    "height": height
                ]
            }
            pages.append(pageData)
        }

        var options: [String: Any] = ["direction": direction]
        if let itemsPerLine {
            options["itemsPerLine"] = itemsPerLine
        }

        try Task.checkCancellation()
        let result = try await webView.callAsyncJavaScript(
            "return await window.excalidrawZHelper.loadPDFTiles(pages, options);",
            arguments: ["pages": pages, "options": options],
            contentWorld: .page
        )
        return result as? [String] ?? []
        #else
        throw NSError(domain: "ExcalidrawCore", code: -1, userInfo: [NSLocalizedDescriptionKey: "PDFKit not available on this platform"])
        #endif
    }

    #if canImport(PDFKit)
    private func renderPDFPage(_ page: PDFPage, imageWidth: Double) throws -> (Data, Double) {
        let bounds = page.bounds(for: .mediaBox)
        let imageHeight = imageWidth * (bounds.height / bounds.width)
        guard bounds.width.isFinite, bounds.height.isFinite,
              bounds.width > 0, bounds.height > 0,
              imageWidth.isFinite, imageHeight.isFinite,
              imageWidth > 0, imageHeight > 0 else {
            throw PDFImportError.pageRenderingFailed
        }

        // Keep unusually long pages from allocating an oversized bitmap.
        // Use the original aspect ratio for the element on the canvas.
        let renderScale = min(2, 4096 / max(imageWidth, imageHeight))
        let width = Int(max(1, ceil(imageWidth * renderScale)))
        let height = Int(max(1, ceil(imageHeight * renderScale)))
        guard let context = CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue
        ) else {
            throw PDFImportError.pageRenderingFailed
        }
        context.setFillColor(CGColor(gray: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        context.interpolationQuality = .high
        let scale = min(Double(width) / bounds.width, Double(height) / bounds.height)
        context.scaleBy(x: scale, y: scale)
        page.draw(with: .mediaBox, to: context)

        let data = NSMutableData()
        guard let image = context.makeImage(),
              let destination = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil) else {
            throw PDFImportError.pageRenderingFailed
        }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else { throw PDFImportError.pageRenderingFailed }
        return (data as Data, imageHeight)
    }
    #endif
}
