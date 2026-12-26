using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class LinkedFolderCatalogStoreTests
{
    private string directory = null!;
    private string CatalogPath => Path.Combine(directory, "preferences", "local-folders.json");

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.LinkedFolders.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public void FirstLaunchHasNoLinkedRootsOrCachedFiles()
    {
        using LinkedFolderCatalogStore store = new(CatalogPath);
        LinkedFolderCatalog catalog = store.Load();
        Assert.IsEmpty(catalog.Roots);
        Assert.IsEmpty(catalog.Folders);
        Assert.IsFalse(File.Exists(CatalogPath));
    }

    [TestMethod]
    public async Task ContinuousWritesDoNotStarveLinkedFolderNotifications()
    {
        TaskCompletionSource published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string changes = Path.Combine(directory, "activity.log");
        using LinkedFolderChangeMonitor monitor = new(directory, paths =>
        {
            if (paths.Contains(changes, StringComparer.OrdinalIgnoreCase)) published.TrySetResult();
        });
        using CancellationTokenSource stop = new();
        Task writing = WriteContinuouslyAsync();
        try { await published.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally
        {
            await stop.CancelAsync();
            await writing;
        }

        async Task WriteContinuouslyAsync()
        {
            using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(35));
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token))
                    await File.AppendAllTextAsync(changes, "entry\n", stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [TestMethod]
    public async Task RestartRestoresRootsAndPreviouslyIndexedSubfolders()
    {
        string root = Path.Combine(directory, "Local drawings");
        string child = Path.Combine(root, "Ideas");
        DateTime modified = new(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc);
        LinkedFolderCatalog catalog = new()
        {
            Roots = [new("Local drawings", root)],
            Folders = [new(root, [new("Ideas", child, true, modified)]),
                new(child, [new("Sketch", Path.Combine(child, "Sketch.excalidraw"), false, modified)])],
        };
        using (LinkedFolderCatalogStore firstRun = new(CatalogPath)) await firstRun.SaveAsync(catalog);
        using LinkedFolderCatalogStore restarted = new(CatalogPath);
        LinkedFolderCatalog restored = restarted.Load();
        Assert.AreEqual("Local drawings", restored.Roots.Single().Name);
        Assert.AreEqual(root, restored.Roots.Single().Path);
        Assert.AreEqual(2, restored.Folders.Count);
        DrawingBrowserEntry file = restored.Folders.Single(folder => folder.Path == child).Entries.Single();
        Assert.AreEqual(Path.Combine(child, "Sketch.excalidraw"), file.Path);
        Assert.AreEqual(modified, file.ModifiedAt);
        Assert.IsFalse(Directory.Exists(root), "Offline/missing roots must remain linked without creating them.");
    }

    [TestMethod]
    public async Task DuplicateRootPathsWithTrailingSeparatorsAreLinkedOnlyOnce()
    {
        string root = Path.Combine(directory, "drawings");
        using LinkedFolderCatalogStore store = new(CatalogPath);
        await store.SaveAsync(new() { Roots = [new("Drawings", root), new("Duplicate", root + Path.DirectorySeparatorChar)] });
        Assert.HasCount(1, store.Load().Roots);
        Assert.AreEqual("Drawings", store.Load().Roots.Single().Name);
    }

    [TestMethod]
    public async Task RestartCanRefreshTheCachedIndexAfterExternalFileChanges()
    {
        string root = Directory.CreateDirectory(Path.Combine(directory, "drawings")).FullName;
        string originalFile = Path.Combine(root, "Original.excalidraw");
        await File.WriteAllTextAsync(originalFile, "{\"elements\":[]}");
        using (LinkedFolderCatalogStore firstRun = new(CatalogPath))
        {
            await firstRun.SaveAsync(new()
            {
                Roots = [new("Drawings", root)],
                Folders = [new(root, await DrawingFileBrowser.ReadFolderAsync(root))],
            });
        }
        File.Delete(originalFile);
        string newFile = Path.Combine(root, "New.excalidraw");
        await File.WriteAllTextAsync(newFile, "{\"elements\":[]}");

        using LinkedFolderCatalogStore restarted = new(CatalogPath);
        LinkedFolderCatalog cached = restarted.Load();
        Assert.AreEqual(originalFile, cached.Folders.Single().Entries.Single().Path);
        await restarted.SaveAsync(cached with
        {
            Folders = [new(root, await DrawingFileBrowser.ReadFolderAsync(root))],
        });
        LinkedFolderCatalog refreshed = restarted.Load();
        Assert.AreEqual(newFile, refreshed.Folders.Single().Entries.Single().Path);
        Assert.AreEqual("Drawings", refreshed.Roots.Single().Name);
        Assert.AreEqual("{\"elements\":[]}", await File.ReadAllTextAsync(newFile));
    }

    [TestMethod]
    public async Task FailedSaveLeavesThePreviousLinksAndIndexAvailable()
    {
        string root = Path.Combine(directory, "drawings");
        using (LinkedFolderCatalogStore store = new(CatalogPath))
            await store.SaveAsync(new() { Roots = [new("Drawings", root)] });
        string before = await File.ReadAllTextAsync(CatalogPath);
        using LinkedFolderCatalogStore failing = new(CatalogPath, new FailingWriter());
        await Assert.ThrowsExactlyAsync<IOException>(() => failing.SaveAsync(new()));
        Assert.AreEqual(before, await File.ReadAllTextAsync(CatalogPath));
        Assert.AreEqual(root, failing.Load().Roots.Single().Path);
    }

    [TestMethod]
    public async Task RemovingALinkAlsoRemovesItsPersistedFileIndex()
    {
        string root = Path.Combine(directory, "drawings");
        using LinkedFolderCatalogStore store = new(CatalogPath);
        LinkedFolderCatalog catalog = new()
        {
            Roots = [new("Drawings", root)],
            Folders = [new(root, [new("Sketch", Path.Combine(root, "Sketch.excalidraw"), false, DateTime.UtcNow)])],
        };
        Task link = store.SaveAsync(catalog);
        Task unlink = store.SaveAsync(catalog with { Roots = [] });
        await Task.WhenAll(link, unlink);
        Assert.IsEmpty(store.Load().Roots);
        Assert.IsEmpty(store.Load().Folders);
    }

    [TestMethod]
    public async Task CachedEntriesCannotEscapeTheirLinkedFolderOrIncludeUnrelatedFiles()
    {
        string root = Path.Combine(directory, "drawings");
        using LinkedFolderCatalogStore store = new(CatalogPath);
        await store.SaveAsync(new()
        {
            Roots = [new("Drawings", root)],
            Folders = [new(root, [new("Valid", Path.Combine(root, "Valid.json"), false, default),
                new("Outside", Path.Combine(directory, "Outside.excalidraw"), false, default),
                new("Other", Path.Combine(root, "Other.pdf"), false, default)]),
                new(root + "-other", [])],
        });
        LinkedFolderIndex folder = store.Load().Folders.Single();
        Assert.AreEqual(root, folder.Path);
        Assert.AreEqual("Valid", folder.Entries.Single().Name);
    }

    [TestMethod]
    public void CorruptCatalogIsReportedWithoutReplacingIt()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
        File.WriteAllText(CatalogPath, "{broken");
        using LinkedFolderCatalogStore store = new(CatalogPath);
        Assert.ThrowsExactly<JsonException>(() => store.Load());
        Assert.AreEqual("{broken", File.ReadAllText(CatalogPath));
    }

    [TestMethod]
    public void FutureCatalogVersionsAreReportedWithoutReplacingThem()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
        const string future = "{\"version\":2,\"roots\":[],\"folders\":[]}";
        File.WriteAllText(CatalogPath, future);
        using LinkedFolderCatalogStore store = new(CatalogPath);
        Assert.ThrowsExactly<InvalidDataException>(() => store.Load());
        Assert.AreEqual(future, File.ReadAllText(CatalogPath));
    }

    private sealed class FailingWriter : IAtomicDocumentStore
    {
        public Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
            throw new IOException("Injected write failure");
    }
}
