//
//  ExcalidrawGenricElement.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 2023/8/6.
//

import Foundation

enum ExcalidrawStrokeSharpness: String, Codable, Sendable {
    case round
    case sharp
}

struct ExcalidrawGenericElement: ExcalidrawElementBase, Sendable {
    /// Ellipse sector angles in radians.
    struct Arc: Codable, Hashable, Sendable {
        var start: Double
        var sweep: Double
    }

    var type: ExcalidrawElementType
    
    var id: String
    var x: Double
    var y: Double
    var strokeColor: String
    var backgroundColor: String
    var fillStyle: ExcalidrawFillStyle
    var strokeWidth: Double
    var strokeStyle: ExcalidrawStrokeStyle
    var roundness: ExcalidrawRoundness?
    var roughness: Double
    var opacity: Double
    var width: Double
    var height: Double
    var angle: Double
    var arc: Arc?
    var seed: Int
    var version: Int
    var versionNonce: Int
    var index: String?
    var isDeleted: Bool
    var groupIds: [String]
    var frameId: String?
    var boundElements: [ExcalidrawBoundElement]?
    var updated: Double? // not available in v1
    var link: String?
    var locked: Bool? // not available in v1
    var customData: [String : AnyCodable]?
    
    // Legacy Properties
    var strokeSharpness: ExcalidrawStrokeSharpness? // deprecated

    enum CodingKeys: String, CodingKey {
        case type
        case id
        case x
        case y
        case strokeColor
        case backgroundColor
        case fillStyle
        case strokeWidth
        case strokeStyle
        case roundness
        case roughness
        case opacity
        case width
        case height
        case angle
        case arc
        case seed
        case version
        case versionNonce
        case index
        case isDeleted
        case groupIds
        case frameId
        case boundElements
        case updated
        case link
        case locked
        case customData
        case strokeSharpness
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: CodingKeys.self)
        try container.encode(type, forKey: .type)
        try container.encode(id, forKey: .id)
        try container.encode(x, forKey: .x)
        try container.encode(y, forKey: .y)
        try container.encode(strokeColor, forKey: .strokeColor)
        try container.encode(backgroundColor, forKey: .backgroundColor)
        try container.encode(fillStyle, forKey: .fillStyle)
        try container.encode(strokeWidth, forKey: .strokeWidth)
        try container.encode(strokeStyle, forKey: .strokeStyle)
        if let roundness {
            try container.encode(roundness, forKey: .roundness)
        } else {
            try container.encodeNil(forKey: .roundness)
        }
        try container.encode(roughness, forKey: .roughness)
        try container.encode(opacity, forKey: .opacity)
        try container.encode(width, forKey: .width)
        try container.encode(height, forKey: .height)
        try container.encode(angle, forKey: .angle)
        try container.encodeIfPresent(arc, forKey: .arc)
        try container.encode(seed, forKey: .seed)
        try container.encode(version, forKey: .version)
        try container.encode(versionNonce, forKey: .versionNonce)
        if let index {
            try container.encode(index, forKey: .index)
        } else {
            try container.encodeNil(forKey: .index)
        }
        try container.encode(isDeleted, forKey: .isDeleted)
        try container.encode(groupIds, forKey: .groupIds)
        if let frameId {
            try container.encode(frameId, forKey: .frameId)
        } else {
            try container.encodeNil(forKey: .frameId)
        }
        if let boundElements {
            try container.encode(boundElements, forKey: .boundElements)
        } else {
            try container.encodeNil(forKey: .boundElements)
        }
        try container.encodeIfPresent(updated, forKey: .updated)
        if let link {
            try container.encode(link, forKey: .link)
        } else {
            try container.encodeNil(forKey: .link)
        }
        try container.encodeIfPresent(locked, forKey: .locked)
        try container.encodeIfPresent(customData, forKey: .customData)
        try container.encodeIfPresent(strokeSharpness, forKey: .strokeSharpness)
    }
    
    static func == (lhs: Self, rhs: Self) -> Bool {
        return lhs.type == rhs.type &&
        lhs.id == rhs.id &&
        lhs.x == rhs.x &&
        lhs.y == rhs.y &&
        lhs.strokeColor == rhs.strokeColor &&
        lhs.backgroundColor == rhs.backgroundColor &&
        lhs.fillStyle == rhs.fillStyle &&
        lhs.strokeWidth == rhs.strokeWidth &&
        lhs.strokeStyle == rhs.strokeStyle &&
        lhs.roundness == rhs.roundness &&
        lhs.roughness == rhs.roughness &&
        lhs.opacity == rhs.opacity &&
        lhs.width == rhs.width &&
        lhs.height == rhs.height &&
        lhs.angle == rhs.angle &&
        lhs.arc == rhs.arc &&
        lhs.seed == rhs.seed &&
        lhs.isDeleted == rhs.isDeleted &&
        lhs.groupIds == rhs.groupIds &&
        lhs.frameId == rhs.frameId &&
        lhs.boundElements == rhs.boundElements &&
        lhs.link == rhs.link &&
        lhs.locked == rhs.locked &&
        lhs.customData == rhs.customData &&
        
        // Lagacy
        lhs.strokeSharpness == rhs.strokeSharpness
    }
}
