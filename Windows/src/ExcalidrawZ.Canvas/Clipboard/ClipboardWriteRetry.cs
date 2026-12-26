namespace ExcalidrawZ.Canvas.Clipboard;

/// <summary>Retries temporary clipboard ownership conflicts without retrying unrelated failures.</summary>
public sealed class ClipboardWriteRetry(Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> wait = delay ?? Task.Delay;
    public const int CannotOpenClipboard = unchecked((int)0x800401D0);

    public async Task PublishAsync(Action publish, CancellationToken token)
    {
        await ExecuteAsync(publish, () => true, token);
    }

    public async Task<bool> TryPersistAsync(Action persist, Func<bool> isCurrent, CancellationToken token)
    {
        try { return await ExecuteAsync(persist, isCurrent, token); }
        catch (Exception exception) when (exception.HResult == CannotOpenClipboard) { return false; }
    }

    private async Task<bool> ExecuteAsync(Action action, Func<bool> isCurrent, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (!isCurrent()) return false;
            try { action(); return true; }
            catch (Exception exception) when (exception.HResult == CannotOpenClipboard && attempt < 5)
            {
                await wait(TimeSpan.FromMilliseconds(40 * (1 << attempt)), token);
            }
        }
    }
}
