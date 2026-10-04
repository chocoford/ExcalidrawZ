using System.Text.Json;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Libraries;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class CanvasLibraryStoreTests
{
    private string directory = null!;
    private string StorePath => Path.Combine(directory, "libraries", "collections.json");

    [TestInitialize]
    public void Initialize() => directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.Libraries.Tests.{Guid.NewGuid():N}");

    [TestCleanup]
    public void Cleanup() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }

    private static CanvasLibrary Library(string name, params string[] ids) => new(Guid.NewGuid(), name, ExcalidrawLibraryDocument.Parse(
        JsonSerializer.Serialize(new { type = "excalidrawlib", version = 2, future = "keep", libraryItems = ids.Select(id => new
        { id, name = id, elements = new[] { new { id = "shape", type = "rectangle", x = 0, y = 0, width = 40, height = 40 } } }) })));

    [TestMethod]
    public async Task LibrariesRoundTripAndEmptySaveRemovesAll()
    {
        CanvasLibraryStore store = new(StorePath);
        Assert.AreEqual(0, store.Load().Count);
        var library = Library("UI", "button", "window");
        await store.SaveAsync([library]);
        var loaded = store.Load();
        Assert.AreEqual(library.Id, loaded[0].Id);
        Assert.AreEqual("UI", loaded[0].Name);
        Assert.AreEqual(2, loaded[0].Document.Items.Count);
        Assert.AreEqual("keep", loaded[0].Document.Root.GetProperty("future").GetString());
        await store.SaveAsync([]);
        Assert.AreEqual(0, new CanvasLibraryStore(StorePath).Load().Count);
    }

    [TestMethod]
    public void RepeatedImportKeepsCollectionIdAndDeduplicatesItems()
    {
        var current = Library("UI", "button");
        var imported = Library("ui", "button", "window");
        var merged = CanvasLibraryStore.Merge([current], [imported, imported]);
        Assert.AreEqual(1, merged.Count);
        Assert.AreEqual(current.Id, merged[0].Id);
        Assert.AreEqual(2, merged[0].Document.Items.Count);
        Assert.AreEqual("button", merged[0].Document.Items[0].Id);
        Assert.AreEqual("window", merged[0].Document.Items[1].Id);
    }

    [TestMethod]
    public async Task InvalidStoreIsReportedWithoutOverwritingTheOriginal()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        await File.WriteAllTextAsync(StorePath, "invalid JSON");
        Assert.Throws<JsonException>(() => new CanvasLibraryStore(StorePath).Load());
        Assert.AreEqual("invalid JSON", await File.ReadAllTextAsync(StorePath));
    }

    [TestMethod]
    public void DifferentNamedLibrariesStaySeparate() => Assert.AreEqual(2,
        CanvasLibraryStore.Merge([Library("UI", "button")], [Library("Charts", "bar")]).Count);
}
