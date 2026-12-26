using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>
/// Writes a complete document to a sibling temporary file, flushes it to disk,
/// and only then replaces the destination.
/// </summary>
public sealed class AtomicFileDocumentStore : IAtomicDocumentStore
{
    public Task WriteAsync(
        string destinationPath,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default) =>
        StageAndWriteAsync(destinationPath, content, expectedVersion: null, createOnly: false, cancellationToken);

    public static Task WriteGeneratedAsync(string destinationPath, Func<Stream, CancellationToken, Task> generate,
        CancellationToken cancellationToken = default) => StageAndWriteAsync(destinationPath,
            (stream, token) => new ValueTask(generate(stream, token)), expectedVersion: null, createOnly: false, cancellationToken);

    internal static Task ReplaceExistingAsync(string destinationPath, ReadOnlyMemory<byte> content,
        string expectedVersion, CancellationToken cancellationToken) =>
        StageAndWriteAsync(destinationPath, content, expectedVersion, createOnly: false, cancellationToken);

    internal static Task CreateNewAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
        StageAndWriteAsync(destinationPath, content, expectedVersion: null, createOnly: true, cancellationToken);

    internal static async Task<string> CreateAtAvailablePathAsync(Func<int, string> candidatePath,
        Func<string, Task> create, CancellationToken token)
    {
        for (int suffix = 0; ; suffix++)
        {
            token.ThrowIfCancellationRequested();
            string path = candidatePath(suffix);
            if (File.Exists(path) || Directory.Exists(path)) continue;
            try
            {
                await create(path);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
    }

    internal static async Task<(long Length, string Sha256)> CopySnapshotAsync(string sourcePath, string destinationPath,
        CancellationToken token)
    {
        await using FileStream source = new(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        await StageAndWriteAsync(destinationPath, async (destination, cancellation) =>
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false)) != 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    length += read;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }, expectedVersion: null, createOnly: true, token).ConfigureAwait(false);
        return (length, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static Task StageAndWriteAsync(string destinationPath, ReadOnlyMemory<byte> content,
        string? expectedVersion, bool createOnly, CancellationToken cancellationToken) =>
        StageAndWriteAsync(destinationPath, (stream, token) => stream.WriteAsync(content, token), expectedVersion, createOnly, cancellationToken);

    private static async Task StageAndWriteAsync(string destinationPath, Func<FileStream, CancellationToken, ValueTask> write,
        string? expectedVersion, bool createOnly, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string fullDestinationPath = Path.GetFullPath(destinationPath);
        string? directoryPath = Path.GetDirectoryName(fullDestinationPath);
        if (string.IsNullOrEmpty(directoryPath))
        {
            throw new ArgumentException("The destination must have a parent directory.", nameof(destinationPath));
        }

        if (expectedVersion is null) Directory.CreateDirectory(directoryPath);

        string temporaryPath = Path.Combine(
            directoryPath,
            $".{Path.GetFileName(fullDestinationPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (FileStream stream = new(temporaryPath, new FileStreamOptions
            {
                Access = FileAccess.Write,
                BufferSize = 64 * 1024,
                Mode = FileMode.CreateNew,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
                Share = FileShare.None,
            }))
            {
                await write(stream, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (createOnly)
            {
                File.Move(temporaryPath, fullDestinationPath);
            }
            else if (expectedVersion is null)
            {
                ReplaceDestination(temporaryPath, fullDestinationPath);
            }
            else
            {
                await Task.Run(() => ReplaceUnchanged(temporaryPath, fullDestinationPath, expectedVersion, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public Task WriteTextAsync(
        string destinationPath,
        string content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return WriteAsync(destinationPath, Encoding.UTF8.GetBytes(content), cancellationToken);
    }

    private static void ReplaceUnchanged(string temporaryPath, string destinationPath, string expectedVersion, CancellationToken token)
    {
        // Serialize the revision check and replacement across editor processes for this path.
        // A mutex is thread-affine, so the entire critical section runs synchronously on one worker.
        string pathKey = OperatingSystem.IsWindows() ? destinationPath.ToUpperInvariant() : destinationPath;
        string mutexName = "ExcalidrawZ.DrawingCommit." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pathKey)));
        using Mutex mutex = new(initiallyOwned: false, mutexName);
        try
        {
            do { token.ThrowIfCancellationRequested(); }
            while (!mutex.WaitOne(TimeSpan.FromMilliseconds(100)));
        }
        catch (AbandonedMutexException) { /* The kernel has granted ownership. Recheck the drawing on disk. */ }

        try
        {
            token.ThrowIfCancellationRequested();
            string version;
            using (var current = File.OpenRead(destinationPath))
                version = Convert.ToHexString(SHA256.HashData(current));
            if (!string.Equals(version, expectedVersion, StringComparison.Ordinal))
                throw new DocumentFileConflictException(destinationPath);
            token.ThrowIfCancellationRequested();
            // Replace fails if the drawing disappears before commit.
            File.Replace(temporaryPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void ReplaceDestination(string temporaryPath, string destinationPath)
    {
        if (File.Exists(destinationPath))
        {
            File.Replace(
                temporaryPath,
                destinationPath,
                destinationBackupFileName: null,
                ignoreMetadataErrors: true);
            return;
        }

        try
        {
            File.Move(temporaryPath, destinationPath);
        }
        catch (IOException) when (File.Exists(destinationPath))
        {
            // Another writer won the create race. Replace that complete file rather
            // than exposing a partially-written destination.
            File.Replace(
                temporaryPath,
                destinationPath,
                destinationBackupFileName: null,
                ignoreMetadataErrors: true);
        }
    }
}
