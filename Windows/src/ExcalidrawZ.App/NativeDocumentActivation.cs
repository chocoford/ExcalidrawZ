using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.App;

internal static class NativeDocumentActivation
{
    internal static IReadOnlyList<string> GetPaths(AppActivationArguments? activation = null, bool initialLaunch = false)
    {
        List<string> candidates = [];
        if (activation?.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs files)
            candidates.AddRange(files.Files.OfType<StorageFile>().Select(file => file.Path));
        if (activation?.Kind == ExtendedActivationKind.Launch && activation.Data is ILaunchActivatedEventArgs launch)
            candidates.AddRange(SplitCommandLine(launch.Arguments));
        if (activation?.Kind == ExtendedActivationKind.Protocol && activation.Data is IProtocolActivatedEventArgs protocol)
            candidates.Add(protocol.Uri.AbsoluteUri);
        if (initialLaunch) candidates.AddRange(Environment.GetCommandLineArgs().Skip(1));
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> invitations = new(StringComparer.Ordinal);
        return candidates.Select(ExternalOpenTarget.Parse).OfType<ExternalOpenTarget>()
            .Where(target => target.Kind == ExternalOpenKind.Collaboration
                ? invitations.Add(target.Value)
                : File.Exists(target.Value) && paths.Add(target.Value))
            .Select(target => target.Value).ToArray();
    }

    private static string[] SplitCommandLine(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return [];
        // Supply argv[0] so a quoted first document follows ordinary Windows argument rules.
        nint argv = CommandLineToArgvW("ExcalidrawZ.exe " + arguments, out int count);
        if (argv == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            string[] result = new string[Math.Max(0, count - 1)];
            for (int i = 1; i < count; i++) result[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { _ = LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
