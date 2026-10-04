namespace ExcalidrawZ.Domain.Libraries;

public sealed class LibraryImportSelection
{
    private readonly IReadOnlyList<CanvasLibrary> libraries;
    private readonly HashSet<(Guid LibraryId, string ItemId)> available;
    private readonly HashSet<(Guid LibraryId, string ItemId)> selected;

    public LibraryImportSelection(IReadOnlyList<CanvasLibrary> libraries)
    {
        this.libraries = libraries;
        available = libraries.SelectMany(library => library.Document.Items.Select(item => (library.Id, item.Id))).ToHashSet();
        selected = [.. available];
    }

    public int Count => selected.Count;
    public int TotalCount => available.Count;
    public bool? AllSelected => GetSelectionState(available);

    public bool IsSelected(Guid libraryId, string itemId) => selected.Contains((libraryId, itemId));

    public bool? GetLibrarySelectionState(Guid libraryId) => GetSelectionState(available.Where(key => key.LibraryId == libraryId));

    public void SelectItem(Guid libraryId, string itemId, bool value)
    {
        var key = (libraryId, itemId);
        if (!available.Contains(key)) throw new ArgumentException("The library item is not part of this import.", nameof(itemId));
        if (value) selected.Add(key); else selected.Remove(key);
    }

    public void SelectAll(bool value)
    {
        selected.Clear();
        if (value) selected.UnionWith(available);
    }

    public void SelectLibrary(Guid libraryId, bool value)
    {
        foreach (var key in available.Where(key => key.LibraryId == libraryId))
            if (value) selected.Add(key); else selected.Remove(key);
    }

    public IReadOnlyList<CanvasLibrary> GetSelectedLibraries() => libraries.Select(library => library with
    {
        Document = library.Document.WithItems(library.Document.Items.Where(item => IsSelected(library.Id, item.Id)).Select(item => item.Root)),
    }).Where(library => library.Document.Items.Count > 0).ToArray();

    private bool? GetSelectionState(IEnumerable<(Guid LibraryId, string ItemId)> keys)
    {
        int total = 0, count = 0;
        foreach (var key in keys) { total++; if (selected.Contains(key)) count++; }
        return count == 0 ? false : count == total ? true : null;
    }
}
