using System.Collections.ObjectModel;

namespace ExcalidrawZ.Domain.Documents;

public sealed class DocumentSearchResults<TDocument> where TDocument : class
{
    private readonly ObservableCollection<TDocument> documents;
    private readonly Func<TDocument, string> getName;
    private readonly Func<TDocument, string> getPath;
    private Func<TDocument, bool>? filter;

    public DocumentSearchResults(ObservableCollection<TDocument> documents,
        Func<TDocument, string> getName, Func<TDocument, string> getPath)
    {
        this.documents = documents;
        this.getName = getName;
        this.getPath = getPath;
        documents.CollectionChanged += (_, _) => Refresh();
        Refresh();
    }

    public string Query { get; private set; } = string.Empty;
    public ObservableCollection<TDocument> Items { get; } = [];

    public void UpdateQuery(string? query)
    {
        Query = query?.Trim() ?? string.Empty;
        Refresh();
    }

    public void SetFilter(Func<TDocument, bool> predicate)
    {
        filter = predicate;
        Refresh();
    }

    private void Refresh()
    {
        List<TDocument> matches = documents.Where(document => (filter?.Invoke(document) ?? true) && (Query.Length == 0 ||
            getName(document).Contains(Query, StringComparison.CurrentCultureIgnoreCase) ||
            getPath(document).Contains(Query, StringComparison.CurrentCultureIgnoreCase))).ToList();

        // Preserve unchanged result rows instead of resetting their containers on every keystroke.
        for (int index = 0; index < matches.Count; index++)
        {
            TDocument document = matches[index];
            if (index < Items.Count && ReferenceEquals(Items[index], document)) continue;
            int existingIndex = index + 1;
            while (existingIndex < Items.Count && !ReferenceEquals(Items[existingIndex], document)) existingIndex++;
            if (existingIndex < Items.Count) Items.Move(existingIndex, index);
            else Items.Insert(index, document);
        }
        while (Items.Count > matches.Count) Items.RemoveAt(Items.Count - 1);
    }
}
