using System.Runtime.InteropServices;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace ExcalidrawZ.App;

internal static class NativeAuthorizationActivation
{
    public static Uri? GetCallback(AppActivationArguments? activation = null)
    {
        bool initialLaunch = activation is null;
        try { activation ??= AppInstance.GetCurrent().GetActivatedEventArgs(); }
        catch (COMException) { }
        if (activation?.Kind == ExtendedActivationKind.Protocol && activation.Data is IProtocolActivatedEventArgs protocol)
            return OAuthCallbackUri.IsNative(protocol.Uri) ? protocol.Uri : null;
        if (!initialLaunch) return null;
        // Keep direct launches useful for installers and manual protocol diagnostics.
        foreach (string argument in Environment.GetCommandLineArgs().Skip(1))
            if (Uri.TryCreate(argument, UriKind.Absolute, out var uri) && OAuthCallbackUri.IsNative(uri)) return uri;
        return null;
    }

    public static void EnsureRegistered(Uri callback)
    {
        OAuthCallbackUri.ValidateRedirect(callback);
        if (!OAuthCallbackUri.IsNative(callback)) return;
        string executable = Environment.ProcessPath ?? throw new IOException("The application executable could not be found.");
        if (!executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable)) throw new IOException("Run ExcalidrawZ from its desktop executable to register sign-in callbacks.");
        // Registration is per-user and does not require elevation. MSIX builds
        // must declare these same schemes in the package manifest instead.
        if (HasPackageIdentity()) return;
        ActivationRegistrationManager.RegisterForProtocolActivation(callback.Scheme, executable + ",0", "ExcalidrawZ", executable);
    }

    public static string? RegisterConfiguredCallbacks()
    {
        try
        {
            foreach (var client in PrivateServiceConfiguration.NativeOAuthClients()) EnsureRegistered(client.RedirectUri);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or COMException or System.Text.Json.JsonException)
        { return "Sign-in callbacks could not be registered. " + exception.Message; }
    }

    private static bool HasPackageIdentity()
    {
        try { return Windows.ApplicationModel.Package.Current is not null; }
        catch (InvalidOperationException) { return false; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    public static void GrantForeground(int processId) => _ = AllowSetForegroundWindow((uint)processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
