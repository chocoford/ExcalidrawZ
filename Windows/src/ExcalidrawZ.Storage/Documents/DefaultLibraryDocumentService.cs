using System.Text;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record CreatedLibraryDocument(string DisplayName, string Path);

/// <summary>
/// Creates persisted drawings in the built-in default group before they are
/// activated in the canvas, matching the library-first lifecycle used by the
/// Apple client.
/// </summary>
public sealed class DefaultLibraryDocumentService(
    IAtomicDocumentStore documentStore,
    string defaultGroupPath)
{
    public async Task<CreatedLibraryDocument> CreateAsync(
        string? groupPath = null,
        JsonElement? initialAppState = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documentStore);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultGroupPath);

        string destinationGroupPath = groupPath is null
            ? defaultGroupPath
            : Path.GetFullPath(groupPath);
        Directory.CreateDirectory(destinationGroupPath);
        ExcalidrawDocument document = ExcalidrawDocument.CreateEmpty();
        if (initialAppState is JsonElement appState)
        {
            document = document.WithAppState(appState);
        }
        return await CreateFromDocumentAsync(document, destinationGroupPath, cancellationToken);
    }

    public async Task<CreatedLibraryDocument> CreateFromDocumentAsync(
        ExcalidrawDocument document, string? groupPath = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        string destinationGroupPath = Path.GetFullPath(groupPath ?? defaultGroupPath);
        Directory.CreateDirectory(destinationGroupPath);
        string destinationPath = FindAvailablePath(destinationGroupPath);
        await documentStore.WriteAsync(
            destinationPath,
            Encoding.UTF8.GetBytes(document.ToJson(writeIndented: true)),
            cancellationToken);

        return new CreatedLibraryDocument(
            Path.GetFileNameWithoutExtension(destinationPath),
            destinationPath);
    }

    private static string FindAvailablePath(string directoryPath)
    {
        for (int suffix = 0; ; suffix++)
        {
            string displayName = suffix == 0 ? "Untitled" : $"Untitled-{suffix}";
            string path = Path.Combine(directoryPath, $"{displayName}.excalidraw");
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }
}
