namespace ExcalidrawZ.Storage.Cloud;

/// <summary>Keep capacity available for an editor or a visible folder during bulk synchronization.</summary>
public sealed class CloudDownloadSlots
{
    public const int MaximumConcurrentDownloads = 6;
    private const int MaximumBackgroundDownloads = 2;
    private readonly object sync = new();
    private readonly List<Request> pending = [];
    private int running, runningBackground;

    internal enum Priority { Background, Visible, Requested }

    private sealed class Request(Func<Priority> priority, CancellationToken token)
    {
        public readonly Func<Priority> GetPriority = priority;
        public readonly CancellationToken Token = token;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Priority? GrantedPriority;
    }

    internal async Task<byte[]> DownloadAsync(ICloudStorageProvider provider, CloudItem item, Func<Priority> priority,
        CancellationToken token)
    {
        Request request = new(priority, token);
        lock (sync) { pending.Add(request); GrantAvailableSlots(); }
        try
        {
            await request.Ready.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await provider.DownloadAsync(item, token).ConfigureAwait(false);
        }
        finally
        {
            lock (sync)
            {
                if (request.GrantedPriority is { } granted)
                {
                    running--;
                    if (granted == Priority.Background) runningBackground--;
                }
                else pending.Remove(request);
                GrantAvailableSlots();
            }
        }
    }

    internal void RefreshPriorities()
    {
        lock (sync) GrantAvailableSlots();
    }

    private void GrantAvailableSlots()
    {
        while (running < MaximumConcurrentDownloads)
        {
            Request? next = null;
            Priority best = Priority.Background;
            foreach (var request in pending)
            {
                if (request.Token.IsCancellationRequested) continue;
                Priority priority = request.GetPriority();
                if ((priority == Priority.Background && runningBackground >= MaximumBackgroundDownloads) ||
                    (next is not null && priority <= best)) continue;
                next = request;
                best = priority;
                if (best == Priority.Requested) break;
            }
            if (next is null) return;
            pending.Remove(next);
            running++;
            if (best == Priority.Background) runningBackground++;
            next.GrantedPriority = best;
            next.Ready.SetResult();
        }
    }
}
