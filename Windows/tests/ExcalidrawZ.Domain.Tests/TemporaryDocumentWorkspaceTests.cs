using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class TemporaryDocumentWorkspaceTests
{
    [TestMethod]
    public void MultipleExternalFilesAreOrderedAndCanonicalDuplicatesAreIgnored()
    {
        TemporaryDocumentWorkspace workspace = new();
        string first = Path.GetFullPath("first.excalidraw"), second = Path.GetFullPath("second.excalidraw");
        Assert.IsTrue(workspace.Register(first)); Assert.IsTrue(workspace.Register(second));
        Assert.IsFalse(workspace.Register(Path.Combine(Path.GetDirectoryName(first)!, ".", "FIRST.excalidraw")));
        CollectionAssert.AreEqual(new[] { first, second }, workspace.Paths.ToArray());
    }

    [TestMethod]
    public void ClosingDoesNotDeleteOrRewriteTheOriginalAndDoesNotCloseOtherDocuments()
    {
        string directory = Directory.CreateTempSubdirectory("ExcalidrawZ.Temporary.").FullName;
        try
        {
            string first = Path.Combine(directory, "外部 Drawing.excalidraw"), second = Path.Combine(directory, "Other.excalidraw");
            byte[] bytes = "original file bytes"u8.ToArray(); File.WriteAllBytes(first, bytes);
            TemporaryDocumentWorkspace workspace = new(); workspace.Register(first); workspace.Register(second);
            Assert.IsTrue(workspace.Close(first)); Assert.IsFalse(workspace.Close(first));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(first));
            CollectionAssert.AreEqual(new[] { second }, workspace.Paths.ToArray());
            Assert.IsTrue(workspace.Register(first));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void RenameRetainsTheEntryWithoutInheritingAnotherOpenDocument()
    {
        TemporaryDocumentWorkspace workspace = new(); workspace.Register("first.excalidraw"); workspace.Register("second.excalidraw");
        workspace.Relocate("first.excalidraw", "renamed.excalidraw");
        Assert.IsFalse(workspace.Contains("first.excalidraw")); Assert.IsTrue(workspace.Contains("renamed.excalidraw"));
        Assert.ThrowsExactly<InvalidOperationException>(() => workspace.Relocate("renamed.excalidraw", "second.excalidraw"));
        Assert.HasCount(2, workspace.Paths);
        Assert.HasCount(0, new TemporaryDocumentWorkspace().Paths, "Temporary membership belongs to the open application session.");
    }
}
