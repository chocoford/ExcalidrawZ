#if DEBUG
namespace ExcalidrawZ.App;

public partial class App
{
    private bool TryStartAnnotationDiagnostic()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        Func<Task>? check = arguments.Contains("--verify-annotation-freeze", StringComparer.Ordinal)
            ? Diagnostics.ScreenAnnotationFreezeCheck.RunAsync
            : arguments.Contains("--verify-annotation-toolbar-layout", StringComparer.Ordinal)
                ? Diagnostics.ScreenAnnotationLayoutCheck.RunAsync
                : arguments.Contains("--verify-native-parity", StringComparer.Ordinal) ? Diagnostics.NativeParityCheck.RunAsync
                : arguments.Contains("--verify-ai-proposal", StringComparer.Ordinal) ? Diagnostics.NativeParityCheck.CheckAiProposalIsolationAsync : null;
        if (check is null) return false;
        _ = RunAnnotationDiagnosticAsync(check);
        return true;
    }

    private async Task RunAnnotationDiagnosticAsync(Func<Task> check)
    {
        try { await check(); }
        finally { Exit(); }
    }
}
#endif
