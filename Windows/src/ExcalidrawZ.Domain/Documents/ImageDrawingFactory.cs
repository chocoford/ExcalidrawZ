using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Domain.Documents;

public static class ImageDrawingFactory
{
    public static ExcalidrawDocument Create(byte[] png, uint width, uint height, JsonObject? appState = null, string mimeType = "image/png")
    {
        ArgumentNullException.ThrowIfNull(png);
        if (mimeType is not ("image/png" or "image/jpeg" or "image/svg+xml")) throw new ArgumentException("Choose a PNG, JPEG or SVG image.", nameof(mimeType));
        if (png.Length is 0 or > 32 * 1024 * 1024 || width is 0 or > 32768 || height is 0 or > 32768)
            throw new ArgumentException("Choose an image no larger than 32 MB or 32768 pixels per side.");
        string fileId = Convert.ToHexStringLower(SHA256.HashData(png));
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        JsonObject element = new()
        {
            ["id"] = Guid.NewGuid().ToString("N"), ["type"] = "image", ["x"] = 0, ["y"] = 0,
            ["width"] = width, ["height"] = height, ["angle"] = 0,
            ["strokeColor"] = "transparent", ["backgroundColor"] = "transparent", ["fillStyle"] = "solid",
            ["strokeWidth"] = 1, ["strokeStyle"] = "solid", ["roughness"] = 0, ["opacity"] = 100,
            ["groupIds"] = new JsonArray(), ["frameId"] = null, ["index"] = "a0", ["roundness"] = null,
            ["seed"] = RandomNumberGenerator.GetInt32(int.MaxValue), ["version"] = 1,
            ["versionNonce"] = RandomNumberGenerator.GetInt32(int.MaxValue), ["isDeleted"] = false,
            ["boundElements"] = null, ["updated"] = now, ["link"] = null, ["locked"] = false,
            ["fileId"] = fileId, ["status"] = "saved", ["scale"] = new JsonArray(1, 1), ["crop"] = null,
        };
        JsonObject root = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject();
        root["elements"] = new JsonArray(element);
        root["appState"] = appState?.DeepClone() ?? root["appState"]?.DeepClone();
        root["files"] = new JsonObject
        {
            [fileId] = new JsonObject
            {
                ["id"] = fileId, ["mimeType"] = mimeType, ["created"] = now, ["lastRetrieved"] = now,
                ["dataURL"] = "data:" + mimeType + ";base64," + Convert.ToBase64String(png),
            },
        };
        return ExcalidrawDocument.Parse(root.ToJsonString());
    }
}
