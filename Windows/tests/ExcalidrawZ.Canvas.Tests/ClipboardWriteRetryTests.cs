using System.Runtime.InteropServices;
using ExcalidrawZ.Canvas.Clipboard;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class ClipboardWriteRetryTests
{
    private static Exception Busy() => Marshal.GetExceptionForHR(ClipboardWriteRetry.CannotOpenClipboard)!;

    [TestMethod]
    public async Task BusyPublicationRetriesBeforeReportingSuccess()
    {
        List<double> delays = []; int attempts = 0;
        ClipboardWriteRetry retry = new((delay, _) => { delays.Add(delay.TotalMilliseconds); return Task.CompletedTask; });
        await retry.PublishAsync(() => { if (++attempts < 3) throw Busy(); }, CancellationToken.None);
        Assert.AreEqual(3, attempts);
        Assert.AreEqual(2, delays.Count); Assert.AreEqual(40d, delays[0]); Assert.AreEqual(80d, delays[1]);
    }

    [TestMethod]
    public async Task FailedPublicationIsNeverReportedAsACopy()
    {
        int attempts = 0;
        ClipboardWriteRetry retry = new((_, _) => Task.CompletedTask);
        var error = await Assert.ThrowsAsync<COMException>(() => retry.PublishAsync(() => { attempts++; throw Busy(); }, CancellationToken.None));
        Assert.AreEqual(ClipboardWriteRetry.CannotOpenClipboard, error.HResult);
        Assert.AreEqual(6, attempts);
    }

    [TestMethod]
    public async Task BusyPersistenceDoesNotTurnAnAcceptedCopyIntoAFailedSave()
    {
        int copies = 0, flushes = 0;
        ClipboardWriteRetry retry = new((_, _) => Task.CompletedTask);
        await retry.PublishAsync(() => copies++, CancellationToken.None);
        bool persisted = await retry.TryPersistAsync(() => { flushes++; throw Busy(); }, () => true, CancellationToken.None);
        Assert.AreEqual(1, copies);
        Assert.AreEqual(6, flushes);
        Assert.IsFalse(persisted);
    }

    [TestMethod]
    public async Task PersistenceRetriesUntilClipboardBecomesAvailable()
    {
        int attempts = 0;
        ClipboardWriteRetry retry = new((_, _) => Task.CompletedTask);
        Assert.IsTrue(await retry.TryPersistAsync(() => { if (++attempts < 4) throw Busy(); }, () => true, CancellationToken.None));
        Assert.AreEqual(4, attempts);
    }

    [TestMethod]
    public async Task ReplacedContentStopsThePendingPersistence()
    {
        int attempts = 0; bool current = true;
        ClipboardWriteRetry retry = new((_, _) => { current = false; return Task.CompletedTask; });
        Assert.IsFalse(await retry.TryPersistAsync(() => { attempts++; throw Busy(); }, () => current, CancellationToken.None));
        Assert.AreEqual(1, attempts);
    }

    [TestMethod]
    public async Task OtherErrorsAreNotRetriedOrTreatedAsClipboardContention()
    {
        int attempts = 0;
        ClipboardWriteRetry retry = new((_, _) => throw new InvalidOperationException("Unexpected retry"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => retry.PublishAsync(() => { attempts++; throw new UnauthorizedAccessException(); }, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => retry.TryPersistAsync(() => { attempts++; throw new UnauthorizedAccessException(); }, () => true, CancellationToken.None));
        Assert.AreEqual(2, attempts);
    }

    [TestMethod]
    public async Task CancellationStopsAnUnsuccessfulPublication()
    {
        using CancellationTokenSource cancellation = new(); int attempts = 0;
        ClipboardWriteRetry retry = new((_, _) => { cancellation.Cancel(); return Task.CompletedTask; });
        await Assert.ThrowsAsync<OperationCanceledException>(() => retry.PublishAsync(() => { attempts++; throw Busy(); }, cancellation.Token));
        Assert.AreEqual(1, attempts);
    }
}
