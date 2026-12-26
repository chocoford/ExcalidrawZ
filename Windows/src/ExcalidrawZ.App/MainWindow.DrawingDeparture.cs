using Microsoft.UI.Xaml;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isSavingDrawingDeparture;

    private Task<bool> FlushBeforeLeavingDrawingAsync() => WithDrawingDepartureFeedbackAsync(
        () => FlushCurrentDocumentAsync(recoverMissing: true, allowDiscard: true));

    private async Task<bool> WithDrawingDepartureFeedbackAsync(Func<Task<bool>> flush)
    {
        if (isSavingDrawingDeparture) return false;
        if (currentPage != MainPage.Canvas || !documentSyncSession.IsDirty) return await flush();

        isSavingDrawingDeparture = true;
        var delay = DispatcherQueue.CreateTimer();
        delay.Interval = TimeSpan.FromMilliseconds(450);
        delay.IsRepeating = false;
        delay.Tick += (_, _) =>
        {
            if (isDisposed || !isSavingDrawingDeparture) return;
            DrawingDepartureText.Text = AppText.Get("SavingTheFile_6eaca5a");
            DrawingDepartureLayer.Visibility = Visibility.Visible;
            DrawingDepartureRing.IsActive = true;
        };
        delay.Start();
        try { return await flush(); }
        finally
        {
            delay.Stop();
            isSavingDrawingDeparture = false;
            if (!isDisposed)
            {
                DrawingDepartureRing.IsActive = false;
                DrawingDepartureLayer.Visibility = Visibility.Collapsed;
            }
        }
    }
}
