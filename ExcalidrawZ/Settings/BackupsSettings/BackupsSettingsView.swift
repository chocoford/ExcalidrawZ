//
//  BackupsSettingsView.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/11/15.
//

import SwiftUI
import SwiftyAlert
import CoreData
import UniformTypeIdentifiers
#if os(macOS)
import AppKit
#endif

import ChocofordUI

#if os(macOS)
struct BackupsSettingsView: View {
    @Environment(\.managedObjectContext) private var viewContext
    @Environment(\.alertToast) var alertToast
    
    @State private var backups: [URL] = []
    
    @State private var selectedBackup: URL?
    @State private var selectedBackupSize: Int = 0

    @State private var selectedBackupDirs: [String : [URL]] = [:]
    
    @State private var selectedFile: URL?
    
    @State private var backupToBeDeleted: URL?
    @State private var isExportingBackup = false
    
    enum Route: Hashable {
        case dateList
        case folderList
    }
    
    @State private var route: Route = .dateList
    
    var body: some View {
        HStack(spacing: 0) {
            ZStack {
                switch route {
                    case .dateList:
                        backupsDateList()
                    case .folderList:
                        VStack(spacing: 0) {
                            HStack {
                                Button {
                                    route = .dateList
                                    self.selectedBackup = nil
                                    self.selectedFile = nil
                                } label: {
                                    Label(.localizable(.navigationButtonBack), systemSymbol: .chevronLeft)
                                }
                                .buttonStyle(.borderless)
                                Spacer()
                            }
                            .padding(6)
                            .transition(.opacity)
                            
                            if let selectedBackup {
                                BackupContentView(
                                    backup: selectedBackup,
                                    selectedFile: $selectedFile,
                                    selectedBackupSize: $selectedBackupSize
                                )
                                .transition(.opacity.combined(with: .offset(x: 50)).animation(.smooth(duration: 0.2)))
                            }
                        }
                        .animation(.default, value: selectedBackup)
                }
            }
            .clipped()
            .animation(.default, value: route)
            .frame(width: 240)
            // .visualEffect(material: .sidebar)

            Divider()
            
            ZStack {
                if let selectedFile {
                    BackupDrawingPreviewView(url: selectedFile)
                        .id(selectedFile)
                } else if let selectedBackup {
                    backupHomeView(selectedBackup)
                } else {
                    placeholderView()
                }
            }
            .frame(maxWidth: .infinity)
        }
        .confirmationDialog(
            String(localizable: .backupsDeleteConfirmationTitle),
            isPresented: Binding { backupToBeDeleted != nil } set: { if !$0 { backupToBeDeleted = nil } }
        ) {
            Button(role: .destructive) {
                deleteBackup()
            } label: {
                Text(.localizable(.generalButtonConfirm))
            }
        }
        .onAppear { loadBackups() }
    }
    
    @ViewBuilder
    private func backupsDateList() -> some View {
        ScrollView {
            LazyVStack(spacing: 4) {
                ForEach(backups, id: \.self) { item in
                    Button {
                        route = .folderList
                        selectedBackup = item
                    } label: {
                        Text(item.lastPathComponent)
                            .lineLimit(1)
                            .truncationMode(.middle)
                    }
                    .buttonStyle(.listCell(selected: selectedBackup == item))
                    .contextMenu {
                        Button(role: .destructive) {
                            backupToBeDeleted = item
                        } label: {
                            Label(.localizable(.generalButtonDelete), systemSymbol: .trash)
                                .labelStyle(.titleAndIcon)
                        }
                    }
                }
            }
            .padding(10)
            .frame(minHeight: 400, alignment: .top)
            .background {
                Color.clear
                    .contentShape(Rectangle())
                    .onTapGesture {
                        selectedBackup = nil
                    }
            }
        }
    }
    
    @ViewBuilder
    private func placeholderView() -> some View {
        BackupsPlaceholderView()
    }

    @ViewBuilder
    private func backupHomeView(_ backup: URL) -> some View {
        BackupHomeView(
            backup: backup,
            selectedBackupSize: selectedBackupSize,
            isExporting: isExportingBackup
        ) { title in
            Task {
                await exportBackup(backup, title: title)
            }
        } onRevealInFinder: {
#if DEBUG
            NSWorkspace.shared.activateFileViewerSelecting([backup])
#endif
        } onDelete: {
            backupToBeDeleted = backup
        }
    }

