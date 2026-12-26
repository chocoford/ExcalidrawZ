using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class AuxiliaryCanvasWindow
{
    private ScreenAnnotationSelectionPanel? annotationSelectionPanel;
    private AnnotationSelection? annotationSelection;
    private DispatcherQueueTimer? annotationSelectionTimer;
    private int annotationSelectionDismissal;

    private void InitializeAnnotationSelection()
    {
        annotationSelectionPanel = new() { Visibility = Visibility.Collapsed };
        Grid.SetRow(annotationSelectionPanel, 1);
        Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(annotationSelectionPanel, 5);
        root.Children.Add(annotationSelectionPanel);
        annotationSelectionTimer = DispatcherQueue.CreateTimer();
        annotationSelectionTimer.IsRepeating = false;
        annotationSelectionTimer.Tick += (_, _) =>
        {
            if (closed || annotationBusy || annotationSelection is not { CanPresent: true } current) return;
            annotationSelectionDismissal++;
            annotationSelectionPanel.SetSelection(current);
            annotationSelectionPanel.Visibility = Visibility.Visible;
            PositionAnnotationSelection();
        };
        annotationSelectionPanel.SizeChanged += (_, _) => PositionAnnotationSelection();
        annotationSelectionPanel.PopoverClosed += (_, _) =>
        {
            if (!closed && !annotationBusy) view.Focus(FocusState.Programmatic);
        };
        annotationSelectionPanel.PropertiesChanged += (_, args) => _ = ApplyAnnotationPropertiesAsync(args);
        root.SizeChanged += (_, _) => PositionAnnotationSelection();
    }

    private void UpdateAnnotationSelection(AnnotationSelection value)
    {
        if (closed || annotationSelectionPanel is null || value.ContextId != contextId) return;
        bool changedSelection = annotationSelection?.SelectionKey != value.SelectionKey;
        bool moved = annotationSelection?.Bounds != value.Bounds;
        annotationSelection = value;
        if (!value.CanPresent || annotationBusy)
        {
            HideAnnotationSelection(); return;
        }
        if (changedSelection || moved || annotationSelectionPanel.Visibility != Visibility.Visible)
        {
            HideAnnotationSelection();
            annotationSelectionTimer!.Interval = TimeSpan.FromMilliseconds(changedSelection ? 120 : 140);
            annotationSelectionTimer.Start();
        }
        else
        {
            annotationSelectionPanel.SetSelection(value);
            PositionAnnotationSelection();
        }
    }

    private void PositionAnnotationSelection()
    {
        if (annotationSelectionPanel is not { Visibility: Visibility.Visible } panel || annotationSelection?.Bounds is not { } bounds) return;
        panel.MaxWidth = Math.Max(36, CanvasWidth - 24);
        var position = bounds.PanelOrigin(panel.ActualWidth, panel.ActualHeight, CanvasWidth, CanvasHeight);
        panel.Margin = new Thickness(position.X, position.Y, 0, 0);
    }

    private void HideAnnotationSelection()
    {
        annotationSelectionTimer?.Stop();
        int dismissal = ++annotationSelectionDismissal;
        if (annotationSelectionPanel is null) return;
        if (annotationSelectionPanel.CloseOpenFlyout()) _ = DismissAnnotationSelectionAsync(dismissal);
        else annotationSelectionPanel.Visibility = Visibility.Collapsed;
    }

    private async Task DismissAnnotationSelectionAsync(int dismissal)
    {
        // Retain the HUD while its popover dismisses, as on macOS.
        await Task.Delay(200, cancellation.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!closed && dismissal == annotationSelectionDismissal) annotationSelectionPanel!.Visibility = Visibility.Collapsed;
    }

    private async Task ApplyAnnotationPropertiesAsync(AnnotationPropertiesChangedEventArgs args)
    {
        if (closed || annotationBusy || annotationSelection?.SelectionKey != args.Selection.SelectionKey) return;
        try
        {
            await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.SetAnnotationProperties, new
            {
                contextId, selectionKey = args.Selection.SelectionKey, elementIds = args.Selection.ElementIds, settings = args.Settings,
            }), BridgeEvents.AnnotationPropertiesApplied, TimeSpan.FromSeconds(10), cancellation.Token);
        }
        catch (Exception error)
        {
            // Selection changes are expected while a popover closes. Keep unrelated selections untouched.
            if (!closed && annotationSelection?.SelectionKey == args.Selection.SelectionKey) annotationToolbar?.ShowStatus(error.Message, error: true);
        }
    }
}
