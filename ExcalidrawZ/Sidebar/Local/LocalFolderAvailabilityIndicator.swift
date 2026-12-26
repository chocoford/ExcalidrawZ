import CoreData
import Observation
import SFSafeSymbols
import SwiftUI
import SwiftyAlert

extension Notification.Name {
    static let localFolderAvailabilityDidChange = Notification.Name("localFolderAvailabilityDidChange")
}

@MainActor
@Observable
final class LocalFolderDownloadState {
    static let shared = LocalFolderDownloadState()

    private(set) var statuses: [NSManagedObjectID: ICloudFileStatus] = [:]
    @ObservationIgnored private var monitors: [NSManagedObjectID: Task<Void, Never>] = [:]
    @ObservationIgnored private var requests: Set<NSManagedObjectID> = []

    func refresh(_ folderID: NSManagedObjectID) async {
        guard monitors[folderID] == nil, !requests.contains(folderID) else { return }
        do {
            let result = try await LinkedFolderDirectoryLoader.shared.downloadStatus(for: folderID)
            guard !Task.isCancelled, monitors[folderID] == nil, !requests.contains(folderID) else { return }
            if result.status == .notDownloaded || result.status == .outdated {
                setStatus(result.status, for: folderID)
                try await download(folderID)
                return
            }
            let wasWaiting = statuses[folderID] == .notDownloaded || statuses[folderID]?.isInProgress == true
            setStatus(result.status, for: folderID)
            if result.status.isInProgress {
                monitor(folderID, justRequested: false)
            } else if wasWaiting, result.status.isAvailable {
                await refreshDownloadedFolder(folderID, url: result.url)
            }
        } catch {
            guard !Task.isCancelled, monitors[folderID] == nil, !requests.contains(folderID) else { return }
            handleAutomaticCheckFailure(error, for: folderID)
        }
    }

    func notePending(_ status: ICloudFileStatus, for folderID: NSManagedObjectID) async {
        guard !Task.isCancelled, monitors[folderID] == nil, !requests.contains(folderID) else { return }
        setStatus(status, for: folderID)
        if status == .notDownloaded {
            do {
                try await download(folderID)
            } catch is CancellationError {
                return
            } catch {
                guard !Task.isCancelled, monitors[folderID] == nil, !requests.contains(folderID) else { return }
                handleAutomaticCheckFailure(error, for: folderID)
            }
        } else if status.isInProgress {
            monitor(folderID, justRequested: false)
        }
    }

    func download(_ folderID: NSManagedObjectID) async throws {
        guard monitors[folderID] == nil, requests.insert(folderID).inserted else { return }
        defer { requests.remove(folderID) }
        let result = try await LinkedFolderDirectoryLoader.shared.downloadStatus(for: folderID, requestDownload: true)
        setStatus(result.status, for: folderID)
        if result.status.isInProgress {
            monitor(folderID, justRequested: true)
        } else if result.status.isAvailable {
            await refreshDownloadedFolder(folderID, url: result.url)
        }
    }

    private func monitor(_ folderID: NSManagedObjectID, justRequested: Bool) {
        monitors[folderID] = Task {
            defer { monitors[folderID] = nil }
            do {
                var graceChecks = justRequested ? 8 : 0
                var statusLookupRetries = 4
                while !Task.isCancelled {
                    try await Task.sleep(for: .milliseconds(750))
                    let result: (status: ICloudFileStatus, url: URL)
                    do {
                        result = try await LinkedFolderDirectoryLoader.shared.downloadStatus(for: folderID)
                    } catch where statusLookupRetries > 0 && LocalFolder.isReadPermissionDenied(error) {
                        statusLookupRetries -= 1
                        continue
                    }
                    statusLookupRetries = 4
                    // iCloud can take a few seconds to report a newly queued request.
                    if graceChecks > 0, result.status == .notDownloaded || result.status == .outdated {
                        graceChecks -= 1
                        continue
                    }
                    graceChecks = 0
                    setStatus(result.status, for: folderID)
                    if result.status.isInProgress { continue }
                    if result.status.isAvailable {
                        await refreshDownloadedFolder(folderID, url: result.url)
                    }
                    return
                }
            } catch is CancellationError {
                return
            } catch {
                handleAutomaticCheckFailure(error, for: folderID)
            }
        }
    }

