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
    public const string DocumentExport = "document.export";
    public const string ToolChanged = "canvas.toolChanged";
    public const string ToolLockChanged = "canvas.toolLockChanged";
    public const string KeyboardAction = "canvas.keyboardAction";
    public const string BridgeError = "bridge.error";
    public const string ContentInserted = "canvas.contentInserted";
    public const string MermaidPreview = "canvas.mermaidPreview";
    public const string RequestMermaidPreview = "canvas.requestMermaidPreview";
    public const string MathPreview = "canvas.mathPreview";
    public const string RequestMathPreview = "canvas.requestMathPreview";
    public const string PdfDropRequested = "canvas.pdfDropRequested";
    public const string CanvasPreferencesChanged = "canvas.preferencesChanged";
    public const string DrawingSettingsChanged = "canvas.drawingSettingsChanged";
    public const string SearchResults = "canvas.searchResults";
    public const string SearchRequested = "canvas.searchRequested";
    public const string ExportRequested = "canvas.exportRequested";
    public const string WindowCommandRequested = "canvas.windowCommandRequested";
    public const string InsertContent = "canvas.insertContent";

    public const string OpenDocument = "document.open";
    public const string RequestSnapshot = "document.requestSnapshot";
    public const string RequestPreview = "document.requestPreview";
    public const string RequestExport = "document.requestExport";
    public const string SetTheme = "canvas.setTheme";
    public const string SetCollaborationProfile = "canvas.setCollaborationProfile";
    public const string SetTool = "canvas.setTool";
    public const string ToggleToolLock = "canvas.toggleToolLock";
    public const string PerformKeyboardAction = "canvas.performKeyboardAction";
    public const string PerformCanvasCommand = "canvas.performCommand";
    public const string RequestCanvasPreferences = "canvas.requestPreferences";
    public const string SetCanvasPreferences = "canvas.setPreferences";
    public const string SetDrawingSettings = "canvas.setDrawingSettings";
    public const string Search = "canvas.search";
    public const string FocusSearchResult = "canvas.focusSearchResult";
    public const string ClearSearch = "canvas.clearSearch";
    public const string RequestPresentationFrames = "canvas.requestPresentationFrames";
    public const string PresentationFrames = "canvas.presentationFrames";
    public const string RequestPresentationPreview = "canvas.requestPresentationPreview";
    public const string UpdateScreenAnnotation = "canvas.updateScreenAnnotation";
    public const string ScreenAnnotationUpdated = "canvas.screenAnnotationUpdated";
    public const string AnnotationSelectionChanged = "canvas.annotationSelectionChanged";
    public const string SetAnnotationProperties = "canvas.setAnnotationProperties";
    public const string AnnotationPropertiesApplied = "canvas.annotationPropertiesApplied";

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
        DocumentExport,
        ToolChanged,
        ToolLockChanged,
        KeyboardAction,
        BridgeError,
        ContentInserted,
        MermaidPreview,
        MathPreview,
        PdfDropRequested,
        CanvasPreferencesChanged,
        DrawingSettingsChanged,
        SearchResults,
        SearchRequested,
        ExportRequested,
        WindowCommandRequested,
        PresentationFrames,
        ScreenAnnotationUpdated,
        AnnotationSelectionChanged,
        AnnotationPropertiesApplied,
    };

    internal static readonly ISet<string> NativeToJavaScriptEvents = new HashSet<string>(
        StringComparer.Ordinal)
    {
        OpenDocument,
        RequestSnapshot,
        RequestPreview,
        RequestExport,
        SetTheme,
        SetCollaborationProfile,
        SetTool,
        ToggleToolLock,
        PerformKeyboardAction,
        PerformCanvasCommand,
        InsertContent,
        RequestMermaidPreview,
        RequestMathPreview,
        RequestCanvasPreferences,
        SetCanvasPreferences,
        SetDrawingSettings,
        Search,
        FocusSearchResult,
        ClearSearch,
        RequestPresentationFrames,
        RequestPresentationPreview,
        UpdateScreenAnnotation,
        SetAnnotationProperties,
    };
}
