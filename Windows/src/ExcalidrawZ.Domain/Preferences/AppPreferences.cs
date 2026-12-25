using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Domain.Preferences;

public sealed class AppPreferences
{
    public AiByokProfile[] AiByokProfiles { get; set; } = [];
    public string? SelectedAiByokProfile { get; set; }
    public bool AiOptimizedByok { get; set; }
    public string? AiSchemeDefaultProfile { get; set; }
    public static IReadOnlyList<string> DefaultToolOrder { get; } = Array.AsReadOnly(new[]
    {
        "selection", "rectangle", "diamond", "ellipse", "arrow", "line", "freedraw", "text",
        "image", "eraser", "laser", "lasso", "hand", "frame", "embeddable", "magicframe",
    });

    public string AppTheme { get; set; } = "system";
    public string CanvasTheme { get; set; } = "system";
    public string[] AddedFonts { get; set; } = [];
    public string FolderStructure { get; set; } = "disclosure";
    public bool ShowMyFiles { get; set; } = true;
    public string DefaultGroupName { get; set; } = Documents.LibraryGroupDisplayNames.DefaultName;
    public bool FeatureTipsEnabled { get; set; } = true;
    public string[] DismissedFeatureTips { get; set; } = [];
    public Version? LastSeenWhatsNewVersion { get; set; }
    public bool AutomaticallyCheckForUpdates { get; set; } = true;
    public bool McpEnabled { get; set; }
    public bool McpOptimized { get; set; }
    public int McpPort { get; set; } = 8490;
    public string? McpReadMe { get; set; }
    public HashSet<string> AutomationExcludedDrawings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AnnotationShortcutEnabled { get; set; } = true;
    public uint AnnotationShortcutModifiers { get; set; } = 3;
    public uint AnnotationShortcutKey { get; set; } = 65;
    public ScreenAnnotationPreferences AnnotationSave { get; set; } = new();
    public Dictionary<string, ScreenAnnotationToolbarPlacement> AnnotationToolbarPlacements { get; set; } = new(StringComparer.Ordinal);
    public bool AutomaticBackups { get; set; } = true;
    public string FileSortField { get; set; } = "updatedAt";
    public double TrailingSidebarWidth { get; set; } = 350;
    public bool ViewerFollowsCamera { get; set; } = true;
    public bool ViewerPointerVisible { get; set; } = true;
    public string ViewerPointerColor { get; set; } = "#ffa8a8";
    public Dictionary<string, long> FileRanks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> FolderRanks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string[] ToolOrder { get; set; } = DefaultToolOrder.ToArray();
    public bool FreehandAutoCloseEnabled { get; set; } = true;
    public JsonObject DrawingDefaults { get; set; } = new();

