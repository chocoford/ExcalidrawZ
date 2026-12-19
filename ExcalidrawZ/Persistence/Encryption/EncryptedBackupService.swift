//
//  EncryptedBackupService.swift
//  ExcalidrawZ
//
//  Created by Codex on 2026/05/31.
//

import CryptoKit
import Foundation
import Security

enum EncryptedBackupError: LocalizedError, Equatable {
    case invalidEnvelope
    case unsupportedVersion(Int)
    case unsupportedAlgorithm(String)
    case missingKey
    case invalidKey
    case keyMismatch
    case keychainError(OSStatus)
    case encryptionFailed
    case decryptionFailed

    var errorDescription: String? {
        switch self {
            case .invalidEnvelope:
                String(localizable: .encryptedBackupErrorInvalidEnvelope)
            case .unsupportedVersion:
                String(localizable: .encryptedBackupErrorUnsupportedVersion)
            case .unsupportedAlgorithm:
                String(localizable: .encryptedBackupErrorUnsupportedAlgorithm)
            case .missingKey:
                String(localizable: .encryptedBackupErrorMissingKey)
            case .invalidKey:
                String(localizable: .encryptedBackupErrorInvalidKey)
            case .keyMismatch:
                String(localizable: .encryptedBackupErrorKeyMismatch)
            case .keychainError:
                String(localizable: .encryptedBackupErrorKeychain)
            case .encryptionFailed:
                String(localizable: .encryptedBackupErrorEncryptionFailed)
            case .decryptionFailed:
                String(localizable: .encryptedBackupErrorDecryptionFailed)
        }
    }
}

struct EncryptedBackupEnvelope: Codable, Equatable, Sendable {
    static let magicValue = "EDZBAK"
    static let currentVersion = 1
    static let algorithmValue = "AES-GCM-256"

    var magic: String
    var version: Int
    var algorithm: String
    var keyID: String?
    var payload: EncryptedContentEnvelope.SealedData
}

enum EncryptedBackupService {
    private static let associatedData = Data("ExcalidrawZ internal backup encrypted file v1".utf8)
    private static let streamMagic = Data("EDZBAK2\n".utf8)
    private static let streamSaltSize = 16
    private static let chunkSize = 1024 * 1024
    private static let sealOverhead = 12 + 16 // AES-GCM nonce and tag

    // Each record authenticates its file header, index and length. An empty final
    // record lets the reader distinguish a complete file from a truncated stream.
    static func encryptFile(
        at source: URL, to destination: URL, reportBytesWritten: ((Int64) -> Void)? = nil
    ) throws {
        let input = try FileHandle(forReadingFrom: source)
        defer { try? input.close() }
        let key = SymmetricKey(data: try BackupEncryptionKeyStore.loadOrCreateKeyData())
        let header = streamMagic + (try RecoveryKeyService.randomSalt(byteCount: streamSaltSize))
        var bytesWritten: Int64 = 0
        var lastReport = ContinuousClock.now
        try writeFile(at: destination) { output in
            try output.write(contentsOf: header)
            var index: UInt64 = 0
            while true {
                try Task.checkCancellation()
                let count = try autoreleasepool {
                    let plaintext = try input.read(upToCount: chunkSize) ?? Data()
                    let length = withUnsafeBytes(of: UInt32(plaintext.count).bigEndian) { Data($0) }
                    let sealed = try AES.GCM.seal(
                        plaintext, using: key, authenticating: chunkMetadata(header, index, length)
                    )
                    guard let combined = sealed.combined else { throw EncryptedBackupError.encryptionFailed }
                    try output.write(contentsOf: length)
                    try output.write(contentsOf: combined)
                    return plaintext.count
                }
                if count == 0 { break }
                index += 1
                bytesWritten += Int64(count)
                if let reportBytesWritten, lastReport.duration(to: .now) >= .milliseconds(100) {
                    lastReport = .now
                    reportBytesWritten(bytesWritten)
                }
            }
        }
        reportBytesWritten?(bytesWritten)
    }

