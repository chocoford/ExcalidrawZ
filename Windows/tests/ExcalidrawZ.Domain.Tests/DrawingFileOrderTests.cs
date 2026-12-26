using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class DrawingFileOrderTests
{
    [TestMethod]
    [DataRow("name", "new-a,old-a,new-b,ranked-c")]
    [DataRow("updatedAt", "new-a,new-b,ranked-c,old-a")]
    [DataRow("rank", "ranked-c,old-a,new-a,new-b")]
    public void SortUsesTheSameTieBreakersForSidebarAndDrawingCards(string field, string expected)
    {
        DateTime recent = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        (string Id, string Name, DateTime Modified, long? Rank)[] entries =
        [
            ("old-a", "A", recent.AddDays(-1), 1),
            ("new-b", "B", recent, null),
            ("ranked-c", "C", recent, 0),
            ("new-a", "a", recent, null),
        ];

        var ordered = DrawingFileOrder.Sort(entries, field, entry => entry.Name, entry => entry.Modified, entry => entry.Rank);

        Assert.AreEqual(expected, string.Join(',', ordered.Select(entry => entry.Id)));
    }
}
