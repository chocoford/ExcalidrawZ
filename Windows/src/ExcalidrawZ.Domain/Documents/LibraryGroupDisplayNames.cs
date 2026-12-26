namespace ExcalidrawZ.Domain.Documents;

/// <summary>The built-in group's identity and storage location survive changes to its displayed name.</summary>
public static class LibraryGroupDisplayNames
{
    public const string DefaultName = "default";

    public static string Validate(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string value = name.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value is "." or ".." || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a valid group name.", nameof(name));
        return value;
    }

    public static string NormalizeDefaultName(string? name)
    {
        if (name is null) return DefaultName;
        try { return Validate(name); }
        catch (ArgumentException) { return DefaultName; }
    }

    public static string GroupName(string path, string defaultGroupPath, string defaultName) =>
        SamePath(path, defaultGroupPath) ? defaultName : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));

    public static string Location(string libraryRoot, string directory, string defaultGroupPath, string defaultName)
    {
        string relative = Path.GetRelativePath(libraryRoot, directory);
        if (relative == ".") return "/";
        string[] parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && SamePath(Path.Combine(libraryRoot, parts[0]), defaultGroupPath)) parts[0] = defaultName;
        return string.Join(" / ", parts);
    }

    private static bool SamePath(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);
}