    static func isChunkedFile(at url: URL) throws -> Bool {
        let input = try FileHandle(forReadingFrom: url)
        defer { try? input.close() }
        return try input.read(upToCount: streamMagic.count) == streamMagic
    }

    static func decryptFile(at source: URL, to destination: URL) throws {
        try writeFile(at: destination) { output in
            try readChunks(at: source) { try output.write(contentsOf: $0) }
        }
    }

    static func readFile(at url: URL) throws -> Data {
        guard try isChunkedFile(at: url) else {
            return try decryptIfNeeded(Data(contentsOf: url, options: .mappedIfSafe))
        }
        var plaintext = Data()
        try readChunks(at: url) { plaintext.append($0) }
        return plaintext
    }

    private static func readChunks(at source: URL, consume: (Data) throws -> Void) throws {
        let input = try FileHandle(forReadingFrom: source)
        defer { try? input.close() }
        let header = try readExactly(streamMagic.count + streamSaltSize, from: input)
        guard header.starts(with: streamMagic) else { throw EncryptedBackupError.invalidEnvelope }
        let key = SymmetricKey(data: try BackupEncryptionKeyStore.loadExistingKeyData())
        var index: UInt64 = 0
        while true {
            try Task.checkCancellation()
            let isFinal = try autoreleasepool {
                let length = try readExactly(4, from: input)
                let count = length.reduce(0) { ($0 << 8) | Int($1) }
                guard count <= chunkSize else { throw EncryptedBackupError.invalidEnvelope }
                let sealed = try readExactly(count + sealOverhead, from: input)
                let plaintext: Data
                do {
                    plaintext = try AES.GCM.open(
                        AES.GCM.SealedBox(combined: sealed), using: key,
                        authenticating: chunkMetadata(header, index, length)
                    )
                } catch {
                    throw EncryptedBackupError.decryptionFailed
                }
                if count == 0 {
                    guard (try input.read(upToCount: 1))?.isEmpty != false else {
                        throw EncryptedBackupError.invalidEnvelope
                    }
                    return true
                }
                try consume(plaintext)
                return false
            }
            if isFinal { return }
            index += 1
        }
    }

    private static func chunkMetadata(_ header: Data, _ index: UInt64, _ length: Data) -> Data {
        header + withUnsafeBytes(of: index.bigEndian) { Data($0) } + length
    }

    private static func readExactly(_ count: Int, from input: FileHandle) throws -> Data {
        var data = Data()
        while data.count < count {
            guard let bytes = try input.read(upToCount: count - data.count), !bytes.isEmpty else {
                throw EncryptedBackupError.invalidEnvelope
            }
            data.append(bytes)
        }
        return data
    }

