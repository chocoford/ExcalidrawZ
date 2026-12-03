#if DEBUG
namespace ExcalidrawZ.App;

public partial class App
{
    private bool TryStartExternalFileDiagnostic()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        if (arguments.Length < 4 || arguments[1] != "--verify-external-files") return false;
        _ = RunExternalFileDiagnosticAsync(arguments[2], arguments[3]); return true;
    }

    private async Task RunExternalFileDiagnosticAsync(string role, string directory)
    {
        try { await Diagnostics.ExternalFileOpenCheck.RunAsync(role, directory); }
        finally { Exit(); }
    }
}
#endif
