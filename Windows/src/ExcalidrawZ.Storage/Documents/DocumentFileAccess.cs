using System.Security.Cryptography;

namespace ExcalidrawZ.Storage.Documents;

public sealed record DocumentFileContent(byte[] Content, string Version, string? ProtectionId = null);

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
        cancellationToken.ThrowIfCancellationRequested();
        // The handle retains this complete version if another editor atomically replaces its path.
        // Continue denying in-place writes while the snapshot is being read.
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long length = input.Length;
        if (length > Array.MaxLength) throw new IOException("The drawing is too large to read.");
        byte[] content = new byte[(int)length];
        await input.ReadExactlyAsync(content, cancellationToken).ConfigureAwait(false);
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
