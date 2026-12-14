import XCTest
@testable import ExcalidrawZ

final class ExcalidrawPNGDecoderTests: XCTestCase {
    // A complete 1x1 PNG with a drawing in its Excalidraw text chunk.
    private let drawingPNG = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAQXRFWHRhcHBsaWNhdGlvbi92bmQuZXhjYWxpZHJhdytqc29uAHsidHlwZSI6ImV4Y2FsaWRyYXciLCJ2ZXJzaW9uIjoyfYwNITEAAAALSURBVHicY2AAAgAABQABel6rPwAAAABJRU5ErkJggg=="

    func testReadsDrawingFromCompletePNG() throws {
        let png = try XCTUnwrap(Data(base64Encoded: drawingPNG))
        let drawing = try XCTUnwrap(ExcalidrawPNGDecoder().decode(from: png))

        XCTAssertEqual(drawing.type, "excalidraw")
        XCTAssertEqual(drawing.version, 2)
    }

    func testRejectsIncompletePNG() throws {
        let png = try XCTUnwrap(Data(base64Encoded: drawingPNG))
        let decoder = ExcalidrawPNGDecoder()

        XCTAssertNil(decoder.decode(from: Data(png.dropLast(12))))
        XCTAssertNil(decoder.decode(from: Data(png.dropLast())))
    }

    func testRejectsPNGWithInvalidChecksum() throws {
        var png = try XCTUnwrap(Data(base64Encoded: drawingPNG))
        png[png.index(before: png.endIndex)] ^= 1

        XCTAssertNil(ExcalidrawPNGDecoder().decode(from: png))
    }

    func testRejectsAnIncompleteCompressedDrawing() {
        XCTAssertThrowsError(try ExcalidrawPNGDecoder().inflate(""))
    }
}
