using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource authorizationLifetime = new();
    private CancellationTokenSource? authorizationCancellation;
    private ContentDialog? authorizationDialog;
    private OAuthConnectionView? authorizationView;

    private Task<CloudTokens> AuthorizeAccountAsync(HttpClient client, OAuthPublicClient configuration, string provider, CancellationToken token = default) =>
        AuthorizeInBrowserAsync(provider, (open, cancellation) =>
        {
            NativeAuthorizationActivation.EnsureRegistered(configuration.RedirectUri);
            return OAuthPkce.AuthorizeAsync(client, configuration, open, ((App)Application.Current).NativeOAuthCallbacks, cancellation);
        }, token);

    private async Task<T> AuthorizeInBrowserAsync<T>(string provider, Func<Func<Uri, Task>, CancellationToken, Task<T>> authorize, CancellationToken token = default)
    {
        if (authorizationCancellation is not null) throw new InvalidOperationException("Finish or cancel the current sign-in attempt first.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, authorizationLifetime.Token);
        OAuthConnectionView content = new(provider);
        content.Width = Math.Max(220, Math.Min(360, RootGrid.XamlRoot.Size.Width - 112));
        content.MaxHeight = Math.Max(220, RootGrid.XamlRoot.Size.Height - 160);
        ContentDialog dialog = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content };
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource retry = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool completing = false;
        content.CancelRequested += () => { cancellation.Cancel(); dialog.Hide(); };
        content.RetryRequested += () => retry.TrySetResult();
        dialog.Opened += (_, _) => opened.TrySetResult();
        dialog.Closing += (_, _) => { if (!completing) cancellation.Cancel(); };
        authorizationCancellation = cancellation; authorizationDialog = dialog; authorizationView = content;
        Task<ContentDialogResult>? display = null;
        try
        {
            display = dialog.ShowAsync().AsTask();
            if (await Task.WhenAny(opened.Task, display).WaitAsync(cancellation.Token) == display)
            { await display; throw new OperationCanceledException(cancellation.Token); }
            await opened.Task.WaitAsync(cancellation.Token);
            while (true)
            {
                cancellation.Token.ThrowIfCancellationRequested(); content.Waiting();
                try
                {
                    var result = await authorize(async uri =>
                    {
                        if (!await Windows.System.Launcher.LaunchUriAsync(uri)) throw new IOException("Windows could not open the sign-in page. Check your default browser and try again.");
                    }, cancellation.Token);
                    ViewModel.StatusText = provider + " authorized"; return result;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    if (isDisposed) throw new OperationCanceledException("The app is closed.", exception, cancellation.Token);
                    content.ShowError(exception); retry = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await retry.Task.WaitAsync(cancellation.Token);
                }
            }
        }
        catch (OperationCanceledException)
        { if (!isDisposed) ViewModel.StatusText = "Connection cancelled"; throw; }
        finally
        {
            try
            {
                completing = true; dialog.Hide();
                if (display is not null) await display;
            }
            finally { authorizationView = null; authorizationDialog = null; authorizationCancellation = null; }
        }
    }

    internal void HandleAuthorizationCallback(NativeOAuthCallbackNotification notification)
    {
        if (isDisposed) return;
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized) presenter.Restore();
        Activate();
        if (notification.Status == NativeOAuthCallbackStatus.Accepted)
        { authorizationView?.Completing(); ViewModel.StatusText = "Finishing account connection…"; }
        else if (notification.Status is NativeOAuthCallbackStatus.Expired or NativeOAuthCallbackStatus.Invalid)
        { authorizationView?.ShowExpiredLink(); ViewModel.StatusText = "This sign-in link is no longer active. Use the current authorization page or connect again."; }
    }

    internal void NotifyAuthorizationStartup(string message)
    {
        void Notify()
        {
            if (isDisposed) return;
            ViewModel.StatusText = message;
            _ = ShowErrorDialogAsync("Account connection", message);
        }
        if (RootGrid.XamlRoot is not null) DispatcherQueue.TryEnqueue(Notify);
        else
        {
            void Loaded(object sender, RoutedEventArgs args)
            { RootGrid.Loaded -= Loaded; DispatcherQueue.TryEnqueue(Notify); }
            RootGrid.Loaded += Loaded;
        }
    }

    private void DisposeAuthorization()
    { authorizationLifetime.Cancel(); authorizationCancellation?.Cancel(); authorizationDialog?.Hide(); authorizationLifetime.Dispose(); }
}
