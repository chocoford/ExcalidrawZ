//
//  BackupLockedPreviewView.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/06/01.
//

import SwiftUI
import CoreData

import ChocofordUI
import SFSafeSymbols

struct BackupDrawingPreviewView: View {
    let url: URL

    private enum Phase {
        case loading
        case locked
        case ready(ExcalidrawFile)
        case failed(String)
    }

    @State private var phase: Phase = .loading
    @State private var isVisible = false
    @State private var isUnlocking = false
    @State private var unlockError: String?
    @State private var showsRecoveryKey = false
    @State private var systemUnlockAvailability: LockedContentSystemUnlockAvailability = .unavailable

    var body: some View {
        SwiftUI.Group {
            switch phase {
                case .loading:
                    BackupEncryptedPreviewLoadingView(isUnlocking: true, errorMessage: nil)
                case .locked:
                    BackupLockedPreviewView(
                        isUnlocking: isUnlocking,
                        errorMessage: unlockError,
                        systemUnlockAvailability: systemUnlockAvailability
                    ) {
                        Task { await unlockWithSystemAuthentication() }
                    } onUseRecoveryKey: {
                        showsRecoveryKey = true
                    }
                case .ready(let file):
                    ExcalidrawRenderer(file: file)
                case .failed(let message):
                    BackupEncryptedPreviewLoadingView(isUnlocking: false, errorMessage: message)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear { isVisible = true }
        .task(id: url) { await loadPreview() }
        .onDisappear {
            isVisible = false
            showsRecoveryKey = false
            phase = .loading
        }
        .sheet(isPresented: $showsRecoveryKey) {
            RecoveryKeyInputSheet(
                title: String(localizable: .lockedContentUseRecoveryKeyButton),
                subtitle: BackupFolderItem.drawingName(for: url),
                primaryButtonTitle: String(localizable: .lockedContentUnlockButton),
                headerLayout: .compact,
                width: 520
            ) { recoveryKey in
                try await showDrawing(recoveryKey: recoveryKey)
            }
        }
    }

    private func loadPreview() async {
        do {
            try await showDrawing(recoveryKey: nil)
        } catch LockedContentSystemUnlockError.noSavedRecoveryKey {
            guard isVisible, !Task.isCancelled else { return }
            systemUnlockAvailability = LockedContentSystemUnlockStore.availability()
            phase = .locked
            await unlockWithSystemAuthentication(isAutomatic: true)
        } catch is CancellationError {
            return
        } catch {
            guard isVisible, !Task.isCancelled else { return }
            phase = .failed(LockedContentErrorPresenter.message(for: error))
        }
    }

    private func unlockWithSystemAuthentication(isAutomatic: Bool = false) async {
        guard isVisible, !isUnlocking else { return }
        unlockError = nil
        isUnlocking = true
        defer { isUnlocking = false }

        do {
            let recoveryKey: RecoveryKey
            if let currentKey = await RecoveryKeyVault.shared.currentRecoveryKey() {
                recoveryKey = currentKey
            } else {
                recoveryKey = try await LockedContentSystemUnlockStore.loadRecoveryKey(
                    reason: LockedContentSystemUnlockReason.previewBackupFile
                )
            }
            try await showDrawing(recoveryKey: recoveryKey)
        } catch {
            guard isVisible, !Task.isCancelled else { return }
            systemUnlockAvailability = LockedContentSystemUnlockStore.availability()
            guard !isAutomatic else { return }
            switch error {
                case is CancellationError, LockedContentSystemUnlockError.canceled:
                    break
                case LockedContentSystemUnlockError.noSavedRecoveryKey:
                    showsRecoveryKey = true
                default:
                    unlockError = LockedContentErrorPresenter.message(for: error)
            }
        }
    }

    private func showDrawing(recoveryKey: RecoveryKey?) async throws {
        let url = url
        let preview = Task.detached(priority: .userInitiated) {
            try await loadBackupDrawingPreview(
                from: url, context: PersistenceController.shared.newTaskContext(), recoveryKey: recoveryKey
            )
        }
        let file = try await withTaskCancellationHandler {
            try await preview.value
        } onCancel: {
            preview.cancel()
        }
        try Task.checkCancellation()
        guard isVisible else { return }
        if let recoveryKey {
            await RecoveryKeyVault.shared.activate(recoveryKey)
        }
        try Task.checkCancellation()
        guard isVisible else { return }
        phase = .ready(file)
        unlockError = nil
    }
}

struct BackupLockedPreviewView: View {
    let isUnlocking: Bool
    let errorMessage: String?
    let systemUnlockAvailability: LockedContentSystemUnlockAvailability
    var onUnlock: () -> Void
    var onUseRecoveryKey: () -> Void

    var body: some View {
        VStack(spacing: 12) {
            Image(systemSymbol: .lockShield)
                .font(.system(size: 44, weight: .semibold))
                .foregroundStyle(Color.accentColor)

            Text(.localizable(.settingsBackupsLockedPreviewTitle))
                .font(.title3.weight(.semibold))

            Text(.localizable(.settingsBackupsLockedPreviewMessage))
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 360)

            VStack(spacing: 6) {
                Button {
                    onUnlock()
                } label: {
                    if isUnlocking {
                        ProgressView()
                            .controlSize(.small)
                    } else {
                        Label(.localizable(.settingsBackupsUnlockPreviewButton), systemSymbol: unlockSystemSymbol)
                    }
                }
                .modernButtonStyle(style: .glassProminent, size: .large, shape: .capsule)
                .disabled(isUnlocking || !systemUnlockAvailability.isAvailable)
                .help(systemUnlockAvailability.buttonTitle)

                Button {
                    onUseRecoveryKey()
                } label: {
                    Text(.localizable(.lockedContentUseRecoveryKeyButton))
                        .font(.callout.weight(.medium))
                }
                .buttonStyle(.plain)
                .foregroundStyle(Color.accentColor)
                .disabled(isUnlocking)
            }
            .padding(.top, 4)

            if let errorMessage {
                Label(errorMessage, systemSymbol: .exclamationmarkTriangle)
                    .font(.callout)
                    .foregroundStyle(.red)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 360)
            }
        }
        .padding()
    }

    private var unlockSystemSymbol: SFSymbol {
        switch systemUnlockAvailability.systemImage {
            case "touchid":
                return .touchid
            case "faceid":
                return .faceid
            case "key.shield":
                if #available(macOS 26.0, iOS 26.0, *) {
                    return .keyShield
                }
                return .key
            default:
                return .key
        }
    }
}

struct BackupEncryptedPreviewLoadingView: View {
    let isUnlocking: Bool
    let errorMessage: String?

    var body: some View {
        VStack(spacing: 12) {
            if isUnlocking {
                ProgressView()
                    .controlSize(.small)
            }

            if let errorMessage {
                Label(errorMessage, systemSymbol: .exclamationmarkTriangle)
                    .font(.callout)
                    .foregroundStyle(.red)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 360)
            }
        }
        .padding()
    }
}
