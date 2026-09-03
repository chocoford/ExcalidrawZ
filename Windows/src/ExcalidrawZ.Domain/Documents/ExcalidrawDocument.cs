using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Domain.Documents;

/// <summary>
/// A validated, platform-neutral Excalidraw document payload.
/// Unknown properties are preserved so newer Excalidraw versions remain compatible.
/// </summary>
public sealed class ExcalidrawDocument
{
    private const string EmptyDocumentJson = """
        {
          "type": "excalidraw",
          "version": 2,
          "source": "https://excalidraw.com",
          "elements": [],
          "appState": {
            "gridSize": null,
            "viewBackgroundColor": "#ffffff"
          },
          "files": {}
        }
        """;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 256,
    };

    private static readonly JsonSerializerOptions IndentedSerializerOptions = new()
    {
        WriteIndented = true,
    };

    private ExcalidrawDocument(JsonElement root)
    {
        Root = root;
    }

    public JsonElement Root { get; }

    public static ExcalidrawDocument CreateEmpty() => Parse(EmptyDocumentJson);

    public static ExcalidrawDocument Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using JsonDocument document = JsonDocument.Parse(json, DocumentOptions);
        JsonElement root = document.RootElement;

        if (root.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("An Excalidraw document must be a JSON object.");
        }

        ValidateOptionalPropertyKind(root, "type", JsonValueKind.String);
        ValidateOptionalPropertyKind(root, "elements", JsonValueKind.Array);
        ValidateOptionalPropertyKind(root, "appState", JsonValueKind.Object);
        ValidateOptionalPropertyKind(root, "files", JsonValueKind.Object);

        return new ExcalidrawDocument(root.Clone());
    }

    public string ToJson(bool writeIndented = false)
    {
        return writeIndented
            ? JsonSerializer.Serialize(Root, IndentedSerializerOptions)
            : Root.GetRawText();
    }

    /// <summary>
    /// Replaces the live scene fields while preserving top-level metadata that
    /// may have been written by newer Excalidraw versions or another client.
    /// </summary>
    public ExcalidrawDocument WithSceneSnapshot(JsonElement snapshot)
    {
        if (snapshot.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("An Excalidraw scene snapshot must be a JSON object.");
        }

        ValidateOptionalPropertyKind(snapshot, "elements", JsonValueKind.Array);
        ValidateOptionalPropertyKind(snapshot, "appState", JsonValueKind.Object);
        ValidateOptionalPropertyKind(snapshot, "files", JsonValueKind.Object);

        JsonObject merged = JsonNode.Parse(Root.GetRawText())?.AsObject() ??
            throw new JsonException("The existing Excalidraw document is invalid.");

        CopySceneProperty(snapshot, merged, "elements", new JsonArray());
        CopySceneProperty(snapshot, merged, "appState", new JsonObject());
        CopySceneProperty(snapshot, merged, "files", new JsonObject());
        return Parse(merged.ToJsonString());
    }

    public ExcalidrawDocument WithAppState(JsonElement appState)
    {
        if (appState.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("The Excalidraw appState must be a JSON object.");
        }

        JsonObject merged = JsonNode.Parse(Root.GetRawText())?.AsObject() ??
            throw new JsonException("The existing Excalidraw document is invalid.");
        merged["appState"] = JsonNode.Parse(appState.GetRawText());
        return Parse(merged.ToJsonString());
    }

    private static void ValidateOptionalPropertyKind(
        JsonElement root,
        string propertyName,
        JsonValueKind expectedKind)
    {
        if (root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind != expectedKind)
        {
            throw new JsonException(
                $"The Excalidraw property '{propertyName}' must be {expectedKind} when present.");
        }
    }

    private static void CopySceneProperty(
        JsonElement snapshot,
        JsonObject destination,
        string propertyName,
        JsonNode fallback)
    {
        destination[propertyName] = snapshot.TryGetProperty(propertyName, out JsonElement value)
            ? JsonNode.Parse(value.GetRawText())
            : fallback;
    }
}
