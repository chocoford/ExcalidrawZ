using Microsoft.Win32;
using Velopack;

namespace ExcalidrawZ.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (Array.Exists(args, argument => argument.Equals(ShellPreview.ExplorerPreviewServer.Argument, StringComparison.OrdinalIgnoreCase)))
        {
            try { ShellPreview.ExplorerPreviewServer.Run(); }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine($"Explorer preview server: {error.Message}");
                Environment.ExitCode = 1;
            }
            return;
        }
        if (MachineDesktopUpdate.HandleStartup(args)) return;

        // Installer hooks must finish before any WinUI, storage or file activation work.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => UnregisterFileTypes())
            .Run();

        XamlGeneratedProgram.XamlGeneratedMain();
    }

    private static void UnregisterFileTypes()
    {
        try
        {
            if (Environment.ProcessPath is { } executable)
            {
                ShellPreview.PreviewProcessLifetime.Stop(executable);
                if (NativeDocumentRegistration.Unregister(Registry.CurrentUser, executable))
                    NativeDocumentRegistration.NotifyShell();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The installer must still be able to finish removing its own files.
            System.Diagnostics.Debug.WriteLine(error.Message);
        }
    }
}
