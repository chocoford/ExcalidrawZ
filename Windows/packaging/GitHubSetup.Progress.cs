using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ExcalidrawZ.Packaging
{
    internal sealed partial class GitHubSetup
    {
        private enum InstallationStage { Preparing, Installing, Verifying }

        private const int PackagePreparedPercent = 10;
        private const int FilesInstalledPercent = 95;
        private static readonly TimeSpan ProgressTransitionDuration = TimeSpan.FromMilliseconds(220);
        private int overallInstallPercent;

        private sealed class InstallationProgress
        {
            public readonly InstallationStage Stage;
            public readonly string Activity;
            public readonly int? StagePercent;

            public InstallationProgress(InstallationStage stage, string activity, int? stagePercent = null)
            {
                Stage = stage;
                Activity = activity;
                StagePercent = stagePercent;
            }

            public int OverallPercent()
            {
                int percent = Math.Max(0, Math.Min(100, StagePercent.GetValueOrDefault()));
                switch (Stage)
                {
                    case InstallationStage.Preparing:
                        return PackagePreparedPercent * percent / 100;
                    case InstallationStage.Installing:
                        return PackagePreparedPercent + (FilesInstalledPercent - PackagePreparedPercent) * percent / 100;
                    default:
                        return FilesInstalledPercent;
                }
            }
        }

        private async Task<InstallationResult> InstallWithProgressAsync(string destination)
        {
            var latest = new InstallationProgress(InstallationStage.Preparing, Local("Checking the installation location…",
                "正在检查安装位置…", "正在檢查安裝位置…"));
            var elapsed = Stopwatch.StartNew();
            var estimate = new ProgressEstimate();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            SetOverallInstallProgress(0, animate: false);
            UpdateInstallProgress(latest, elapsed.Elapsed, estimate);
            // Read the most recent report without posting a UI event for every MSI file.
            timer.Tick += (sender, args) => UpdateInstallProgress(Volatile.Read(ref latest), elapsed.Elapsed, estimate);
            if (SystemParameters.ClientAreaAnimation)
                progressActivityRotation.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1000)) { RepeatBehavior = RepeatBehavior.Forever });
            timer.Start();
            try
            {
                InstallationResult result = await Task.Run(() => RunInstaller(destination, update => Volatile.Write(ref latest, update)));
                timer.Stop();
                if (!result.RequiresRestart)
                {
                    UpdateInstallProgress(Volatile.Read(ref latest), elapsed.Elapsed, estimate);
                    if (SetOverallInstallProgress(100)) await Task.Delay(ProgressTransitionDuration);
                }
                return result;
            }
            finally
            {
                timer.Stop();
                SetOverallInstallProgress(overallInstallPercent, animate: false);
                progressActivityRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            }
        }

        private void UpdateInstallProgress(InstallationProgress update, TimeSpan elapsed, ProgressEstimate estimate)
        {
            progressText.Text = update.Activity;
            int measuredPercent = update.OverallPercent();
            // Compare reports against the target because the displayed value can still be animating.
            if (measuredPercent > overallInstallPercent) SetOverallInstallProgress(measuredPercent);
            progressTiming.Text = string.Format(Local("Elapsed {0}", "已用时 {0}", "已用時 {0}"), FormatDuration(elapsed));
            // Use the MSI's measured progress for the estimate. Estimates from extracting the package do not predict installation time.
            bool canEstimate = update.Stage == InstallationStage.Installing && update.StagePercent.HasValue &&
                measuredPercent == overallInstallPercent;
            TimeSpan? remaining = estimate.Update(canEstimate ? (int?)measuredPercent : null, elapsed);
            if (remaining.HasValue)
                progressTiming.Text += string.Format(Local("  ·  About {0} remaining", "  ·  预计还需 {0}", "  ·  預計還需 {0}"),
                    FormatDuration(remaining.Value));
        }

        private bool SetOverallInstallProgress(int percent, bool animate = true)
        {
            double displayed = progress.Value;
            bool transition = animate && SystemParameters.ClientAreaAnimation && displayed < percent;
            overallInstallPercent = percent;
            progress.Value = transition ? displayed : percent;
            progress.BeginAnimation(ProgressBar.ValueProperty, transition
                ? new DoubleAnimation(displayed, percent, ProgressTransitionDuration)
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                }
                : null);
            return transition;
        }

        private static string FormatDuration(TimeSpan duration)
        {
            return duration.ToString(duration.TotalHours < 1 ? @"mm\:ss" : @"h\:mm\:ss", UiCulture);
        }

        private sealed class ProgressEstimate
        {
            private int? percent;
            private int firstPercent;
            private TimeSpan started;
            private TimeSpan lastChange;

            public TimeSpan? Update(int? nextPercent, TimeSpan now)
            {
                if (!percent.HasValue || !nextPercent.HasValue || nextPercent < percent)
                {
                    firstPercent = nextPercent.GetValueOrDefault();
                    started = lastChange = now;
                }
                else if (nextPercent > percent) lastChange = now;
                percent = nextPercent;

                int gained = percent.GetValueOrDefault() - firstPercent;
                double measuredSeconds = (lastChange - started).TotalSeconds;
                if (gained < 10 || measuredSeconds < 4 || percent >= 95 || (now - lastChange).TotalSeconds > 5)
                    return null;

                double seconds = measuredSeconds * (100 - percent.Value) / gained;
                return TimeSpan.FromSeconds(Math.Ceiling(seconds / 5) * 5);
            }
        }
    }
}
