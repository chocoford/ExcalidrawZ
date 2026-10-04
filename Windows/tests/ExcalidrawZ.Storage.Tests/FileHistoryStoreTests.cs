using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class FileHistoryStoreTests
{
    private string directory = null!;
    private string HistoryPath => Path.Combine(directory, "history");
    private string DrawingPath => Path.Combine(directory, "drawings", "Drawing.excalidraw");
    private string SnapshotPath(FileHistoryCheckpoint checkpoint) => Path.Combine(HistoryPath, "snapshots", $"{checkpoint.ContentId:N}.excalidraw");
    private static ExcalidrawDocument Drawing(int x = 1)
    {
        var json = JsonNode.Parse("""
            {"type":"excalidraw","version":2,"future":{"enabled":true},"elements":[{"id":"a","x":1},{"id":"deleted","isDeleted":true}],"appState":{"viewBackgroundColor":"#fff","scrollX":10},"files":{"image":{"dataURL":"data:image/png;base64,eA==","mimeType":"image/png"}}}
            """)!;
        json["elements"]![0]!["x"] = x;
        return ExcalidrawDocument.Parse(json.ToJsonString());
    }

    [TestInitialize]
    public void Initialize() => directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.History.Tests.{Guid.NewGuid():N}");

    [TestCleanup]
    public void Cleanup() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }

    [TestMethod]
    public async Task RoundTripIncludesImagesUnknownMetadataAndElementCounts()
    {
        using FileHistoryStore store = new(HistoryPath);
        Assert.AreEqual(0, (await store.LoadAsync(DrawingPath)).Count);
        var checkpoint = await store.RecordAsync(DrawingPath, Drawing());
        using FileHistoryStore reopened = new(HistoryPath);
        var loaded = await reopened.ReadDocumentAsync(DrawingPath, (await reopened.LoadAsync(DrawingPath))[0]);
        Assert.IsTrue(JsonElement.DeepEquals(Drawing().Root, loaded.Root));
        Assert.AreEqual(1, checkpoint.ElementCount);
        Assert.AreEqual("Drawing", checkpoint.Filename);
        Assert.AreEqual(Encoding.UTF8.GetByteCount(Drawing().ToJson()), checkpoint.ByteCount);
    }

    [TestMethod]
    public async Task OnlyRegularCheckpointsCanBeUpdatedAndOldPayloadIsRemoved()
    {
        using FileHistoryStore store = new(HistoryPath);
        var first = await store.RecordAsync(DrawingPath, Drawing());
        var updated = await store.RecordAsync(DrawingPath, Drawing(2), checkpointToUpdate: first.Id);
        Assert.AreEqual(first.Id, updated.Id);
        Assert.AreNotEqual(first.ContentId, updated.ContentId);
        Assert.IsFalse(File.Exists(SnapshotPath(first)));
        Assert.AreEqual(1, (await store.LoadAsync(DrawingPath)).Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadDocumentAsync(DrawingPath, first));
        var restored = await store.RecordAsync(DrawingPath, Drawing(3), FileCheckpointSource.RestorePost, updated.Id);
        var next = await store.RecordAsync(DrawingPath, Drawing(4), checkpointToUpdate: restored.Id);
        Assert.AreNotEqual(restored.Id, next.Id);
        Assert.AreEqual(3, (await store.LoadAsync(DrawingPath)).Count);
        Assert.IsTrue(File.Exists(SnapshotPath(restored)));
    }

    [TestMethod]
    public async Task RetentionKeepsNewestFiftyEvenWithEqualTimestamps()
    {
        using FileHistoryStore store = new(HistoryPath, clock: new FixedClock());
        var first = await store.RecordAsync(DrawingPath, Drawing());
        FileHistoryCheckpoint latest = first;
        for (int i = 0; i < 55; i++) latest = await store.RecordAsync(DrawingPath, Drawing(i));
        var loaded = await store.LoadAsync(DrawingPath);
        Assert.AreEqual(FileHistoryStore.MaximumCheckpoints, loaded.Count);
        Assert.AreEqual(latest.Id, loaded[0].Id);
        Assert.IsFalse(File.Exists(SnapshotPath(first)));
        Assert.AreEqual(50, Directory.GetFiles(Path.Combine(HistoryPath, "snapshots")).Length);
    }

    [TestMethod]
    public async Task WrongFileStaleVersionAndDamagedContentAreRejected()
    {
        using FileHistoryStore store = new(HistoryPath);
        var checkpoint = await store.RecordAsync(DrawingPath, Drawing());
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadDocumentAsync(DrawingPath + "other", checkpoint));
        await File.WriteAllTextAsync(SnapshotPath(checkpoint), "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadDocumentAsync(DrawingPath, checkpoint));
        Assert.AreEqual(1, (await store.LoadAsync(DrawingPath)).Count);
    }

    [TestMethod]
    public async Task DeletedCheckpointsAndTheirContentAreRemoved()
    {
        using FileHistoryStore store = new(HistoryPath);
        var first = await store.RecordAsync(DrawingPath, Drawing());
        var second = await store.RecordAsync(DrawingPath, Drawing(2));
        await store.DeleteAsync(DrawingPath, first.Id);
        Assert.IsFalse(File.Exists(SnapshotPath(first)));
        Assert.IsTrue(File.Exists(SnapshotPath(second)));
        await store.DeleteAsync(DrawingPath, second.Id);
        Assert.AreEqual(0, (await store.LoadAsync(DrawingPath)).Count);
        await store.DeleteAsync(DrawingPath, second.Id);
    }

    [TestMethod]
    public async Task FileAndGroupMovesPreserveHistoryWithoutMovingPayloads()
    {
        using FileHistoryStore store = new(HistoryPath);
        var first = await store.RecordAsync(DrawingPath, Drawing());
        string renamed = Path.Combine(directory, "drawings", "Renamed.excalidraw");
        await store.RelocateAsync(DrawingPath, renamed);
        Assert.AreEqual(0, (await store.LoadAsync(DrawingPath)).Count);
        Assert.AreEqual(first.Id, (await store.LoadAsync(renamed))[0].Id);
        string moved = Path.Combine(directory, "moved");
        await store.RelocateAsync(Path.GetDirectoryName(renamed)!, moved);
        var content = await store.ReadDocumentAsync(Path.Combine(moved, "Renamed.excalidraw"), first);
        Assert.IsTrue(JsonElement.DeepEquals(Drawing().Root, content.Root));
        Assert.IsTrue(File.Exists(SnapshotPath(first)));
    }

    [TestMethod]
    public async Task MoveConflictDoesNotOverwriteEitherHistory()
    {
        using FileHistoryStore store = new(HistoryPath);
        var first = await store.RecordAsync(DrawingPath, Drawing());
        string destination = Path.Combine(directory, "Other.excalidraw");
        var other = await store.RecordAsync(destination, Drawing(2));
        await Assert.ThrowsAsync<IOException>(() => store.RelocateAsync(DrawingPath, destination));
        Assert.AreEqual(first.Id, (await store.LoadAsync(DrawingPath))[0].Id);
        Assert.AreEqual(other.Id, (await store.LoadAsync(destination))[0].Id);
    }

    [TestMethod]
    public async Task RemovingAGroupDoesNotRemovePrefixNeighbors()
    {
        using FileHistoryStore store = new(HistoryPath);
        var removed = await store.RecordAsync(DrawingPath, Drawing());
        string neighbor = Path.Combine(directory, "drawings-2", "Other.excalidraw");
        var retained = await store.RecordAsync(neighbor, Drawing(2));
        await store.RemoveUnderAsync(Path.GetDirectoryName(DrawingPath)!);
        Assert.AreEqual(0, (await store.LoadAsync(DrawingPath)).Count);
        Assert.AreEqual(retained.Id, (await store.LoadAsync(neighbor))[0].Id);
        Assert.IsFalse(File.Exists(SnapshotPath(removed)));
        Assert.IsTrue(File.Exists(SnapshotPath(retained)));
    }

    [TestMethod]
    public async Task FailedIndexPublicationKeepsThePreviousCompleteCheckpoint()
    {
        using FileHistoryStore store = new(HistoryPath);
        var original = await store.RecordAsync(DrawingPath, Drawing());
        using FileHistoryStore failing = new(HistoryPath, new FailingIndexWriter());
        await Assert.ThrowsAsync<IOException>(() => failing.RecordAsync(DrawingPath, Drawing(2), checkpointToUpdate: original.Id));
        Assert.AreEqual(original.ContentId, (await store.LoadAsync(DrawingPath))[0].ContentId);
        Assert.IsTrue(JsonElement.DeepEquals(Drawing().Root, (await store.ReadDocumentAsync(DrawingPath, original)).Root));
    }

    [TestMethod]
    public async Task InvalidIndexIsReportedWithoutOverwritingIt()
    {
        Directory.CreateDirectory(HistoryPath);
        string index = Path.Combine(HistoryPath, "index.json");
        await File.WriteAllTextAsync(index, "invalid JSON");
        using FileHistoryStore store = new(HistoryPath);
        await Assert.ThrowsAsync<JsonException>(() => store.RecordAsync(DrawingPath, Drawing()));
        Assert.AreEqual("invalid JSON", await File.ReadAllTextAsync(index));
    }

    [TestMethod]
    public async Task ConcurrentRecordsAreSerializedAndCancellationDoesNotPublish()
    {
        using FileHistoryStore store = new(HistoryPath);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => store.RecordAsync(DrawingPath, Drawing(i))));
        Assert.AreEqual(8, (await store.LoadAsync(DrawingPath)).Count);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.RecordAsync(DrawingPath, Drawing(), token: cancellation.Token));
        Assert.AreEqual(8, (await store.LoadAsync(DrawingPath)).Count);
    }

    [TestMethod]
    public async Task ExternalChangesBlockRestoreWritesAndLeaveTheFileIntact()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DrawingPath)!);
        await File.WriteAllTextAsync(DrawingPath, Drawing().ToJson());
        var before = await DocumentFileAccess.ReadAsync(DrawingPath);
        string external = Drawing(9).ToJson();
        await File.WriteAllTextAsync(DrawingPath, external);
        await Assert.ThrowsAsync<DocumentFileConflictException>(() => DocumentFileAccess.EnsureUnchangedAsync(DrawingPath, before.Version));
        Assert.AreEqual(external, await File.ReadAllTextAsync(DrawingPath));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-10-04T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class FailingIndexWriter : IAtomicDocumentStore
    {
        private readonly AtomicFileDocumentStore writer = new();
        public Task WriteAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
            Path.GetFileName(path) == "index.json" ? Task.FromException(new IOException("Simulated index failure")) : writer.WriteAsync(path, content, cancellationToken);
    }
}
