using System.Text.Json;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Preferences;

public sealed class AppPreferencesStore(string path, IAtomicDocumentStore? documentWriter = null) : IDisposable
{
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private readonly IAtomicDocumentStore writer = documentWriter ?? new AtomicFileDocumentStore();

    public void Dispose() => saveGate.Dispose();

    public AppPreferences Load()
    {
        AppPreferences preferences = File.Exists(path)
            ? JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path)) ?? new()
            : new();
        preferences.Normalize();
        return preferences;
    }

    public async Task SaveAsync(AppPreferences preferences)
    {
        preferences.Normalize();
        string json = JsonSerializer.Serialize(preferences);
        await saveGate.WaitAsync();
        try
        {
            await writer.WriteAsync(path, System.Text.Encoding.UTF8.GetBytes(json));
        }
        finally
        {
            saveGate.Release();
        }
    }
}
