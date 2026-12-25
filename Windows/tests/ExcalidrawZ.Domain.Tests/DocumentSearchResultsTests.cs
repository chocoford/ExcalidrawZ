using System.Collections.ObjectModel;
using System.Collections.Specialized;
using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class DocumentSearchResultsTests
{
    private sealed record Document(string Name, string Path);
    private static readonly Document Alpha = new("Alpha drawing", @"C:\Library\default\Alpha drawing.excalidraw");
    private static readonly Document Beta = new("Beta", @"C:\Library\project\Beta.excalidraw");
    private static readonly Document Chinese = new("\u8349\u56fe", @"C:\Library\default\sketch.excalidraw");
    private static readonly Document[] AllDocuments = [Alpha, Beta, Chinese];
    private static readonly Document[] AlphaOnly = [Alpha];
    private static readonly Document[] BetaOnly = [Beta];
    private static readonly Document[] ChineseOnly = [Chinese];
    private static readonly Document[] PromotedOrder = [Beta, Alpha, Chinese];

    private static DocumentSearchResults<Document> Search(ObservableCollection<Document> documents) =>
        new(documents, document => document.Name, document => document.Path);

    [TestMethod]
    public void HiddenDrawingsStayOutOfRecentsAndSearchWithoutChangingTheSource()
    {
        ObservableCollection<Document> documents = new([Alpha, Beta]);
        var search = Search(documents);
        search.SetFilter(document => document == Beta);
        CollectionAssert.AreEqual(BetaOnly, search.Items.ToArray());
        search.UpdateQuery("Alpha");
        Assert.AreEqual(0, search.Items.Count);
        Assert.AreEqual(2, documents.Count);
        search.SetFilter(_ => true);
        CollectionAssert.AreEqual(AlphaOnly, search.Items.ToArray());
    }

    [TestMethod]
    public void SearchMatchesNamesIgnoringCaseAndSurroundingWhitespace()
    {
        DocumentSearchResults<Document> search = Search(new(AllDocuments));
        search.UpdateQuery("  ALPHA  ");
        CollectionAssert.AreEqual(AlphaOnly, search.Items.ToArray());
        Assert.AreEqual("ALPHA", search.Query);
    }

    [TestMethod]
    public void SearchAlsoMatchesTheDocumentLocation()
    {
        DocumentSearchResults<Document> search = Search(new(AllDocuments));
        search.UpdateQuery("PROJECT");
        CollectionAssert.AreEqual(BetaOnly, search.Items.ToArray());
    }

    [TestMethod]
    public void SearchSupportsNonAsciiFilenames()
    {
        DocumentSearchResults<Document> search = Search(new(AllDocuments));
        search.UpdateQuery("\u8349");
        CollectionAssert.AreEqual(ChineseOnly, search.Items.ToArray());
    }

    [TestMethod]
    public void TypingNeverChangesOrResetsTheRecentlyVisitedCollection()
    {
        ObservableCollection<Document> recent = new(AllDocuments);
        DocumentSearchResults<Document> search = Search(recent);
        int recentChanges = 0;
        recent.CollectionChanged += (_, _) => recentChanges++;
        search.UpdateQuery("a");
        search.UpdateQuery("alpha");
        search.UpdateQuery("does not exist");
        search.UpdateQuery(string.Empty);
        Assert.AreEqual(0, recentChanges);
        CollectionAssert.AreEqual(AllDocuments, recent.ToArray());
    }

    [TestMethod]
    public void EquivalentResultsKeepTheirRowsWithoutCollectionNotifications()
    {
        DocumentSearchResults<Document> search = Search(new(AllDocuments));
        search.UpdateQuery("alpha");
        int resultChanges = 0;
        search.Items.CollectionChanged += (_, _) => resultChanges++;
        search.UpdateQuery("ALPHA");
        search.UpdateQuery("alpha drawing");
        Assert.AreEqual(0, resultChanges);
        Assert.AreSame(Alpha, search.Items.Single());
    }

    [TestMethod]
    public void ChangingTheQueryAppliesDeltasInsteadOfResettingResultContainers()
    {
        DocumentSearchResults<Document> search = Search(new(AllDocuments));
        List<NotifyCollectionChangedAction> actions = [];
        search.Items.CollectionChanged += (_, args) => actions.Add(args.Action);
        search.UpdateQuery("beta");
        search.UpdateQuery(string.Empty);
        Assert.IsFalse(actions.Contains(NotifyCollectionChangedAction.Reset));
        CollectionAssert.AreEqual(AllDocuments, search.Items.ToArray());
    }

    [TestMethod]
    public void NoMatchesOnlyEmptiesTheSearchResults()
    {
        ObservableCollection<Document> recent = new(AllDocuments);
        DocumentSearchResults<Document> search = Search(recent);
        search.UpdateQuery("not a filename");
        Assert.AreEqual(0, search.Items.Count);
        CollectionAssert.AreEqual(AllDocuments, recent.ToArray());
    }

    [TestMethod]
    public void ClearingTheQueryRestoresAllSuggestions()
    {
        DocumentSearchResults<Document> search = Search(new(AllDocuments));
        search.UpdateQuery("alpha");
        search.UpdateQuery("  ");
        CollectionAssert.AreEqual(AllDocuments, search.Items.ToArray());
        search.UpdateQuery("beta");
        search.UpdateQuery(null);
        CollectionAssert.AreEqual(AllDocuments, search.Items.ToArray());
    }

    [TestMethod]
    public void LibraryChangesRetainTheTypedQueryAndIgnoreUnrelatedFiles()
    {
        ObservableCollection<Document> recent = new(AllDocuments);
        DocumentSearchResults<Document> search = Search(recent);
        search.UpdateQuery("alpha");
        int resultChanges = 0;
        search.Items.CollectionChanged += (_, _) => resultChanges++;
        recent.Insert(0, new("Other", @"C:\Library\Other.excalidraw"));
        Assert.AreEqual("alpha", search.Query);
        Assert.AreEqual(0, resultChanges);
        CollectionAssert.AreEqual(AlphaOnly, search.Items.ToArray());
        Document newMatch = new("Alpha copy", @"C:\Library\Alpha copy.excalidraw");
        recent.Insert(0, newMatch);
        Assert.AreEqual(2, search.Items.Count);
        Assert.AreSame(newMatch, search.Items[0]);
        Assert.AreSame(Alpha, search.Items[1]);
    }

    [TestMethod]
    public void DeletedDocumentsDisappearFromActiveSearchResults()
    {
        ObservableCollection<Document> recent = new(AllDocuments);
        DocumentSearchResults<Document> search = Search(recent);
        search.UpdateQuery("alpha");
        recent.Remove(Alpha);
        Assert.AreEqual(0, search.Items.Count);
        Assert.AreEqual("alpha", search.Query);
    }

    [TestMethod]
    public void VisitingAFileMovesTheExistingResultWithoutResettingIt()
    {
        ObservableCollection<Document> recent = new(AllDocuments);
        DocumentSearchResults<Document> search = Search(recent);
        List<NotifyCollectionChangedAction> actions = [];
        search.Items.CollectionChanged += (_, args) => actions.Add(args.Action);
        recent.Move(1, 0);
        Assert.AreEqual(1, actions.Count);
        Assert.AreEqual(NotifyCollectionChangedAction.Move, actions[0]);
        CollectionAssert.AreEqual(PromotedOrder, search.Items.ToArray());
        Assert.AreSame(Beta, search.Items[0]);
    }

    [TestMethod]
    public void ReplacingAFileDoesNotKeepAnOldEqualResultInstance()
    {
        ObservableCollection<Document> recent = new(AllDocuments);
        DocumentSearchResults<Document> search = Search(recent);
        search.UpdateQuery("alpha");
        Document replacement = new(Alpha.Name, Alpha.Path);
        recent[0] = replacement;
        Assert.AreSame(replacement, search.Items.Single());
    }
}
