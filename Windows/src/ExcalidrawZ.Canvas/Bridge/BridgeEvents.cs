namespace ExcalidrawZ.Canvas.Bridge;

public static class BridgeEvents
{
    public const string CanvasReady = "canvas.ready";
    public const string DocumentLoaded = "document.loaded";
    public const string DocumentChanged = "document.changed";
    public const string DocumentSnapshot = "document.snapshot";
    public const string DocumentSnapshotStreamStarted = "document.snapshotStreamStarted";
    public const string DocumentSnapshotStreamChunk = "document.snapshotStreamChunk";
    public const string DocumentSnapshotStreamFinished = "document.snapshotStreamFinished";
    public const string DocumentSnapshotStreamFailed = "document.snapshotStreamFailed";
    public const string DocumentPreview = "document.preview";
    public const string ToolChanged = "canvas.toolChanged";
    public const string ToolLockChanged = "canvas.toolLockChanged";
    public const string KeyboardAction = "canvas.keyboardAction";
    public const string BridgeError = "bridge.error";

    public const string OpenDocument = "document.open";
    public const string RequestSnapshot = "document.requestSnapshot";
    public const string RequestPreview = "document.requestPreview";
    public const string SetTheme = "canvas.setTheme";
    public const string SetTool = "canvas.setTool";
    public const string ToggleToolLock = "canvas.toggleToolLock";
    public const string PerformKeyboardAction = "canvas.performKeyboardAction";

    internal static readonly ISet<string> JavaScriptToNativeEvents = new HashSet<string>(
        StringComparer.Ordinal)
    {
        CanvasReady,
        DocumentLoaded,
        DocumentChanged,
        DocumentSnapshot,
        DocumentSnapshotStreamStarted,
        DocumentSnapshotStreamChunk,
        DocumentSnapshotStreamFinished,
        DocumentSnapshotStreamFailed,
        DocumentPreview,
        ToolChanged,
        ToolLockChanged,
        KeyboardAction,
        BridgeError,
    };

    internal static readonly ISet<string> NativeToJavaScriptEvents = new HashSet<string>(
        StringComparer.Ordinal)
    {
        OpenDocument,
        RequestSnapshot,
        RequestPreview,
        SetTheme,
        SetTool,
        ToggleToolLock,
        PerformKeyboardAction,
    };
}