    private static func writeFile(at destination: URL, write: (FileHandle) throws -> Void) throws {
        let manager = FileManager.default
        let temporary = destination.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString)")
        guard manager.createFile(atPath: temporary.path, contents: nil, attributes: [.posixPermissions: 0o600]) else {
            throw CocoaError(.fileWriteUnknown)
        }
        defer { try? manager.removeItem(at: temporary) }
        let output = try FileHandle(forWritingTo: temporary)
        do {
            try write(output)
            try output.close()
        } catch {
            try? output.close()
            throw error
        }
        try Task.checkCancellation()
        try manager.moveItem(at: temporary, to: destination)
    }

    static func encrypt(_ plaintext: Data) throws -> Data {
        do {
            let keyData = try BackupEncryptionKeyStore.loadOrCreateKeyData()
            let key = SymmetricKey(data: keyData)
            let sealedBox = try AES.GCM.seal(
                plaintext,
                using: key,
                authenticating: associatedData
            )
            let envelope = EncryptedBackupEnvelope(
                magic: EncryptedBackupEnvelope.magicValue,
                version: EncryptedBackupEnvelope.currentVersion,
                algorithm: EncryptedBackupEnvelope.algorithmValue,
                keyID: keyIdentifier(for: keyData),
                payload: .init(sealedBox: sealedBox)
            )
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.sortedKeys]
            return try encoder.encode(envelope)
        } catch let error as EncryptedBackupError {
            throw error
        } catch {
            throw EncryptedBackupError.encryptionFailed
        }
    }

    static func decrypt(_ encryptedData: Data) throws -> Data {
        let envelope = try decodeEnvelope(encryptedData)
        try validate(envelope)

        do {
            let keyData = try BackupEncryptionKeyStore.loadExistingKeyData()
            if let keyID = envelope.keyID,
               keyID != keyIdentifier(for: keyData) {
                throw EncryptedBackupError.keyMismatch
            }
            return try AES.GCM.open(
                envelope.payload.sealedBox(),
                using: SymmetricKey(data: keyData),
                authenticating: associatedData
            )
        } catch let error as EncryptedBackupError {
            throw error
        } catch {
            throw EncryptedBackupError.decryptionFailed
        }
    }

    static func decryptIfNeeded(_ data: Data) throws -> Data {
        isEncryptedEnvelope(data) ? try decrypt(data) : data
    }

    static func decodeEnvelope(_ data: Data) throws -> EncryptedBackupEnvelope {
        do {
            return try JSONDecoder().decode(EncryptedBackupEnvelope.self, from: data)
        } catch {
            throw EncryptedBackupError.invalidEnvelope
        }
    }

    static func isEncryptedEnvelope(_ data: Data) -> Bool {
        guard let envelope = try? decodeEnvelope(data) else {
            return false
        }
        return envelope.magic == EncryptedBackupEnvelope.magicValue
    }

    private static func validate(_ envelope: EncryptedBackupEnvelope) throws {
        guard envelope.magic == EncryptedBackupEnvelope.magicValue else {
            throw EncryptedBackupError.invalidEnvelope
        }
        guard envelope.version == EncryptedBackupEnvelope.currentVersion else {
            throw EncryptedBackupError.unsupportedVersion(envelope.version)
        }
        guard envelope.algorithm == EncryptedBackupEnvelope.algorithmValue else {
            throw EncryptedBackupError.unsupportedAlgorithm(envelope.algorithm)
        }
    }

    private static func keyIdentifier(for keyData: Data) -> String {
        Data(SHA256.hash(data: keyData).prefix(16)).base64EncodedString()
    }
}

private enum BackupEncryptionKeyStore {
    private static let byteCount = 32
    private static let account = "InternalBackupMasterKey"
    private static let service = "\(Bundle.main.bundleIdentifier ?? "com.chocoford.ExcalidrawZ").backup-encryption"

    static func loadOrCreateKeyData() throws -> Data {
        if let existingKeyData = try loadKeyDataIfPresent() {
            return try validatedKeyData(existingKeyData)
        }

        let keyData = try RecoveryKeyService.randomSalt(byteCount: byteCount)
        return try saveKeyData(keyData)
    }

    static func loadExistingKeyData() throws -> Data {
        guard let existingKeyData = try loadKeyDataIfPresent() else {
            throw EncryptedBackupError.missingKey
        }
        return try validatedKeyData(existingKeyData)
    }

    private static func validatedKeyData(_ keyData: Data) throws -> Data {
        guard keyData.count == byteCount else {
            throw EncryptedBackupError.invalidKey
        }
        return keyData
    }

    private static func loadKeyDataIfPresent() throws -> Data? {
        var query = baseQuery()
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne

        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        switch status {
            case errSecSuccess:
                guard let data = item as? Data else {
                    throw EncryptedBackupError.invalidKey
                }
                return data
            case errSecItemNotFound:
                return nil
            default:
                throw EncryptedBackupError.keychainError(status)
        }
    }

    private static func saveKeyData(_ keyData: Data) throws -> Data {
        guard keyData.count == byteCount else {
            throw EncryptedBackupError.invalidKey
        }

        var attributes = baseQuery()
        attributes[kSecValueData as String] = keyData
        attributes[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly

        let status = SecItemAdd(attributes as CFDictionary, nil)
        if status == errSecDuplicateItem {
            return try loadExistingKeyData()
        }

        guard status == errSecSuccess else {
            throw EncryptedBackupError.keychainError(status)
        }
        return keyData
    }

    private static func baseQuery() -> [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account
        ]
    }
}
