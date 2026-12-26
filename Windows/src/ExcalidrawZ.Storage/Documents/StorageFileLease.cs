namespace ExcalidrawZ.Storage.Documents;

/// <summary>Serializes a storage transaction across windows and processes, including across awaits.</summary>
internal static class StorageFileLease
{
    public static async Task<IDisposable> AcquireAsync(string path, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 ||
                !OperatingSystem.IsWindows() && (error.HResult & 0xffff) == 11)
            { await Task.Delay(100, token).ConfigureAwait(false); }
        }
    }
}
