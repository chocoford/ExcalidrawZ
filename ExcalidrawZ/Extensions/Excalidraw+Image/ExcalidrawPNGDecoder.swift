//
//  ExcalidrawPNGDecoder.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2024/10/10.
//

import Foundation
import zlib

class ExcalidrawPNGDecoder: ExcalidrawImageDecoder {
    struct TextChunk {
        var keyword: String
        var text: String
    }
    

    func decode(from imageData: Data) -> ExcalidrawFile? {
        guard !self.isValidJSON(imageData) else { return nil }
        
        guard let textChunk = findTextChunk(from: imageData) else {
            return nil
        }
        let chunk = TextChunk(keyword: textChunk.0, text: textChunk.1)
        guard chunk.keyword == "application/vnd.excalidraw+json" else {
            return nil
        }
        
        /// packages/excalidraw/data/image.ts - 47
        guard let textData = chunk.text.data(using: .utf8) else {
            return nil
        }
        do {
            guard let encodedData = try JSONSerialization.jsonObject(with: textData) as? [String : Any] else {
                return nil
            }
            
            if encodedData.keys.contains("encoded") {
                let decoded = try self.decodeEncodedData(data: textData)
                
                if let data = decoded.data(using: .utf8) {
                    return try ExcalidrawFile(data: data)
                }
                
            } else if let type = encodedData["type"] as? String, type == "excalidraw" {
                if let data = chunk.text.data(using: .utf8) {
                    return try ExcalidrawFile(data: data)
                }
            }
        } catch {
            return nil
        }
        
        if let data = chunk.text.data(using: .utf8) {
            return try? ExcalidrawFile(data: data)
        } else {
            return nil
        }
    }
}

extension ExcalidrawPNGDecoder {
    private func findTextChunk(from imageData: Data) -> (keyword: String, text: String)? {
        let signature: [UInt8] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]
        guard imageData.starts(with: signature) else { return nil }

        return imageData.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) in
            guard let baseAddress = bytes.bindMemory(to: UInt8.self).baseAddress else { return nil }

            // Each chunk has a four-byte length, type, and CRC around the payload.
            let chunkOverhead = 12
            var offset = signature.count
            var textRange: Range<Int>?

            while bytes.count - offset >= chunkOverhead {
                let length = Int(UInt32(bigEndian: bytes.loadUnaligned(fromByteOffset: offset, as: UInt32.self)))
                guard length <= Int(Int32.max),
                      length <= bytes.count - offset - chunkOverhead else { return nil }

                let typeOffset = offset + 4
                let payloadOffset = typeOffset + 4
                let crcOffset = payloadOffset + length
                let expectedCRC = UInt32(bigEndian: bytes.loadUnaligned(fromByteOffset: crcOffset, as: UInt32.self))
                let checksum = crc32(0, baseAddress.advanced(by: typeOffset), UInt32(length + 4))
                guard checksum == UInt(expectedCRC) else { return nil }

                let type = String(decoding: bytes[typeOffset..<payloadOffset], as: UTF8.self)
                if type == "IEND" {
                    guard length == 0, let textRange else { return nil }
                    return decodeTextChunk(from: Data(bytes[textRange]))
                }
                if type == "tEXt", textRange == nil {
                    textRange = payloadOffset..<crcOffset
                }

                offset = crcOffset + 4
            }

            return nil
        }
    }

    /// https://github.com/hughsk/png-chunk-text/blob/master/decode.js
    private func decodeTextChunk(from data: Data) -> (keyword: String, text: String)? {
        var naming = true
        var keyword = ""
        var text = ""
        
        for byte in data {
            if naming {
                if byte != 0 {
                    keyword.append(Character(UnicodeScalar(byte)))
                } else {
                    naming = false
                }
            } else {
                if byte != 0 {
                    text.append(Character(UnicodeScalar(byte)))
                } else {
                    return nil
                }
            }
        }
        
        return (keyword, text)
    }
    
}
