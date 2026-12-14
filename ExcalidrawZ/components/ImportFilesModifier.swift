//
//  ImportFilesModifier.swift
//  ExcalidrawZ
//

import SwiftUI

struct ImportFilesModifier: ViewModifier {
    @Environment(FileState.self) private var fileState
    @Binding var isPresented: Bool
    var linkedDestination: FileState.ActiveGroup?

    func body(content: Content) -> some View {
        content
            .fileImporterWithAlert(
                isPresented: $isPresented,
                allowedContentTypes: [
                    .excalidrawFile, .excalidrawPNG, .excalidrawSVG, .png, .svg
                ] + (linkedDestination == nil ? [.folder] : []),
                allowsMultipleSelection: true
            ) { urls in
                if let linkedDestination {
                    try await fileState.importDrawings(urls, into: linkedDestination)
                } else if AppPreference.showsMyFiles {
                    NotificationCenter.default.post(name: .shouldHandleImport, object: urls)
                }
            }
    }
}
