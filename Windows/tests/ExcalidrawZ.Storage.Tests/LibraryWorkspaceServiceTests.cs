using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class LibraryWorkspaceServiceTests
{
    [TestMethod]
    public void CreateGroupCreatesARealDirectoryAndRejectsDuplicates()
    {
        using TemporaryDirectory directory = new();
        LibraryWorkspaceService service = new(directory.Path);

        string created = service.CreateGroup(directory.Path, "Ideas");

        Assert.IsTrue(Directory.Exists(created));
        Assert.ThrowsExactly<IOException>(() => service.CreateGroup(directory.Path, "Ideas"));
    }

    [TestMethod]
    public async Task ImportAsyncValidatesAndResolvesDuplicateNames()
    {
        using TemporaryDirectory directory = new();
        using TemporaryDirectory sourceDirectory = new();
        string source = Path.Combine(sourceDirectory.Path, "Drawing.json");
        await File.WriteAllTextAsync(source, "{\"type\":\"excalidraw\",\"version\":2,\"source\":\"test\",\"elements\":[],\"appState\":{},\"files\":{}}");
        LibraryWorkspaceService service = new(directory.Path);

        IReadOnlyList<string> first = await service.ImportAsync([source], directory.Path);
        IReadOnlyList<string> second = await service.ImportAsync([source], directory.Path);

        Assert.AreEqual("Drawing.excalidraw", Path.GetFileName(first[0]));
        Assert.AreEqual("Drawing-1.excalidraw", Path.GetFileName(second[0]));
    }

    [TestMethod]
    public async Task ConcurrentImportsAndCreationReserveDistinctCompleteFiles()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory outside = new();
        var targetDirectory = Directory.CreateDirectory(Path.Combine(library.Path, "Drawing.excalidraw"));
        string[] sources = new string[12];
        for (int i = 0; i < sources.Length; i++)
        {
            string folder = Directory.CreateDirectory(Path.Combine(outside.Path, $"Source-{i}")).FullName;
            sources[i] = Path.Combine(folder, "Drawing.excalidraw");
            await File.WriteAllTextAsync(sources[i], $"{{\"elements\":[],\"source\":\"source-{i}\"}}");
        }

        var workspace = new LibraryWorkspaceService(library.Path);
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        var create = new DefaultLibraryDocumentService(store, library.Path);
        Task<string> createTask = CreateAsync();
        async Task<string> CreateAsync() => (await create.CreateNamedDocumentAsync(ExcalidrawDocument.Parse("""{"elements":[],"source":"created"}"""), "Drawing")).Path;
        string[] imported = await Task.WhenAll(sources.Select(async source => (await workspace.ImportAsync([source], library.Path)).Single()));
        string created = await createTask;

        Assert.HasCount(sources.Length + 1, imported.Append(created).ToHashSet(StringComparer.OrdinalIgnoreCase));
        for (int i = 0; i < sources.Length; i++)
            Assert.AreEqual($"source-{i}", ExcalidrawDocument.Parse(await File.ReadAllTextAsync(imported[i])).Root.GetProperty("source").GetString());
        Assert.AreEqual("created", ExcalidrawDocument.Parse(await File.ReadAllTextAsync(created)).Root.GetProperty("source").GetString());
        Assert.IsTrue(targetDirectory.Exists);
        Assert.HasCount(sources.Length + 1, Directory.GetFiles(library.Path));
    }

    [TestMethod]
    public async Task ImportKeepsAProtectedDrawingEncryptedAndRejectsNonDrawingEnvelopes()
    {
        using TemporaryDirectory library = new();
        using TemporaryDirectory outside = new();
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        string drawing = Path.Combine(outside.Path, "Drawing.excalidraw"), invalid = Path.Combine(outside.Path, "Notes.excalidraw");
        byte[] encrypted = LockedContentEnvelope.Encrypt("{\"elements\":[]}"u8, key, "file", "drawing");
        await File.WriteAllBytesAsync(drawing, encrypted);
        await File.WriteAllBytesAsync(invalid, LockedContentEnvelope.Encrypt("{}"u8, key, "presentation", "drawing"));
        var workspace = new LibraryWorkspaceService(library.Path);

        string copy = (await workspace.ImportAsync([drawing], library.Path)).Single();
        CollectionAssert.AreEqual(encrypted, await File.ReadAllBytesAsync(copy));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => workspace.ImportAsync([invalid], library.Path));
        Assert.HasCount(1, Directory.GetFiles(library.Path));
    }

    [TestMethod]
    public void OperationsRejectPathsOutsideTheLibrary()
    {
        using TemporaryDirectory directory = new();
        using TemporaryDirectory outside = new();
        LibraryWorkspaceService service = new(directory.Path);

        Assert.IsFalse(service.IsInLibrary(outside.Path));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => service.CreateGroup(outside.Path, "Nope"));
    }

    [TestMethod]
    public async Task ImportFolderAsyncPreservesTheGroupTree()
    {
        using TemporaryDirectory directory = new();
        using TemporaryDirectory sourceDirectory = new();
        string child = System.IO.Path.Combine(sourceDirectory.Path, "Child");
        Directory.CreateDirectory(child);
        string source = System.IO.Path.Combine(child, "Drawing.excalidraw");
        await File.WriteAllTextAsync(source, "{\"type\":\"excalidraw\",\"version\":2,\"source\":\"test\",\"elements\":[],\"appState\":{},\"files\":{}}");
        LibraryWorkspaceService service = new(directory.Path);

        IReadOnlyList<string> imported = await service.ImportFolderAsync(
            sourceDirectory.Path,
            directory.Path);

        Assert.HasCount(1, imported);
        Assert.IsTrue(File.Exists(System.IO.Path.Combine(
            directory.Path,
            System.IO.Path.GetFileName(sourceDirectory.Path),
            "Child",
            "Drawing.excalidraw")));
    }

    [TestMethod]
    public async Task ImportFolderRejectsCopyingIntoItselfOrItsDescendantBeforeCreatingFiles()
    {
        using TemporaryDirectory source = new();
        string child = System.IO.Path.Combine(source.Path, "Child");
        Directory.CreateDirectory(child);
        LibraryWorkspaceService workspace = new(source.Path);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => workspace.ImportFolderAsync(source.Path, source.Path));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => workspace.ImportFolderAsync(source.Path, child));
        Assert.AreEqual(1, Directory.GetDirectories(source.Path, "*", SearchOption.AllDirectories).Length);
        Assert.AreEqual(0, Directory.GetFiles(source.Path, "*", SearchOption.AllDirectories).Length);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"ExcalidrawZ.LibraryWorkspace.Tests.{Guid.NewGuid():N}");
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
