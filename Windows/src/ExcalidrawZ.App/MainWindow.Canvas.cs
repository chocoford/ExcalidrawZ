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
        if (isDisposed || FindCanvasSession(sender) is not { } session) return;
        // Streamed saves and room snapshots belong to their source surface, even
        // when a different room or local document is currently visible.
        switch (message.EventName)
        {
            case BridgeEvents.ViewerStateChanged:
                if (ReferenceEquals(activeCanvasSession, session)) ForwardViewerState(message.Payload);
                return;
            case BridgeEvents.ViewerSceneChanged:
                if (ReferenceEquals(activeCanvasSession, session)) ForwardViewerScene(message.Payload);
                return;
            case BridgeEvents.ViewerStreamFailed:
                if (ReferenceEquals(activeCanvasSession, session) && IsCurrentViewerFrame(message.Payload))
                { ForwardViewerFailure(message.Payload); StopViewerTracking(); }
                return;
            case BridgeEvents.CanvasReady:
                session.IsReady = true;
                session.SupportsFreehandAutoClose = message.HasCapability(BridgeEvents.SetFreehandAutoClose);
                if (ReferenceEquals(session, localCanvasSession))
                    SettingsViewControl.SetFreehandAutoCloseSupported(session.SupportsFreehandAutoClose);
                ApplyFreehandAutoClose(session);
                _ = ApplyCanvasFontsAsync();
                if (session.Room is not null || !ReferenceEquals(activeCanvasSession, session)) return;
                break;
            case BridgeEvents.DocumentLoaded:
                if (HandleDocumentLoaded(message, session) && ReferenceEquals(activeCanvasSession, session))
                {
                    QueueFeatureTip();
                    UpdateViewerBinding();
                    RefreshTrailingSidebarForLoadedDocument();
                }
                return;
            case BridgeEvents.DocumentChanged:
                if (session.DeletedDrawing is not null) return;
                HandleDocumentChanged(message, session);
                if (ReferenceEquals(activeCanvasSession, session)) HandlePresentationCanvasChange(message);
                return;
            case BridgeEvents.DocumentSnapshot:
                HandleDirectDocumentSnapshot(message, session);
                return;
            case BridgeEvents.DocumentSnapshotStreamStarted:
                HandleDocumentSnapshotStreamStarted(message, session);
                return;
            case BridgeEvents.DocumentSnapshotStreamChunk:
                HandleDocumentSnapshotStreamChunk(message, session);
                return;
            case BridgeEvents.DocumentSnapshotStreamFinished:
                HandleDocumentSnapshotStreamFinished(message, session);
                return;
            case BridgeEvents.DocumentSnapshotStreamFailed:
                HandleDocumentSnapshotStreamFailed(message, session);
                return;
            case BridgeEvents.BridgeError:
                if (HandleDocumentSyncError(message, session)) return;
                break;
            case BridgeEvents.DrawingSettingsChanged:
                HandleCanvasDrawingSettingsChanged(message, session);
                return;
            case BridgeEvents.ToolChanged:
                if (message.Payload.TryGetProperty("tool", out JsonElement tool))
                    session.Tool = tool.GetString() ?? "selection";
                break;
            case BridgeEvents.ToolLockChanged:
                if (message.Payload.TryGetProperty("isLocked", out JsonElement locked) &&
                    locked.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    session.ToolLocked = locked.GetBoolean();
                break;
        }
        if (!ReferenceEquals(activeCanvasSession, session)) return;

        switch (message.EventName)
        {
            case BridgeEvents.CanvasReady:
                long loadingGeneration = collaborationLoadingGeneration;
                ViewModel.IsCanvasReady = true;
                InvalidatePresentation(delayed: true);
                ViewModel.StatusText = AppText.Get("CanvasBridgeReady_b39c8c8");
                if (startupDocumentPath is null)
                {
                    CanvasWebView.Opacity = 1;
                }
                CanvasToolbar.IsHitTestVisible = !IsCollaborationLoading;
                CanvasToolbar.Opacity = IsCollaborationLoading ? 0 : 1;
                SyncCanvasTheme();
                QueueLibraryPreviews();

                if (startupDocumentPath is not null)
                {
                    string documentPath = startupDocumentPath;
                    var deletedDrawing = TrashCardForPath(documentPath);
                    startupDocumentPath = null;

                    try
                    {
                        await OpenDocumentAsync(documentPath, deletedDrawing: deletedDrawing);
                    }
                    catch (Exception exception)
                    {
                        ViewModel.StatusText = AppText.Format("OpenFailed_e86bd5f", exception.Message);
                    }
                }
                await OpenQueuedExternalFilesAsync();

                if (currentCollaborationRoom is not null) MarkCollaborationPreviewDirty();
                HideCollaborationLoading(loadingGeneration);
                QueueMissingFileCovers();
                if (ReferenceEquals(session, localCanvasSession))
                    _ = RunMenuActionAsync(AppText.Get("WhatsNewMenu"), ShowStartupWhatsNewAsync);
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
                    isApplyingCanvasPreferences = true;
                    CanvasToolLockSwitch.IsOn = toolIsLocked;
                    isApplyingCanvasPreferences = false;
                }
                break;

            case BridgeEvents.CanvasPreferencesChanged:
                HandleCanvasPreferencesChanged(message);
                break;

            case BridgeEvents.SearchResults:
                HandleCanvasSearchResults(message);
                break;

            case BridgeEvents.SearchRequested:
                OpenCanvasSearch();
                break;
            case BridgeEvents.ExportRequested:
                await ShowDrawingExportAsync();
                break;
            case BridgeEvents.WindowCommandRequested:
                string command = message.Payload.GetProperty("command").GetString()!;
                await RunMenuActionAsync(command, () => ExecuteWindowCommandAsync(command));
                break;
            case BridgeEvents.PdfDropRequested:
                await HandlePdfDropAsync(message.Payload);
                break;
            case BridgeEvents.NativeDropStarted:
                await HandleNativeCanvasDropAsync(message.Payload, session);
                break;

            case BridgeEvents.KeyboardAction:
                if (message.Payload.TryGetProperty("key", out JsonElement keyboardKey) &&
                    keyboardKey.GetString() is string key)
                {
                    HandleCanvasKeyboardAction(key);
                }
                break;

            case BridgeEvents.BridgeError:
                string error = message.Payload.TryGetProperty("message", out JsonElement errorMessage)
                    ? errorMessage.GetString() ?? "Canvas reported an error"
                    : "Canvas reported an error";
                ViewModel.StatusText = AppText.Format("CanvasError_87db054", error);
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
        if (sender is ToggleMenuFlyoutItem { Tag: string tool } item)
        {
            if (tool == "image") item.IsChecked = activeToolbarTool == "image";
            ActivateCanvasTool(tool);
        }
    }

    private void ActivateCanvasTool(string tool)
    {
        if (RequestRecoveryForCanvasDrawing())
        {
            SetActiveToolbarTool(activeToolbarTool);
            return;
        }
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        if (tool == "image")
        {
            SetActiveToolbarTool(activeToolbarTool);
            _ = PickCanvasImagesAsync();
            return;
        }

        SetActiveToolbarTool(tool);
        canvasHost.Send(BridgeMessage.Create(BridgeEvents.SetTool, new { tool }));
    }

    private void HandleCanvasKeyboardAction(string key)
    {
        if (CurrentDeletedDrawing is not null || canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        if (CanvasKeyboardShortcuts.TryGetTool(key, preferencesService.Preferences.ToolOrder, out string? tool) && tool is not null)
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
        if (RequestRecoveryForCanvasDrawing())
        {
            ToolLockButton.IsChecked = activeCanvasSession.ToolLocked;
            return;
        }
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
        activeCanvasSession.Tool = tool;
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

    private void CanvasToolbarHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        QueueCanvasToolbarLayout();
        QueueTitleBarRegions();
    }

    private void QueueCanvasToolbarLayout()
    {
        if (isToolbarLayoutQueued || isDisposed || isNavigationPaneTransitioning)
        {
            return;
        }

        isToolbarLayoutQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            isToolbarLayoutQueued = false;
            if (!isDisposed && !isNavigationPaneTransitioning)
            {
                UpdateCanvasToolbarLayout();
            }
        });
    }

    private void UpdateCanvasToolbarLayout()
    {
        if (currentPage != MainPage.Canvas || CanvasToolbar.Visibility != Visibility.Visible ||
            isNavigationPaneTransitioning || !CanvasToolbarHost.IsLoaded ||
            ToolLockSurface is null || ToolbarOverflowSurface is null ||
            CanvasToolGroupSurface is null || MoreToolsSurface is null ||
            ToolLockButton is null || ToolbarOverflowButton is null ||
            MoreToolsButton is null || CanvasToolbar is null)
        {
            return;
        }

        double availableWidth = CanvasToolbarHost.ActualWidth;
        double availableHeight = CanvasToolbarHost.ActualHeight;
        if (!double.IsFinite(availableWidth) || !double.IsFinite(availableHeight) ||
            availableWidth < 0 || availableHeight < 0)
        {
            return;
        }

        CanvasToolbarHost.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, availableWidth, availableHeight),
        };
        var buttonsByTool = GetCanvasToolButtons().ToDictionary(button => (string)button.Tag);
        List<AppBarToggleButton> tools = preferencesService.Preferences.ToolOrder
            .Select(tool => buttonsByTool[tool]).ToList();
        double lockWidth = ToolLockButton.Width + HorizontalChrome(ToolLockSurface);
        double overflowWidth = ToolbarOverflowButton.Width + HorizontalChrome(ToolbarOverflowSurface);
        int primaryCount = CanvasToolbarLayout.GetPrimaryCount(
            Math.Max(0, availableWidth - 8),
            tools.Select(button => button.Width + button.Margin.Left + button.Margin.Right).ToArray(),
            lockWidth, HorizontalChrome(CanvasToolGroupSurface), overflowWidth, CanvasToolbar.Spacing,
            MoreToolsButton.Width + HorizontalChrome(MoreToolsSurface));
        string layoutSignature = string.Join('\u001F', preferencesService.Preferences.ToolOrder) +
            $"\u001E{primaryCount}\u001E{activeToolbarTool}";
        if (string.Equals(appliedCanvasToolbarLayout, layoutSignature, StringComparison.Ordinal))
        {
            return;
        }

        CanvasToolbarSizeClass sizeClass = primaryCount switch
        {
            0 => CanvasToolbarSizeClass.Dense,
            6 => CanvasToolbarSizeClass.Compact,
            9 => CanvasToolbarSizeClass.Regular,
            _ => CanvasToolbarSizeClass.Expanded,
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
        appliedCanvasToolbarLayout = layoutSignature;
        QueueTitleBarRegions();
    }

    private static double HorizontalChrome(Border? border) => border is null
        ? 0
        : border.Padding.Left + border.Padding.Right + border.BorderThickness.Left +
            border.BorderThickness.Right + border.Margin.Left + border.Margin.Right;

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
