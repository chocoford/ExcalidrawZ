//
//  ICloudStatusChecker.swift
//  ExcalidrawZ
//
//  Created by Claude on 12/30/25.
//

import Foundation
import Logging

/// Resolves iCloud status for files using url.resourceValues
///
/// This actor provides the actual iCloud status checking capability
/// that NSMetadataQuery lacks. While NSMetadataQuery can tell us
/// when files change, we need url.resourceValues to get the actual
/// iCloud download/upload status.
public actor ICloudStatusChecker {
    public static let shared = ICloudStatusChecker()

    private let logger = Logger(label: "ICloudStatusChecker")

    private init() {}

    /// Check iCloud status for a single file
    /// - Parameter url: The file URL to check
    /// - Returns: The current ICloudFileStatus
    /// - Throws: Error if unable to read resource values
    public func checkStatus(for url: URL) async throws -> ICloudFileStatus {
        var url = url
        url.removeAllCachedResourceValues()
        do {
            let values = try url.resourceValues(forKeys: [
                .isUbiquitousItemKey,
                .ubiquitousItemDownloadingStatusKey,
                .ubiquitousItemIsDownloadingKey,
                .ubiquitousItemIsUploadingKey,
                .ubiquitousItemHasUnresolvedConflictsKey,
            ])
            guard values.isUbiquitousItem == true || values.ubiquitousItemDownloadingStatus != nil else {
                return .local
            }
            if values.ubiquitousItemHasUnresolvedConflicts == true { return .conflict }
            if values.ubiquitousItemIsDownloading == true { return .downloading(progress: nil) }
            switch values.ubiquitousItemDownloadingStatus {
                case .notDownloaded:
                    return .notDownloaded
                case .downloaded:
                    return values.ubiquitousItemIsUploading == true ? .uploading : .outdated
                case .current:
                    return values.ubiquitousItemIsUploading == true ? .uploading : .downloaded
                default:
                    return values.ubiquitousItemIsUploading == true ? .uploading : .loading
            }
        } catch {
            logger.error("Failed to check iCloud status for \(url.lastPathComponent): \(error)")
            throw error
        }
    }

    /// Batch check iCloud status for multiple files
    /// - Parameter urls: Array of file URLs to check
    /// - Returns: Dictionary mapping URLs to their ICloudFileStatus
    public func batchCheckStatus(_ urls: [URL]) async -> [URL: ICloudFileStatus] {
        var results: [URL: ICloudFileStatus] = [:]

        // Check files concurrently with limited concurrency
        await withTaskGroup(of: (URL, ICloudFileStatus?).self) { group in
            for url in urls {
                group.addTask {
                    do {
                        let status = try await self.checkStatus(for: url)
                        return (url, status)
                    } catch {
                        self.logger.error("Error checking status for \(url.lastPathComponent): \(error)")
                        return (url, .error(error.localizedDescription))
                    }
                }
            }

            for await (url, status) in group {
                if let status = status {
                    results[url] = status
                }
            }
        }

        return results
    }
}
