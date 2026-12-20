using System.ComponentModel;
using System.Diagnostics;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace ExcalidrawZ.App;

internal enum DesktopUpdateState { Idle, Checking, Downloading, Current, Ready, Failed }

internal sealed class DesktopUpdateService
{
    private const string ReleasesRepository = "https://github.com/chocoford/ExcalidrawZ";
    private readonly UpdateManager manager;
    private VelopackAsset? downloaded;

    internal DesktopUpdateService(UpdateManager manager)
    {
        this.manager = manager;
        downloaded = manager.UpdatePendingRestart;
        State = downloaded is null ? DesktopUpdateState.Idle : DesktopUpdateState.Ready;
    }

    public static DesktopUpdateService? ForCurrentInstallation()
    {
        if (NativeDocumentRegistration.HasPackageIdentity()) return null;
        var installation = VelopackLocator.Current;
        if (installation.CurrentlyInstalledVersion is null) return null;
        bool preview = installation.Channel?.EndsWith("-preview", StringComparison.Ordinal) == true;
        var manager = new UpdateManager(new GithubSource(ReleasesRepository, accessToken: null, prerelease: preview));
        return new DesktopUpdateService(manager);
    }

    public DesktopUpdateState State { get; private set; }
    public string? ReadyVersion => downloaded?.Version.ToString();
    public bool IsBusy => State is DesktopUpdateState.Checking or DesktopUpdateState.Downloading;
    public event EventHandler? Changed;

    public async Task CheckAndDownloadAsync(CancellationToken token)
    {
        if (IsBusy || State == DesktopUpdateState.Ready || token.IsCancellationRequested) return;
        try
        {
            SetState(DesktopUpdateState.Checking);
            UpdateInfo? update = await manager.CheckForUpdatesAsync().WaitAsync(token);
            if (update is null)
            {
                SetState(DesktopUpdateState.Current);
                return;
            }

            SetState(DesktopUpdateState.Downloading);
            await manager.DownloadUpdatesAsync(update, cancelToken: token);
            token.ThrowIfCancellationRequested();
            downloaded = manager.UpdatePendingRestart
                ?? throw new IOException("Velopack did not stage the downloaded update.");
            SetState(DesktopUpdateState.Ready);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { SetState(DesktopUpdateState.Idle); }
        catch (Exception error)
        {
            Debug.WriteLine($"Checking for a desktop update failed: {error}");
            SetState(DesktopUpdateState.Failed);
        }
    }

    public static bool HasOtherRunningInstances()
    {
        string? executable = Environment.ProcessPath;
        if (executable is null) return false;
        Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            foreach (Process process in processes)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (string.Equals(executable, process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (InvalidOperationException) { /* The process exited after enumeration. */ }
                catch (Win32Exception) { return true; }
            }
            return false;
        }
        finally
        {
            foreach (Process process in processes) process.Dispose();
        }
    }

    public void ApplyAfterExit()
    {
        if (downloaded is null) throw new InvalidOperationException("No desktop update is ready to install.");
        manager.WaitExitThenApplyUpdates(downloaded, restartArgs: []);
    }

    private void SetState(DesktopUpdateState state)
    {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