    @MainActor
    private func exportBackup(_ backup: URL, title: String) async {
        guard !isExportingBackup else { return }

        let panel = NSSavePanel()
        panel.nameFieldStringValue = title
        panel.canCreateDirectories = true

        guard panel.runModal() == .OK, let targetURL = panel.url else {
            return
        }

        isExportingBackup = true
        defer { isExportingBackup = false }

        do {
            let recoveryKey: RecoveryKey?
            let containsEncryptedFiles = try await Task.detached(priority: .userInitiated) {
                try backupContainsEncryptedExcalidrawFiles(backup)
            }.value

            if containsEncryptedFiles {
                if let currentRecoveryKey = await RecoveryKeyVault.shared.currentRecoveryKey() {
                    recoveryKey = currentRecoveryKey
                } else {
                    recoveryKey = try await LockedContentSystemUnlockStore.loadRecoveryKey(
                        reason: LockedContentSystemUnlockReason.exportBackup
                    )
                }
            } else {
                recoveryKey = nil
            }

            try await exportBackupRecord(
                from: backup,
                to: targetURL,
                context: viewContext,
                recoveryKey: recoveryKey
            )

            alertToast(.init(
                displayMode: .hud,
                type: .complete(.green),
                title: String(localizable: .generalFileExporterSaved)
            ))
        } catch let unlockError as LockedContentSystemUnlockError where unlockError == .canceled {
            return
        } catch {
            alertToast(error)
        }
    }

    private func loadBackups() {
        do {
            let backupsDir = try getBackupsDir()
            
            let backupDirs: [URL] = try FileManager.default.contentsOfDirectory(
                at: backupsDir,
                includingPropertiesForKeys: [.nameKey, .isDirectoryKey, .creationDateKey]
            )
                .filter({ (try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true })
                .sorted(by: {
                    ((try? $0.resourceValues(forKeys: [.creationDateKey]))?.creationDate ?? .distantPast) > ((try? $1.resourceValues(forKeys: [.creationDateKey]))?.creationDate ?? .distantPast)
                })
                        
            self.backups = backupDirs
        } catch {
            alertToast(error)
        }
    }
    
    private func deleteBackup() {
        guard let item = backupToBeDeleted, let index = backups.firstIndex(of: item) else {
            return
        }
        do {
            try FileManager.default.removeItem(at: item)
            backups.remove(at: index)
            selectedBackup = nil
            selectedBackupSize = 0
            selectedBackupDirs = [:]
            selectedFile = nil
            backupToBeDeleted = nil
            route = .dateList
        } catch {
            alertToast(error)
        }
    }
}

#elseif os(iOS)
struct BackupsSettingsView: View {
    @Environment(\.alertToast) private var alertToast
    @State private var backups: [BackupRecord] = []
    @State private var isLoading = true

    private struct BackupRecord: Identifiable, Hashable, Sendable {
        let url: URL
        let date: Date
        var id: URL { url }
    }

    var body: some View {
        NavigationStack {
            backupList
                .navigationTitle(.localizable(.settingsBackupsName))
                .navigationDestination(for: BackupRecord.self) { backup in
                    IOSBackupContentsView(backupURL: backup.url, date: backup.date)
                }
                .task(id: IOSBackupCoordinator.shared.completedBackupCount) {
                    await loadBackups()
                }
        }
    }

    private var backupList: some View {
        List {
            Section {
                if let latest = backups.first {
                    LabeledContent {
                        Text(latest.date.formatted(date: .abbreviated, time: .shortened))
                    } label: {
                        Text(.localizable(.settingsBackupsIOSLastSuccessful))
                    }
                } else if isLoading {
                    ProgressView()
                } else {
                    Text(.localizable(.settingsBackupsIOSEmpty))
                        .foregroundStyle(.secondary)
                }
            } footer: {
                Text(.localizable(.settingsBackupsIOSAutomaticMessage))
            }

            if !backups.isEmpty {
                Section {
                    ForEach(backups) { backup in
                        NavigationLink(value: backup) {
                            Text(backup.date.formatted(date: .abbreviated, time: .shortened))
                        }
                    }
                } header: {
                    Text(.localizable(.settingsBackupsName))
                } footer: {
                    Text(.localizable(.settingsBackupsEncryptedStorageMessage))
                }
            }
        }
    }

