import CoreData
import XCTest
@testable import ExcalidrawZ

@MainActor
final class ExcalidrawFileExportTests: XCTestCase {
    private let externalIDs = [
        "microsoft.onedrive:account:11111111-1111-1111-1111-111111111111:item",
        "file:///Linked%20Folder/Test.excalidraw",
    ]
    private let imageDataURL = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGOQLLsEAAINAWJE/stjAAAAAElFTkSuQmCC"

    func testSmallExternalDrawingsExportWithoutAMediaStore() async throws {
        let context = NSManagedObjectContext(concurrencyType: .mainQueueConcurrencyType)

        for id in externalIDs {
            let file = try drawing(id: id, elementCount: 1)
            let sharedFile = SharedFile(file: file, myFilesMediaID: nil)
            let exported = try await sharedFile.documentForExport(fileName: "Small", context: context)
            let reopened = try reopen(exported)

            XCTAssertEqual(reopened.elements.map(\.id), ["element-0"])
            XCTAssertTrue(reopened.files.isEmpty)
        }
    }

    func testLargeExternalDrawingsExportWithEmbeddedImages() async throws {
        let context = NSManagedObjectContext(concurrencyType: .mainQueueConcurrencyType)

        for id in externalIDs {
            let file = try drawing(id: id, elementCount: 4_096, embedsImage: true)
            let sharedFile = SharedFile(file: file, myFilesMediaID: nil)
            let exported = try await sharedFile.documentForExport(fileName: "Large", context: context)
            let reopened = try reopen(exported)

            XCTAssertGreaterThan(try XCTUnwrap(exported.content).count, 1_000_000)
            XCTAssertEqual(reopened.elements.map(\.id), file.elements.map(\.id))
            XCTAssertEqual(reopened.files["image"]?.dataURL, imageDataURL)
        }
    }

    func testMyFilesExportStillLoadsStoredMedia() async throws {
        let modelURL = try XCTUnwrap(Bundle.main.url(forResource: "Model", withExtension: "momd"))
        let model = try XCTUnwrap(NSManagedObjectModel(contentsOf: modelURL))
        let coordinator = NSPersistentStoreCoordinator(managedObjectModel: model)
        try coordinator.addPersistentStore(ofType: NSInMemoryStoreType, configurationName: nil, at: nil, options: nil)
        let context = NSManagedObjectContext(concurrencyType: .mainQueueConcurrencyType)
        context.persistentStoreCoordinator = coordinator

        let fileID = UUID()
        let storedDrawing = File(context: context)
        storedDrawing.id = fileID
        let media = MediaItem(context: context)
        media.id = "image"
        media.mimeType = "image/png"
        media.dataURL = imageDataURL
        media.file = storedDrawing
        try context.save()

        let file = try drawing(id: fileID.uuidString, elementCount: 1)
        let sharedFile = SharedFile(file: file, myFilesMediaID: fileID)
        let exported = try await sharedFile.documentForExport(fileName: "My Drawing", context: context)

        XCTAssertEqual(try reopen(exported).files["image"]?.dataURL, imageDataURL)

        var archived = file
        try await archived.syncFiles(context: context)
        XCTAssertEqual(try reopen(archived).files["image"]?.dataURL, imageDataURL)
    }

    func testLinkedFolderExportEmbedsReferencedMediaWithoutRewritingElements() async throws {
        let elements: [[String: Any]] = [
            ["id": "one", "type": "image", "fileId": "shared", "isDeleted": false, "customField": [1, 2]],
            ["id": "two", "type": "image", "fileId": "present", "isDeleted": false],
            ["id": "three", "type": "image", "fileId": "removed", "isDeleted": true],
        ]
        let inline = ["id": "present", "mimeType": "image/png", "dataURL": imageDataURL]
        let content = try JSONSerialization.data(withJSONObject: ["elements": elements, "files": ["present": inline]])

        let result = try await FileRepository.linkedFolderExportContent(content) { ids in
            XCTAssertEqual(ids, ["shared"])
            let file = ExcalidrawFile.ResourceFile(mimeType: "image/png", id: "shared", dataURL: imageDataURL)
            return [file.id: file]
        }

        let document = try XCTUnwrap(JSONSerialization.jsonObject(with: result) as? [String: Any])
        let exportedElements = try XCTUnwrap(document["elements"] as? [[String: Any]])
        XCTAssertEqual(exportedElements.map { $0["id"] as? String }, ["one", "two", "three"])
        XCTAssertEqual(exportedElements.first?["customField"] as? [Int], [1, 2])
        let files = try XCTUnwrap(document["files"] as? [String: [String: String]])
        XCTAssertEqual(files["present"], inline)
        XCTAssertEqual(files["shared"]?["dataURL"], imageDataURL)
    }

    func testLinkedFolderExportFailsWhenReferencedMediaIsUnavailable() async throws {
        let content = Data(#"{"elements":[{"type":"image","fileId":"missing","isDeleted":false}]}"#.utf8)

        do {
            _ = try await FileRepository.linkedFolderExportContent(content) { _ in [:] }
            XCTFail("An export with missing media must fail.")
        } catch ExportError.missingMedia {}
    }

    private func drawing(id: String, elementCount: Int, embedsImage: Bool = false) throws -> ExcalidrawFile {
        let elements: [[String: Any]] = (0..<elementCount).map { index in
            var element: [String: Any] = [
                "id": "element-\(index)", "type": "rectangle", "x": index, "y": 0,
                "width": 100, "height": 80, "strokeColor": "#000000", "backgroundColor": "transparent",
                "fillStyle": "solid", "strokeWidth": 1, "strokeStyle": "solid", "roughness": 1,
                "opacity": 100, "angle": 0, "seed": 1, "version": 1, "versionNonce": 1,
                "isDeleted": false, "groupIds": [],
            ]
            if embedsImage, index == 0 {
                element["type"] = "image"
                element["fileId"] = "image"
                element["status"] = "saved"
                element["scale"] = [1, 1]
            }
            return element
        }
        let files = embedsImage ? ["image": ["id": "image", "mimeType": "image/png", "dataURL": imageDataURL]] : [:]
        let data = try JSONSerialization.data(withJSONObject: [
            "type": "excalidraw", "version": 2, "elements": elements, "files": files,
        ])
        return try ExcalidrawFile(data: data, id: id)
    }

    private func reopen(_ exported: ExcalidrawFile) throws -> ExcalidrawFile {
        let url = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString).appendingPathExtension("excalidraw")
        defer { try? FileManager.default.removeItem(at: url) }
        try XCTUnwrap(exported.content).write(to: url, options: .atomic)
        return try ExcalidrawFile(data: Data(contentsOf: url))
    }
}
