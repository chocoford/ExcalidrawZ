using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class CollaborationPreviewStoreTests
{
    private string directory = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.RoomPreviews.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public async Task RestartRestoresRoomContentsViewportAndImageResourcesWithoutChangingTheSourceDrawing()
    {
        string source = Path.Combine(directory, "original.excalidraw");
        await File.WriteAllTextAsync(source, ExcalidrawDocument.CreateEmpty().ToJson());
        string original = await File.ReadAllTextAsync(source);
        ExcalidrawDocument snapshot = ExcalidrawDocument.Parse("""
            {"type":"excalidraw","version":2,"elements":[{"id":"latest","type":"image","fileId":"asset"}],
             "appState":{"scrollX":123,"scrollY":-40,"zoom":{"value":1.5}},
             "files":{"asset":{"dataURL":"data:image/png;base64,eA==","mimeType":"image/png"}}}
            """);
        CollaborationPreviewStore firstRun = new(Path.Combine(directory, "previews"));
        await firstRun.SaveAsync("room-a,secret-a", snapshot);
        CollaborationPreviewStore restarted = new(Path.Combine(directory, "previews"));
        ExcalidrawDocument restored = ExcalidrawDocument.Parse(await File.ReadAllTextAsync(restarted.GetPath("room-a,secret-a")));
        Assert.AreEqual("latest", restored.Root.GetProperty("elements")[0].GetProperty("id").GetString());
        Assert.AreEqual(123, restored.Root.GetProperty("appState").GetProperty("scrollX").GetInt32());
        Assert.AreEqual(1.5, restored.Root.GetProperty("appState").GetProperty("zoom").GetProperty("value").GetDouble());
        Assert.AreEqual("data:image/png;base64,eA==", restored.Root.GetProperty("files").GetProperty("asset").GetProperty("dataURL").GetString());
        Assert.AreEqual(original, await File.ReadAllTextAsync(source));
        Assert.IsFalse(Path.GetFileName(restarted.GetPath("room-a,secret-a")).Contains("secret-a", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task UpdatingOneRoomDoesNotReplaceAnotherRoomsCover()
    {
        CollaborationPreviewStore store = new(Path.Combine(directory, "previews"));
        ExcalidrawDocument first = ExcalidrawDocument.Parse("""{"elements":[{"id":"first"}],"appState":{},"files":{}}""");
        await store.SaveAsync("room-a,key-a", first);
        await store.SaveAsync("room-b,key-b", ExcalidrawDocument.CreateEmpty());
        Assert.AreNotEqual(store.GetPath("room-a,key-a"), store.GetPath("room-b,key-b"));
        Assert.AreEqual(first.ToJson(writeIndented: false), await File.ReadAllTextAsync(store.GetPath("room-a,key-a")));
    }

    [TestMethod]
    public async Task FailedRefreshRetainsTheLastCompleteRoomPreview()
    {
        string previews = Path.Combine(directory, "previews");
        CollaborationPreviewStore store = new(previews);
        await store.SaveAsync("room,key", ExcalidrawDocument.CreateEmpty());
        string previous = await File.ReadAllTextAsync(store.GetPath("room,key"));
        CollaborationPreviewStore failing = new(previews, new FailingWriter());
        await Assert.ThrowsExactlyAsync<IOException>(() => failing.SaveAsync("room,key", ExcalidrawDocument.CreateEmpty()));
        Assert.AreEqual(previous, await File.ReadAllTextAsync(store.GetPath("room,key")));
    }

    private sealed class FailingWriter : IAtomicDocumentStore
    {
        public Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
            throw new IOException("Injected preview write failure");
    }
}