    private func loadBackups() async {
        defer { isLoading = false }
        do {
            let loaded = try await Task.detached(priority: .utility) {
                let keys: Set<URLResourceKey> = [.isDirectoryKey, .contentModificationDateKey]
                return try FileManager.default.contentsOfDirectory(
                    at: getBackupsDir(),
                    includingPropertiesForKeys: Array(keys),
                    options: .skipsHiddenFiles
                ).compactMap { url -> BackupRecord? in
                    let values = try url.resourceValues(forKeys: keys)
                    guard values.isDirectory == true, let date = values.contentModificationDate else { return nil }
                    return BackupRecord(url: url, date: date)
                }.sorted { $0.date > $1.date }
            }.value
            guard !Task.isCancelled else { return }
            backups = loaded
        } catch {
            guard !Task.isCancelled else { return }
            alertToast(error)
        }
    }
}

private struct IOSBackupContentsView: View {
    @Environment(\.alertToast) private var alertToast

    let backupURL: URL
    let date: Date

    @State private var selectedFile: URL?
    @State private var isPreparingExport = false
    @State private var preparedExport: PreparedExport?
    @State private var isExporting = false

    private struct PreparedExport: Sendable {
        let directory: URL
        let name: String
        let document: ArchiveFolderDocument
    }

    var body: some View {
        BackupContentView(backup: backupURL, selectedFile: $selectedFile)
            .navigationTitle(date.formatted(date: .abbreviated, time: .omitted))
            .navigationBarTitleDisplayMode(.inline)
            .navigationDestination(item: $selectedFile) { url in
                BackupDrawingPreviewView(url: url)
                    .navigationTitle(url.deletingPathExtension().lastPathComponent)
                    .navigationBarTitleDisplayMode(.inline)
            }
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    if isPreparingExport {
                        ProgressView()
                    } else {
                        Button {
                            isPreparingExport = true
                        } label: {
                            Label(.localizable(.backupButtonExport), systemSymbol: .squareAndArrowUp)
                        }
                        .disabled(isExporting)
                    }
                }
            }
            .task(id: isPreparingExport) {
                guard isPreparingExport else { return }
                await prepareExport()
            }
            .fileExporter(
                isPresented: $isExporting,
                document: preparedExport?.document,
                contentTypes: [.folder],
                defaultFilename: preparedExport?.name
            ) { result in
                finishExport()
                if case .failure(let error) = result { alertToast(error) }
            } onCancellation: {
                finishExport()
            }
    }

    private func prepareExport() async {
        defer { isPreparingExport = false }
        let backup = backupURL
        let task = Task.detached(priority: .userInitiated) {
            let directory = FileManager.default.temporaryDirectory
                .appendingPathComponent(UUID().uuidString, conformingTo: .directory)
            let name = "ExcalidrawZ Backup \(backup.lastPathComponent)"
            let destination = directory.appendingPathComponent(name, conformingTo: .directory)
            do {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
                try await writeExportedBackupRecord(
                    from: backup,
                    to: destination,
                    context: PersistenceController.shared.newTaskContext(),
                    recoveryKey: nil,
                    preservesLockedFiles: true
                )
                try Task.checkCancellation()
                let wrapper = try FileWrapper(url: destination)
                return PreparedExport(directory: directory, name: name, document: ArchiveFolderDocument(rootWrapper: wrapper))
            } catch {
                try? FileManager.default.removeItem(at: directory)
                throw error
            }
        }
        do {
            let prepared = try await withTaskCancellationHandler {
                try await task.value
            } onCancel: {
                task.cancel()
            }
            guard !Task.isCancelled else {
                Self.removeTemporaryExport(at: prepared.directory)
                return
            }
            preparedExport = prepared
            isExporting = true
        } catch is CancellationError {
        } catch {
            alertToast(error)
        }
    }

    private func finishExport() {
        if let preparedExport { Self.removeTemporaryExport(at: preparedExport.directory) }
        preparedExport = nil
    }

    private static func removeTemporaryExport(at directory: URL) {
        Task.detached(priority: .utility) {
            try? FileManager.default.removeItem(at: directory)
        }
    }
}
#endif
#Preview {
    BackupsSettingsView()
}
