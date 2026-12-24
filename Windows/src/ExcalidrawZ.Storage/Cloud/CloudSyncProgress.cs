namespace ExcalidrawZ.Storage.Cloud;

public enum CloudSyncPhase { Queued, Checking, Downloading, Uploading, Processing, Synced, Conflict, Failed, Offline }
public enum CloudSyncDirection { Upload, Download }

public sealed record CloudSyncProgress(CloudSyncPhase Phase, string? RelativePath = null, string? Message = null, CloudSyncDirection? Direction = null)
{
    public bool IsActive => Phase is CloudSyncPhase.Checking or CloudSyncPhase.Downloading or CloudSyncPhase.Uploading or CloudSyncPhase.Processing;
    public bool NeedsAttention => Phase is CloudSyncPhase.Conflict or CloudSyncPhase.Failed or CloudSyncPhase.Offline;
}

/// <summary>Tracks actual transfers and pending local edits independently of UI dispatch timing.</summary>
public sealed class CloudSyncStateTracker
{
    private readonly object gate = new();
    private readonly Dictionary<string, CloudSyncProgress> items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> localVersions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> checkedVersions = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, CloudSyncProgress>? folderStatuses;
    private CloudSyncProgress summary = new(CloudSyncPhase.Queued, Direction: CloudSyncDirection.Download);
    private CloudSyncProgress? warning;
    private bool hasSynced;

    public CloudSyncProgress Summary { get { lock (gate) return summary; } }
    public CloudSyncProgress? Warning { get { lock (gate) return warning; } }
    public bool HasSynced { get { lock (gate) return hasSynced; } }

    public bool Report(CloudSyncProgress update)
    {
        lock (gate)
        {
            bool changed = false;
            if (update.Phase == CloudSyncPhase.Failed) warning = update;
            if (update.RelativePath is { } relative)
            {
                string path = Normalize(relative);
                if (update.Phase == CloudSyncPhase.Checking)
                {
                    checkedVersions[path] = localVersions.GetValueOrDefault(path);
                    return items.TryAdd(path, update);
                }
                var next = update.Phase == CloudSyncPhase.Synced && localVersions.GetValueOrDefault(path) > checkedVersions.GetValueOrDefault(path)
                    ? new(CloudSyncPhase.Queued, path, Direction: CloudSyncDirection.Upload) : update;
                changed = SetItem(path, next);
            }
            if (update.Phase == CloudSyncPhase.Checking && hasSynced) return changed;
            if (update.RelativePath is null || update.IsActive || update.NeedsAttention)
            { changed |= summary != update; summary = update; }
            return changed;
        }
    }

    public void QueueUpload(string relativePath, bool isFolder = false)
    {
        lock (gate)
        {
            string path = Normalize(relativePath);
            if (!isFolder) localVersions[path] = localVersions.GetValueOrDefault(path) + 1;
            if (!isFolder && (!items.TryGetValue(path, out var previous) || !previous.IsActive))
                SetItem(path, new(CloudSyncPhase.Queued, path, Direction: CloudSyncDirection.Upload));
            if (!summary.IsActive && !summary.NeedsAttention)
                summary = new(CloudSyncPhase.Queued, path, Direction: CloudSyncDirection.Upload);
        }
    }

    public void FinishDrawingCheck(string relativePath, CloudSyncPhase phase, string? message = null)
    {
        lock (gate)
        {
            string path = Normalize(relativePath);
            if (!items.TryGetValue(path, out var current) || current.Phase != CloudSyncPhase.Downloading) return;
            var next = phase == CloudSyncPhase.Synced && localVersions.GetValueOrDefault(path) > checkedVersions.GetValueOrDefault(path)
                ? new CloudSyncProgress(CloudSyncPhase.Queued, path, Direction: CloudSyncDirection.Upload) : new(phase, path, message);
            SetItem(path, next);
            if (summary == current) summary = warning ?? next;
        }
    }

    public void Complete(CloudSyncResult result)
    {
        lock (gate)
        {
            hasSynced = true;
            warning = result.HasBlockedMoves
                ? warning is { Phase: CloudSyncPhase.Failed } ? warning : new(CloudSyncPhase.Failed, Message: "A cloud move is pending because its source or destination changed.")
                : null;
            summary = result.Conflicts.Count > 0
                ? new(CloudSyncPhase.Conflict, Message: "Choose a local or cloud version to resolve conflicting drawings.")
                : warning ?? items.Values.FirstOrDefault(item => item.Phase == CloudSyncPhase.Queued)
                    ?? new(CloudSyncPhase.Synced);
        }
    }

    public void Fail(string message, bool offline)
    {
        lock (gate)
        {
            if (summary.RelativePath is { } path && summary.IsActive)
                SetItem(Normalize(path), new(offline ? CloudSyncPhase.Offline : CloudSyncPhase.Failed, path, message));
            summary = new(offline ? CloudSyncPhase.Offline : CloudSyncPhase.Failed, Message: message);
            if (!offline || warning is null) warning = summary;
        }
    }

    public CloudSyncProgress GetStatus(string relativePath, bool isFolder = false, bool hasUnsavedChanges = false)
    {
        string path = Normalize(relativePath);
        lock (gate)
        {
            if (summary.Phase is CloudSyncPhase.Failed or CloudSyncPhase.Offline) return summary;
            if (!isFolder)
            {
                items.TryGetValue(path, out var item);
                if (item?.IsActive == true || item?.Phase == CloudSyncPhase.Conflict) return item;
                if (hasUnsavedChanges) return new(CloudSyncPhase.Queued, path, Direction: CloudSyncDirection.Upload);
                return item ?? new(CloudSyncPhase.Queued, path, Direction: hasSynced ? CloudSyncDirection.Upload : CloudSyncDirection.Download);
            }
            if (path.Length == 0) return summary;
            bool Contains(string? candidate) => candidate is not null &&
                (candidate.Equals(path, StringComparison.OrdinalIgnoreCase) || candidate.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
            if (Contains(summary.RelativePath) && (summary.IsActive || summary.Phase == CloudSyncPhase.Queued)) return summary;
            folderStatuses ??= BuildFolderStatuses();
            return folderStatuses.GetValueOrDefault(path) ?? new(hasSynced ? CloudSyncPhase.Synced : CloudSyncPhase.Checking);
        }
    }

    private bool SetItem(string path, CloudSyncProgress next)
    {
        items.TryGetValue(path, out var previous);
        if (previous == next) return false;
        if (previous?.Phase == CloudSyncPhase.Queued || previous?.NeedsAttention == true || next.Phase == CloudSyncPhase.Queued || next.NeedsAttention)
            folderStatuses = null;
        items[path] = next; return true;
    }

    private Dictionary<string, CloudSyncProgress> BuildFolderStatuses()
    {
        Dictionary<string, CloudSyncProgress> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.Values.Where(item => item.RelativePath is not null && (item.Phase == CloudSyncPhase.Queued || item.NeedsAttention)))
        {
            string parent = Normalize(item.RelativePath!);
            while (parent.LastIndexOf('/') is var separator && separator >= 0)
            {
                parent = parent[..separator];
                if (!result.TryGetValue(parent, out var previous) || item.NeedsAttention && !previous.NeedsAttention) result[parent] = item;
            }
        }
        return result;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim('/');
}
