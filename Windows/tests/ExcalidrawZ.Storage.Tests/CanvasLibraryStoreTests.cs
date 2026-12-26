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
    public void ReimportCanReplaceTheMatchingLibraryOrCreateAnIndependentCopy()
    {
        var current = Library("UI", "button");
        var imported = Library("ui", "button", "window");
        var input = new CanvasLibraryImport(imported, imported with { Document = imported.Document.WithItems([imported.Document.Items[1].Root]) });
        var plan = CanvasLibraryStore.PlanImport([current], [input]);
        Assert.AreEqual(current.Id, plan.Imports.Single().ReplacementId);
        var updated = CanvasLibraryStore.ApplyImport([current], plan.Imports).Single();
        Assert.AreEqual(current.Id, updated.Id);
        Assert.AreEqual("window", updated.Document.Items.Single().Id);
        var copies = CanvasLibraryStore.ApplyImport([current], [input]);
        Assert.AreEqual(2, copies.Count);
        Assert.AreNotEqual(copies[0].Id, copies[1].Id);
        Assert.IsTrue(CanvasLibraryStore.PlanImport([current, Library("UI", "button")], [input]).Ambiguous);
        Assert.ThrowsExactly<InvalidOperationException>(() => CanvasLibraryStore.ApplyImport([], plan.Imports));
    }

    [TestMethod]
    public async Task ConcurrentImportsMergeAndAStaleEditDoesNotReplaceThem()
    {
        CanvasLibraryStore first = new(StorePath), second = new(StorePath);
        var a = Library("UI", "button");
        var b = Library("Charts", "bar");
        var snapshot = first.Load();
        await Task.WhenAll(first.UpdateAsync(libraries => CanvasLibraryStore.ApplyImport(libraries, [new(a, a)])),
            second.UpdateAsync(libraries => CanvasLibraryStore.ApplyImport(libraries, [new(b, b)])));
        Assert.IsFalse(await first.TrySaveAsync(snapshot, [a]));
        var fresh = first.Load();
        Assert.IsTrue(await first.TrySaveAsync(fresh, fresh.Where(library => library.Name != a.Name).ToArray()));
        Assert.AreEqual(b.Name, second.Load().Single().Name);
    }

    [TestMethod]
    public async Task InvalidStoreIsReportedWithoutOverwritingTheOriginal()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        await File.WriteAllTextAsync(StorePath, "invalid JSON");
        Assert.Throws<JsonException>(() => new CanvasLibraryStore(StorePath).Load());
        Assert.AreEqual("invalid JSON", await File.ReadAllTextAsync(StorePath));
    }

}
