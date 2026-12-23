using System.Text.Json;
using System.Text.Json.Serialization;
using ExcalidrawZ.Canvas.Input;

namespace ExcalidrawZ.Canvas.Bridge;

public static class BridgeJsonCodec
{
    internal static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static BridgeParseResult Deserialize(string json, BridgeDirection direction)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return BridgeParseResult.Failure("The bridge message is empty.");
        }

        BridgeMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<BridgeMessage>(json, SerializerOptions);
        }
        catch (JsonException exception)
        {
            return BridgeParseResult.Failure($"The bridge message is invalid JSON: {exception.Message}");
        }

        if (message is null)
        {
            return BridgeParseResult.Failure("The bridge message cannot be null.");
        }

        string? validationError = Validate(message, direction);
        return validationError is null
            ? BridgeParseResult.Success(message)
            : BridgeParseResult.Failure(validationError);
    }

    public static string Serialize(BridgeMessage message, BridgeDirection direction)
    {
        ArgumentNullException.ThrowIfNull(message);

        string? validationError = Validate(message, direction);
        if (validationError is not null)
        {
            throw new ArgumentException(validationError, nameof(message));
        }

        return JsonSerializer.Serialize(message, SerializerOptions);
    }

    private static string? Validate(BridgeMessage message, BridgeDirection direction)
    {
        if (message.ProtocolVersion != BridgeProtocol.CurrentVersion)
        {
            return $"Unsupported bridge protocol version '{message.ProtocolVersion}'.";
        }

        if (!Guid.TryParseExact(message.MessageId, "D", out _))
        {
            return "The bridge messageId must be a canonical GUID.";
        }

        if (message.CorrelationId is not null &&
            !Guid.TryParseExact(message.CorrelationId, "D", out _))
        {
            return "The bridge correlationId must be a canonical GUID when present.";
        }

        ISet<string> allowedEvents = direction switch
        {
            BridgeDirection.JavaScriptToNative => BridgeEvents.JavaScriptToNativeEvents,
            BridgeDirection.NativeToJavaScript => BridgeEvents.NativeToJavaScriptEvents,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, null),
        };

        if (string.IsNullOrWhiteSpace(message.EventName) || !allowedEvents.Contains(message.EventName))
        {
            return $"The event '{message.EventName}' is not allowed for {direction}.";
        }

        if (message.Payload.ValueKind is JsonValueKind.Undefined)
        {
            return "The bridge payload is required.";
        }

        return ValidatePayload(message);
    }

    private static string? ValidatePayload(BridgeMessage message)
    {
        if (message.Payload.ValueKind is not JsonValueKind.Object)
        {
            return $"The payload for '{message.EventName}' must be a JSON object.";
        }

        return message.EventName switch
        {
            BridgeEvents.CanvasReady => ValidateArrayProperty(message.Payload, "capabilities"),
            BridgeEvents.SetViewerTracking => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateBooleanProperty(message.Payload, "enabled"),
            BridgeEvents.HideViewer => ValidateStringProperty(message.Payload, "sessionId"),
            BridgeEvents.ViewerStreamFailed => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.AcknowledgeViewerScene => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateStringProperty(message.Payload, "contextId") ?? ValidatePositiveIntegerProperty(message.Payload, "sequence"),
            BridgeEvents.ViewerSceneChanged => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateStringProperty(message.Payload, "contextId") ?? ValidateObjectProperty(message.Payload, "scene"),
            BridgeEvents.SetViewerOptions => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateBooleanProperty(message.Payload, "followCamera") ??
                ValidateBooleanProperty(message.Payload, "pointerVisible") ?? ValidateStringProperty(message.Payload, "pointerColor"),
            BridgeEvents.UpdateViewer => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateStringProperty(message.Payload, "contextId") ??
                ValidateObjectProperty(message.Payload, "scene"),
            BridgeEvents.UpdateViewerPointer or BridgeEvents.ViewerStateChanged => ValidateStringProperty(message.Payload, "sessionId") ??
                ValidateStringProperty(message.Payload, "contextId") ?? ValidateObjectProperty(message.Payload, "viewport") ?? ValidateObjectProperty(message.Payload, "pointer"),
            BridgeEvents.ViewerUpdated => ValidateStringProperty(message.Payload, "sessionId") ?? ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.AnnotationSelectionChanged => ValidateStringProperty(message.Payload, "contextId") ??
                (Input.AnnotationSelection.Parse(message.Payload) is null ? "Invalid annotation selection." : null),
            BridgeEvents.SetAnnotationProperties => ValidateStringProperty(message.Payload, "contextId") ??
                ValidateStringProperty(message.Payload, "selectionKey") ?? ValidateArrayProperty(message.Payload, "elementIds") ??
                ValidateObjectProperty(message.Payload, "settings"),
            BridgeEvents.AnnotationPropertiesApplied => ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.UpdateScreenAnnotation => ValidateStringProperty(message.Payload, "contextId") ??
                (message.Payload.TryGetProperty("action", out var annotationAction) && annotationAction.ValueKind == JsonValueKind.String &&
                 annotationAction.GetString() is "clear" ? null : "Choose a supported annotation action."),
            BridgeEvents.ScreenAnnotationUpdated => message.CorrelationId is null ? "Annotation updates require correlationId." :
                ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.PrepareScreenAnnotation => ValidateStringProperty(message.Payload, "contextId") ?? ValidateObjectProperty(message.Payload, "options"),
            BridgeEvents.InsertScreenAnnotation or BridgeEvents.ScreenAnnotationPrepared => ValidateStringProperty(message.Payload, "contextId") ?? ValidateObjectProperty(message.Payload, "document"),
            BridgeEvents.ScreenAnnotationInserted => ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.CreateElements => ValidateStringProperty(message.Payload, "contextId") ?? ValidateArrayProperty(message.Payload, "elements"),
            BridgeEvents.ApplyOperations => ValidateStringProperty(message.Payload, "contextId") ?? ValidateArrayProperty(message.Payload, "ops"),
            BridgeEvents.NavigateCanvas => ValidateStringProperty(message.Payload, "contextId") ??
                (message.Payload.TryGetProperty("arguments", out var navigationArguments) && navigationArguments.ValueKind == JsonValueKind.Object
                    ? ValidateStringProperty(navigationArguments, "action") : "Navigation arguments must be an object."),
            BridgeEvents.CanvasNavigated => message.CorrelationId is null ? "Navigation results require correlationId." :
                ValidateBooleanProperty(message.Payload, "ok") ?? ValidateStringProperty(message.Payload, "action") ??
                (message.Payload.TryGetProperty("camera", out var camera) && camera.ValueKind == JsonValueKind.Object ? null : "Navigation results require a camera."),
            BridgeEvents.OperationsApplied => message.CorrelationId is null ? "Operation results require correlationId." : ValidateArrayProperty(message.Payload, "createdIds"),
            BridgeEvents.ElementsCreated => message.CorrelationId is null ? "Element conversion requires correlationId." : ValidateArrayProperty(message.Payload, "elements"),
            BridgeEvents.DocumentLoaded =>
                message.CorrelationId is null
                    ? "A document load acknowledgement must include correlationId."
                    : ValidateStringProperty(message.Payload, "fileId"),
            BridgeEvents.DocumentChanged =>
                ValidateBooleanProperty(message.Payload, "isDirty") ??
                ValidateOptionalStringProperty(message.Payload, "fileId") ??
                ValidateOptionalIntegerProperty(message.Payload, "revision") ??
                ValidateOptionalBooleanProperty(message.Payload, "contentDirty") ??
                ValidateOptionalBooleanProperty(message.Payload, "appStateDirty") ??
                ValidateOptionalObjectProperty(message.Payload, "appState"),
            BridgeEvents.ToolChanged => ValidateTool(message.Payload),
            BridgeEvents.ToolLockChanged => ValidateBooleanProperty(message.Payload, "isLocked"),
            BridgeEvents.KeyboardAction => ValidateKeyboardAction(message.Payload),
            BridgeEvents.DocumentSnapshot =>
                message.CorrelationId is null
                    ? "A document snapshot must include correlationId."
                    : ValidateObjectProperty(message.Payload, "document") ??
                        ValidateStringProperty(message.Payload, "fileId") ??
                        ValidateOptionalIntegerProperty(message.Payload, "revision"),
            BridgeEvents.DocumentSnapshotStreamStarted =>
                ValidateStringProperty(message.Payload, "streamId") ??
                ValidateStringProperty(message.Payload, "fileId") ??
                ValidateNonNegativeIntegerProperty(message.Payload, "totalBytes"),
            BridgeEvents.DocumentSnapshotStreamChunk =>
                ValidateStringProperty(message.Payload, "streamId") ??
                ValidateNonNegativeIntegerProperty(message.Payload, "index") ??
                ValidateStringProperty(message.Payload, "base64"),
            BridgeEvents.DocumentSnapshotStreamFinished =>
                ValidateStringProperty(message.Payload, "streamId") ??
                ValidateStringProperty(message.Payload, "fileId") ??
                ValidateNonNegativeIntegerProperty(message.Payload, "totalBytes") ??
                ValidateStringProperty(message.Payload, "sha256"),
            BridgeEvents.DocumentSnapshotStreamFailed =>
                ValidateStringProperty(message.Payload, "streamId") ??
                ValidateStringProperty(message.Payload, "message"),
            BridgeEvents.DocumentPreview =>
                message.CorrelationId is null
                    ? "A document preview must include correlationId."
                    : ValidateStringProperty(message.Payload, "blobData"),
            BridgeEvents.DocumentExport => message.CorrelationId is null
                ? "An export response must include correlationId."
                : CanvasExportValidation.ValidateResponse(message.Payload),
            BridgeEvents.BridgeError => ValidateStringProperty(message.Payload, "message"),
            BridgeEvents.ContentInserted => message.CorrelationId is null
                ? "An insert acknowledgement must include correlationId."
                : ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.MermaidPreview => message.CorrelationId is null
                ? "A Mermaid preview must include correlationId."
                : CanvasInsertValidation.ValidateMermaidPreviewResponse(message.Payload),
            BridgeEvents.RequestMermaidPreview => CanvasInsertValidation.ValidateMermaidPreviewRequest(message.Payload),
            BridgeEvents.RequestMathPreview => CanvasInsertValidation.ValidateMathPreviewRequest(message.Payload),
            BridgeEvents.MathPreview => message.CorrelationId is null
                ? "A math preview must include correlationId."
                : CanvasInsertValidation.ValidateMathPreviewResponse(message.Payload),
            BridgeEvents.PdfDropRequested => CanvasInsertValidation.ValidatePdfDrop(message.Payload),
            BridgeEvents.NativeDropStarted => ValidateDropId(message.Payload) ??
                ValidateStringProperty(message.Payload, "contextId") ??
                ValidateStringProperty(message.Payload, "fileName") ??
                ValidateDropInteger(message.Payload, "size", 1, 64 * 1024 * 1024),
            BridgeEvents.ReadNativeDrop => ValidateDropId(message.Payload) ??
                ValidateDropInteger(message.Payload, "offset", 0, 64 * 1024 * 1024 - 1) ??
                ValidateDropInteger(message.Payload, "length", 1, 128 * 1024),
            BridgeEvents.NativeDropChunk => message.CorrelationId is null ? "A drop chunk must include correlationId." :
                ValidateDropId(message.Payload) ?? ValidateDropInteger(message.Payload, "offset", 0, 64 * 1024 * 1024 - 1) ??
                ValidateStringProperty(message.Payload, "base64"),
            BridgeEvents.ReleaseNativeDrop => ValidateDropId(message.Payload),
            BridgeEvents.CanvasPreferencesChanged =>
                ValidateObjectProperty(message.Payload, "preferences"),
            BridgeEvents.DrawingSettingsChanged =>
                ValidateObjectProperty(message.Payload, "settings"),
            BridgeEvents.SearchResults => message.CorrelationId is null
                ? "Search results must include correlationId."
                : ValidateArrayProperty(message.Payload, "results"),
            BridgeEvents.SearchRequested => null,
            BridgeEvents.ExportRequested => null,
            BridgeEvents.WindowCommandRequested => message.Payload.TryGetProperty("command", out JsonElement windowCommand) &&
                windowCommand.ValueKind == JsonValueKind.String && CanvasMenuCommands.IsWindowCommand(windowCommand.GetString())
                ? null : "The requested window command is not supported.",
            BridgeEvents.PresentationFrames => message.CorrelationId is null
                ? "Presentation frames must include correlationId."
                : ValidateStringProperty(message.Payload, "contextId") ?? ValidatePresentationFrames(message.Payload),
            BridgeEvents.RequestPresentationFrames => ValidateStringProperty(message.Payload, "contextId"),
            BridgeEvents.RequestPresentationPreview => ValidateStringProperty(message.Payload, "contextId") ??
                ValidateStringProperty(message.Payload, "frameId") ?? ValidateStringProperty(message.Payload, "renderKey") ?? ValidateTheme(message.Payload),
            BridgeEvents.InsertContent => CanvasInsertValidation.Validate(message.Payload),
            BridgeEvents.OpenDocument =>
                ValidateObjectProperty(message.Payload, "document") ??
                ValidateStringProperty(message.Payload, "fileName") ??
                ValidateStringProperty(message.Payload, "fileId"),
            BridgeEvents.RequestSnapshot =>
                ValidateStringProperty(message.Payload, "fileId") ??
                ValidateStringProperty(message.Payload, "streamId") ??
                ValidatePositiveIntegerProperty(message.Payload, "chunkSize") ??
                ValidateBooleanProperty(message.Payload, "includeFiles"),
            BridgeEvents.RequestPreview =>
                (message.Payload.TryGetProperty("contextId", out var previewContext) && previewContext.ValueKind != JsonValueKind.Null
                    ? ValidateStringProperty(message.Payload, "contextId")
                    : ValidateObjectProperty(message.Payload, "document")) ??
                ValidateOptionalBooleanProperty(message.Payload, "fitToElements") ??
                ValidateOptionalIntegerProperty(message.Payload, "maxViewportEdge") ??
                ValidateTheme(message.Payload),
            BridgeEvents.RequestExport => CanvasExportValidation.ValidateRequest(message.Payload),
            BridgeEvents.SetTheme => ValidateTheme(message.Payload),
            BridgeEvents.SetCollaborationProfile => ValidateStringProperty(message.Payload, "username"),
            BridgeEvents.SetTool => ValidateTool(message.Payload),
            BridgeEvents.ToggleToolLock => null,
            BridgeEvents.PerformKeyboardAction => ValidateForwardedKeyboardAction(message.Payload),
            BridgeEvents.PerformCanvasCommand => ValidateStringProperty(message.Payload, "contextId") ??
                (message.Payload.TryGetProperty("command", out JsonElement canvasCommand) && canvasCommand.ValueKind == JsonValueKind.String &&
                 CanvasMenuCommands.IsSupported(canvasCommand.GetString()) ? null : "The requested canvas command is not supported."),
            BridgeEvents.RequestCanvasPreferences => null,
            BridgeEvents.SetCanvasPreferences =>
                ValidateObjectProperty(message.Payload, "preferences"),
            BridgeEvents.SetDrawingSettings =>
                ValidateObjectProperty(message.Payload, "settings"),
            BridgeEvents.SetFreehandAutoClose =>
                ValidateBooleanProperty(message.Payload, "enabled"),
            BridgeEvents.Search =>
                ValidateStringProperty(message.Payload, "query") ??
                ValidateBooleanProperty(message.Payload, "caseSensitive"),
            BridgeEvents.FocusSearchResult => ValidateStringProperty(message.Payload, "elementId"),
            BridgeEvents.ClearSearch => null,
            _ => $"No payload schema is registered for '{message.EventName}'.",
        };
    }

    private static string? ValidateDropId(JsonElement payload) =>
        payload.TryGetProperty("id", out JsonElement value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out _)
            ? null : "The drop identifier must be a GUID.";

    private static string? ValidateDropInteger(JsonElement payload, string property, int min, int max) =>
        payload.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int number) && number >= min && number <= max ? null : $"Invalid drop {property}.";

    private static string? ValidateArrayProperty(JsonElement payload, string propertyName)
    {
        return payload.TryGetProperty(propertyName, out JsonElement value) &&
            value.ValueKind is JsonValueKind.Array
            ? null
            : $"The payload property '{propertyName}' must be an array.";
    }

    private static string? ValidateBooleanProperty(JsonElement payload, string propertyName)
    {
        return payload.TryGetProperty(propertyName, out JsonElement value) &&
            value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? null
            : $"The payload property '{propertyName}' must be a boolean.";
    }

    private static string? ValidateObjectProperty(JsonElement payload, string propertyName)
    {
        return payload.TryGetProperty(propertyName, out JsonElement value) &&
            value.ValueKind is JsonValueKind.Object
            ? null
            : $"The payload property '{propertyName}' must be an object.";
    }

    private static string? ValidateStringProperty(JsonElement payload, string propertyName)
    {
        return payload.TryGetProperty(propertyName, out JsonElement value) &&
            value.ValueKind is JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(value.GetString())
            ? null
            : $"The payload property '{propertyName}' must be a non-empty string.";
    }

    private static string? ValidateTheme(JsonElement payload)
    {
        string? propertyError = ValidateStringProperty(payload, "theme");
        if (propertyError is not null)
        {
            return propertyError;
        }

        string? theme = payload.GetProperty("theme").GetString();
        return theme is "light" or "dark" or "system"
            ? null
            : "The canvas theme must be 'light', 'dark', or 'system'.";
    }

    private static string? ValidatePresentationFrames(JsonElement payload)
    {
        if (!payload.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array || frames.GetArrayLength() > 10000)
            return "Presentation frames must be an array of at most 10,000 frames.";
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var frame in frames.EnumerateArray())
        {
            if (frame.ValueKind != JsonValueKind.Object || ValidateStringProperty(frame, "id") is not null ||
                ValidateStringProperty(frame, "title") is not null || ValidateStringProperty(frame, "renderKey") is not null)
                return "Each presentation frame must contain an id, title and renderKey.";
            string id = frame.GetProperty("id").GetString()!;
            if (id.Length > 1024 || !ids.Add(id) || frame.GetProperty("title").GetString()!.Length > 4096 || frame.GetProperty("renderKey").GetString()!.Length != 64)
                return "Invalid or duplicate presentation frame metadata.";
        }
        return null;
    }

    private static string? ValidateOptionalStringProperty(JsonElement payload, string propertyName)
    {
        return !payload.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind is JsonValueKind.Null ||
            value.ValueKind is JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? null
            : $"The payload property '{propertyName}' must be a non-empty string when present.";
    }

    private static string? ValidateOptionalIntegerProperty(JsonElement payload, string propertyName)
    {
        return !payload.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind is JsonValueKind.Null ||
            value.ValueKind is JsonValueKind.Number && value.TryGetInt64(out _)
            ? null
            : $"The payload property '{propertyName}' must be an integer when present.";
    }

    private static string? ValidateOptionalBooleanProperty(JsonElement payload, string propertyName)
    {
        return !payload.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind is JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False
            ? null
            : $"The payload property '{propertyName}' must be a boolean when present.";
    }

    private static string? ValidateOptionalObjectProperty(JsonElement payload, string propertyName)
    {
        return !payload.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind is JsonValueKind.Null or JsonValueKind.Object
            ? null
            : $"The payload property '{propertyName}' must be an object when present.";
    }

    private static string? ValidateNonNegativeIntegerProperty(JsonElement payload, string propertyName)
    {
        return payload.TryGetProperty(propertyName, out JsonElement value) &&
            value.ValueKind is JsonValueKind.Number &&
            value.TryGetInt64(out long number) &&
            number >= 0
            ? null
            : $"The payload property '{propertyName}' must be a non-negative integer.";
    }

    private static string? ValidatePositiveIntegerProperty(JsonElement payload, string propertyName)
    {
        return payload.TryGetProperty(propertyName, out JsonElement value) &&
            value.ValueKind is JsonValueKind.Number &&
            value.TryGetInt64(out long number) &&
            number > 0
            ? null
            : $"The payload property '{propertyName}' must be a positive integer.";
    }

    private static string? ValidateTool(JsonElement payload)
    {
        string? propertyError = ValidateStringProperty(payload, "tool");
        if (propertyError is not null)
        {
            return propertyError;
        }

        string? tool = payload.GetProperty("tool").GetString();
        return tool is
            "selection" or
            "rectangle" or
            "diamond" or
            "ellipse" or
            "arrow" or
            "line" or
            "freedraw" or
            "text" or
            "image" or
            "eraser" or
            "laser" or
            "hand" or
            "frame" or
            "embeddable" or
            "magicframe" or
            "lasso"
            ? null
            : $"The canvas tool '{tool}' is not supported.";
    }

    private static string? ValidateKeyboardAction(JsonElement payload)
    {
        string? propertyError = ValidateStringProperty(payload, "key");
        if (propertyError is not null)
        {
            return propertyError;
        }

        string key = payload.GetProperty("key").GetString()!;
        return CanvasKeyboardShortcuts.IsSupported(key)
            ? null
            : $"The canvas keyboard action '{key}' is not supported.";
    }

    private static string? ValidateForwardedKeyboardAction(JsonElement payload)
    {
        string? propertyError = ValidateStringProperty(payload, "key");
        if (propertyError is not null)
        {
            return propertyError;
        }

        string key = payload.GetProperty("key").GetString()!;
        return CanvasKeyboardShortcuts.IsForwardedAction(key)
            ? null
            : $"The forwarded canvas keyboard action '{key}' is not supported.";
    }
}
