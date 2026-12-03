namespace ExcalidrawZ.Domain.Preferences;

public sealed class ScreenAnnotationPreferences
{
    public string Destination { get; set; } = "my-files";
    public string Format { get; set; } = "raw";
    public string Quality { get; set; } = "balanced";
    public string? FilePath { get; set; }
    public List<string> RecentFiles { get; set; } = [];
    public Dictionary<string, Guid> FileIdentities { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> FormatsByDestination { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> QualitiesByDestination { get; set; } = new(StringComparer.Ordinal);

    public ScreenAnnotationPreferences Copy() => new()
    {
        Destination = Destination, Format = Format, Quality = Quality, FilePath = FilePath,
        RecentFiles = [.. RecentFiles],
        FileIdentities = new(FileIdentities, StringComparer.OrdinalIgnoreCase),
        FormatsByDestination = new(FormatsByDestination, StringComparer.Ordinal),
        QualitiesByDestination = new(QualitiesByDestination, StringComparer.Ordinal),
    };

    public void SelectDestination(string destination)
    {
        FormatsByDestination[PreferenceKey(Destination)] = Format;
        QualitiesByDestination[PreferenceKey(Destination)] = Quality;
        Destination = destination;
        string key = PreferenceKey(destination);
        Format = FormatsByDestination.GetValueOrDefault(key, key == "my-files" ? "raw" : "png");
        Quality = QualitiesByDestination.GetValueOrDefault(key, "balanced");
        Normalize();
    }

    public void SelectFile(string path)
    {
        FilePath = Path.GetFullPath(path);
        SelectDestination("file");
        RecentFiles = RecentFiles.Prepend(FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
    }

    private static string PreferenceKey(string destination) => destination == "file" ? "my-files" : destination;

    public void ResolveManagedFiles(Func<string, Guid?> identify, Func<Guid, string?> locate)
    {
        Dictionary<string, Guid> identities = new(StringComparer.OrdinalIgnoreCase);
        string? Resolve(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (FileIdentities.TryGetValue(path, out var id)) path = locate(id);
            if (path is null) return null;
            if (identify(path) is { } currentId) identities[path] = currentId;
            return path;
        }
        FilePath = Resolve(FilePath);
        RecentFiles = RecentFiles.Select(Resolve).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
        FileIdentities = identities;
        Normalize();
    }

    public void Normalize()
    {
        Destination = Destination is "clipboard" or "location" or "file" ? Destination : "my-files";
        if (Destination == "file" && string.IsNullOrWhiteSpace(FilePath)) Destination = "my-files";
        RecentFiles = (RecentFiles ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
        FileIdentities = (FileIdentities ?? []).Where(pair => RecentFiles.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) ||
            string.Equals(pair.Key, FilePath, StringComparison.OrdinalIgnoreCase)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        Format = Format is "png" or "jpeg" ? Format : "raw";
        Quality = Quality is "original" or "compact" ? Quality : "balanced";
        FormatsByDestination = (FormatsByDestination ?? []).Where(pair =>
            pair.Key is "my-files" or "clipboard" or "location" && pair.Value is "raw" or "png" or "jpeg")
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        QualitiesByDestination = (QualitiesByDestination ?? []).Where(pair =>
            pair.Key is "my-files" or "clipboard" or "location" && pair.Value is "original" or "balanced" or "compact")
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }
}

public sealed record ScreenAnnotationToolbarPlacement(double X, double Y)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => double.IsFinite(X) && double.IsFinite(Y) && X is >= 0 and <= 1 && Y is >= 0 and <= 1;
}
