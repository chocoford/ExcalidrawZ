using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Preferences;

public sealed class AppPreferencesStore(string path, IAtomicDocumentStore? documentWriter = null) : IDisposable
{
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private readonly IAtomicDocumentStore writer = documentWriter ?? new AtomicFileDocumentStore();
    private JsonObject? savedSnapshot;

    public void Dispose() => saveGate.Dispose();

    public AppPreferences Load()
    {
        AppPreferences preferences = File.Exists(path)
            ? JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path)) ?? new()
            : new();
        preferences.Normalize();
        savedSnapshot ??= ToSnapshot(preferences);
        return preferences;
    }

    public async Task SaveAsync(AppPreferences preferences)
    {
        preferences.Normalize();
        JsonObject snapshot = ToSnapshot(preferences);
        await saveGate.WaitAsync();
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock").ConfigureAwait(false);
            JsonObject baseline = savedSnapshot ?? ToSnapshot(new());
            JsonObject latest = File.Exists(path)
                ? JsonNode.Parse(await File.ReadAllTextAsync(path).ConfigureAwait(false))?.AsObject()
                    ?? throw new JsonException("Invalid saved preferences.")
                : (JsonObject)baseline.DeepClone();
            ApplyChanges(baseline, snapshot, latest, isRoot: true);
            await writer.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(latest)).ConfigureAwait(false);
            // Compare future edits with this window's snapshot. Other windows' saved changes
            // may not be reflected in this window's controls yet.
            savedSnapshot = snapshot;
        }
        finally
        {
            saveGate.Release();
        }
    }

    private static JsonObject ToSnapshot(AppPreferences preferences) => JsonSerializer.SerializeToNode(preferences)!.AsObject();

    private static void ApplyChanges(JsonObject baseline, JsonObject snapshot, JsonObject latest, bool isRoot = false)
    {
        foreach (var (key, _) in baseline)
            if (!snapshot.ContainsKey(key)) latest.Remove(key);
        foreach (var (key, value) in snapshot)
        {
            baseline.TryGetPropertyValue(key, out JsonNode? before);
            if (JsonNode.DeepEquals(before, value) && baseline.ContainsKey(key)) continue;

            if (isRoot && key == nameof(AppPreferences.AutomationExcludedDrawings))
            {
                var exclusions = ReadExclusions(latest[key]);
                var previous = ReadExclusions(before);
                var current = ReadExclusions(value);
                exclusions.ExceptWith(previous.Except(current, StringComparer.OrdinalIgnoreCase));
                exclusions.UnionWith(current.Except(previous, StringComparer.OrdinalIgnoreCase));
                latest[key] = JsonSerializer.SerializeToNode(exclusions);
            }
            else if (before is JsonObject beforeObject && value is JsonObject newObject && latest[key] is JsonObject latestObject)
                ApplyChanges(beforeObject, newObject, latestObject);
            else
                latest[key] = value?.DeepClone();
        }
    }

    private static HashSet<string> ReadExclusions(JsonNode? value) =>
        new(value?.Deserialize<string[]>() ?? [], StringComparer.OrdinalIgnoreCase);
}
