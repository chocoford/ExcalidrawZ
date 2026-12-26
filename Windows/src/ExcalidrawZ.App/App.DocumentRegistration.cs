using System.Text.Json;
using Microsoft.Win32;

namespace ExcalidrawZ.App;

public partial class App
{
    private bool TryStartDocumentRegistrationCommand()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        if (arguments.Length < 2 || arguments[1] is not ("--register-file-types" or "--unregister-file-types" or "--verify-file-types")) return false;
        object report;
        try
        {
            if (arguments[1] == "--verify-file-types")
            {
#if DEBUG
                report = Diagnostics.DocumentRegistrationCheck.Run();
#else
                throw new InvalidOperationException("File type diagnostics require a Debug build.");
#endif
            }
            else
            {
                bool changed;
                if (arguments[1] == "--unregister-file-types")
                {
                    changed = NativeDocumentRegistration.Unregister(Registry.CurrentUser, Environment.ProcessPath!);
                    if (changed) NativeDocumentRegistration.NotifyShell();
                }
                else
                {
                    if (AppProfile.IsDevelopment)
                        throw new InvalidOperationException("Register file associations from the Release build. Use --verify-file-types to test registration in Debug.");
                    changed = NativeDocumentRegistration.RegisterCurrentBuild();
                }
                report = new { success = true, changed, progId = NativeDocumentRegistration.ProgId,
                    executable = Environment.ProcessPath, documentIcon = NativeDocumentRegistration.DocumentIcon(Environment.ProcessPath!) };
            }
        }
        catch (Exception exception) { Environment.ExitCode = 1; report = new { success = false, error = exception.ToString() }; }
        try { if (arguments.Length > 2) File.WriteAllText(Path.GetFullPath(arguments[2]), JsonSerializer.Serialize(report)); }
        finally { Exit(); }
        return true;
    }
}
