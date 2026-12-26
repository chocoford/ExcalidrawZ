using System.Security.Cryptography;
using System.Text;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>Stores bounded PNG covers for saved, unprotected document revisions.</summary>
public sealed class FileCoverDiskCache(string directory)
{
    private const int VersionLength = 64;
    private const int MaximumCoverBytes = 8 * 1024 * 1024;
    private const long MaximumCacheBytes = 256 * 1024 * 1024;
    private const int MaximumEntries = 4000;
    private static readonly SemaphoreSlim MutationGate = new(1, 1);
    private static readonly AtomicFileDocumentStore Writer = new();
    private DateTime lastPruned;

    public bool HasEntry(string key, string theme) => File.Exists(CoverPath(key, theme));

    public async Task<byte[]?> LoadAsync(string key, string theme, string version)
    {
        await MutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            string path = CoverPath(key, theme);
            FileInfo file = new(path);
            if (!file.Exists || file.Length <= VersionLength || file.Length > MaximumCoverBytes + VersionLength)
                return null;

            byte[] record = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            if (record.Length <= VersionLength ||
                !record.AsSpan(0, VersionLength).SequenceEqual(Encoding.ASCII.GetBytes(version))) return null;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return record[VersionLength..];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        finally { MutationGate.Release(); }
    }

    public async Task StoreAsync(string key, string source, string theme, string version, byte[] png,
        bool replacesViewport = false)
    {
        if (version.Length != VersionLength || png.Length == 0 || png.Length > MaximumCoverBytes) return;
        await MutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            DocumentFileContent current = await DocumentFileAccess.ReadAsync(source).ConfigureAwait(false);
            if (LockedContentEnvelope.IsLocked(current.Content) || current.Version != version) return;

            byte[] record = new byte[VersionLength + png.Length];
            Encoding.ASCII.GetBytes(version, record);
            png.CopyTo(record, VersionLength);
            await Writer.WriteAsync(CoverPath(key, theme), record).ConfigureAwait(false);
            if (replacesViewport) File.Delete(CoverPath(key, theme == "dark" ? "light" : "dark"));
            PruneIfNeeded();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally { MutationGate.Release(); }
    }

    public async Task RemoveAsync(string key)
    {
        await MutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            File.Delete(CoverPath(key, "light"));
            File.Delete(CoverPath(key, "dark"));
        }
        catch (DirectoryNotFoundException) { }
        finally { MutationGate.Release(); }
    }

    public static async Task FlushAsync()
    {
        await MutationGate.WaitAsync().ConfigureAwait(false);
        MutationGate.Release();
    }

    private string CoverPath(string key, string theme)
    {
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(directory, $"{digest}-{(theme == "dark" ? "dark" : "light")}.preview");
    }

    private void PruneIfNeeded()
    {
        DateTime now = DateTime.UtcNow;
        if (now - lastPruned < TimeSpan.FromMinutes(1)) return;
        lastPruned = now;

        FileInfo[] entries = new DirectoryInfo(directory).GetFiles("*.preview");
        long bytes = entries.Sum(file => file.Length);
        int count = entries.Length;
        if (bytes <= MaximumCacheBytes && count <= MaximumEntries) return;
        foreach (FileInfo file in entries.OrderBy(file => file.LastWriteTimeUtc))
        {
            long length = file.Length;
            file.Delete();
            bytes -= length;
            count--;
            if (bytes <= MaximumCacheBytes && count <= MaximumEntries) return;
        }
    }
}
