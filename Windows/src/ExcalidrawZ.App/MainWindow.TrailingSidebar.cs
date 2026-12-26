using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const double TrailingSidebarMinimumWidth = 280;
    private const double TrailingSidebarMaximumWidth = 400;

    private enum TrailingSidebarTab
    {
        Preferences,
        Search,
        Library,
        History,
        Presentation,
        AiChat,
    }

    private readonly ObservableCollection<CanvasSearchResultItem> canvasSearchResults = [];
    private DispatcherTimer? canvasSearchDebounceTimer;
    private TrailingSidebarTab activeTrailingSidebarTab = TrailingSidebarTab.Preferences;
    private string? pendingCanvasSearchMessageId;
    private int selectedCanvasSearchIndex = -1;
    private bool canvasSearchCaseSensitive = true;
    private bool isApplyingCanvasPreferences;
    private bool isApplyingCanvasBackgroundColor;
    private bool isApplyingCanvasDrawingSettings;
    private bool customizeCanvasDrawingSettingsOverride
    {
        get => activeCanvasSession.CustomizeDrawingSettings;
        set => activeCanvasSession.CustomizeDrawingSettings = value;
    }
    private JsonObject currentCanvasDrawingSettings
    {
        get => activeCanvasSession.DrawingSettings;
        set => activeCanvasSession.DrawingSettings = value;
    }
    private JsonObject appliedGlobalDrawingSettings = new();

    private void InitializeTrailingSidebar()
    {
        trailingSidebarWidth = Math.Clamp(
            preferencesService.Preferences.TrailingSidebarWidth,
            TrailingSidebarMinimumWidth,
            TrailingSidebarMaximumWidth);
        ApplyTrailingSidebarInset(0);
        CanvasSearchResultsList.ItemsSource = canvasSearchResults;
        appliedGlobalDrawingSettings = CreateGlobalDrawingSettings();
        currentCanvasDrawingSettings = (JsonObject)appliedGlobalDrawingSettings.DeepClone();
        ApplyCanvasDrawingSettingsPresentation();
        ApplyCanvasSearchCasePresentation();
        UpdateTrailingSidebarPresentation();
    }

    private void TrailingSidebarTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not AppBarToggleButton { Tag: string tag } ||
            !TryParseTrailingSidebarTab(tag, out TrailingSidebarTab tab))
        {
            return;
        }

        ToggleTrailingSidebar(tab);
    }

    private void ToggleTrailingSidebar(TrailingSidebarTab tab)
    {
        if (RequestRecoveryForCanvasDrawing())
        {
            UpdateTrailingSidebarPresentation();
            return;
        }
        bool wasSearchVisible = isTrailingSidebarOpen &&
            activeTrailingSidebarTab == TrailingSidebarTab.Search;
        if (isTrailingSidebarOpen && activeTrailingSidebarTab == tab)
        {
            CloseTrailingSidebar();
            return;
        }

        activeTrailingSidebarTab = tab;
        if (tab != TrailingSidebarTab.Presentation) InvalidatePresentation(delayed: true);
        SetTrailingSidebarOpen(true);
        if (wasSearchVisible && tab != TrailingSidebarTab.Search)
        {
            ClearCanvasSearchHighlights();
        }
        UpdateTrailingSidebarPresentation();

        if (tab == TrailingSidebarTab.Preferences)
        {
            RequestCanvasPreferences();
        }
        else if (tab == TrailingSidebarTab.Search)
        {
            DispatcherQueue.TryEnqueue(() => CanvasSearchBox.Focus(FocusState.Programmatic));
        }
        else if (tab == TrailingSidebarTab.History)
        {
            QueueFileHistoryRefresh();
        }
        else if (tab == TrailingSidebarTab.Presentation)
        {
            QueuePresentationRefresh();
        }
    }

    private void CloseTrailingSidebar()
    {
        if (activeTrailingSidebarTab == TrailingSidebarTab.Search)
        {
            ClearCanvasSearchHighlights();
        }
        SetTrailingSidebarOpen(false);
        InvalidatePresentation(delayed: true);
        UpdateTrailingSidebarPresentation();
    }

    private void UpdateTrailingSidebarPresentation()
    {
        bool isOpen = isTrailingSidebarOpen;
        bool showingWelcome = activeTrailingSidebarTab == TrailingSidebarTab.AiChat && !aiChatStarted ||
            activeTrailingSidebarTab == TrailingSidebarTab.Presentation && !subscriptionEntitlements.CanUsePresentation;
        TrailingSidebarHeader.Visibility = showingWelcome
            ? Visibility.Collapsed : Visibility.Visible;
        CanvasPreferencesTabButton.IsChecked = isOpen && activeTrailingSidebarTab == TrailingSidebarTab.Preferences;
        CanvasSearchTabButton.IsChecked = isOpen && activeTrailingSidebarTab == TrailingSidebarTab.Search;
        CanvasLibraryTabButton.IsChecked = isOpen && activeTrailingSidebarTab == TrailingSidebarTab.Library;
        CanvasHistoryTabButton.IsChecked = isOpen && activeTrailingSidebarTab == TrailingSidebarTab.History;
        CanvasPresentationTabButton.IsChecked = isOpen && activeTrailingSidebarTab == TrailingSidebarTab.Presentation;
        CanvasAiChatTabButton.IsChecked = isOpen && activeTrailingSidebarTab == TrailingSidebarTab.AiChat;
        foreach (AppBarToggleButton button in TrailingSidebarTabButtons())
        {
            ApplyToolbarToggleVisual(button, button.IsChecked == true);
        }

        CanvasPreferencesPanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Preferences
            ? Visibility.Visible : Visibility.Collapsed;
        CanvasSearchPanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Search
            ? Visibility.Visible : Visibility.Collapsed;
        CanvasLibrariesPanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Library
            ? Visibility.Visible : Visibility.Collapsed;
        CanvasHistoryPanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.History
            ? Visibility.Visible : Visibility.Collapsed;
        CanvasPresentationPanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Presentation && subscriptionEntitlements.CanUsePresentation
            ? Visibility.Visible : Visibility.Collapsed;
        PresentationUpgradePanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Presentation && !subscriptionEntitlements.CanUsePresentation
            ? Visibility.Visible : Visibility.Collapsed;
        CanvasAiChatWelcomePanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.AiChat && !aiChatStarted
            ? Visibility.Visible : Visibility.Collapsed;
        CanvasAiChatPanel.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.AiChat && aiChatStarted && aiChatWindow is null ? Visibility.Visible : Visibility.Collapsed;

        TrailingSidebarTitle.Text = activeTrailingSidebarTab switch
        {
            TrailingSidebarTab.Preferences => AppText.Get("CanvasPreferences_0e8cf26"),
            TrailingSidebarTab.Search => AppText.Get("Search"),
            TrailingSidebarTab.Library => AppText.Get("Libraries_62ef6fd"),
            TrailingSidebarTab.History => AppText.Get("FileHistory"),
            TrailingSidebarTab.Presentation => AppText.Get("Presentation_5d5ee15"),
            TrailingSidebarTab.AiChat => AppText.Get("AIChat_fe98f42"),
            _ => throw new ArgumentOutOfRangeException(),
        };

        LibraryOptionsHeaderButton.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Library
            ? Visibility.Visible : Visibility.Collapsed;
        PresentationStartHeaderButton.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.Presentation && subscriptionEntitlements.CanUsePresentation
            ? Visibility.Visible : Visibility.Collapsed;
        AiChatIslandHeaderButton.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.AiChat
            ? Visibility.Visible : Visibility.Collapsed;
        AiChatMoreHeaderButton.Visibility = activeTrailingSidebarTab == TrailingSidebarTab.AiChat
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateCanvasLibraryHeader();
        UpdatePresentationHeader();
        QueueLibraryPreviews();
        QueueHistoryPreviews();

        appliedCanvasToolbarLayout = null;
        QueueCanvasToolbarLayout();
    }

    private IEnumerable<AppBarToggleButton> TrailingSidebarTabButtons()
    {
        yield return CanvasPreferencesTabButton;
        yield return CanvasSearchTabButton;
        yield return CanvasLibraryTabButton;
        yield return CanvasHistoryTabButton;
        yield return CanvasPresentationTabButton;
        yield return CanvasAiChatTabButton;
    }

    private void TrailingSidebarResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double width = Math.Clamp(
            trailingSidebarWidth - e.HorizontalChange,
            TrailingSidebarMinimumWidth,
            TrailingSidebarMaximumWidth);
        trailingSidebarWidth = width;
        CompleteTrailingSidebarAnimation();
    }

    private void TrailingSidebarResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        preferencesService.SetTrailingSidebarWidth(trailingSidebarWidth);
    }

    private static bool TryParseTrailingSidebarTab(string tag, out TrailingSidebarTab tab)
    {
        tab = tag switch
        {
            "preferences" => TrailingSidebarTab.Preferences,
            "search" => TrailingSidebarTab.Search,
            "library" => TrailingSidebarTab.Library,
            "history" => TrailingSidebarTab.History,
            "presentation" => TrailingSidebarTab.Presentation,
            "aiChat" => TrailingSidebarTab.AiChat,
            _ => (TrailingSidebarTab)(-1),
        };
        return Enum.IsDefined(tab);
    }

    private void CanvasSearchKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        if (currentPage != MainPage.Canvas)
        {
            return;
        }

        args.Handled = true;
        OpenCanvasSearch();
    }

    private void OpenCanvasSearch()
    {
        if (!isTrailingSidebarOpen ||
            activeTrailingSidebarTab != TrailingSidebarTab.Search)
        {
            ToggleTrailingSidebar(TrailingSidebarTab.Search);
        }
        else
        {
            CanvasSearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void CanvasBackgroundButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string color })
        {
            UpdateCanvasBackgroundSelection(color);
            SendCanvasPreferences(new Dictionary<string, object?>
            {
                ["viewBackgroundColor"] = color,
            });
        }
    }

    private void CanvasPreferencesPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        CanvasPreferencesContent.Width = Math.Max(0, e.NewSize.Width - 32);
    }

    private void CanvasBackgroundColorPicker_ColorChanged(
        ColorPicker sender,
        ColorChangedEventArgs e)
    {
        if (isApplyingCanvasBackgroundColor)
        {
            return;
        }

        string color = $"#{e.NewColor.R:x2}{e.NewColor.G:x2}{e.NewColor.B:x2}";
        UpdateCanvasBackgroundSelection(color);
        SendCanvasPreferences(new Dictionary<string, object?>
        {
            ["viewBackgroundColor"] = color,
        });
    }

    private void CanvasSelectionModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (isApplyingCanvasPreferences || sender is not ToggleButton { Tag: string mode })
        {
            return;
        }

        UpdateCanvasSelectionMode(mode);
        SendCanvasPreferences(new Dictionary<string, object?>
        {
            ["boxSelectionMode"] = mode,
        });
    }

    private void CanvasToolLockSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (isApplyingCanvasPreferences || canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }
        canvasHost.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
    }

    private void CanvasPreferenceToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (isApplyingCanvasPreferences || sender is not ToggleSwitch { Tag: string key } toggle)
        {
            return;
        }

        object value = key == "bindingPreference"
            ? toggle.IsOn ? "enabled" : "disabled"
            : toggle.IsOn;
        SendCanvasPreferences(new Dictionary<string, object?> { [key] = value });
    }

    private void RequestCanvasPreferences()
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }
        canvasHost.Send(BridgeMessage.Create(BridgeEvents.RequestCanvasPreferences, new { }));
    }

    private void RefreshTrailingSidebarForLoadedDocument()
    {
        ResetPresentationSession();
        pendingCanvasSearchMessageId = null;
        canvasSearchResults.Clear();
        selectedCanvasSearchIndex = -1;
        UpdateCanvasSearchSelectionText();
        if (!isTrailingSidebarOpen)
        {
            return;
        }
        if (activeTrailingSidebarTab == TrailingSidebarTab.Preferences)
        {
            RequestCanvasPreferences();
            ApplyCanvasDrawingSettingsPresentation();
        }
        else if (activeTrailingSidebarTab == TrailingSidebarTab.Search &&
            !string.IsNullOrWhiteSpace(CanvasSearchBox.Text))
        {
            SendCanvasSearch();
        }
    }

    private void SendCanvasPreferences(IReadOnlyDictionary<string, object?> preferences)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }
        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.SetCanvasPreferences,
            new { preferences }));
    }

    private void HandleCanvasPreferencesChanged(BridgeMessage message)
    {
        if (!message.Payload.TryGetProperty("preferences", out JsonElement preferences) ||
            preferences.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        isApplyingCanvasPreferences = true;
        try
        {
            ApplyBooleanPreference(preferences, "objectsSnapModeEnabled", CanvasObjectsSnapSwitch);
            ApplyBooleanPreference(preferences, "gridModeEnabled", CanvasGridSwitch);
            ApplyBooleanPreference(preferences, "zenModeEnabled", CanvasZenSwitch);
            ApplyBooleanPreference(preferences, "viewModeEnabled", CanvasViewModeSwitch);
            ApplyBooleanPreference(preferences, "stats", CanvasStatsSwitch);
            ApplyBooleanPreference(preferences, "isMidpointSnappingEnabled", CanvasMidpointSwitch);
            if (preferences.TryGetProperty("bindingPreference", out JsonElement binding) &&
                binding.ValueKind == JsonValueKind.String)
            {
                CanvasBindingSwitch.IsOn = binding.GetString() != "disabled";
            }
            if (preferences.TryGetProperty("boxSelectionMode", out JsonElement selection) &&
                selection.ValueKind == JsonValueKind.String)
            {
                UpdateCanvasSelectionMode(selection.GetString() == "overlap" ? "overlap" : "contain");
            }
            if (preferences.TryGetProperty("viewBackgroundColor", out JsonElement background) &&
                background.ValueKind == JsonValueKind.String &&
                background.GetString() is string color)
            {
                UpdateCanvasBackgroundSelection(color);
            }
        }
        finally
        {
            isApplyingCanvasPreferences = false;
        }
    }

    private static void ApplyBooleanPreference(
        JsonElement preferences,
        string key,
        ToggleSwitch toggle)
    {
        if (preferences.TryGetProperty(key, out JsonElement value) &&
            value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            toggle.IsOn = value.GetBoolean();
        }
    }

    private void UpdateCanvasSelectionMode(string mode)
    {
        CanvasSelectionContainButton.IsChecked = mode != "overlap";
        CanvasSelectionOverlapButton.IsChecked = mode == "overlap";
    }

    private void UpdateCanvasBackgroundSelection(string selectedColor)
    {
        foreach (ToggleButton button in CanvasBackgroundButtons())
        {
            button.IsChecked = string.Equals(
                button.Tag as string,
                selectedColor,
                StringComparison.OrdinalIgnoreCase);
        }

        if (TryParseHexColor(selectedColor) is not Windows.UI.Color color)
        {
            return;
        }

        CanvasBackgroundCustomSwatch.Background = new SolidColorBrush(color);
        isApplyingCanvasBackgroundColor = true;
        try
        {
            CanvasBackgroundColorPicker.Color = color;
        }
        finally
        {
            isApplyingCanvasBackgroundColor = false;
        }
    }

    private static Windows.UI.Color? TryParseHexColor(string value)
    {
        if (value.Length != 7 || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            return null;
        }

        return Microsoft.UI.ColorHelper.FromArgb(
            255,
            (byte)(rgb >> 16),
            (byte)(rgb >> 8),
            (byte)rgb);
    }

    private IEnumerable<ToggleButton> CanvasBackgroundButtons()
    {
        yield return CanvasBackgroundWhiteButton;
        yield return CanvasBackgroundSlateButton;
        yield return CanvasBackgroundBlueButton;
        yield return CanvasBackgroundYellowButton;
        yield return CanvasBackgroundBronzeButton;
    }

    private void CanvasDrawingPreferencesSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (isApplyingCanvasDrawingSettings)
        {
            return;
        }

        if (CanvasDrawingPreferencesSwitch.IsOn)
        {
            customizeCanvasDrawingSettingsOverride = true;
            UpdateCanvasDrawingPreferencesPresentation();
            return;
        }

        customizeCanvasDrawingSettingsOverride = false;
        ApplyCanvasDrawingSettings(CreateGlobalDrawingSettings(), sendToCanvas: true);
    }

    private void CanvasDrawingSettingsPanel_SettingsChanged(
        object sender,
        DrawingSettingsChangedEventArgs e)
    {
        if (isApplyingCanvasDrawingSettings || !CanvasDrawingPreferencesSwitch.IsOn)
        {
            return;
        }

        customizeCanvasDrawingSettingsOverride = true;
        currentCanvasDrawingSettings = CreateEffectiveDrawingSettings(e.Settings);
        UpdateCanvasDrawingPreferencesPresentation();
        SendCanvasDrawingSettings(currentCanvasDrawingSettings);
    }

    private void RefreshCanvasDrawingSettingsFromDocument()
    {
        JsonObject? fileSettings = null;
        if (currentDocumentBase?.Root.TryGetProperty("appState", out JsonElement appState) == true &&
            appState.ValueKind == JsonValueKind.Object)
        {
            fileSettings = JsonNode.Parse(appState.GetRawText())?.AsObject();
        }

        customizeCanvasDrawingSettingsOverride = false;
        ApplyCanvasDrawingSettings(
            CreateEffectiveDrawingSettings(fileSettings),
            sendToCanvas: true);
    }

    private void HandleCanvasDrawingSettingsChanged(BridgeMessage message, CanvasSession session)
    {
        if (!message.Payload.TryGetProperty("settings", out JsonElement settings) ||
            settings.ValueKind != JsonValueKind.Object ||
            JsonNode.Parse(settings.GetRawText()) is not JsonObject settingsObject)
        {
            return;
        }

        JsonObject updated = (JsonObject)session.DrawingSettings.DeepClone();
        foreach ((string key, JsonNode? value) in AppPreferences.SelectDrawingSettings(settingsObject))
        {
            updated[key] = value?.DeepClone();
        }
        updated.Remove("currentItemStrokeWidth");
        session.DrawingSettings = AppPreferences.SelectDrawingSettings(updated);
        if (ReferenceEquals(activeCanvasSession, session)) ApplyCanvasDrawingSettingsPresentation();
    }

    private void ApplyCanvasDrawingSettings(JsonObject settings, bool sendToCanvas)
    {
        currentCanvasDrawingSettings = AppPreferences.SelectDrawingSettings(settings);
        ApplyCanvasDrawingSettingsPresentation();
        if (sendToCanvas)
        {
            SendCanvasDrawingSettings(currentCanvasDrawingSettings);
        }
    }

    private void ApplyCanvasDrawingSettingsPresentation()
    {
        isApplyingCanvasDrawingSettings = true;
        try
        {
            CanvasDrawingSettingsPanel.SetSettings(currentCanvasDrawingSettings);
            UpdateCanvasDrawingPreferencesPresentation();
        }
        finally
        {
            isApplyingCanvasDrawingSettings = false;
        }
    }

    private void UpdateCanvasDrawingPreferencesPresentation()
    {
        bool isCustomizing = customizeCanvasDrawingSettingsOverride ||
            !JsonNode.DeepEquals(currentCanvasDrawingSettings, CreateGlobalDrawingSettings());
        CanvasDrawingPreferencesSwitch.IsOn = isCustomizing;
        CanvasDrawingPreferencesDescription.Text = isCustomizing
            ? AppText.Get("UsingDrawingPreferencesCustomizedFor_237690a")
            : AppText.Get("FollowingTheGlobalDefaultsFrom_74d8481");
        CanvasDrawingSettingsPanel.IsEnabled = isCustomizing;
        CanvasDrawingSettingsPanel.Opacity = isCustomizing ? 1 : 0.55;
    }

    private JsonObject CreateGlobalDrawingSettings()
    {
        JsonObject state = JsonNode.Parse(
            preferencesService.Preferences.CreateInitialAppState().GetRawText())?.AsObject() ?? new();
        JsonObject settings = AppPreferences.SelectDrawingSettings(state);
        settings.Remove("currentItemStrokeWidth");
        return settings;
    }

    private JsonObject CreateEffectiveDrawingSettings(JsonObject? overrides)
    {
        JsonObject effective = CreateGlobalDrawingSettings();
        if (overrides is not null)
        {
            foreach ((string key, JsonNode? value) in AppPreferences.SelectDrawingSettings(overrides))
            {
                effective[key] = value?.DeepClone();
            }
        }
        effective.Remove("currentItemStrokeWidth");
        return effective;
    }

    private void RefreshCanvasDrawingSettingsForGlobalPreferences()
    {
        bool wasFollowingGlobal = !customizeCanvasDrawingSettingsOverride &&
            JsonNode.DeepEquals(currentCanvasDrawingSettings, appliedGlobalDrawingSettings);
        appliedGlobalDrawingSettings = CreateGlobalDrawingSettings();
        if (wasFollowingGlobal && currentDocumentBase is not null)
        {
            ApplyCanvasDrawingSettings(
                (JsonObject)appliedGlobalDrawingSettings.DeepClone(),
                sendToCanvas: true);
        }
        else
        {
            ApplyCanvasDrawingSettingsPresentation();
        }
    }

    private void SendCanvasDrawingSettings(JsonObject settings)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.SetDrawingSettings,
            new { settings }));
    }

    private void CanvasSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        canvasSearchDebounceTimer?.Stop();
        string query = CanvasSearchBox.Text.Trim();
        if (query.Length == 0)
        {
            pendingCanvasSearchMessageId = null;
            canvasSearchResults.Clear();
            selectedCanvasSearchIndex = -1;
            CanvasSearchCountText.Text = "0 / 0";
            ClearCanvasSearchHighlights();
            return;
        }

        canvasSearchDebounceTimer ??= CreateCanvasSearchDebounceTimer();
        canvasSearchDebounceTimer.Start();
    }

    private DispatcherTimer CreateCanvasSearchDebounceTimer()
    {
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            SendCanvasSearch();
        };
        return timer;
    }

    private void CanvasSearchCaseButton_Click(object sender, RoutedEventArgs e)
    {
        canvasSearchCaseSensitive = !canvasSearchCaseSensitive;
        ApplyCanvasSearchCasePresentation();
        if (!string.IsNullOrWhiteSpace(CanvasSearchBox.Text))
        {
            canvasSearchDebounceTimer?.Stop();
            SendCanvasSearch();
        }
    }

    private void ApplyCanvasSearchCasePresentation()
    {
        CanvasSearchCaseButton.Background = canvasSearchCaseSensitive
            ? (Brush)CanvasSearchPanel.Resources["CanvasSearchOptionCheckedBackgroundBrush"]
            : (Brush)CanvasSearchPanel.Resources["CanvasSearchOptionUncheckedBackgroundBrush"];
        CanvasSearchCaseButton.BorderBrush = canvasSearchCaseSensitive
            ? (Brush)CanvasSearchPanel.Resources["CanvasSearchOptionCheckedBorderBrush"]
            : (Brush)CanvasSearchPanel.Resources["CanvasSearchOptionUncheckedBorderBrush"];
        CanvasSearchCaseButton.Foreground = (Brush)CanvasSearchPanel.Resources[
            canvasSearchCaseSensitive
                ? "CanvasSearchOptionCheckedForegroundBrush"
                : "CanvasSearchOptionUncheckedForegroundBrush"];
        ToolTipService.SetToolTip(
            CanvasSearchCaseButton,
            canvasSearchCaseSensitive ? AppText.Get("CaseSensitiveOn_dfba78e") : AppText.Get("CaseSensitiveOff_5c07fd5"));
    }

    private void SendCanvasSearch()
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady ||
            string.IsNullOrWhiteSpace(CanvasSearchBox.Text))
        {
            return;
        }

        BridgeMessage request = BridgeMessage.Create(BridgeEvents.Search, new
        {
            query = CanvasSearchBox.Text.Trim(),
            caseSensitive = canvasSearchCaseSensitive,
        });
        pendingCanvasSearchMessageId = request.MessageId;
        canvasHost.Send(request);
    }

    private void HandleCanvasSearchResults(BridgeMessage message)
    {
        if (!string.Equals(message.CorrelationId, pendingCanvasSearchMessageId, StringComparison.Ordinal) ||
            !message.Payload.TryGetProperty("results", out JsonElement results) ||
            results.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        canvasSearchResults.Clear();
        foreach (JsonElement result in results.EnumerateArray())
        {
            if (!result.TryGetProperty("elementId", out JsonElement id) ||
                id.GetString() is not { Length: > 0 } elementId)
            {
                continue;
            }

            string elementType = result.TryGetProperty("elementType", out JsonElement type)
                ? type.GetString() ?? "text" : "text";
            string previewText = result.TryGetProperty("preview", out JsonElement preview) &&
                preview.ValueKind == JsonValueKind.Object &&
                preview.TryGetProperty("text", out JsonElement text)
                ? text.GetString() ?? string.Empty : string.Empty;
            int matchIndex = result.TryGetProperty("matchIndex", out JsonElement index) &&
                index.TryGetInt32(out int parsedIndex) ? parsedIndex : 0;
            canvasSearchResults.Add(new CanvasSearchResultItem(
                elementId,
                elementType,
                matchIndex,
                previewText));
        }
        selectedCanvasSearchIndex = -1;
        CanvasSearchResultsList.SelectedIndex = -1;
        UpdateCanvasSearchSelectionText();
    }

    private void CanvasSearchResultsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CanvasSearchResultItem item)
        {
            selectedCanvasSearchIndex = canvasSearchResults.IndexOf(item);
            FocusCanvasSearchResult(item);
            UpdateCanvasSearchSelectionText();
        }
    }

    private void CanvasSearchPreviousButton_Click(object sender, RoutedEventArgs e)
    {
        MoveCanvasSearchSelection(-1);
    }

    private void CanvasSearchNextButton_Click(object sender, RoutedEventArgs e)
    {
        MoveCanvasSearchSelection(1);
    }

    private void MoveCanvasSearchSelection(int delta)
    {
        if (canvasSearchResults.Count == 0)
        {
            return;
        }
        selectedCanvasSearchIndex = selectedCanvasSearchIndex < 0
            ? delta < 0 ? canvasSearchResults.Count - 1 : 0
            : (selectedCanvasSearchIndex + delta + canvasSearchResults.Count) % canvasSearchResults.Count;
        CanvasSearchResultsList.SelectedIndex = selectedCanvasSearchIndex;
        CanvasSearchResultsList.ScrollIntoView(canvasSearchResults[selectedCanvasSearchIndex]);
        FocusCanvasSearchResult(canvasSearchResults[selectedCanvasSearchIndex]);
        UpdateCanvasSearchSelectionText();
    }

    private void FocusCanvasSearchResult(CanvasSearchResultItem item)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }
        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.FocusSearchResult,
            new { elementId = item.ElementId }));
    }

    private void CanvasSearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        CanvasSearchBox.Text = string.Empty;
        CanvasSearchBox.Focus(FocusState.Programmatic);
    }

    private void ClearCanvasSearchHighlights()
    {
        if (canvasHost is not null && ViewModel.IsCanvasReady)
        {
            canvasHost.Send(BridgeMessage.Create(BridgeEvents.ClearSearch, new { }));
        }
    }

    private void UpdateCanvasSearchSelectionText()
    {
        CanvasSearchCountText.Text = selectedCanvasSearchIndex >= 0
            ? $"{selectedCanvasSearchIndex + 1} / {canvasSearchResults.Count}"
            : $"0 / {canvasSearchResults.Count}";
    }
}

public sealed record CanvasSearchResultItem(
    string ElementId,
    string ElementType,
    int MatchIndex,
    string PreviewText)
{
    public string IconGlyph => ElementType == "frame" ? "\uE7FB" : "\uE8D2";
}
