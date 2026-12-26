using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private TeachingTip? featureTip;
    private DispatcherQueueTimer? featureTipDelay;
    private bool showedFeatureTipThisSession;

    private void QueueFeatureTip()
    {
        if (isDisposed || !preferencesService.Preferences.FeatureTipsEnabled) return;
        if (featureTipDelay is null)
        {
            featureTipDelay = DispatcherQueue.CreateTimer(); featureTipDelay.IsRepeating = false;
            featureTipDelay.Interval = TimeSpan.FromMilliseconds(600);
            featureTipDelay.Tick += (_, _) => ShowNextFeatureTip();
        }
        featureTipDelay.Stop(); featureTipDelay.Start();
    }

    private void ShowNextFeatureTip()
    {
        if (showedFeatureTipThisSession || !CanUseCanvasMenuCommands || featureTip?.IsOpen == true || !preferencesService.Preferences.FeatureTipsEnabled) return;
        (string Id, string Title, string Description, FrameworkElement Target)[] tips =
        [
            ("insert", AppText.Get("TipInsertTitle"), AppText.Get("TipInsertDescription"), MoreToolsButton),
            ("library", AppText.Get("TipLibraryTitle"), AppText.Get("TipLibraryDescription"), CanvasLibraryTabButton),
            ("export", AppText.Get("TipExportTitle"), AppText.Get("TipExportDescription"), CanvasExportButton),
            ("search", AppText.Get("TipSearchTitle"), AppText.Get("TipSearchDescription"), CanvasSearchTabButton),
        ];
        var remaining = tips.Where(tip => !preferencesService.Preferences.DismissedFeatureTips.Contains(tip.Id, StringComparer.Ordinal));
        foreach (var tip in remaining)
        {
            if (tip.Target.ActualWidth <= 0 || tip.Target.Visibility != Visibility.Visible) continue;
            featureTip = new TeachingTip { Target = tip.Target, Title = tip.Title, Subtitle = tip.Description, IsLightDismissEnabled = true,
                PreferredPlacement = TeachingTipPlacementMode.Bottom, CloseButtonContent = AppText.Get("ActionGotIt"), MaxWidth = 340 };
            TeachingTip shown = featureTip;
            shown.Closed += (_, _) =>
            {
                RootGrid.Children.Remove(shown); if (ReferenceEquals(featureTip, shown)) featureTip = null;
                if (isDisposed) return;
                preferencesService.Preferences.DismissedFeatureTips = preferencesService.Preferences.DismissedFeatureTips.Append(tip.Id).Distinct(StringComparer.Ordinal).ToArray();
                _ = preferencesService.SaveAsync();
            };
            RootGrid.Children.Add(shown); showedFeatureTipThisSession = true; shown.IsOpen = true; break;
        }
    }
}
