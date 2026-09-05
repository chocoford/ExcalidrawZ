using System.Text.Json;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private enum CanvasToolbarSizeClass
    {
        Dense,
        Compact,
        Regular,
        Expanded,
    }

    private async void CanvasHost_MessageReceived(object? sender, BridgeMessage message)
    {
        switch (message.EventName)
        {
            case BridgeEvents.CanvasReady:
                ViewModel.IsCanvasReady = true;
                ViewModel.StatusText = "Canvas bridge ready";
                if (startupDocumentPath is null)
                {
                    CanvasWebView.Opacity = 1;
                }
                CanvasToolbar.IsHitTestVisible = true;
                CanvasToolbar.Opacity = 1;
                SyncCanvasTheme();

                if (startupDocumentPath is not null)
                {
                    string documentPath = startupDocumentPath;
                    startupDocumentPath = null;

                    try
                    {
                        await OpenDocumentAsync(documentPath);
                    }
                    catch (Exception exception)
                    {
                        ViewModel.StatusText = $"Open failed: {exception.Message}";
                    }
                }

                QueueMissingFileCovers();
                break;

            case BridgeEvents.DocumentPreview:
                await HandleFileCoverAsync(message);
                break;

            case BridgeEvents.DocumentLoaded:
                HandleDocumentLoaded(message);
                break;

            case BridgeEvents.DocumentChanged:
                HandleDocumentChanged(message);
                break;

            case BridgeEvents.DocumentSnapshot:
                HandleDirectDocumentSnapshot(message);
                break;

            case BridgeEvents.DocumentSnapshotStreamStarted:
                HandleDocumentSnapshotStreamStarted(message);
                break;

            case BridgeEvents.DocumentSnapshotStreamChunk:
                HandleDocumentSnapshotStreamChunk(message);
                break;

            case BridgeEvents.DocumentSnapshotStreamFinished:
                HandleDocumentSnapshotStreamFinished(message);
                break;

            case BridgeEvents.DocumentSnapshotStreamFailed:
                HandleDocumentSnapshotStreamFailed(message);
                break;

            case BridgeEvents.ToolChanged:
                if (message.Payload.TryGetProperty("tool", out JsonElement activeTool))
                {
                    SetActiveToolbarTool(activeTool.GetString());
                }
                break;

            case BridgeEvents.ToolLockChanged:
                if (message.Payload.TryGetProperty("isLocked", out JsonElement isLocked) &&
                    isLocked.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    bool toolIsLocked = isLocked.GetBoolean();
                    ToolLockButton.IsChecked = toolIsLocked;
                    ToolLockIcon.Glyph = toolIsLocked ? "\uE72E" : "\uE785";
                    ApplyToolbarToggleVisual(ToolLockButton, toolIsLocked);
                }
                break;

            case BridgeEvents.KeyboardAction:
                if (message.Payload.TryGetProperty("key", out JsonElement keyboardKey) &&
                    keyboardKey.GetString() is string key)
                {
                    HandleCanvasKeyboardAction(key);
                }
                break;

            case BridgeEvents.BridgeError:
                if (HandleFileCoverError(message.CorrelationId))
                {
                    break;
                }

                if (HandleDocumentSyncError(message))
                {
                    break;
                }

                string error = message.Payload.TryGetProperty("message", out JsonElement errorMessage)
                    ? errorMessage.GetString() ?? "Canvas reported an error"
                    : "Canvas reported an error";
                ViewModel.StatusText = $"Canvas error: {error}";
                break;
        }
    }

    private void CanvasToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not AppBarToggleButton button ||
            button.Tag is not string tool)
        {
            return;
        }

        ActivateCanvasTool(tool);
    }

    private void CanvasToolMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem { Tag: string tool })
        {
            ActivateCanvasTool(tool);
        }
    }

    private void ActivateCanvasTool(string tool)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        SetActiveToolbarTool(tool);
        canvasHost.Send(BridgeMessage.Create(BridgeEvents.SetTool, new { tool }));
    }

    private void HandleCanvasKeyboardAction(string key)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        if (CanvasKeyboardShortcuts.TryGetTool(key, out string? tool) && tool is not null)
        {
            ActivateCanvasTool(tool);
            return;
        }

        if (CanvasKeyboardShortcuts.IsToolLockKey(key))
        {
            canvasHost.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
            return;
        }

        if (CanvasKeyboardShortcuts.IsForwardedAction(key))
        {
            canvasHost.Send(BridgeMessage.Create(
                BridgeEvents.PerformKeyboardAction,
                new { key }));
        }
    }

    private void ToolLockButton_Click(object sender, RoutedEventArgs e)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        canvasHost.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
    }

    private void SetActiveToolbarTool(string? tool)
    {
        if (string.IsNullOrWhiteSpace(tool))
        {
            return;
        }

        activeToolbarTool = tool;
        foreach (AppBarToggleButton button in GetCanvasToolButtons())
        {
            bool isActive = string.Equals(
                button.Tag?.ToString(),
                tool,
                StringComparison.Ordinal);
            button.IsChecked = isActive;
            ApplyToolbarToggleVisual(button, isActive);
        }

        AppBarToggleButton? activeButton = GetCanvasToolButtons().FirstOrDefault(
            button => string.Equals(button.Tag?.ToString(), tool, StringComparison.Ordinal));
        if (activeButton is not null)
        {
            DenseToolPickerButton.Label = activeButton.Label;
            ToolTipService.SetToolTip(DenseToolPickerButton, activeButton.Label);
            if (activeButton.Icon is not null)
            {
                DenseToolPickerButton.Icon = CloneToolbarIcon(activeButton.Icon);
                DenseToolPickerButton.Icon.Foreground =
                    ToolbarBrush("CanvasToolbarActiveForegroundBrush");
            }
        }

        UpdateCanvasToolbarLayout();
    }

    private IEnumerable<AppBarToggleButton> GetCanvasToolButtons()
    {
        yield return SelectionToolButton;
        yield return RectangleToolButton;
        yield return DiamondToolButton;
        yield return EllipseToolButton;
        yield return ArrowToolButton;
        yield return LineToolButton;
        yield return DrawToolButton;
        yield return TextToolButton;
        yield return ImageToolButton;
        yield return EraserToolButton;
        yield return LaserToolButton;
        yield return HandToolButton;
        yield return FrameToolButton;
        yield return LassoToolButton;
        yield return WebEmbedToolButton;
        yield return MagicFrameToolButton;
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        QueueCanvasToolbarLayout();
    }

    private void QueueCanvasToolbarLayout()
    {
        if (isToolbarLayoutQueued || isDisposed)
        {
            return;
        }

        isToolbarLayoutQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            isToolbarLayoutQueued = false;
            if (!isDisposed)
            {
                UpdateCanvasToolbarLayout();
            }
        });
    }

    private void UpdateCanvasToolbarLayout()
    {
        double width = RootGrid.ActualWidth;
        bool hasSidebar = ShellNavigationView.IsPaneOpen;
        CanvasToolbarSizeClass sizeClass = hasSidebar
            ? width switch
            {
                < 1330 => CanvasToolbarSizeClass.Dense,
                < 1480 => CanvasToolbarSizeClass.Compact,
                < 1680 => CanvasToolbarSizeClass.Regular,
                _ => CanvasToolbarSizeClass.Expanded,
            }
            : width switch
            {
                < 1170 => CanvasToolbarSizeClass.Dense,
                < 1330 => CanvasToolbarSizeClass.Compact,
                < 1510 => CanvasToolbarSizeClass.Regular,
                _ => CanvasToolbarSizeClass.Expanded,
            };

        List<AppBarToggleButton> tools = GetCanvasToolButtons().ToList();
        int primaryCount = sizeClass switch
        {
            CanvasToolbarSizeClass.Dense => 0,
            CanvasToolbarSizeClass.Compact => 6,
            CanvasToolbarSizeClass.Regular => 9,
            _ => tools.Count,
        };

        DenseToolPickerButton.Visibility = sizeClass == CanvasToolbarSizeClass.Dense
            ? Visibility.Visible
            : Visibility.Collapsed;

        for (int index = 0; index < tools.Count; index++)
        {
            bool isVisible = index < primaryCount;
            tools[index].Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            tools[index].BorderThickness = isVisible && index < primaryCount - 1
                ? new Thickness(0, 0, 1, 0)
                : new Thickness(0);
        }

        ConfigureToolMenu(DenseToolPickerButton, tools);
        List<AppBarToggleButton> overflowTools = tools.Skip(primaryCount).ToList();
        bool activeToolIsInOverflow = overflowTools.Any(
            button => string.Equals(
                button.Tag?.ToString(),
                activeToolbarTool,
                StringComparison.Ordinal));
        ToolbarOverflowIcon.Foreground = ToolbarBrush(
            activeToolIsInOverflow
                ? "CanvasToolbarActiveForegroundBrush"
                : "CanvasToolbarInactiveForegroundBrush");
        bool showsOverflow = sizeClass is
            CanvasToolbarSizeClass.Compact or CanvasToolbarSizeClass.Regular;
        ToolbarOverflowSurface.Visibility = showsOverflow
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConfigureToolMenu(ToolbarOverflowButton, overflowTools);
    }

    private static void ApplyToolbarToggleVisual(AppBarToggleButton button, bool isActive)
    {
        button.Background = ToolbarBrush(
            isActive
                ? "CanvasToolbarActiveFillBrush"
                : "CanvasToolbarTransparentBrush");
        Brush foreground = ToolbarBrush(
            isActive
                ? "CanvasToolbarActiveForegroundBrush"
                : "CanvasToolbarInactiveForegroundBrush");
        button.Foreground = foreground;
        if (button.Icon is not null)
        {
            button.Icon.Foreground = foreground;
        }
    }

    private static Brush ToolbarBrush(string resourceKey)
    {
        return (Brush)Application.Current.Resources[resourceKey];
    }

    private void ConfigureToolMenu(
        AppBarButton owner,
        IEnumerable<AppBarToggleButton> toolButtons)
    {
        MenuFlyout flyout = new();
        foreach (AppBarToggleButton button in toolButtons)
        {
            string? tool = button.Tag?.ToString();
            if (tool is null)
            {
                continue;
            }

            ToggleMenuFlyoutItem item = new()
            {
                Icon = button.Icon is null ? null : CloneToolbarIcon(button.Icon),
                IsChecked = string.Equals(tool, activeToolbarTool, StringComparison.Ordinal),
                Tag = tool,
                Text = button.Label,
            };
            item.Click += CanvasToolMenuItem_Click;
            flyout.Items.Add(item);
        }

        owner.Flyout = flyout;
    }

    private static IconElement CloneToolbarIcon(IconElement icon)
    {
        IconElement clone = icon switch
        {
            BitmapIcon bitmapIcon => new BitmapIcon
            {
                ShowAsMonochrome = bitmapIcon.ShowAsMonochrome,
                UriSource = bitmapIcon.UriSource,
            },
            ImageIcon imageIcon => new ImageIcon { Source = imageIcon.Source },
            FontIcon fontIcon => new FontIcon
            {
                FontFamily = fontIcon.FontFamily,
                FontSize = fontIcon.FontSize,
                FontStyle = fontIcon.FontStyle,
                FontWeight = fontIcon.FontWeight,
                Glyph = fontIcon.Glyph,
            },
            PathIcon pathIcon => new PathIcon { Data = pathIcon.Data },
            SymbolIcon symbolIcon => new SymbolIcon(symbolIcon.Symbol),
            _ => throw new NotSupportedException(
                $"Unsupported toolbar icon type: {icon.GetType().Name}"),
        };
        clone.Foreground = icon.Foreground;
        return clone;
    }

}
