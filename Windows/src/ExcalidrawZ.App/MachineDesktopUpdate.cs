using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;

namespace ExcalidrawZ.App;

internal sealed class MachineDesktopUpdate(NamedPipeServerStream pipe, Process worker) : IDisposable
{
    private const string ApplyArgument = "--apply-machine-desktop-update";
    private const string ResumeArgument = "--resume-machine-desktop-update";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MSI:" + DesktopUpdateSource.PackageId;
    private const string ReadyReply = "ready";
    private const string InvalidPackageReply = "invalid-package";
    private const string PackageRequestPrefix = "package:";
    private const byte ApplyCommand = 1;
    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromMinutes(15);
    private sealed class ApplyException(Exception error) : IOException(error.Message, error);

    internal int WorkerId => worker.Id;

    internal void ApplyAfterExit()
    {
        if (worker.HasExited) throw new IOException("Windows closed the update preparation process.");
        pipe.WriteByte(ApplyCommand);
    }

    public void Dispose()
    {
        pipe.Dispose();
        worker.Dispose();
    }

    internal static bool NeedsElevatedStaging(IVelopackLocator installation) =>
        installation.RootAppDir is { } root && installation.PackagesDir is { } packages &&
        File.Exists(Path.Combine(root, ".msi-installed")) &&
        !SamePath(packages, Path.Combine(root, "packages"));

