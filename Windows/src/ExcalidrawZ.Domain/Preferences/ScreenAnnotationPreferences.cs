namespace ExcalidrawZ.Domain.Preferences;

public sealed class ScreenAnnotationPreferences
{
    public string Destination { get; set; } = "my-files";
    public string Format { get; set; } = "raw";
    public string Quality { get; set; } = "balanced";
    public Dictionary<string, string> FormatsByDestination { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> QualitiesByDestination { get; set; } = new(StringComparer.Ordinal);

    public ScreenAnnotationPreferences Copy() => new()
    {
        Destination = Destination, Format = Format, Quality = Quality,
        FormatsByDestination = new(FormatsByDestination, StringComparer.Ordinal),
        QualitiesByDestination = new(QualitiesByDestination, StringComparer.Ordinal),
    };

    public void SelectDestination(string destination)
    {
        FormatsByDestination[Destination] = Format;
        QualitiesByDestination[Destination] = Quality;
        Destination = destination;
        Format = FormatsByDestination.GetValueOrDefault(destination, destination == "my-files" ? "raw" : "png");
        Quality = QualitiesByDestination.GetValueOrDefault(destination, "balanced");
        Normalize();
    }

    public void Normalize()
    {
        Destination = Destination is "clipboard" or "location" ? Destination : "my-files";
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
