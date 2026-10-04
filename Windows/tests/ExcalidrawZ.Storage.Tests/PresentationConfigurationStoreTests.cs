using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Presentation;
using ExcalidrawZ.Storage.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class PresentationConfigurationStoreTests
{
    private string directory = null!;
    private string StorePath => Path.Combine(directory, "presentation.json");
    private string DrawingPath => Path.Combine(directory, "drawings", "Test.excalidraw");
    private static PresentationConfiguration Configuration => new() { Pages = [new("frame", true, "slide", 0.8, "Speaker notes")] };
    [TestInitialize] public void Initialize() => directory = Path.Combine(Path.GetTempPath(), "ExcalidrawZ.Presentation.Tests." + Guid.NewGuid().ToString("N"));
    [TestCleanup] public void Cleanup() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }

    [TestMethod]
    public async Task SettingsRoundTripSeparatelyWithoutTouchingTheDrawing()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DrawingPath)!);
        await File.WriteAllTextAsync(DrawingPath, "drawing bytes");
        using (PresentationConfigurationStore store = new(StorePath))
            await store.SaveAsync(PresentationConfigurationStore.FileKey(DrawingPath), Configuration);
        using PresentationConfigurationStore reopened = new(StorePath);
        var restored = await reopened.LoadAsync(PresentationConfigurationStore.FileKey(DrawingPath.ToLowerInvariant()));
        Assert.AreEqual(Configuration.Pages[0], restored.Pages[0]);
        Assert.AreEqual("drawing bytes", await File.ReadAllTextAsync(DrawingPath));
        StringAssert.Contains(await File.ReadAllTextAsync(StorePath), "frameID");
    }

    [TestMethod]
    public async Task MovesCopiesAndDeletionKeepOtherDocumentsAndRoomsIsolated()
    {
        using PresentationConfigurationStore store = new(StorePath);
        string renamed = Path.Combine(directory, "drawings", "Renamed.excalidraw");
        string other = Path.Combine(directory, "drawings-other", "Other.excalidraw");
        await store.SaveAsync(PresentationConfigurationStore.FileKey(DrawingPath), Configuration);
        await store.SaveAsync(PresentationConfigurationStore.FileKey(other), Configuration);
        await store.SaveAsync(PresentationConfigurationStore.RoomKey("ABC"), Configuration);
        await store.RelocateAsync(DrawingPath, renamed);
        Assert.AreEqual(0, (await store.LoadAsync(PresentationConfigurationStore.FileKey(DrawingPath))).Pages.Count);
        string copy = Path.Combine(directory, "drawings", "Copy.excalidraw");
        await store.CopyAsync(renamed, copy);
        await store.SaveAsync(PresentationConfigurationStore.FileKey(copy), new());
        Assert.AreEqual(1, (await store.LoadAsync(PresentationConfigurationStore.FileKey(renamed))).Pages.Count);
        await store.RelocateAsync(Path.Combine(directory, "drawings"), Path.Combine(directory, "moved"));
        Assert.AreEqual(1, (await store.LoadAsync(PresentationConfigurationStore.FileKey(Path.Combine(directory, "moved", "Renamed.excalidraw")))).Pages.Count);
        await store.RemoveUnderAsync(Path.Combine(directory, "moved"));
        Assert.AreEqual(1, (await store.LoadAsync(PresentationConfigurationStore.FileKey(other))).Pages.Count);
        Assert.AreEqual(1, (await store.LoadAsync(PresentationConfigurationStore.RoomKey("ABC"))).Pages.Count);
        Assert.AreEqual(0, (await store.LoadAsync(PresentationConfigurationStore.RoomKey("abc"))).Pages.Count);
    }

    [TestMethod]
    public async Task ConcurrentFileSavesNeverReplaceAnotherFilesConfiguration()
    {
        using PresentationConfigurationStore store = new(StorePath);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(index => store.SaveAsync("room:" + index, new() { Pages = [new("frame-" + index)] })));
        for (int index = 0; index < 12; index++) Assert.AreEqual("frame-" + index, (await store.LoadAsync("room:" + index)).Pages[0].FrameId);
    }

    [TestMethod]
    public async Task DamagedAndFutureSettingsAreNeverOverwritten()
    {
        Directory.CreateDirectory(directory);
        foreach (string json in new[] { "not JSON", "{\"room:a\":{\"version\":99,\"pages\":[]}}", "{\"room:a\":{\"pages\":null}}" })
        {
            await File.WriteAllTextAsync(StorePath, json);
            using PresentationConfigurationStore store = new(StorePath);
            await Assert.ThrowsAsync<Exception>(() => store.SaveAsync("room:b", Configuration));
            Assert.AreEqual(json, await File.ReadAllTextAsync(StorePath));
        }
    }

    [TestMethod]
    public async Task FailedAtomicWriteKeepsPreviouslySavedSettings()
    {
        using (PresentationConfigurationStore store = new(StorePath)) await store.SaveAsync("room:a", Configuration);
        string before = await File.ReadAllTextAsync(StorePath);
        using PresentationConfigurationStore failing = new(StorePath, new FailingWriter());
        await Assert.ThrowsAsync<IOException>(() => failing.SaveAsync("room:b", Configuration));
        Assert.AreEqual(before, await File.ReadAllTextAsync(StorePath));
    }

    private sealed class FailingWriter : IAtomicDocumentStore
    {
        public Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) => throw new IOException("Injected write failure");
    }
}
