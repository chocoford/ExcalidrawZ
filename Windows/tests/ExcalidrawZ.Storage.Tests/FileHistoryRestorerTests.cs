using System.Text;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class FileHistoryRestorerTests
{
    private string directory = null!;
    private string DrawingPath => Path.Combine(directory, "Drawing.excalidraw");
    private string HistoryPath => Path.Combine(directory, "history");
    private static ExcalidrawDocument Original => ExcalidrawDocument.Parse("""{"elements":[{"id":"new"}],"files":{"image":{"dataURL":"data:image/png;base64,eA=="}},"future":{"keep":true}}""");
    private static ExcalidrawDocument Earlier => ExcalidrawDocument.Parse("""{"elements":[{"id":"old"}],"files":{},"future":{"old":true}}""");

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.Restore.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }

    private async Task<DocumentFileContent> WriteOriginalAsync()
    {
        await File.WriteAllTextAsync(DrawingPath, Original.ToJson());
        return await DocumentFileAccess.ReadAsync(DrawingPath);
    }

    [TestMethod]
    public async Task RestorationPublishesTheCheckpointAndRetainsThePreRestoreDrawing()
    {
        var original = await WriteOriginalAsync();
        using FileHistoryStore history = new(HistoryPath);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        await restorer.RestoreAsync(DrawingPath, Earlier, original.Version, async (document, version) =>
        {
            Assert.IsTrue(JsonElement.DeepEquals(Earlier.Root, document.Root));
            Assert.AreEqual(version, (await DocumentFileAccess.ReadAsync(DrawingPath)).Version);
        });
        var checkpoint = (await history.LoadAsync(DrawingPath))[0];
        Assert.IsTrue(JsonElement.DeepEquals(Original.Root, (await history.ReadDocumentAsync(DrawingPath, checkpoint)).Root));
        Assert.AreEqual(Earlier.ToJson(), await File.ReadAllTextAsync(DrawingPath));
    }

    [TestMethod]
    public async Task ClosedDrawingRestoreWritesOnlyItsTargetAndRetainsTheRecoveryAnchor()
    {
        var original = await WriteOriginalAsync();
        string activeDrawing = Path.Combine(directory, "Active.excalidraw");
        await File.WriteAllTextAsync(activeDrawing, Original.ToJson());
        using FileHistoryStore history = new(HistoryPath);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());

        await restorer.RestoreAsync(DrawingPath, Earlier, original.Version);

        Assert.AreEqual(Earlier.ToJson(), await File.ReadAllTextAsync(DrawingPath));
        Assert.AreEqual(Original.ToJson(), await File.ReadAllTextAsync(activeDrawing));
        var checkpoint = (await history.LoadAsync(DrawingPath)).Single();
        Assert.IsTrue(JsonElement.DeepEquals(Original.Root, (await history.ReadDocumentAsync(DrawingPath, checkpoint)).Root));
        await Assert.ThrowsAsync<DocumentFileConflictException>(() => restorer.RestoreAsync(DrawingPath, Original, original.Version));
        Assert.AreEqual(Earlier.ToJson(), await File.ReadAllTextAsync(DrawingPath));
    }

    [TestMethod]
    public async Task ExistingCompleteRecoveryAnchorIsNotDuplicated()
    {
        var original = await WriteOriginalAsync();
        using FileHistoryStore history = new(HistoryPath);
        await history.RecordAsync(DrawingPath, Original);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        await restorer.RestoreAsync(DrawingPath, Earlier, original.Version, (_, _) => Task.CompletedTask);
        Assert.AreEqual(1, (await history.LoadAsync(DrawingPath)).Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnusableRecoveryPayloadIsReplacedBeforeRestoring(bool corrupt)
    {
        var original = await WriteOriginalAsync();
        using FileHistoryStore history = new(HistoryPath);
        var checkpoint = await history.RecordAsync(DrawingPath, Original);
        string path = Path.Combine(HistoryPath, "snapshots", $"{checkpoint.ContentId:N}.excalidraw");
        if (corrupt) File.WriteAllText(path, "corrupt snapshot");
        else File.Delete(path);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        await restorer.RestoreAsync(DrawingPath, Earlier, original.Version, (_, _) => Task.CompletedTask);
        var recovery = (await history.LoadAsync(DrawingPath))[0];
        Assert.AreNotEqual(checkpoint.ContentId, recovery.ContentId);
        Assert.IsTrue(JsonElement.DeepEquals(Original.Root, (await history.ReadDocumentAsync(DrawingPath, recovery)).Root));
    }

    [TestMethod]
    public async Task FailedCanvasLoadRollsBackExactBytesAndReloadsTheOriginal()
    {
        byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Original.ToJson(writeIndented: true))).ToArray();
        await File.WriteAllBytesAsync(DrawingPath, bytes);
        var original = await DocumentFileAccess.ReadAsync(DrawingPath);
        using FileHistoryStore history = new(HistoryPath);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        int reloads = 0;
        var error = await Assert.ThrowsAsync<FileHistoryRestoreException>(() => restorer.RestoreAsync(DrawingPath, Earlier, original.Version, (document, version) =>
        {
            if (++reloads == 1) throw new IOException("Simulated canvas failure");
            Assert.AreEqual(original.Version, version);
            Assert.IsTrue(JsonElement.DeepEquals(Original.Root, document.Root));
            return Task.CompletedTask;
        }));
        Assert.IsTrue(error.OriginalRestored);
        Assert.AreEqual(2, reloads);
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(DrawingPath));
    }

    [TestMethod]
    public async Task RollbackCannotOverwriteAnExternalEdit()
    {
        var original = await WriteOriginalAsync();
        using FileHistoryStore history = new(HistoryPath);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        var error = await Assert.ThrowsAsync<FileHistoryRestoreException>(() => restorer.RestoreAsync(DrawingPath, Earlier, original.Version, async (_, _) =>
        {
            await File.WriteAllTextAsync(DrawingPath, "external edit");
            throw new IOException("Simulated canvas failure");
        }));
        Assert.IsFalse(error.OriginalRestored);
        Assert.AreEqual("external edit", await File.ReadAllTextAsync(DrawingPath));
        var recovery = (await history.LoadAsync(DrawingPath))[0];
        Assert.IsTrue(JsonElement.DeepEquals(Original.Root, (await history.ReadDocumentAsync(DrawingPath, recovery)).Root));
    }

    [TestMethod]
    public async Task ExternalVersionConflictDoesNotWriteOrReload()
    {
        var original = await WriteOriginalAsync();
        await File.WriteAllTextAsync(DrawingPath, "external edit");
        using FileHistoryStore history = new(HistoryPath);
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        await Assert.ThrowsAsync<DocumentFileConflictException>(() => restorer.RestoreAsync(DrawingPath, Earlier, original.Version, (_, _) => throw new AssertFailedException("Must not reload")));
        Assert.AreEqual("external edit", await File.ReadAllTextAsync(DrawingPath));
        Assert.AreEqual(0, (await history.LoadAsync(DrawingPath)).Count);
    }

    [TestMethod]
    public async Task CancellationAfterPublicationStillRecoversTheOriginalFile()
    {
        var original = await WriteOriginalAsync();
        using FileHistoryStore history = new(HistoryPath);
        using CancellationTokenSource cancellation = new();
        FileHistoryRestorer restorer = new(history, new AtomicFileDocumentStore());
        int reloads = 0;
        var error = await Assert.ThrowsAsync<FileHistoryRestoreException>(() => restorer.RestoreAsync(DrawingPath, Earlier, original.Version, (_, _) =>
        {
            if (++reloads == 1) { cancellation.Cancel(); throw new OperationCanceledException(); }
            return Task.CompletedTask;
        }, cancellation.Token));
        Assert.IsTrue(error.OriginalRestored);
        Assert.AreEqual(original.Version, (await DocumentFileAccess.ReadAsync(DrawingPath)).Version);
    }
}
