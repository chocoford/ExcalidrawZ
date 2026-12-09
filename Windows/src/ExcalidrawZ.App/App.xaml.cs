using Microsoft.UI.Xaml;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.Windows.AppLifecycle;
using Microsoft.UI.Dispatching;

namespace ExcalidrawZ.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WinUI owns application lifetime; MainWindow disposes on Closed and the app's Closed handler disposes the callback broker.")]
public partial class App : Application
{
    private MainWindow? mainWindow;
    private DispatcherQueue? appDispatcher;
    private NativeOAuthCallbackBroker? nativeOAuthCallbacks;
    internal NativeOAuthCallbackBroker NativeOAuthCallbacks
    {
        get
        {
            if (nativeOAuthCallbacks is null)
            {
                nativeOAuthCallbacks = new NativeOAuthCallbackBroker();
                nativeOAuthCallbacks.CallbackReceived += (_, notification) => mainWindow?.DispatcherQueue.TryEnqueue(() => mainWindow.HandleAuthorizationCallback(notification));
            }
            return nativeOAuthCallbacks;
        }
    }

    public App()
    {
#if DEBUG
        string? language = Diagnostics.LocalizationCheck.Language;
        if (language is null && Environment.GetCommandLineArgs().Contains("--verify-native-parity", StringComparer.Ordinal))
            language = "en-US";
        if (language is not null)
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
#endif
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (await TryStartViewerAsync()) return;
        if (TryStartDocumentRegistrationCommand()) return;
#if DEBUG
        if (Diagnostics.LocalizationCheck.Language is not null)
        {
            await Diagnostics.LocalizationCheck.RunAsync();
            Exit();
            return;
        }
        if (TryStartExternalFileDiagnostic()) return;
        if (TryStartTitleBarDiagnostic()) return;
        if (TryStartAnnotationDiagnostic()) return;
#endif
        Uri? callback = NativeAuthorizationActivation.GetCallback();
        if (callback is not null && await NativeOAuthCallbackBroker.ForwardAsync(callback, NativeAuthorizationActivation.GrantForeground))
        {
            // The original process owns the verifier and pending UI. This launch
            // only delivers the response; it must not create another editor.
            Exit(); return;
        }
        appDispatcher = DispatcherQueue.GetForCurrentThread();
        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        AppInstance.GetCurrent().Activated += App_Activated;
        mainWindow = new MainWindow();
        mainWindow.Closed += async (_, _) =>
        {
            AppInstance.GetCurrent().Activated -= App_Activated;
            if (nativeOAuthCallbacks is not null) await nativeOAuthCallbacks.DisposeAsync();
        };
        mainWindow.OpenExternalFiles(NativeDocumentActivation.GetPaths(activation, initialLaunch: true));
        mainWindow.Activate();
        string? fileRegistrationError = NativeDocumentRegistration.TryRegister();
        if (fileRegistrationError is not null) mainWindow.ViewModel.StatusText = fileRegistrationError;
        string? registrationError = NativeAuthorizationActivation.RegisterConfiguredCallbacks();
        if (callback is not null) mainWindow.NotifyAuthorizationStartup(AppText.Get("ThisSignInAttemptHas_a1898c6"));
        else if (registrationError is not null) mainWindow.NotifyAuthorizationStartup(registrationError);
    }

    private async void App_Activated(object? sender, AppActivationArguments activation)
    {
        Uri? callback = NativeAuthorizationActivation.GetCallback(activation);
        if (callback is null)
        {
            IReadOnlyList<string> paths = NativeDocumentActivation.GetPaths(activation);
            appDispatcher?.TryEnqueue(() =>
            {
                mainWindow?.OpenExternalFiles(paths);
                mainWindow?.Activate();
            });
            return;
        }
        if (nativeOAuthCallbacks?.TryReceive(callback) == true) return;
        if (!await NativeOAuthCallbackBroker.ForwardAsync(callback, NativeAuthorizationActivation.GrantForeground))
            mainWindow?.DispatcherQueue.TryEnqueue(() => mainWindow.NotifyAuthorizationStartup(AppText.Get("ThisSignInLinkIs_88a375d")));
    }
}