    public void Normalize()
    {
        AiByokProfiles = (AiByokProfiles ?? []).Where(profile => profile is not null && Guid.TryParseExact(profile.Id, "N", out _) &&
            profile.BaseUrl is not null && profile.Provider is not null && !string.IsNullOrEmpty(profile.Model))
            .DistinctBy(profile => profile.Id).ToArray();
        if (!AiByokProfiles.Any(profile => profile.Id == SelectedAiByokProfile))
        {
            SelectedAiByokProfile = null;
            AiOptimizedByok = false;
        }
        AppTheme = NormalizeTheme(AppTheme);
        ViewerPointerColor = ViewerPointerColor is { Length: 7 } && ViewerPointerColor[0] == '#' && ViewerPointerColor.Skip(1).All(Uri.IsHexDigit)
            ? ViewerPointerColor.ToLowerInvariant() : "#ffa8a8";
        CanvasTheme = NormalizeTheme(CanvasTheme);
        AddedFonts = (AddedFonts ?? []).Where(name => !string.IsNullOrWhiteSpace(name) && name.Length <= 200)
            .Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToArray();
        FolderStructure = FolderStructure == "tree" ? "tree" : "disclosure";
        DefaultGroupName = Documents.LibraryGroupDisplayNames.NormalizeDefaultName(DefaultGroupName);
        DismissedFeatureTips = (DismissedFeatureTips ?? []).Where(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 100).Distinct(StringComparer.Ordinal).Take(100).ToArray();
        McpPort = McpPort is >= 1024 and <= 65535 ? McpPort : 8490;
        if (McpReadMe?.Length > 256 * 1024) McpReadMe = null;
        AutomationExcludedDrawings = (AutomationExcludedDrawings ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AnnotationShortcutModifiers &= 15;
        if (AnnotationShortcutKey is 0 or > 255) AnnotationShortcutKey = 65;
        AnnotationSave ??= new();
        AnnotationSave.Normalize();
        AnnotationToolbarPlacements = (AnnotationToolbarPlacements ?? []).Where(pair =>
            pair.Key.Length <= 100 && pair.Value is { IsValid: true }).Take(20)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        FileSortField = NormalizeFileSortField(FileSortField);
        TrailingSidebarWidth = double.IsFinite(TrailingSidebarWidth)
            ? Math.Clamp(TrailingSidebarWidth, 280, 400)
            : 350;
        Dictionary<string, long> normalizedRanks = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, long rank) in FileRanks ?? [])
        {
            if (string.IsNullOrWhiteSpace(path) || rank < 0)
            {
                continue;
            }

            try
            {
                normalizedRanks[Path.GetFullPath(path)] = rank;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                // Ignore malformed paths from an older or manually edited settings file.
            }
        }
        FileRanks = normalizedRanks;
        FolderRanks = new Dictionary<string, long>(FolderRanks ?? [], StringComparer.OrdinalIgnoreCase);
        ToolOrder = (ToolOrder ?? []).Where(DefaultToolOrder.Contains)
            .Concat(DefaultToolOrder).Distinct(StringComparer.Ordinal).ToArray();
        DrawingDefaults = SelectDrawingSettings(DrawingDefaults ?? new());
    }

    public static string NormalizeTheme(string? theme) => theme is "light" or "dark" ? theme : "system";

    public static string NormalizeFileSortField(string? field) => field switch
    {
        "name" => "name",
        "rank" => "rank",
        _ => "updatedAt",
    };

    public static JsonObject SelectDrawingSettings(JsonObject source)
    {
        JsonObject result = new();
        foreach ((string key, JsonNode? value) in source)
        {
            if (key is "currentItemStrokeWidthKey" or "currentItemStrokeWidth" or "currentItemStrokeVariability"
                or "currentItemStrokeColor" or "currentItemBackgroundColor" or "currentItemStrokeStyle"
                or "currentItemFillStyle" or "currentItemRoughness" or "currentItemOpacity"
                or "currentItemFontFamily" or "currentItemFontSize" or "currentItemTextAlign"
                or "currentItemRoundness" or "currentItemArrowType" or "currentItemStartArrowhead"
                or "currentItemEndArrowhead")
            {
                if (value is null or JsonValue)
                {
                    result[key] = value?.DeepClone();
                }
            }
        }
        if (!result.ContainsKey("currentItemStrokeWidthKey") &&
            result["currentItemStrokeWidth"] is JsonValue width && width.GetValueKind() == JsonValueKind.Number &&
            JsonSerializer.SerializeToElement(width).TryGetDouble(out double legacyWidth))
        {
            string? widthKey = legacyWidth switch { 1 => "thin", 2 => "medium", 4 => "bold", _ => null };
            if (widthKey is not null) result["currentItemStrokeWidthKey"] = widthKey;
        }
        return result;
    }

    public JsonElement CreateInitialAppState()
    {
        // Explicit defaults prevent the web canvas from inheriting the previous file's tool state.
        JsonObject state = new()
        {
            ["currentItemStrokeWidthKey"] = "medium", ["currentItemStrokeWidth"] = 2,
            ["currentItemStrokeVariability"] = "constant", ["currentItemStrokeColor"] = "#1e1e1e",
            ["currentItemBackgroundColor"] = "transparent", ["currentItemStrokeStyle"] = "solid",
            ["currentItemFillStyle"] = "solid", ["currentItemRoughness"] = 1, ["currentItemOpacity"] = 100,
            ["currentItemFontFamily"] = 5, ["currentItemFontSize"] = 20, ["currentItemTextAlign"] = "left",
            ["currentItemRoundness"] = "round", ["currentItemArrowType"] = "sharp",
            ["currentItemStartArrowhead"] = null, ["currentItemEndArrowhead"] = "arrow",
            ["gridSize"] = null, ["viewBackgroundColor"] = "#ffffff",
        };
        foreach ((string key, JsonNode? value) in SelectDrawingSettings(DrawingDefaults))
            state[key] = value?.DeepClone();
        state["currentItemStrokeWidth"] = state["currentItemStrokeWidthKey"]?.ToString() switch
        {
            "thin" => 1, "bold" => 4, _ => 2,
        };
        return JsonSerializer.SerializeToElement(state);
    }
}
