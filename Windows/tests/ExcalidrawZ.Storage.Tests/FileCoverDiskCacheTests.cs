using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class FileCoverDiskCacheTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aZ3sAAAAASUVORK5CYII=");
    private readonly string root = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.FileCovers.Tests.{Guid.NewGuid():N}");
    private string Source => Path.Combine(root, "Drawing.excalidraw");
    private string CacheDirectory => Path.Combine(root, "covers");

    [TestInitialize]
    public async Task Initialize()
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Source, ExcalidrawDocument.CreateEmpty().ToJson());
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, recursive: true);

    [TestMethod]
    public async Task RestartRestoresOnlyTheRequestedRevisionAndAppearance()
    {
        string version = (await DocumentFileAccess.ReadAsync(Source)).Version;
        FileCoverDiskCache cache = new(CacheDirectory);
        await cache.StoreAsync("drawing", Source, "light", version, Png);
        await cache.StoreAsync("drawing", Source, "dark", version, Png);
        await cache.StoreAsync("drawing", Source, "light", version, Png, replacesViewport: true);

        FileCoverDiskCache restarted = new(CacheDirectory);
        CollectionAssert.AreEqual(Png, await restarted.LoadAsync("drawing", "light", version));
        Assert.IsNull(await restarted.LoadAsync("drawing", "dark", version));
        await File.AppendAllTextAsync(Source, " ");
        string newVersion = (await DocumentFileAccess.ReadAsync(Source)).Version;
        Assert.IsNull(await restarted.LoadAsync("drawing", "light", newVersion));
        await restarted.StoreAsync("drawing", Source, "dark", version, Png);
        Assert.IsFalse(restarted.HasEntry("drawing", "dark"));
    }

    [TestMethod]
    public async Task LockingARenamedDrawingPurgesBothAppearancesAndRejectsLateCovers()
    {
        const string libraryKey = "library:2d00ae33e1b04a4985437f076520433b";
        string version = (await DocumentFileAccess.ReadAsync(Source)).Version;
        FileCoverDiskCache cache = new(CacheDirectory);
        await cache.StoreAsync(libraryKey, Source, "light", version, Png);
        await cache.StoreAsync(libraryKey, Source, "dark", version, Png);

        string renamed = Path.Combine(root, "Renamed.excalidraw");
        File.Move(Source, renamed);
        CollectionAssert.AreEqual(Png, await cache.LoadAsync(libraryKey, "dark", version));

        using ProtectedDocumentStore documents = new(new AtomicFileDocumentStore());
        await documents.LockAsync(renamed, LockedContentEnvelope.GenerateRecoveryKey(), (_, _) => cache.RemoveAsync(libraryKey));
        await cache.RemoveAsync(libraryKey);
        await cache.StoreAsync(libraryKey, renamed, "dark", version, Png);
        string encryptedVersion = (await DocumentFileAccess.ReadAsync(renamed)).Version;
        await cache.StoreAsync(libraryKey, renamed, "light", encryptedVersion, Png);
        Assert.IsFalse(cache.HasEntry(libraryKey, "light"));
        Assert.IsFalse(cache.HasEntry(libraryKey, "dark"));
    }
}
