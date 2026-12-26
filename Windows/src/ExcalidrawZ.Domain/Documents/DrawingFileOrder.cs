namespace ExcalidrawZ.Domain.Documents;

public static class DrawingFileOrder
{
    public static IEnumerable<T> Sort<T>(IEnumerable<T> items, string field, Func<T, string> name,
        Func<T, DateTime> modifiedAt, Func<T, long?> rank)
    {
        StringComparer byName = StringComparer.CurrentCultureIgnoreCase;
        return field switch
        {
            "name" => items.OrderBy(name, byName).ThenByDescending(modifiedAt),
            "rank" => items.OrderBy(item => rank(item) ?? long.MaxValue).ThenByDescending(modifiedAt).ThenBy(name, byName),
            _ => items.OrderByDescending(modifiedAt).ThenBy(name, byName),
        };
    }
}
