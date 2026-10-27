using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class LibraryArchiveExporterTests
{
    private const string Drawing = "{\"elements\":[],\"files\":{\"asset\":{\"dataURL\":\"data:image/png;base64,eA==\"}},\"futureMetadata\":42}";

    [TestMethod]
    public async Task ArchivePreservesGroupsResourcesAndOriginalFiles()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory destination = new();
        string group = Path.Combine(library.Path, "Group", "Nested");
        Directory.CreateDirectory(group);
        string original = Path.Combine(group, "Drawing.excalidraw");
        await File.WriteAllTextAsync(original, Drawing);
        await File.WriteAllTextAsync(Path.Combine(group, "Ignore.txt"), "ignore");
        var result = await LibraryArchiveExporter.ExportAsync(library.Path, destination.Path);
        Assert.AreEqual(1, result.Exported);
        Assert.HasCount(0, result.FailedFiles);
        Assert.AreEqual(Drawing, await File.ReadAllTextAsync(Path.Combine(result.FolderPath, "Group", "Nested", "Drawing.excalidraw")));
        Assert.AreEqual(Drawing, await File.ReadAllTextAsync(original));
        Assert.HasCount(1, Directory.GetFiles(result.FolderPath, "*", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task InvalidFilesAreReportedWithoutLosingOtherDrawings()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory destination = new();
        await File.WriteAllTextAsync(Path.Combine(library.Path, "Good.excalidraw"), Drawing);
        await File.WriteAllTextAsync(Path.Combine(library.Path, "Bad.excalidraw"), "not JSON");
        var result = await LibraryArchiveExporter.ExportAsync(library.Path, destination.Path);
        Assert.AreEqual(1, result.Exported);
        Assert.HasCount(1, result.FailedFiles);
        Assert.AreEqual("Bad.excalidraw", result.FailedFiles[0]);
    }

    [TestMethod]
    public async Task RepeatedArchivesNeverOverwritePreviousExports()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory destination = new();
        var first = await LibraryArchiveExporter.ExportAsync(library.Path, destination.Path);
        var second = await LibraryArchiveExporter.ExportAsync(library.Path, destination.Path);
        Assert.AreNotEqual(first.FolderPath, second.FolderPath);
        Assert.IsTrue(Directory.Exists(first.FolderPath));
    }

    [TestMethod]
    public async Task CannotArchiveBackIntoTheSourceLibrary()
    {
        using TemporaryDirectory library = new();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => LibraryArchiveExporter.ExportAsync(library.Path, library.Path));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => LibraryArchiveExporter.ExportAsync(library.Path, Path.Combine(library.Path, "Archive")));
    }

    [TestMethod]
    public async Task CanceledExportDoesNotCreateAFolder()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory destination = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => LibraryArchiveExporter.ExportAsync(library.Path, destination.Path, cancellationToken: cancellation.Token));
        Assert.HasCount(0, Directory.GetFileSystemEntries(destination.Path));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ExcalidrawZ.Archive.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
