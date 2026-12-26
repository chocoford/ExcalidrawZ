//
//  FileICloudStatusIndicator.swift
//  ExcalidrawZ
//
//  Created by Chocoford on 1/3/26.
//

import SFSafeSymbols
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
                    let status = indicatorStatus(fileStatus)
                    iCloudStatusContent(status)
                        .symbolRenderingMode(.multicolor)
                        .animation(.smooth, value: status)
                }
        }
    }

    private func indicatorStatus(_ fileStatus: FileStatus?) -> ICloudFileStatus? {
        guard let fileStatus else { return nil }
        switch fileStatus.iCloudStatus {
            case .notDownloaded, .downloading:
                return fileStatus.iCloudStatus
            default:
                if case .inaccessible(let message) = fileStatus.contentAvailability { return .error(message) }
                return fileStatus.iCloudStatus
        }
    }

    @ViewBuilder
    private func iCloudStatusContent(_ status: ICloudFileStatus?) -> some View {
        switch status {
            case .notDownloaded:
                statusIcon(.icloudAndArrowDown)
                    .accessibilityLabel(Text(.localizable(.fileStatusDescriptionNeedsDownload)))
            case .downloading(let progress):
                downloadProgress(progress)
            case .outdated:
                Image(systemName: "icloud.dashed")
            case .loading:
                ProgressView()
            case .uploading:
                statusIcon(.icloudAndArrowUp)
            case .conflict:
                statusIcon(.xmarkIcloud)
            case .error(let message):
                Image(systemSymbol: .exclamationmarkTriangle)
                    .foregroundStyle(.orange)
                    .accessibilityLabel(Text(message))
                    .help(message)
            default:
                EmptyView()
        }
    }

    @ViewBuilder
    private func statusIcon(_ symbol: SFSymbol) -> some View {
        if #available(macOS 26.0, iOS 26.0, *) {
            Image(systemSymbol: symbol).drawOnAppear(options: .speed(2))
        } else {
            Image(systemSymbol: symbol)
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
