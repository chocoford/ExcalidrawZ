using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace ExcalidrawZ.App;

internal enum DesktopUpdateState { Idle, Checking, Downloading, Current, Ready, Preparing, Failed, VerificationFailed }

internal sealed class DesktopUpdateService : IDisposable
{
    private readonly UpdateManager manager;
    private readonly IUpdateSource source;
    private readonly IVelopackLocator installation;
    private readonly bool requiresElevatedStaging;
    private IVelopackLogger Log => installation.Log;
    private VelopackAsset? release;
    private Task? pendingUpdate;
    private FileStream? prefetchedPackage;
    private bool restartRequested;
    private int downloadGeneration;

    internal DesktopUpdateService(UpdateManager manager, IUpdateSource source, IVelopackLocator installation,
        bool requiresElevatedStaging = false)
    {
        this.manager = manager;
        this.source = source;
        this.installation = installation;
        this.requiresElevatedStaging = requiresElevatedStaging;
    }

    public static DesktopUpdateService? ForCurrentInstallation()
    {
        if (NativeDocumentRegistration.HasPackageIdentity()) return null;
        var installation = VelopackLocator.Current;
        if (installation.CurrentlyInstalledVersion is null) return null;
        var source = new DesktopUpdateSource();
        return new DesktopUpdateService(new UpdateManager(source, locator: installation), source, installation,
            MachineDesktopUpdate.NeedsElevatedStaging(installation));
    }

    public DesktopUpdateState State { get; private set; }
    public string? AvailableVersion => release?.Version.ToString();
    public int DownloadPercent { get; private set; }
    public bool CanRequestUpdate => !restartRequested && release is not null;
    public bool ShowsDownloadProgress => restartRequested && State == DesktopUpdateState.Downloading;
    public bool IsBusy => restartRequested || State is DesktopUpdateState.Checking or DesktopUpdateState.Downloading or DesktopUpdateState.Preparing;
    public event EventHandler? Changed;

    public string AvailabilityText => AvailableVersion is { } version
        ? $"{AppText.Get("DesktopUpdateAvailable")} · {AppText.Get("Version_dd16790")} {version}"
        : AppText.Get("DesktopUpdateAvailable");

    public string StatusText => State switch
    {
        DesktopUpdateState.Checking => AppText.Get("DesktopUpdateChecking"),
        DesktopUpdateState.Downloading when ShowsDownloadProgress =>
            $"{AppText.Get("DesktopUpdateDownloading")} {(DownloadPercent / 100d).ToString("P0", CultureInfo.CurrentCulture)}",
        DesktopUpdateState.Current => AppText.Get("DesktopUpdateCurrent"),
        DesktopUpdateState.Downloading or DesktopUpdateState.Ready => AvailabilityText,
        DesktopUpdateState.Preparing => AppText.Get("DesktopUpdateChecking"),
        DesktopUpdateState.Failed => AppText.Get("DesktopUpdateFailed"),
        DesktopUpdateState.VerificationFailed => AppText.Get("DesktopUpdateVerificationFailed"),
        _ => "",
    };

    public Task CheckAndDownloadAsync(CancellationToken token)
    {
        if (IsBusy || State == DesktopUpdateState.Ready || token.IsCancellationRequested) return Task.CompletedTask;
        return pendingUpdate = CheckAndDownloadCoreAsync(token);
    }

    private async Task CheckAndDownloadCoreAsync(CancellationToken token)
    {
        try
        {
            SetState(DesktopUpdateState.Checking);
            UpdateInfo? update = await manager.CheckForUpdatesAsync().WaitAsync(token);
            if (update is null)
            {
                SetState(DesktopUpdateState.Current);
                return;
            }

            release = update.TargetFullRelease;
            SetState(DesktopUpdateState.Downloading);
            Action<int> progress = TrackDownload();
            if (requiresElevatedStaging)
            {
                await PrefetchPackageAsync(release, progress, token);
            }
            else
            {
                await StagePackageAsync(update, progress, token);
            }
            SetState(DesktopUpdateState.Ready);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { SetState(DesktopUpdateState.Idle); }
        catch (Exception error) { FailUpdate(error); }
    }

    private async Task StagePackageAsync(UpdateInfo update, Action<int> progress, CancellationToken token)
    {
        VelopackAsset asset = update.TargetFullRelease;
        string path = DesktopUpdateSource.LocalPackagePath(installation.PackagesDir, asset);
        if (File.Exists(path))
        {
            if (await DesktopUpdateSource.MatchesPackageAsync(path, asset, token)) return;
            // Velopack skips a full package by filename when one is already present.
            File.Delete(path);
        }
        await manager.DownloadUpdatesAsync(update, progress, token);
        token.ThrowIfCancellationRequested();
        await VerifyStagedPackageAsync(asset, token);
    }

    private async Task VerifyStagedPackageAsync(VelopackAsset asset, CancellationToken token)
    {
        string path = DesktopUpdateSource.LocalPackagePath(installation.PackagesDir, asset);
        if (await DesktopUpdateSource.MatchesPackageAsync(path, asset, token)) return;
        File.Delete(path);
        throw new ChecksumFailedException(path, "The staged package did not match the release index.");
    }

    private async Task PrefetchPackageAsync(VelopackAsset asset, Action<int> progress, CancellationToken token)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ-update-{Guid.NewGuid():N}.nupkg");
        FileStream? package = null;
        try
        {
            await source.DownloadReleaseEntry(Log, asset, path, progress, token);
            package = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            if (!await DesktopUpdateSource.MatchesPackageAsync(package, asset, token))
                throw new ChecksumFailedException(path,
                    $"The downloaded package did not match the release index (expected {asset.Size} bytes, received {package.Length}).");
            token.ThrowIfCancellationRequested();
            prefetchedPackage = package;
        }
        finally
        {
            if (prefetchedPackage is null)
            {
                package?.Dispose();
                File.Delete(path);
            }
        }
    }

