namespace ExcalidrawZ.App;

public partial class App
{
    private bool TryStartAnnotationDiagnostic()
    {
#if DEBUG
        string[] arguments = Environment.GetCommandLineArgs();
        Func<Task>? check = arguments.Contains("--verify-annotation-freeze", StringComparer.Ordinal)
            ? Diagnostics.ScreenAnnotationFreezeCheck.RunAsync
            : arguments.Contains("--verify-annotation-toolbar-layout", StringComparer.Ordinal)
                ? Diagnostics.ScreenAnnotationLayoutCheck.RunAsync : null;
        if (check is null) return false;
        _ = RunAnnotationDiagnosticAsync(check);
        return true;
#else
        return false;
#endif
    }

#if DEBUG
    private async Task RunAnnotationDiagnosticAsync(Func<Task> check)
    {
        try { await check(); }
        finally { Exit(); }
    }
#endif
}
