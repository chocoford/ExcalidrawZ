using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Preferences;

/// <summary>Owns application preferences and their persistence without depending on a settings view.</summary>
public sealed class PreferencesService : IAsyncDisposable
{
    private readonly AppPreferencesStore store;
    private readonly bool readable = true;
    private Task pendingSave = Task.CompletedTask;
    private bool isDisposed;

    public PreferencesService(string path, IAtomicDocumentStore? documentWriter = null)
    {
        store = new AppPreferencesStore(path, documentWriter);
        try { Preferences = store.Load(); }
        catch (Exception exception)
        {
            readable = false;
            ErrorMessage = $"Settings could not be loaded: {exception.Message}";
        }
    }

    public AppPreferences Preferences { get; } = new();
    public string? ErrorMessage { get; private set; }
    public LibraryCatalog? Catalog { get; set; }
    public long? GetFileRank(string path) => Catalog?.Contains(path) == true
        ? Catalog.IsInitialized ? Catalog.Find(path)?.Rank : null
        : Preferences.FileRanks.TryGetValue(Path.GetFullPath(path), out long rank) ? rank : null;
    public event EventHandler? Changed;
    public event EventHandler? StatusChanged;

    public bool ShouldShowWhatsNew(Version version) =>
        Preferences.LastSeenWhatsNewVersion is not { } seen || version > seen;

    public Task AcknowledgeWhatsNewAsync(Version version)
    {
        if (!ShouldShowWhatsNew(version)) return Task.CompletedTask;
        Preferences.LastSeenWhatsNewVersion = version;
        return SaveAsync();
    }

    public async Task RenameDefaultGroupAsync(string name)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        string validName = LibraryGroupDisplayNames.Validate(name);
        if (Catalog is not null)
        {
            Catalog.RenameDefaultGroup(validName);
            Preferences.DefaultGroupName = validName;
            await SaveAsync();
            return;
        }
        if (Preferences.DefaultGroupName == validName) return;
        string previous = Preferences.DefaultGroupName;
        Preferences.DefaultGroupName = validName;
        await SaveAsync();
        if (ErrorMessage is not null)
        {
            Preferences.DefaultGroupName = previous;
            throw new IOException(ErrorMessage);
        }
    }

    public void SetFileSortField(string field)
    {
        string normalized = AppPreferences.NormalizeFileSortField(field);
        if (Preferences.FileSortField == normalized)
        {
            return;
        }

        Preferences.FileSortField = normalized;
        _ = SaveAsync();
    }

    public void SetTrailingSidebarWidth(double width)
    {
        double normalized = double.IsFinite(width) ? Math.Clamp(width, 280, 400) : 350;
        if (Math.Abs(Preferences.TrailingSidebarWidth - normalized) < 0.5)
        {
            return;
        }
        Preferences.TrailingSidebarWidth = normalized;
        _ = SaveAsync();
    }

    public void SetCustomFileOrders(IEnumerable<IReadOnlyList<string>> orderedGroups)
    {
        Dictionary<string, long> managed = new(StringComparer.OrdinalIgnoreCase);
        foreach (IReadOnlyList<string> orderedPaths in orderedGroups)
        {
            for (int index = 0; index < orderedPaths.Count; index++)
            {
                string path = Path.GetFullPath(orderedPaths[index]);
                if (Catalog?.Contains(path) == true) managed[path] = index;
                else Preferences.FileRanks[path] = index;
            }
        }

        if (managed.Count > 0) Catalog!.SetRanks(managed);
        Preferences.FileSortField = "rank";
        _ = SaveAsync();
    }

    public void TransferFileRank(string sourcePath, string destinationPath, bool append)
    {
        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(destinationPath);
        if (Catalog is not null && (Catalog.Contains(source) || Catalog.Contains(destination)))
        {
            long? preserved = Catalog.Find(source)?.Rank ?? Catalog.Find(destination)?.Rank ?? GetFileRank(source);
            if (append)
            {
                string parent = Path.GetDirectoryName(destination)!;
                preserved = (Catalog.Contains(destination) ? Catalog.Children(parent).Select(item => item.Rank ?? -1)
                    : Preferences.FileRanks.Where(pair => string.Equals(Path.GetDirectoryName(pair.Key), parent, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Value))
                    .DefaultIfEmpty(-1).Max() + 1;
            }
            if (preserved is { } value)
            {
                if (Catalog.Contains(destination)) Catalog.SetRanks(new Dictionary<string, long> { [destination] = value });
                else { Preferences.FileRanks[destination] = value; _ = SaveAsync(); }
            }
            return;
        }
        bool hadRank = Preferences.FileRanks.Remove(source, out long rank);
        if (append)
        {
            string? destinationDirectory = Path.GetDirectoryName(destination);
            rank = Preferences.FileRanks
                .Where(pair => string.Equals(
                    Path.GetDirectoryName(pair.Key),
                    destinationDirectory,
                    StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Value)
                .DefaultIfEmpty(-1)
                .Max() + 1;
            hadRank = true;
        }

        if (hadRank)
        {
            Preferences.FileRanks[destination] = rank;
            _ = SaveAsync();
        }
    }

    public void TransferFileRanksUnder(string sourceDirectoryPath, string destinationDirectoryPath)
    {
        string source = Path.GetFullPath(sourceDirectoryPath);
        string destination = Path.GetFullPath(destinationDirectoryPath);
        Dictionary<string, long> moved = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, long rank) in Preferences.FileRanks.ToArray())
        {
            string relative = Path.GetRelativePath(source, path);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            Preferences.FileRanks.Remove(path);
            moved[Path.Combine(destination, relative)] = rank;
        }

        if (moved.Count > 0)
        {
            foreach ((string path, long rank) in moved)
            {
                Preferences.FileRanks[path] = rank;
            }
            _ = SaveAsync();
        }
    }

    public void RemoveFileRanksUnder(string path)
    {
        string root = Path.GetFullPath(path);
        bool changed = false;
        foreach (string rankedPath in Preferences.FileRanks.Keys.ToArray())
        {
            string relative = Path.GetRelativePath(root, rankedPath);
            if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                changed |= Preferences.FileRanks.Remove(rankedPath);
            }
        }

        if (changed)
        {
            _ = SaveAsync();
        }
    }

    public Task SaveAsync()
    {
        if (isDisposed) return Task.CompletedTask;
        if (!readable)
        {
            SetError("The saved settings could not be read. Resolve the settings file error before saving changes.");
            return Task.CompletedTask;
        }
        pendingSave = SaveCoreAsync();
        return pendingSave;
    }

    public Task FlushAsync() => pendingSave;

    private async Task SaveCoreAsync()
    {
        try
        {
            await store.SaveAsync(Preferences);
            if (isDisposed) return;
            Changed?.Invoke(this, EventArgs.Empty);
            SetError(null);
        }
        catch (Exception exception)
        {
            if (!isDisposed) SetError($"Settings could not be saved: {exception.Message}");
        }
    }

    private void SetError(string? message)
    {
        ErrorMessage = message;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        if (isDisposed) return;
        isDisposed = true;
        await pendingSave;
        store.Dispose();
    }
}
