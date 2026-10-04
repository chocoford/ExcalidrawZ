using System.Text.Json;
using ExcalidrawZ.Domain.Libraries;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class LibraryImportSelectionTests
{
    private static CanvasLibrary Library(string name, params string[] ids) => new(Guid.NewGuid(), name, ExcalidrawLibraryDocument.Parse(
        JsonSerializer.Serialize(new
        {
            type = "excalidrawlib", version = 2, future = "keep", files = new { image = new { dataURL = "data:image/png;base64,eA==" } },
            libraryItems = ids.Select(id => new { id, name = id, created = 123, custom = true,
                elements = new[] { new { id = "shape", type = "rectangle", x = 0, y = 0, width = 40, height = 40 } } }),
        })));

    [TestMethod]
    public void ImportStartsWithAllItemsSelectedLikeMacOS()
    {
        var first = Library("People", "man", "girl");
        var second = Library("UI", "button");
        LibraryImportSelection selection = new([first, second]);
        Assert.AreEqual(3, selection.TotalCount);
        Assert.AreEqual(3, selection.Count);
        Assert.IsTrue(selection.AllSelected);
        Assert.IsTrue(selection.GetLibrarySelectionState(first.Id));
    }

    [TestMethod]
    public void IndividualSelectionUpdatesGlobalAndGroupPartialStates()
    {
        var first = Library("People", "man", "girl");
        var second = Library("UI", "button");
        LibraryImportSelection selection = new([first, second]);
        selection.SelectItem(first.Id, "man", false);
        Assert.AreEqual(2, selection.Count);
        Assert.IsNull(selection.AllSelected);
        Assert.IsNull(selection.GetLibrarySelectionState(first.Id));
        Assert.IsTrue(selection.GetLibrarySelectionState(second.Id));
        selection.SelectItem(first.Id, "girl", false);
        Assert.IsFalse(selection.GetLibrarySelectionState(first.Id));
        selection.SelectItem(second.Id, "button", false);
        Assert.IsFalse(selection.AllSelected);
        Assert.AreEqual(0, selection.GetSelectedLibraries().Count);
    }

    [TestMethod]
    public void GroupSelectionDoesNotAffectOtherLibrariesWithTheSameItemId()
    {
        var first = Library("One", "shared");
        var second = Library("Two", "shared");
        LibraryImportSelection selection = new([first, second]);
        selection.SelectLibrary(first.Id, false);
        Assert.IsFalse(selection.IsSelected(first.Id, "shared"));
        Assert.IsTrue(selection.IsSelected(second.Id, "shared"));
        selection.SelectLibrary(first.Id, true);
        Assert.IsTrue(selection.AllSelected);
    }

    [TestMethod]
    public void SelectAllClearsAndRestoresEveryGroup()
    {
        var first = Library("One", "a", "b");
        var second = Library("Two", "c");
        LibraryImportSelection selection = new([first, second]);
        selection.SelectAll(false);
        Assert.AreEqual(0, selection.Count);
        Assert.IsFalse(selection.GetLibrarySelectionState(second.Id));
        selection.SelectAll(true);
        Assert.AreEqual(3, selection.Count);
        Assert.IsTrue(selection.AllSelected);
    }

    [TestMethod]
    public void SelectedImportPreservesOrderIdsMetadataAndEmbeddedFiles()
    {
        var library = Library("People", "man", "girl", "child");
        LibraryImportSelection selection = new([library]);
        selection.SelectItem(library.Id, "girl", false);
        var imported = selection.GetSelectedLibraries().Single();
        Assert.AreEqual(library.Id, imported.Id);
        Assert.AreEqual("People", imported.Name);
        Assert.AreEqual(2, imported.Document.Items.Count);
        Assert.AreEqual("man", imported.Document.Items[0].Id);
        Assert.AreEqual("child", imported.Document.Items[1].Id);
        Assert.IsTrue(imported.Document.Items[0].Root.GetProperty("custom").GetBoolean());
        Assert.AreEqual("keep", imported.Document.Root.GetProperty("future").GetString());
        Assert.AreEqual("data:image/png;base64,eA==", imported.Document.Root.GetProperty("files").GetProperty("image").GetProperty("dataURL").GetString());
        Assert.AreEqual(3, library.Document.Items.Count);
    }

    [TestMethod]
    public void EmptyImportHasNoSelectionAndUnknownItemsAreRejected()
    {
        LibraryImportSelection selection = new([]);
        Assert.IsFalse(selection.AllSelected);
        Assert.AreEqual(0, selection.TotalCount);
        selection.SelectAll(true);
        Assert.AreEqual(0, selection.Count);
        Assert.ThrowsExactly<ArgumentException>(() => selection.SelectItem(Guid.NewGuid(), "missing", true));
    }
}
