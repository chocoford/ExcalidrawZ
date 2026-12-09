using System.Text;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class AtomicFileDocumentStoreTests
{
    [TestMethod]
    public async Task WriteAsyncCreatesNewDocument()
    {
        using TemporaryDirectory directory = new();
        string destinationPath = Path.Combine(directory.Path, "drawing.excalidraw");
        AtomicFileDocumentStore store = new();

        await store.WriteAsync(destinationPath, Encoding.UTF8.GetBytes("{\"elements\":[]}"));

        Assert.AreEqual("{\"elements\":[]}", await File.ReadAllTextAsync(destinationPath));
        Assert.AreEqual(0, Directory.GetFiles(directory.Path, "*.tmp").Length);
    }

    [TestMethod]
    public async Task WriteAsyncReplacesExistingDocument()
    {
        using TemporaryDirectory directory = new();
        string destinationPath = Path.Combine(directory.Path, "drawing.excalidraw");
        await File.WriteAllTextAsync(destinationPath, "old");
        AtomicFileDocumentStore store = new();

        await store.WriteAsync(destinationPath, Encoding.UTF8.GetBytes("new"));

        Assert.AreEqual("new", await File.ReadAllTextAsync(destinationPath));
        Assert.AreEqual(0, Directory.GetFiles(directory.Path, "*.tmp").Length);
    }

    [TestMethod]
    public async Task DocumentFileAccessDetectsExternalChanges()
    {
        using TemporaryDirectory directory = new();
        string destinationPath = Path.Combine(directory.Path, "drawing.excalidraw");
        await File.WriteAllTextAsync(destinationPath, "first");
        DocumentFileContent original = await DocumentFileAccess.ReadAsync(destinationPath);
        await File.WriteAllTextAsync(destinationPath, "second");

        await Assert.ThrowsAsync<DocumentFileConflictException>(() =>
            DocumentFileAccess.EnsureUnchangedAsync(destinationPath, original.Version));
    }

    [TestMethod]
    public async Task ReplacingAnOpenDocumentDoesNotRecreateAnExternallyDeletedFile()
    {
        using TemporaryDirectory directory = new();
        string path = Path.Combine(directory.Path, "drawing.excalidraw");
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await File.WriteAllTextAsync(path, "original");
        string version = (await store.ReadAsync(path)).Version;
        await DocumentFileAccess.EnsureUnchangedAsync(path, version);

        File.Delete(path);

        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() =>
            store.ReplaceExistingAsync(path, Encoding.UTF8.GetBytes("unsaved edits"), version));
        Assert.IsFalse(File.Exists(path));
        Assert.HasCount(0, Directory.GetFiles(directory.Path));
    }

    [TestMethod]
    public async Task ConcurrentEditorsCannotBothReplaceTheSameDrawingRevision()
    {
        using TemporaryDirectory directory = new();
        string path = Path.Combine(directory.Path, "drawing.excalidraw");
        byte[] original = new byte[4 * 1024 * 1024];
        await File.WriteAllBytesAsync(path, original);
        string version = DocumentFileAccess.ComputeVersion(original);
        using ProtectedDocumentStore first = new(new AtomicFileDocumentStore());
        using ProtectedDocumentStore second = new(new AtomicFileDocumentStore());

        var outcomes = await Task.WhenAll(Commit(first, "first edit"), Commit(second, "second edit"));

        Assert.HasCount(1, outcomes.Where(outcome => outcome is not null).ToArray());
        Assert.AreEqual(outcomes.Single(outcome => outcome is not null), await File.ReadAllTextAsync(path));
        Assert.HasCount(0, Directory.GetFiles(directory.Path, "*.tmp"));

        async Task<string?> Commit(ProtectedDocumentStore store, string edit)
        {
            try
            {
                await store.ReplaceExistingAsync(path, Encoding.UTF8.GetBytes(edit), version);
                return edit;
            }
            catch (DocumentFileConflictException) { return null; }
        }
    }

    [TestMethod]
    public async Task ReplacingAnOpenDocumentStillRejectsAStaleVersion()
    {
        using TemporaryDirectory directory = new();
        string path = Path.Combine(directory.Path, "drawing.excalidraw");
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await File.WriteAllTextAsync(path, "original");
        string version = (await store.ReadAsync(path)).Version;
        await File.WriteAllTextAsync(path, "external edits");

        await Assert.ThrowsExactlyAsync<DocumentFileConflictException>(() =>
            store.ReplaceExistingAsync(path, Encoding.UTF8.GetBytes("unsaved edits"), version));
        Assert.AreEqual("external edits", await File.ReadAllTextAsync(path));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"ExcalidrawZ.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
