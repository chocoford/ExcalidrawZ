using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class AppPreferencesStoreTests
{
    private string directory = null!;
    private string SettingsPath => Path.Combine(directory, "preferences", "settings.json");

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.Settings.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public async Task PreferencesRoundTripIndependentThemesAndDrawingDefaults()
    {
        using AppPreferencesStore store = new(SettingsPath);
        AppPreferences preferences = new()
        {
            AppTheme = "dark", CanvasTheme = "light",
            FileSortField = "name",
            TrailingSidebarWidth = 392,
            FileRanks = new Dictionary<string, long> { [Path.Combine(directory, "Drawing.excalidraw")] = 3 },
            DrawingDefaults = new JsonObject { ["currentItemStrokeColor"] = "#ff0000", ["currentItemEndArrowhead"] = null },
            ToolOrder = ["text", "rectangle"],
            AnnotationSave = new() { Destination = "clipboard", Format = "jpeg", Quality = "compact" },
            AnnotationToolbarPlacements = new() { ["display-1"] = new(0.6, 0.7) },
        };
        await store.SaveAsync(preferences);
        AppPreferences restored = store.Load();
        Assert.AreEqual("dark", restored.AppTheme);
        Assert.AreEqual("light", restored.CanvasTheme);
        Assert.AreEqual("name", restored.FileSortField);
        Assert.AreEqual(392, restored.TrailingSidebarWidth);
        Assert.AreEqual(3, restored.FileRanks[Path.Combine(directory, "Drawing.excalidraw")]);
        Assert.AreEqual("text", restored.ToolOrder[0]);
        Assert.AreEqual("clipboard", restored.AnnotationSave.Destination);
        Assert.AreEqual("jpeg", restored.AnnotationSave.Format);
        Assert.AreEqual("compact", restored.AnnotationSave.Quality);
        Assert.AreEqual(new ScreenAnnotationToolbarPlacement(0.6, 0.7), restored.AnnotationToolbarPlacements["display-1"]);
        Assert.AreEqual("#ff0000", restored.DrawingDefaults["currentItemStrokeColor"]!.GetValue<string>());
        Assert.IsTrue(restored.DrawingDefaults.ContainsKey("currentItemEndArrowhead"));
        Assert.IsNull(restored.DrawingDefaults["currentItemEndArrowhead"]);
    }

    [TestMethod]
    public async Task RapidChangesPersistTheNewestCompleteSnapshot()
    {
        using AppPreferencesStore store = new(SettingsPath);
        AppPreferences preferences = new();
        Task first = store.SaveAsync(preferences);
        preferences.CanvasTheme = "dark";
        Task second = store.SaveAsync(preferences);
        preferences.CanvasTheme = "light";
        Task last = store.SaveAsync(preferences);
        await Task.WhenAll(first, second, last);
        Assert.AreEqual("light", store.Load().CanvasTheme);
    }

    [TestMethod]
    public void InvalidSettingsAreReportedWithoutOverwritingTheFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, "{broken");
        using AppPreferencesStore store = new(SettingsPath);
        Assert.ThrowsExactly<JsonException>(() => store.Load());
        Assert.AreEqual("{broken", File.ReadAllText(SettingsPath));
    }

    [TestMethod]
    public async Task SeparateEditorsPreserveEachOthersSettingsAndExclusions()
    {
        using AppPreferencesStore first = new(SettingsPath);
        using AppPreferencesStore second = new(SettingsPath);
        AppPreferences a = first.Load(), b = second.Load();
        string firstDrawing = Path.Combine(directory, "First.excalidraw");
        string secondDrawing = Path.Combine(directory, "Second.excalidraw");
        a.AppTheme = "dark";
        a.AutomationExcludedDrawings.Add(firstDrawing);
        await first.SaveAsync(a);
        b.CanvasTheme = "light";
        b.AutomationExcludedDrawings.Add(secondDrawing);
        await second.SaveAsync(b);
        a.AutomationExcludedDrawings.Remove(firstDrawing);
        await first.SaveAsync(a);

        AppPreferences saved = second.Load();
        Assert.AreEqual("dark", saved.AppTheme);
        Assert.AreEqual("light", saved.CanvasTheme);
        CollectionAssert.AreEquivalent(new[] { secondDrawing }, saved.AutomationExcludedDrawings.ToArray());
    }

    [TestMethod]
    public void NormalizationKeepsValidOrderAndRejectsUnrelatedCapturedState()
    {
        AppPreferences preferences = new()
        {
            AppTheme = "invalid",
            TrailingSidebarWidth = double.PositiveInfinity,
            FileSortField = "invalid",
            FileRanks = new Dictionary<string, long> { [Path.Combine(directory, "Drawing.excalidraw")] = -1 },
            ToolOrder = ["text", "text", "unknown", "arrow"],
            DrawingDefaults = new JsonObject
            {
                ["currentItemOpacity"] = 75, ["scrollX"] = 500, ["theme"] = "dark",
                ["selectedElementIds"] = new JsonObject { ["a"] = true },
            },
        };
        preferences.Normalize();
        Assert.AreEqual("system", preferences.AppTheme);
        Assert.AreEqual("updatedAt", preferences.FileSortField);
        Assert.AreEqual(350, preferences.TrailingSidebarWidth);
        Assert.IsEmpty(preferences.FileRanks);
        Assert.AreEqual("text", preferences.ToolOrder[0]);
        Assert.AreEqual("arrow", preferences.ToolOrder[1]);
        Assert.AreEqual(AppPreferences.DefaultToolOrder.Count, preferences.ToolOrder.Distinct().Count());
        Assert.AreEqual(1, preferences.DrawingDefaults.Count);
    }

    [TestMethod]
    public void NewCanvasesHaveCompleteDefaultsAndCaptureLegacyStrokeWidth()
    {
        AppPreferences preferences = new()
        {
            DrawingDefaults = new JsonObject { ["currentItemStrokeWidth"] = 4 },
        };
        preferences.Normalize();
        Assert.AreEqual("bold", preferences.DrawingDefaults["currentItemStrokeWidthKey"]!.GetValue<string>());
        JsonElement state = preferences.CreateInitialAppState();
        Assert.AreEqual(4, state.GetProperty("currentItemStrokeWidth").GetInt32());
        Assert.AreEqual(100, state.GetProperty("currentItemOpacity").GetInt32());
        Assert.AreEqual("#1e1e1e", state.GetProperty("currentItemStrokeColor").GetString());
        Assert.AreEqual(JsonValueKind.Null, state.GetProperty("currentItemStartArrowhead").ValueKind);
    }

    [TestMethod]
    public async Task DefaultsOnlyAffectNewFilesAndPreserveSceneStructure()
    {
        DefaultLibraryDocumentService documents = new(new AtomicFileDocumentStore(), directory);
        CreatedLibraryDocument original = await documents.CreateAsync();
        string originalJson = await File.ReadAllTextAsync(original.Path);
        AppPreferences preferences = new()
        {
            DrawingDefaults = new JsonObject { ["currentItemOpacity"] = 35, ["currentItemFontFamily"] = 8 },
        };
        CreatedLibraryDocument created = await documents.CreateAsync(initialAppState: preferences.CreateInitialAppState());
        ExcalidrawDocument document = ExcalidrawDocument.Parse(await File.ReadAllTextAsync(created.Path));
        Assert.AreEqual(35, document.Root.GetProperty("appState").GetProperty("currentItemOpacity").GetInt32());
        Assert.AreEqual("#ffffff", document.Root.GetProperty("appState").GetProperty("viewBackgroundColor").GetString());
        Assert.AreEqual(0, document.Root.GetProperty("elements").GetArrayLength());
        Assert.AreEqual(originalJson, await File.ReadAllTextAsync(original.Path));
    }
}
