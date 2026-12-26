//
//  ExcalidrawDocumentAppStatePersistenceTests.swift
//  ExcalidrawZTests
//

import XCTest
@testable import ExcalidrawZ

final class ExcalidrawDocumentAppStatePersistenceTests: XCTestCase {
    func testAppStateRebaseKeepsNewerElementsAndImages() throws {
        let stored = Data(##"{"elements":[{"id":"new-image","fileId":"image-file"}],"files":{"image-file":{"id":"image-file"}},"appState":{"viewBackgroundColor":"#000000"}}"##.utf8)

        let merged = try XCTUnwrap(ExcalidrawDocumentAppStatePersistence.updatingAppState(
            in: stored,
            from: ["viewBackgroundColor": "#ffffff"],
            nativeFileName: nil
        ))
        let document = try XCTUnwrap(JSONSerialization.jsonObject(with: merged) as? [String: Any])
        XCTAssertEqual((document["elements"] as? [[String: String]])?.first?["id"], "new-image")
        XCTAssertNotNil((document["files"] as? [String: Any])?["image-file"])
        XCTAssertEqual((document["appState"] as? [String: Any])?["viewBackgroundColor"] as? String, "#ffffff")
    }

    func testAppStateOnlyProjectionDropsRuntimeAndViewportFields() {
        let fields = ExcalidrawDocumentAppStatePersistence.persistentFields(from: [
            "gridModeEnabled": .bool(true),
            "stats": .object(["open": .bool(true)]),
            "editingTextElement": .object(["id": .string("text")]),
            "scrollX": .number(100)
        ])

        XCTAssertEqual(Set(fields.keys), ["gridModeEnabled", "stats"])
        XCTAssertEqual(fields["gridModeEnabled"] as? Bool, true)
        XCTAssertEqual((fields["stats"] as? [String: Bool])?["open"], true)
    }

    func testDocumentDataStripsRuntimeCollaboratorsAndSetsNativeName() throws {
        let input = Data(#"{"type":"excalidraw","appState":{"collaborators":{},"name":"Untitled"}}"#.utf8)

        let output = try ExcalidrawDocumentAppStatePersistence.documentData(
            input,
            settingNativeFileName: "Lecture Notes"
        )
        let document = try XCTUnwrap(
            JSONSerialization.jsonObject(with: output) as? [String: Any]
        )
        let appState = try XCTUnwrap(document["appState"] as? [String: Any])

        XCTAssertNil(appState["collaborators"])
        XCTAssertEqual(appState["name"] as? String, "Lecture Notes")
    }

    func testDocumentDataStripsRuntimeCollaboratorsWithoutNativeName() throws {
        let input = Data(##"{"type":"excalidraw","appState":{"collaborators":{},"viewBackgroundColor":"#ffffff"}}"##.utf8)

        let output = try ExcalidrawDocumentAppStatePersistence.documentData(
            input,
            settingNativeFileName: nil
        )
        let document = try XCTUnwrap(
            JSONSerialization.jsonObject(with: output) as? [String: Any]
        )
        let appState = try XCTUnwrap(document["appState"] as? [String: Any])

        XCTAssertNil(appState["collaborators"])
        XCTAssertEqual(appState["viewBackgroundColor"] as? String, "#ffffff")
    }
}
