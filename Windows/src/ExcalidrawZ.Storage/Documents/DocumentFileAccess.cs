using System.Security.Cryptography;

namespace ExcalidrawZ.Storage.Documents;

public sealed record DocumentFileContent(byte[] Content, string Version);

public sealed class DocumentFileConflictException(string path) : IOException(
    $"The drawing was changed outside ExcalidrawZ: {System.IO.Path.GetFileName(path)}")
{
    public string Path { get; } = path;
}

/// <summary>
/// Reads document bytes together with a content version used to keep autosave
/// from silently overwriting a newer external edit.
/// </summary>
public static class DocumentFileAccess
{
    public static async Task<DocumentFileContent> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        byte[] content = await File.ReadAllBytesAsync(path, cancellationToken);
        return new DocumentFileContent(content, ComputeVersion(content));
    }

    public static async Task EnsureUnchangedAsync(
        string path,
        string expectedVersion,
        CancellationToken cancellationToken = default)
    {
        DocumentFileContent current = await ReadAsync(path, cancellationToken);
        if (!string.Equals(current.Version, expectedVersion, StringComparison.Ordinal))
        {
            throw new DocumentFileConflictException(path);
        }
    }

    public static string ComputeVersion(ReadOnlySpan<byte> content)
    {
        return Convert.ToHexString(SHA256.HashData(content));
    }
}
