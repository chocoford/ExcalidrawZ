//
//  URL+Extension.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/1/4.
//

import Foundation

extension URL {
    var isDirectory: Bool {
       (try? resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true
    }

    func rebased(from oldRootURL: URL, to newRootURL: URL) -> URL? {
        guard let components = relativeFilePathComponents(in: oldRootURL) else { return nil }
        return components.reduce(newRootURL.standardizedFileURL) { $0.appendingPathComponent($1) }
    }

    func hasSameFileSystemPath(as other: URL) -> Bool {
        comparableFilePathComponents == other.comparableFilePathComponents
    }

    func isContained(in directoryURL: URL) -> Bool {
        relativeFilePathComponents(in: directoryURL) != nil
    }

    func relativeFilePathComponents(in directoryURL: URL) -> ArraySlice<String>? {
        guard isFileURL, directoryURL.isFileURL else { return nil }
        let path = comparableFilePathComponents
        let directory = directoryURL.comparableFilePathComponents
        guard path.starts(with: directory) else { return nil }
        return path.dropFirst(directory.count)
    }

    var linkedFileStatusKey: String {
        NSString.path(withComponents: comparableFilePathComponents)
    }

    private var comparableFilePathComponents: [String] {
        var components = standardizedFileURL.pathComponents
        // An undownloaded File Provider item may not be accessible enough
        // for Foundation to resolve the system /var alias.
        if isFileURL, components.starts(with: ["/", "private", "var"]) {
            components.remove(at: 1)
        }
        return components
    }
}
