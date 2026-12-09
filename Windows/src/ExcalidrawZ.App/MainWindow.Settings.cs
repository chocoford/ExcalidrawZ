using ExcalidrawZ.Canvas.Bridge;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Windows.UI.ViewManagement.UISettings systemSettings = new();
    private string? appliedCanvasTheme;
    private string[] appliedToolOrder = [];
    private string? appliedFolderStructure;

    private void SettingsPage_PreferencesChanged(object? sender, EventArgs e)
    {
        ApplySettings();
        _ = ApplyCanvasFontsAsync();
        _ = UpdateMcpAsync();
        InitializeAnnotationShortcut();
        QueueAutomaticBackup();
        QueueFeatureTip();
        RefreshCanvasDrawingSettingsForGlobalPreferences();
        foreach (CanvasSession session in CanvasSessions) ApplyFreehandAutoClose(session);
        annotationWindow?.SetFreehandAutoClose(preferencesService.Preferences.FreehandAutoCloseEnabled);
    }

    private void ApplyFreehandAutoClose(CanvasSession session)
    {
        if (session is { IsReady: true, SupportsFreehandAutoClose: true })
            session.Host.Send(BridgeMessage.Create(BridgeEvents.SetFreehandAutoClose,
                new { enabled = preferencesService.Preferences.FreehandAutoCloseEnabled }));
    }

    private void ApplySettings()
    {
        string folderStructure = preferencesService.Preferences.FolderStructure;
        if (folderStructure != appliedFolderStructure)
        {
            bool initialized = appliedFolderStructure is not null;
            appliedFolderStructure = folderStructure;
            if (initialized) RefreshRecentDocumentNavigationItems();
        }
        RootGrid.RequestedTheme = preferencesService.Preferences.AppTheme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        if (appliedCanvasTheme != preferencesService.Preferences.CanvasTheme)
        {
            appliedCanvasTheme = preferencesService.Preferences.CanvasTheme;
            SyncCanvasTheme();
            QueueMissingFileCovers(resetForTheme: true);
            RefreshLibraryTheme();
            QueueFileHistoryRefresh(resetPreviews: true);
            InvalidatePresentation(delayed: true);
        }
        if (!appliedToolOrder.SequenceEqual(preferencesService.Preferences.ToolOrder))
        {
            appliedToolOrder = preferencesService.Preferences.ToolOrder.ToArray();
            ApplyToolbarOrder();
        }
    }

    private JsonObject? CaptureCurrentDrawingSettings()
    {
        return currentDocumentBase?.Root.TryGetProperty("appState", out var state) == true
            ? JsonNode.Parse(state.GetRawText())?.AsObject() : null;
    }

    private void SystemSettings_ColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isDisposed) return;
            SyncCanvasTheme();
            QueueMissingFileCovers(resetForTheme: true);
            RefreshLibraryTheme();
            QueueFileHistoryRefresh(resetPreviews: true);
            InvalidatePresentation(delayed: true);
        });
    }

    private void ApplyToolbarOrder()
    {
        if (CanvasToolGroupSurface.Child is not Microsoft.UI.Xaml.Controls.StackPanel panel) return;
        var buttons = GetCanvasToolButtons().ToDictionary(button => (string)button.Tag);
        foreach (var button in buttons.Values) panel.Children.Remove(button);
        foreach (string tool in preferencesService.Preferences.ToolOrder)
        {
            var button = buttons[tool];
            int index = Array.IndexOf(preferencesService.Preferences.ToolOrder, tool);
            button.KeyboardAcceleratorTextOverride = index < 10 && tool != "lasso"
                ? ((index + 1) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
            panel.Children.Add(button);
        }
        UpdateCanvasToolbarLayout();
    }

    private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateTipModalChromeTheme();
        if (preferencesService.Preferences.CanvasTheme == "system")
        {
            SyncCanvasTheme();
            QueueMissingFileCovers(resetForTheme: true);
            RefreshLibraryTheme();
            QueueFileHistoryRefresh(resetPreviews: true);
            InvalidatePresentation(delayed: true);
        }
    }

    private void SyncCanvasTheme()
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.SetTheme,
            new { theme = preferencesService.Preferences.CanvasTheme }));
    }

    private string GetEffectiveTheme() => preferencesService.Preferences.CanvasTheme switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => systemSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background).R < 128
            ? "dark" : "light",
    };
}