    private func handleAutomaticCheckFailure(_ error: Error, for folderID: NSManagedObjectID) {
#if os(iOS)
        if LocalFolder.isReadPermissionDenied(error) {
            // A passive metadata lookup can fail while File Provider is materializing a child folder.
            if case .downloading = statuses[folderID] { setStatus(.notDownloaded, for: folderID) }
            return
        }
#endif
        setStatus(.error(error.localizedDescription), for: folderID)
    }

    private func setStatus(_ status: ICloudFileStatus, for folderID: NSManagedObjectID) {
        let displayStatus: ICloudFileStatus? = status == .local || status == .downloaded ? nil : status
        guard statuses[folderID] != displayStatus else { return }
        statuses[folderID] = displayStatus
    }

    private func refreshDownloadedFolder(_ folderID: NSManagedObjectID, url: URL) async {
        try? await LocalFolder.refreshImmediateChildren(of: folderID)
        await LinkedFolderIndexState.configureFromPersistence()
        await LinkedFolderIndex.shared.invalidate([url], recursively: true)
        NotificationCenter.default.post(name: .localFolderAvailabilityDidChange, object: folderID)
    }
}

@MainActor
struct LocalFolderAvailabilityIndicator: View {
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.alertToast) private var alertToast

    let folder: LocalFolder
    var showsDownloadButton = false

    @State private var downloads = LocalFolderDownloadState.shared
    @State private var refreshRevision = 0
    private var status: ICloudFileStatus? { downloads.statuses[folder.objectID] }

    var body: some View {
        ZStack {
            switch status {
                case .notDownloaded, .outdated:
                    if showsDownloadButton {
                        HStack(spacing: 8) {
                            if status == .notDownloaded {
                                Text(.localizable(.fileStatusDescriptionNeedsDownload))
                                    .foregroundStyle(.secondary)
                            }
                            Button {
                                Task {
                                    do { try await downloads.download(folder.objectID) }
                                    catch { alertToast(error) }
                                }
                            } label: {
                                Label(.localizable(.generalButtonDownload), systemSymbol: .icloudAndArrowDown)
                            }
                            .buttonStyle(.bordered)
                        }
                        .padding(.vertical, 8)
                    } else {
                        statusIcon(.icloudAndArrowDown, label: String(localizable: .fileStatusDescriptionNeedsDownload))
                    }
                case .downloading:
                    if showsDownloadButton {
                        ProgressView { Text(.localizable(.cloudStorageStatusDownloading)) }
                            .controlSize(.small)
                            .padding(.vertical, 8)
                    } else {
                        ProgressView()
                            .controlSize(.mini)
                            .frame(width: 16, height: 16)
                            .accessibilityLabel(Text(.localizable(.cloudStorageStatusDownloading)))
                    }
                case .error(let message):
                    if showsDownloadButton {
                        Label(message, systemSymbol: .exclamationmarkTriangle)
                            .font(.callout)
                            .foregroundStyle(.secondary)
                            .padding(8)
                    } else {
                        statusIcon(.exclamationmarkTriangle, label: message)
                    }
                default:
                    EmptyView()
            }
        }
        .task(id: monitorID) {
            guard scenePhase == .active else { return }
            await downloads.refresh(folder.objectID)
        }
        .onReceive(NotificationCenter.default.publisher(for: .linkedFolderContentsDidChange)) { notification in
            if LinkedFolderIndexState.affects(notification, folderURL: folder.url) { refreshRevision &+= 1 }
        }
    }

    private var monitorID: String {
        "\(folder.objectID.uriRepresentation())|\(folder.filePath ?? "")|\(scenePhase)|\(refreshRevision)"
    }

    private func statusIcon(_ symbol: SFSymbol, label: String) -> some View {
        Image(systemSymbol: symbol)
            .foregroundStyle(.secondary)
            .font(.footnote)
            .frame(width: 16, height: 16)
            .help(label)
            .accessibilityLabel(label)
    }
}
