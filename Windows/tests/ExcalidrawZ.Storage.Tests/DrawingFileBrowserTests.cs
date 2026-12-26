using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class DrawingFileBrowserTests
{
    private static readonly string[] ImmediateEntryNames = ["Ideas", "Drawing", "Imported"];
    private static readonly string[] NestedEntryNames = ["Nested"];
    private static readonly string[] SortedEntryNames = ["Alpha", "Zebra", "Zebra", "Alpha"];

    [TestMethod]
    public async Task ListsOnlyImmediateFoldersAndSupportedDrawings()
    {
        using TemporaryFolder folder = new();
        string child = Path.Combine(folder.Path, "Ideas");
        Directory.CreateDirectory(child);
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "Drawing.excalidraw"), "{}");
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "Imported.JSON"), "{}");
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "Image.png"), "image");
        await File.WriteAllTextAsync(Path.Combine(child, "Nested.excalidraw"), "{}");

        IReadOnlyList<DrawingBrowserEntry> entries = await DrawingFileBrowser.ReadFolderAsync(folder.Path);

        CollectionAssert.AreEqual(ImmediateEntryNames,
            entries.OrderBy(entry => !entry.IsDirectory).ThenBy(entry => entry.Name).Select(entry => entry.Name).ToArray());
        Assert.IsTrue(entries[0].IsDirectory);
        Assert.IsTrue(entries.All(entry => Path.IsPathFullyQualified(entry.Path)));
        Assert.IsFalse(entries.Any(entry => entry.Name == "Nested"));
        CollectionAssert.AreEqual(NestedEntryNames,
            (await DrawingFileBrowser.ReadFolderAsync(child)).Select(entry => entry.Name).ToArray());
    }

    [TestMethod]
    public async Task SortsFoldersByNameAndFilesByMostRecentUpdate()
    {
        using TemporaryFolder folder = new();
        Directory.CreateDirectory(Path.Combine(folder.Path, "Zebra"));
        Directory.CreateDirectory(Path.Combine(folder.Path, "Alpha"));
        string older = Path.Combine(folder.Path, "Alpha.excalidraw");
        string newer = Path.Combine(folder.Path, "Zebra.excalidraw");
        await File.WriteAllTextAsync(older, "{}");
        await File.WriteAllTextAsync(newer, "{}");
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        IReadOnlyList<DrawingBrowserEntry> entries = await DrawingFileBrowser.ReadFolderAsync(folder.Path);

        CollectionAssert.AreEqual(SortedEntryNames, entries.Select(entry => entry.Name).ToArray());
        Assert.IsTrue(entries.Take(2).All(entry => entry.IsDirectory));
        Assert.IsTrue(entries.Skip(2).All(entry => !entry.IsDirectory));
    }

    [TestMethod]
    public async Task MissingFolderReportsAnErrorInsteadOfShowingAnEmptyFolder()
    {
        using TemporaryFolder folder = new();
        await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(
            () => DrawingFileBrowser.ReadFolderAsync(Path.Combine(folder.Path, "missing")));
    }

    [TestMethod]
    public async Task CancelsAnObsoleteFolderRead()
    {
        using TemporaryFolder folder = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => DrawingFileBrowser.ReadFolderAsync(folder.Path, cancellation.Token));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ExcalidrawZ.Browser.Tests.{Guid.NewGuid():N}");

        public TemporaryFolder() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