    public void Dispose() => prefetchedPackage?.Dispose();

    public static bool HasOtherRunningInstances(int? updateWorkerId = null)
    {
        string? executable = Environment.ProcessPath;
        if (executable is null) return false;
        Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            foreach (Process process in processes)
            {
                if (process.Id == Environment.ProcessId || process.Id == updateWorkerId) continue;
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

    public async Task RestartAsync(Func<Action, Task> closeAfterSaving, CancellationToken token)
    {
        if (!CanRequestUpdate || State == DesktopUpdateState.VerificationFailed) return;
        bool retryDownload = State == DesktopUpdateState.Failed;
        restartRequested = true;
        try
        {
            if (retryDownload)
            {
                await (pendingUpdate = CheckAndDownloadCoreAsync(token));
            }
            else
            {
                Changed?.Invoke(this, EventArgs.Empty);
                if (pendingUpdate is { } pending) await pending;
            }
            token.ThrowIfCancellationRequested();
            if (State == DesktopUpdateState.VerificationFailed) return;
            if (State != DesktopUpdateState.Ready || release is not { } asset)
                throw new IOException(AppText.Get("DesktopUpdateFailed"));
            if (!requiresElevatedStaging) await VerifyStagedPackageAsync(asset, token);
            using MachineDesktopUpdate? prepared = requiresElevatedStaging ? await PrepareProtectedUpdateAsync(asset, token) : null;
            token.ThrowIfCancellationRequested();
            await closeAfterSaving(() =>
            {
                if (Environment.ProcessPath is { } executable) ShellPreview.PreviewProcessLifetime.Stop(executable);
                if (HasOtherRunningInstances(prepared?.WorkerId))
                    throw new InvalidOperationException(AppText.Get("DesktopUpdateCloseOtherWindows"));
                if (prepared is not null) prepared.ApplyAfterExit();
                else manager.WaitExitThenApplyUpdates(asset, restartArgs: []);
            });
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { /* The user declined UAC. */ }
        catch (ChecksumFailedException error)
        {
            if (State != DesktopUpdateState.VerificationFailed) FailUpdate(error);
        }
        finally
        {
            restartRequested = false;
            if (State == DesktopUpdateState.Preparing) SetState(DesktopUpdateState.Ready);
            else Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<MachineDesktopUpdate> PrepareProtectedUpdateAsync(VelopackAsset asset, CancellationToken token)
    {
        SetState(DesktopUpdateState.Preparing);
        try
        {
            return await MachineDesktopUpdate.PrepareAsync(asset,
                prefetchedPackage ?? throw new IOException("The downloaded update is no longer available."), token);
        }
        catch (Exception error) when (error is IOException or ChecksumFailedException)
        {
            prefetchedPackage?.Dispose();
            prefetchedPackage = null;
            FailUpdate(error);
            throw;
        }
    }

    private void FailUpdate(Exception error)
    {
        Log.Log(VelopackLogLevel.Error, $"Could not check for or prepare a desktop update (version {AvailableVersion ?? "unknown"}).", error);
        SetState(error is ChecksumFailedException ? DesktopUpdateState.VerificationFailed : DesktopUpdateState.Failed);
    }

    private Action<int> TrackDownload()
    {
        int generation = ++downloadGeneration;
        IProgress<int> progress = new Progress<int>(value =>
        {
            // Keep completion reserved for the verified package.
            int percent = Math.Clamp(value, 0, 99);
            if (generation != downloadGeneration || State != DesktopUpdateState.Downloading || DownloadPercent == percent) return;
            DownloadPercent = percent;
            if (ShowsDownloadProgress) Changed?.Invoke(this, EventArgs.Empty);
        });
        return progress.Report;
    }

    private void SetState(DesktopUpdateState state)
    {
        // Keep a known update visible after a download or verification error.
        if (state is DesktopUpdateState.Idle or DesktopUpdateState.Current) release = null;
        DownloadPercent = 0;
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
