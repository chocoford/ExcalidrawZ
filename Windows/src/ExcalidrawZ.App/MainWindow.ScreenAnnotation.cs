using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Input;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private AuxiliaryCanvasWindow? annotationWindow;
    private bool capturingScreen;
    private GlobalShortcutRegistration? annotationShortcut;
    private (bool Enabled, uint Modifiers, uint Key)? appliedAnnotationShortcut;
    private readonly RetainedClipboardPublisher annotationClipboard = new();

    private void InitializeAnnotationShortcut()
    {
        var preferences = preferencesService.Preferences;
        var desired = (preferences.AnnotationShortcutEnabled, preferences.AnnotationShortcutModifiers, preferences.AnnotationShortcutKey);
        if (isDisposed || desired == appliedAnnotationShortcut) return;
        annotationShortcut?.Dispose(); annotationShortcut = null; appliedAnnotationShortcut = desired;
        if (!desired.AnnotationShortcutEnabled) return;
        try
        {
            annotationShortcut = new(WinRT.Interop.WindowNative.GetWindowHandle(this), desired.AnnotationShortcutModifiers, desired.AnnotationShortcutKey,
                () => _ = RunMenuActionAsync(AppText.Get("ScreenAnnotation_9582e24"), () => StartScreenAnnotationAsync(region: false)));
        }
        catch (Exception exception) { ViewModel.StatusText = exception.Message; }
    }

    private async Task StartScreenAnnotationAsync(bool region)
    {
        if (isDisposed || allowWindowClose || isClosingAfterFlush || capturingScreen) return;
        if (annotationWindow is { IsClosed: false } current) { current.Close(); return; }
        capturingScreen = true;
        try
        {
            await Task.Delay(120); // Let the native menu close before capturing the desktop.
            var displayBounds = ScreenCaptureService.ForegroundScreen();
            Windows.Graphics.RectInt32? captureRegion = null;
            if (isDisposed) return;
            if (region)
            {
                DesktopCapture capture = await ScreenCaptureService.CaptureAsync(displayBounds);
                var picker = new ScreenRegionPickerWindow(capture, await DecodeExportPreviewAsync(capture.Png)); picker.Activate();
                var selected = await picker.Selection; if (selected is null || isDisposed) return;
                captureRegion = selected.Value;
            }
            if (isDisposed) return;
            AuxiliaryCanvasWindow window = new("Screen annotation", async document =>
            {
                if (!ShowsMyFiles) throw new InvalidOperationException(AppText.Get("myFilesHiddenError"));
                var created = await defaultLibraryDocuments.CreateFromDocumentAsync(document, defaultGroupPath);
                LoadDefaultLibraryDocuments(); ViewModel.StatusText = AppText.Get("SavedScreenAnnotationToMy_63ee082") + created.DisplayName;
            }, CanvasKeyboardShortcuts.GetScreenAnnotationTools(preferencesService.Preferences.ToolOrder));
            annotationWindow = window; window.Closed += (_, _) => { if (ReferenceEquals(annotationWindow, window)) annotationWindow = null; };
            string preparationStage = AppText.Get("PreparingTheAnnotationWindow_dcb7b3c");
            try
            {
                string displayKey = FormattableString.Invariant($"{displayBounds.X},{displayBounds.Y},{displayBounds.Width},{displayBounds.Height}");
                window.EnableScreenAnnotation(displayBounds, new ScreenAnnotationSessionOptions
                {
                    Preferences = ResolveAnnotationDestinations(preferencesService.Preferences.AnnotationSave),
                    Theme = RootGrid.ActualTheme,
                    Placement = preferencesService.Preferences.AnnotationToolbarPlacements.GetValueOrDefault(displayKey),
                    CaptureRegion = captureRegion,
                    ChooseFileAsync = () => ChooseAnnotationFileAsync(window),
                    SaveAsync = options => SaveScreenAnnotationAsync(window, options),
                    CaptureAsync = token => ScreenCaptureService.CaptureExcludingAsync(displayBounds, window.NativeHandle, token),
                    PreferencesChangedAsync = async options => { preferencesService.Preferences.AnnotationSave = ResolveAnnotationDestinations(options); await preferencesService.SaveAsync(); },
                    PlacementChangedAsync = async placement => { preferencesService.Preferences.AnnotationToolbarPlacements[displayKey] = placement; await preferencesService.SaveAsync(); },
                });
                window.Activate();
                preparationStage = "Starting the annotation canvas";
                window.SetFreehandAutoClose(preferencesService.Preferences.FreehandAutoCloseEnabled);
                await window.InitializeAsync(CancellationToken.None);
                preparationStage = "Preparing the live annotation surface";
                JsonObject scene = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject();
                scene["appState"]!["scrollX"] = 0; scene["appState"]!["scrollY"] = 0;
                scene["appState"]!["zoom"] = new JsonObject { ["value"] = 1 };
                scene["appState"]!["viewBackgroundColor"] = "transparent";
                await window.LoadAsync(scene, CancellationToken.None);
            }
            catch (Exception) when (window.IsClosed) { } // Closing during preparation cancels this session.
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Screen annotation: {preparationStage}\n{exception}");
                if (!window.IsClosed) window.Close();
                if (!isDisposed)
                {
                    Activate();
                    string message = AppText.Format("Failed_3c756f0", preparationStage, exception.Message);
                    ViewModel.StatusText = AppText.Get("ScreenAnnotation_9fb866d") + exception.Message;
                    await ShowErrorDialogAsync(AppText.Get("CouldnTStartScreenAnnotation_3206949"), message);
                }
            }
        }
        finally { capturingScreen = false; }
    }

    private async Task RecordAnnotationShortcutAsync()
    {
        uint modifiers = preferencesService.Preferences.AnnotationShortcutModifiers, key = preferencesService.Preferences.AnnotationShortcutKey;
        TextBox recorder = new() { Header = AppText.Get("PressAShortcutWithCtrl_139d6d0"), IsReadOnly = true, Text = ShortcutLabel(modifiers, key), MinWidth = 280 };
        recorder.KeyDown += (_, args) =>
        {
            args.Handled = true;
            if (args.Key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;
            bool Down(VirtualKey value) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(value).HasFlag(CoreVirtualKeyStates.Down);
            uint captured = (Down(VirtualKey.Menu) ? 1u : 0) | (Down(VirtualKey.Control) ? 2u : 0) | (Down(VirtualKey.Shift) ? 4u : 0) | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? 8u : 0);
            if ((captured & 11) == 0) return;
            modifiers = captured; key = (uint)args.Key; recorder.Text = ShortcutLabel(modifiers, key);
        };
        if (!await ShowCloudFormAsync(AppText.Get("ScreenAnnotationShortcut_8850e12"), recorder, AppText.Get("Save"))) return;
        preferencesService.Preferences.AnnotationShortcutEnabled = true; preferencesService.Preferences.AnnotationShortcutModifiers = modifiers; preferencesService.Preferences.AnnotationShortcutKey = key;
        await preferencesService.SaveAsync(); InitializeAnnotationShortcut();
    }
    private static string ShortcutLabel(uint modifiers, uint key) => string.Join('+', new[]
    { (modifiers & 2) != 0 ? "Ctrl" : null, (modifiers & 1) != 0 ? "Alt" : null, (modifiers & 4) != 0 ? "Shift" : null, (modifiers & 8) != 0 ? "Win" : null, ((VirtualKey)key).ToString() }.OfType<string>());
}
