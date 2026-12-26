import Foundation
import XCTest
@testable import ExcalidrawZ

final class ExcalidrawFileIdentityTests: XCTestCase {
    func testConcurrentLookupsReturnOneID() async {
        let url = temporaryRoot().appendingPathComponent("Drawing.excalidraw")

        let ids = await withTaskGroup(of: String.self) { group in
            for _ in 0..<64 {
                group.addTask { ExcalidrawFile.localFileID(for: url) }
            }
            var ids: Set<String> = []
            for await id in group {
                ids.insert(id)
            }
            return ids
        }

        XCTAssertEqual(ids.count, 1)
    }

    func testRenameAndFolderMovePreserveTheFileID() {
        let oldRoot = temporaryRoot()
        let newRoot = temporaryRoot()
        let source = oldRoot.appendingPathComponent("Drawing.excalidraw")
        let renamed = oldRoot.appendingPathComponent("Renamed.excalidraw")
        let relocated = newRoot.appendingPathComponent("Renamed.excalidraw")
        let id = ExcalidrawFile.localFileID(for: source)

        ExcalidrawFile.moveLocalFileID(from: source, to: renamed)
        XCTAssertEqual(ExcalidrawFile.localFileID(for: renamed), id)
        XCTAssertNotEqual(ExcalidrawFile.localFileID(for: source), id)

        ExcalidrawFile.rebaseLocalFileIDs(from: oldRoot, to: newRoot)
        XCTAssertEqual(ExcalidrawFile.localFileID(for: relocated), id)
        XCTAssertNotEqual(ExcalidrawFile.localFileID(for: renamed), id)

        let refreshedID = ExcalidrawFile.localFileID(for: relocated, refresh: true)
        XCTAssertNotEqual(refreshedID, id)
        XCTAssertEqual(ExcalidrawFile.localFileID(for: relocated), refreshedID)
    }

    private func temporaryRoot() -> URL {
        FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
    }
}
