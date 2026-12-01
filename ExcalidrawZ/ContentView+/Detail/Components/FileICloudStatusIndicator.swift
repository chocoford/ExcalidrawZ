//
//  FileICloudStatusIndicator.swift
//  ExcalidrawZ
//
//  Created by Chocoford on 1/3/26.
//

import SwiftUI

@MainActor
struct FileICloudStatusIndicator: View {
    var file: FileState.ActiveFile

    @ViewBuilder
    var body: some View {
        switch file {
            case .cloudStorageFile(let reference):
                CloudStorageDocumentSyncIndicator(reference: reference)

            default:
                FileStatusProvider(file: file) { fileStatus in
                    iCloudStatusContent(fileStatus?.iCloudStatus)
                        .symbolRenderingMode(.multicolor)
                        .animation(.smooth, value: fileStatus?.iCloudStatus)
                }
        }
    }

    // Ready files have no badge, whether they are local or downloaded from iCloud.
    private func iCloudStatusContent(_ status: ICloudFileStatus?) -> some View {
        ZStack {
            if #available(macOS 26.0, iOS 26.0, *) {
                switch status {
                    case .notDownloaded:
                        Image(systemSymbol: .icloudAndArrowDown)
                            .drawOnAppear(options: .speed(2))
                    case .downloading(let progress):
                        downloadProgress(progress)
                    case .outdated:
                        Image(systemName: "icloud.dashed")
                    case .loading:
                        ProgressView()
                    case .local, .downloaded:
                        EmptyView()
                    case .uploading:
                        Image(systemSymbol: .icloudAndArrowUp)
                            .drawOnAppear(options: .speed(2))
                    case .conflict:
                        Image(systemSymbol: .xmarkIcloud)
                            .drawOnAppear(options: .speed(2))
                    case .error(_):
                        Image(systemSymbol: .exclamationmarkTriangle)
                            .symbolEffect(.drawOn, options: .speed(2), isActive: {
                                if case .error = status {
                                    return true
                                }
                                return false
                            }())
                    default:
                        EmptyView()
                }
            } else {
                switch status {
                    case .notDownloaded:
                        Image(systemSymbol: .icloudAndArrowDown)
                    case .downloading(let progress):
                        downloadProgress(progress)
                    case .outdated:
                        Image(systemName: "icloud.dashed")
                    case .loading:
                        ProgressView()
                    case .local, .downloaded:
                        EmptyView()
                    case .uploading:
                        Image(systemSymbol: .icloudAndArrowUp)
                    case .conflict:
                        Image(systemSymbol: .xmarkIcloud)
                    case .error(_):
                        Image(systemSymbol: .exclamationmarkTriangle)
                    default:
                        EmptyView()
                }
            }
        }
    }

    @ViewBuilder
    private func downloadProgress(_ progress: Double?) -> some View {
        if let progress {
            CircularProgressIndicator(progress: progress, size: 16)
        } else {
            ProgressView()
                .controlSize(.mini)
                .accessibilityLabel(Text(.localizable(.cloudStorageStatusDownloading)))
        }
    }
}
