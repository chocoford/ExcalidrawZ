using ExcalidrawZ.Canvas.Synchronization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class DocumentCoverCacheTests
{
    [TestMethod]
    public void NewCoverStartsWithoutAnImageOrTheme()
    {
        DocumentCoverCache<object> cache = new();
        Assert.IsNull(cache.Image);
        Assert.IsNull(cache.Theme);
        Assert.AreEqual(0L, cache.Revision);
    }

    [TestMethod]
    public void CurrentRenderPublishesItsImageAndTheme()
    {
        DocumentCoverCache<object> cache = new();
        object image = new();
        Assert.IsTrue(cache.TryUpdate(image, "light", cache.Revision));
        Assert.AreSame(image, cache.Image);
        Assert.AreEqual("light", cache.Theme);
    }

    [TestMethod]
    public void SavingInvalidatesFreshnessWithoutFlashingAPlaceholder()
    {
        DocumentCoverCache<object> cache = new();
        object image = new();
        cache.TryUpdate(image, "dark", cache.Revision);
        cache.Invalidate();
        Assert.AreSame(image, cache.Image);
        Assert.IsNull(cache.Theme);
        Assert.AreEqual(1L, cache.Revision);
    }

    [TestMethod]
    public void RenderStartedBeforeSaveCannotMarkTheOldCoverAsCurrent()
    {
        DocumentCoverCache<object> cache = new();
        object retained = new();
        cache.TryUpdate(retained, "dark", cache.Revision);
        long inFlightRevision = cache.Revision;
        cache.Invalidate();
        Assert.IsFalse(cache.TryUpdate(new(), "dark", inFlightRevision));
        Assert.AreSame(retained, cache.Image);
        Assert.IsNull(cache.Theme);
    }

    [TestMethod]
    public void LiveCoverSupersedesPendingDiskRenders()
    {
        DocumentCoverCache<object> cache = new();
        long pendingDiskRevision = cache.Revision;
        object currentViewport = new();
        Assert.IsTrue(cache.TryUpdate(currentViewport, "dark", pendingDiskRevision, supersedePendingRenders: true));
        Assert.IsFalse(cache.TryUpdate(new(), "dark", pendingDiskRevision));
        Assert.AreSame(currentViewport, cache.Image);
        Assert.AreEqual("dark", cache.Theme);
    }

    [TestMethod]
    public void SaveDuringDecodeCannotOverwriteTheNewestCover()
    {
        DocumentCoverCache<object> cache = new();
        long decodingRevision = cache.Revision;
        cache.Invalidate();
        object latest = new();
        cache.TryUpdate(latest, "dark", cache.Revision);
        Assert.IsFalse(cache.TryUpdate(new(), "dark", decodingRevision));
        Assert.AreSame(latest, cache.Image);
        Assert.AreEqual("dark", cache.Theme);
    }

    [TestMethod]
    public void ReturningAfterSeveralSavesOnlyAcceptsTheLatestRevision()
    {
        DocumentCoverCache<object> cache = new();
        long first = cache.Revision;
        cache.Invalidate();
        long second = cache.Revision;
        cache.Invalidate();
        Assert.IsFalse(cache.TryUpdate(new(), "light", first));
        Assert.IsFalse(cache.TryUpdate(new(), "light", second));
        object latest = new();
        Assert.IsTrue(cache.TryUpdate(latest, "light", cache.Revision));
        Assert.AreSame(latest, cache.Image);
    }

    [TestMethod]
    public void SavingOneDocumentDoesNotInvalidateAnotherDocumentsCover()
    {
        DocumentCoverCache<object> first = new(), second = new();
        object image = new();
        second.TryUpdate(image, "dark", second.Revision);
        first.Invalidate();
        Assert.AreEqual(0L, second.Revision);
        Assert.AreSame(image, second.Image);
        Assert.AreEqual("dark", second.Theme);
    }
}
