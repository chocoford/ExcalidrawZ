#if DEBUG
namespace ExcalidrawZ.App;

public partial class App
{
    private bool TryStartTitleBarDiagnostic()
    {
        if (!Environment.GetCommandLineArgs().Contains("--verify-titlebar-input", StringComparer.Ordinal)) return false;
        _ = RunTitleBarDiagnosticAsync();
        return true;
    }

    private async Task RunTitleBarDiagnosticAsync()
    {
        try { await Diagnostics.TitleBarInputCheck.RunAsync(); }
        finally { Exit(); }
    }
}
#endif
