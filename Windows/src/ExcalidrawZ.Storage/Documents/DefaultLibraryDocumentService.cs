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
    string defaultGroupPath,
    LibraryCatalog? catalog = null)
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

    public Task<CreatedLibraryDocument> CreateFromDocumentAsync(
        ExcalidrawDocument document, string? groupPath = null, CancellationToken cancellationToken = default) =>
        CreateNamedDocumentAsync(document, null, groupPath, cancellationToken);

    public async Task<CreatedLibraryDocument> CreateNamedDocumentAsync(
        ExcalidrawDocument document, string? displayName, string? groupPath = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        string destinationGroupPath = Path.GetFullPath(groupPath ?? defaultGroupPath);
        if (catalog?.Contains(destinationGroupPath) == true && !catalog.IsInitialized)
            throw new InvalidOperationException("The My Files catalog is not available.");
        Directory.CreateDirectory(destinationGroupPath);
        byte[] bytes = Encoding.UTF8.GetBytes(document.ToJson(writeIndented: true));
        string destinationPath = await LibraryWorkspaceService.CreateUniqueDrawingAsync(destinationGroupPath, SafeDisplayName(displayName),
            path => documentStore switch
            {
                ProtectedDocumentStore protectedStore => protectedStore.WriteNewDocumentAsync(path, bytes, cancellationToken),
                AtomicFileDocumentStore => AtomicFileDocumentStore.CreateNewAsync(path, bytes, cancellationToken),
                _ => documentStore.WriteAsync(path, bytes, cancellationToken),
            }, cancellationToken);

        if (catalog?.Contains(destinationPath) == true) catalog.RegisterFile(destinationPath);

        return new CreatedLibraryDocument(
            Path.GetFileNameWithoutExtension(destinationPath),
            destinationPath);
    }

    private static string SafeDisplayName(string? displayName)
    {
        string name = displayName?.Trim().TrimEnd('.') ?? "";
        if (name.Length == 0 || name.Length > 160 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            name = "Untitled";
        return name;
    }
}
