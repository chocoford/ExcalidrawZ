namespace ExcalidrawZ.Storage.Documents;

/// <summary>Coalesces filesystem events without scanning or hydrating the linked tree.</summary>
public sealed class LinkedFolderChangeMonitor : IDisposable
{
    private readonly object sync = new();
    private readonly FileSystemWatcher watcher;
    private readonly Timer timer;
    private readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<IReadOnlyList<string>> notify;
    private bool disposed;
    public string Root { get; }

    public LinkedFolderChangeMonitor(string root, Action<IReadOnlyList<string>> notify)
    {
        Root = Path.GetFullPath(root); this.notify = notify;
        timer = new(_ => Publish(), null, Timeout.Infinite, Timeout.Infinite);
        watcher = new(Root) { IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
        watcher.Created += Changed; watcher.Deleted += Changed; watcher.Changed += Changed;
        watcher.Renamed += Renamed; watcher.Error += (_, _) => Queue(Root);
        try { watcher.EnableRaisingEvents = true; }
        catch { watcher.Dispose(); timer.Dispose(); throw; }
    }

    private void Changed(object sender, FileSystemEventArgs args) => Queue(args.FullPath);
    private void Renamed(object sender, RenamedEventArgs args) { Queue(args.OldFullPath); Queue(args.FullPath); }
    private void Queue(string path)
    {
        lock (sync)
        {
            if (disposed) return;
            bool startBatch = changed.Count == 0;
            if (changed.Count >= 1024) { changed.Clear(); changed.Add(Root); }
            else changed.Add(path);
            if (startBatch) timer.Change(200, Timeout.Infinite);
        }
    }
    private void Publish()
    {
        string[] paths;
        lock (sync) { if (disposed || changed.Count == 0) return; paths = changed.ToArray(); changed.Clear(); }
        notify(paths);
    }
    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; changed.Clear(); }
        watcher.Dispose(); timer.Dispose();
    }
}
