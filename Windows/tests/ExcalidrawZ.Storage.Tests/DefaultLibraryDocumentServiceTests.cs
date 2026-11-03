using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class DefaultLibraryDocumentServiceTests
{
    [TestMethod]
    public async Task CreateAsyncPersistsAndReturnsTheFirstUntitledDocument()
    {
        using TemporaryDirectory directory = new();
        DefaultLibraryDocumentService service = new(new AtomicFileDocumentStore(), directory.Path);

        CreatedLibraryDocument created = await service.CreateAsync();

        Assert.AreEqual("Untitled", created.DisplayName);
        Assert.AreEqual(Path.Combine(directory.Path, "Untitled.excalidraw"), created.Path);
        ExcalidrawDocument document = ExcalidrawDocument.Parse(await File.ReadAllTextAsync(created.Path));
        Assert.AreEqual(0, document.Root.GetProperty("elements").GetArrayLength());
    }

    [TestMethod]
    public async Task CreateAsyncUsesTheNextAvailableUntitledName()
    {
        using TemporaryDirectory directory = new();
        DefaultLibraryDocumentService service = new(new AtomicFileDocumentStore(), directory.Path);

        CreatedLibraryDocument first = await service.CreateAsync();
        CreatedLibraryDocument second = await service.CreateAsync();

        Assert.AreEqual("Untitled", first.DisplayName);
        Assert.AreEqual("Untitled-1", second.DisplayName);
        Assert.IsTrue(File.Exists(second.Path));
    }

    [TestMethod]
    public async Task CreateAsyncCanTargetTheActiveGroup()
    {
        using TemporaryDirectory directory = new();
        string groupPath = System.IO.Path.Combine(directory.Path, "Ideas");
        DefaultLibraryDocumentService service = new(new AtomicFileDocumentStore(), directory.Path);

        CreatedLibraryDocument created = await service.CreateAsync(groupPath);

        Assert.AreEqual(System.IO.Path.Combine(groupPath, "Untitled.excalidraw"), created.Path);
    }

    [TestMethod]
    public async Task CreatesInTheChosenLocalFolderWithoutWritingToTheDefaultGroup()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory localFolder = new();
        DefaultLibraryDocumentService service = new(new AtomicFileDocumentStore(), library.Path);

        CreatedLibraryDocument created = await service.CreateAsync(localFolder.Path);

        Assert.AreEqual(System.IO.Path.Combine(localFolder.Path, "Untitled.excalidraw"), created.Path);
        Assert.IsTrue(File.Exists(created.Path));
        Assert.AreEqual(0, Directory.GetFiles(library.Path).Length);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"ExcalidrawZ.DefaultLibrary.Tests.{Guid.NewGuid():N}");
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