    internal static async Task<MachineDesktopUpdate> PrepareAsync(VelopackAsset asset, Stream package, CancellationToken token)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The installed program could not be located.");
        Guid request = Guid.NewGuid();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory,
        };
        start.ArgumentList.Add(ApplyArgument);
        start.ArgumentList.Add(asset.Version.ToString());
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(request.ToString("N"));

        NamedPipeServerStream server = CreateRequestPipe(request);
        Process? process = null;
        try
        {
            token.ThrowIfCancellationRequested();
            process = Process.Start(start) ?? throw new IOException("Windows could not start the update.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(PreparationTimeout);
            try
            {
                await WaitForVerificationAsync(server, process, asset, package, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("Windows did not finish verifying the update in time.");
            }
            finally { deadline.Cancel(); }
            return new MachineDesktopUpdate(server, process);
        }
        catch
        {
            server.Dispose();
            process?.Dispose();
            throw;
        }
    }

    private static NamedPipeServerStream CreateRequestPipe(Guid request)
    {
        // UAC can use a different administrator account. Restrict the endpoint and check each peer's PID as well.
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        var access = new PipeSecurity();
        access.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName(request), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, access);
    }

    private static async Task WaitForVerificationAsync(NamedPipeServerStream server, Process process,
        VelopackAsset asset, Stream package, CancellationToken token)
    {
        Task connection = server.WaitForConnectionAsync(token);
        if (await Task.WhenAny(connection, process.WaitForExitAsync(token)).ConfigureAwait(false) != connection && !server.IsConnected)
        {
            token.ThrowIfCancellationRequested();
            throw new IOException("Windows closed the update preparation process before verification.");
        }
        await connection.ConfigureAwait(false);
        if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out uint client) || client != (uint)process.Id)
            throw new IOException("Windows could not verify the update preparation process.");

        using var reader = new StreamReader(server, leaveOpen: true);
        bool packageSent = false;
        while (true)
        {
            string? reply = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (reply == ReadyReply) return;
            if (reply == InvalidPackageReply) throw new ChecksumFailedException(asset.FileName);
            if (reply is not null && reply.StartsWith(PackageRequestPrefix, StringComparison.Ordinal))
            {
                if (packageSent || reply != PackageRequest(asset) || package.Length != asset.Size)
                    throw new IOException("The update changed since it was downloaded. Check for updates again.");
                package.Position = 0;
                await package.CopyToAsync(server, token).ConfigureAwait(false);
                packageSent = true;
                continue;
            }
            throw new IOException(reply ?? "Windows closed the update preparation process before verification.");
        }
    }

    internal static bool HandleStartup(string[] args)
    {
        if (args is [ResumeArgument])
        {
            if (!IsAdministrator()) return false;
            TryResumeApp();
            return true;
        }
        if (args is not [ApplyArgument, ..]) return false;

        try
        {
            if (args is not [_, var versionText, var parentText, var requestText] ||
                !IsAdministrator() || !SemanticVersion.TryParse(versionText, out SemanticVersion? version) ||
                !int.TryParse(parentText, out int parentId) || parentId <= 0 || parentId == Environment.ProcessId ||
                !Guid.TryParseExact(requestText, "N", out Guid request))
                throw new InvalidOperationException("The update must be started from the installed app.");
            using var deadline = new CancellationTokenSource(PreparationTimeout);
            RunWorkerAsync(version!, parentId, request, deadline.Token).GetAwaiter().GetResult();
        }
        catch (ApplyException error)
        {
            ShowError(error.Message);
            TryResumeApp();
            Environment.ExitCode = 1;
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Environment.ExitCode = 1;
        }
        return true;
    }

    private static string PipeName(Guid request) => $"ExcalidrawZ.DesktopUpdate.{request:N}";

    private static async Task RunWorkerAsync(SemanticVersion version, int parentId, Guid request, CancellationToken token)
    {
        using var channel = new NamedPipeClientStream(".", PipeName(request), PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        await channel.ConnectAsync(10_000, token).ConfigureAwait(false);
        if (!GetNamedPipeServerProcessId(channel.SafePipeHandle, out uint server) || server != (uint)parentId)
            throw new IOException("Windows could not verify the process requesting the update.");

        bool applyRequested = false;
        try
        {
            using Process parent = Process.GetProcessById(parentId);
            if (parent.HasExited || !SamePath(parent.MainModule?.FileName ?? "", Environment.ProcessPath!))
                throw new InvalidOperationException("The update must be started from the installed app.");

            var (manager, asset) = await StageAsync(version, channel, token).ConfigureAwait(false);
            await WriteReplyAsync(channel, ReadyReply, token).ConfigureAwait(false);
            // The editor only sends authorization after saving. A closed pipe leaves the installation alone.
            byte[] command = new byte[1];
            if (await channel.ReadAsync(command.AsMemory(), token).ConfigureAwait(false) != 1 || command[0] != ApplyCommand) return;
            applyRequested = true;

            await parent.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            if (Environment.ProcessPath is { } executable) ShellPreview.PreviewProcessLifetime.Stop(executable);
            if (DesktopUpdateService.HasOtherRunningInstances())
                throw new InvalidOperationException("Close the other ExcalidrawZ windows and try the update again.");

            // Velopack extracts and swaps the application on the installation volume after the editor closes.
            manager.WaitExitThenApplyUpdates(asset, restartArgs: [ResumeArgument]);
        }
        catch (Exception error)
        {
            if (applyRequested) throw new ApplyException(error);

            Environment.ExitCode = 1;
            string reply = error is ChecksumFailedException ? InvalidPackageReply : error.Message.ReplaceLineEndings(" ");
            try { await WriteReplyAsync(channel, reply, token).ConfigureAwait(false); }
            catch (Exception replyError) when (replyError is IOException or OperationCanceledException or InvalidOperationException)
            { Debug.WriteLine(replyError); }
        }
    }

    private static ValueTask WriteReplyAsync(NamedPipeClientStream channel, string reply, CancellationToken token) =>
        channel.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n").AsMemory(), token);

    private static string PackageRequest(VelopackAsset asset) =>
        FormattableString.Invariant($"{PackageRequestPrefix}{asset.Size}:{asset.SHA256?.ToUpperInvariant()}");

    private static async Task ReceivePackageAsync(NamedPipeClientStream channel, VelopackAsset asset, string path, CancellationToken token)
    {
        await WriteReplyAsync(channel, PackageRequest(asset), token).ConfigureAwait(false);
        // Only the package bytes cross the pipe. The editor cannot choose a path for the elevated worker to read.
        byte[] buffer = new byte[81920];
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous);
        for (long remaining = asset.Size; remaining > 0;)
        {
            Memory<byte> chunk = buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length));
            await channel.ReadExactlyAsync(chunk, token).ConfigureAwait(false);
            await output.WriteAsync(chunk, token).ConfigureAwait(false);
            remaining -= chunk.Length;
        }
    }

    private static async Task<(UpdateManager, VelopackAsset)> StageAsync(SemanticVersion requestedVersion,
        NamedPipeClientStream channel, CancellationToken token)
    {
        string executable = Environment.ProcessPath!;
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var application = machine.OpenSubKey(UninstallKey);
        if (application?.GetValue("InstallLocation") is not string root ||
            !SamePath(executable, Path.Combine(root, "current", "ExcalidrawZ.App.exe")) ||
            !File.Exists(Path.Combine(root, ".msi-installed")))
            throw new InvalidOperationException("The Windows Installer registration does not match this installation.");

        string packages = Path.Combine(root, "packages");
        ValidateInstallDirectories(root, packages);
        IVelopackLocator locator = VelopackLocator.CreateDefaultForPlatform();
        if (locator.AppId != DesktopUpdateSource.PackageId || locator.PackagesDir is not { } resolvedPackages ||
            !SamePath(resolvedPackages, packages) || locator.UpdateExePath is not { } updater ||
            !SamePath(updater, Path.Combine(root, "Update.exe")))
            throw new IOException("The update could not be staged on the installation drive.");
        ValidateInstallDirectories(root, packages);
        if (!File.Exists(updater) || (File.GetAttributes(updater) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The installed update program could not be located.");

        // Resolve the release independently and let Velopack verify the transferred bytes before staging them.
        var manager = new UpdateManager(new DesktopUpdateSource((entry, path, cancellation) =>
            ReceivePackageAsync(channel, entry, path, cancellation)), locator: locator);
        UpdateInfo? candidate = await manager.CheckForUpdatesAsync().WaitAsync(token).ConfigureAwait(false);
        if (candidate is null || candidate.TargetFullRelease.Version != requestedVersion)
            throw new IOException("The selected release is no longer available from the official update source.");

        VelopackAsset asset = candidate.TargetFullRelease;
        string package = DesktopUpdateSource.LocalPackagePath(packages, asset);
        if (File.Exists(package) && !await DesktopUpdateSource.MatchesPackageAsync(package, asset, token).ConfigureAwait(false)) File.Delete(package);
        await manager.DownloadUpdatesAsync(new UpdateInfo(asset, false), cancelToken: token).ConfigureAwait(false);
        if (!await DesktopUpdateSource.MatchesPackageAsync(package, asset, token).ConfigureAwait(false))
        {
            File.Delete(package);
            throw new ChecksumFailedException(package);
        }
        return (manager, asset);
    }

    private static void ValidateInstallDirectories(string root, string packages)
    {
        var install = new DirectoryInfo(root);
        for (DirectoryInfo? directory = install; directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The installation path must use regular directories.");
        foreach (var directory in new[] { new DirectoryInfo(Path.Combine(root, "current")), new DirectoryInfo(packages) })
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The installation path must use regular directories.");
    }

    private static bool SamePath(string left, string right) => left.Length != 0 && right.Length != 0 &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void TryResumeApp()
    {
        try
        {
            if (DesktopUpdateService.HasOtherRunningInstances() || Environment.ProcessPath is not { } executable) return;
            if (!IsAdministrator()) { Process.Start(executable)?.Dispose(); return; }
            // Ask the interactive desktop to launch the editor with the user's token after UAC.
            Type shellWindows = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!;
            dynamic windows = Activator.CreateInstance(shellWindows)!;
            object location = 0;
            object? identifier = null;
            int handle;
            dynamic desktop = windows.FindWindowSW(ref location, ref identifier, 8, out handle, 1);
            desktop.Document.Application.ShellExecute(executable, "", Path.GetDirectoryName(executable), "open", 1);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            ShowError("Open ExcalidrawZ again from the Start menu.");
        }
    }

    private static void ShowError(string message) => _ = MessageBoxW(IntPtr.Zero, message, "ExcalidrawZ", 0x10);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr parent, string message, string caption, uint type);
}
