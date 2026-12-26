using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Storage.AI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const string ByokVault = AppProfile.Name + ".AI.BYOK";
    private const string BasicByok = "basicBYOK";
    private const string OptimizedByok = "optimizedBYOK";
    private readonly HttpClient byokHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(60) };

    private AiByokProfile? SelectedByokProfile =>
        (preferencesService.Preferences.AiByokProfiles ?? []).FirstOrDefault(
            profile => profile.Id == preferencesService.Preferences.SelectedAiByokProfile);

    private string ByokKey(string id)
    {
        try
        {
            var credential = recoveryVault.Retrieve(ByokVault, id);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (System.Runtime.InteropServices.COMException) { throw new IOException(AppText.Get("ByokMissingKey")); }
    }

    private static AiConversationRoute ByokRoute(AiByokProfile profile, string mode) =>
        new(mode, profile.Id, new AiByokConfiguration(profile).Endpoint.AbsoluteUri, profile.Provider,
            SchemeId: mode == OptimizedByok ? ChatSchemeId : null);

    private AiByokProfile RequireByokProfile(AiConversationRoute route)
    {
        var profile = (preferencesService.Preferences.AiByokProfiles ?? []).FirstOrDefault(item => item.Id == route.ConnectionId);
        if (profile is null || ByokRoute(profile, route.Mode) != route)
            throw new IOException("This conversation belongs to a different provider connection. Restore it or start a new conversation.");
        return profile;
    }

    private Task StartByokAsync(AiByokProfile profile) => RunAiStartupAsync(async token =>
    {
        _ = ByokKey(profile.Id);
        _ = new AiByokConfiguration(profile).ResolveModel(profile.Model);
        if (preferencesService.Preferences.AiOptimizedByok) await RequireOptimizedByokAsync();
        await aiRunning;
        if (isDisposed || systemSessionLocked || !aiRunning.IsCompleted) return;
        token.ThrowIfCancellationRequested();
        CanvasAiChatPanel.SetModels([profile.Model], profile.Model);
        aiChatStarted = true;
        aiCredits = null;
        NewAiConversation();
        await RefreshAiHistoryAsync();
        UpdateTrailingSidebarPresentation();
    }, replacePending: true);

    private Task RequireOptimizedByokAsync()
    {
        if (!PrivateServiceConfiguration.AiConfigured || !subscriptionEntitlements.CanUseOptimizedByokServices)
            throw new UnauthorizedAccessException("Optimized BYOK requires an eligible plan and an AI account.");
        return StartAiServiceOnlyAsync();
    }

    private async Task ChangeByokIntegrationAsync(bool optimized)
    {
        if (!aiRunning.IsCompleted || SelectedByokProfile is not { } profile ||
            optimized == preferencesService.Preferences.AiOptimizedByok) return;
        if (optimized)
        {
            if (!subscriptionEntitlements.CanUseOptimizedByokServices)
            {
                await ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.OptimizedByok);
                return;
            }
            await RequireOptimizedByokAsync();
            if (!await ShowCloudFormAsync("Enable Optimized BYOK",
                SettingsFormLayout.Text("ExcalidrawZ's AI service forwards your API key and AI content to the configured provider. Your provider bills model usage. Platform services may also use ExcalidrawZ credits."),
                AppText.Get("Enable_5342e09"))) return;
            await EnsureManagedAiAccountAsync();
        }
        if (SelectedByokProfile?.Id != profile.Id) return;
        preferencesService.Preferences.AiOptimizedByok = optimized;
        await preferencesService.SaveAsync();
        await StartByokAsync(profile);
    }

    private async Task ConfigureBasicByokAsync()
    {
        if (!PrivateServiceConfiguration.BasicByokConfigured || !aiRunning.IsCompleted || RootGrid.XamlRoot is not { } root) return;
        var preferences = preferencesService.Preferences;
        var profiles = preferences.AiByokProfiles ?? [];
        ComboBox connections = new() { Header = AppText.Get("ByokConnectionsTitle"), HorizontalAlignment = HorizontalAlignment.Stretch };
        connections.Items.Add(new ComboBoxItem { Content = AppText.Get("ByokAddConnection") });
        foreach (var saved in profiles) connections.Items.Add(new ComboBoxItem { Content = saved.Name, Tag = saved });
        ComboBox providers = new() { Header = AppText.Get("ByokProvider"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var preset in AiByokPreset.All) providers.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset });
        providers.Items.Add(new ComboBoxItem { Content = AppText.Get("ByokCustomConnection") });
        TextBox name = new() { Header = AppText.Get("ByokConnectionName") };
        TextBox endpoint = new() { Header = AppText.Get("ByokBaseUrl"), PlaceholderText = "https://example.com/v1/" };
        PasswordBox key = new() { Header = AppText.Get("ByokKeyPlaceholder") };
        TextBox model = new() { Header = AppText.Get("Model_5e2c614") };
        ComboBox searchAdapter = new() { Header = AppText.Get("AiSearchCompatibility"), HorizontalAlignment = HorizontalAlignment.Stretch };
        searchAdapter.Items.Add(new ComboBoxItem { Content = AppText.Get("NoMargins") });
        foreach (var (label, id) in AiByokConfiguration.SearchAdapters)
            searchAdapter.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        ToggleSwitch webSearch = new() { Header = AppText.Get("AiProviderSearch") };
        TextBlock searchHelp = SettingsFormLayout.Text(AppText.Get("AiSearchBilling"));
        ComboBox discovered = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch };
        Button discover = new() { Content = AppText.Get("ByokModelDiscoveryEnabled") };
        InfoBar error = new() { Severity = InfoBarSeverity.Error };
        AiByokProfile? current = null;
        AiByokProfile? removed = null;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(SettingsFormLayout.Text(AppText.Get("ByokDirectConsentData")));
        panel.Children.Add(SettingsFormLayout.Text(AppText.Get("ByokDirectNoCredits")));
        foreach (var field in new FrameworkElement[] { connections, name, providers, endpoint, key, model, discover, discovered, searchAdapter, webSearch, searchHelp, error }) panel.Children.Add(field);
        ContentDialog dialog = new()
        {
            XamlRoot = root, Title = AppText.Get("AiBasicByok"), Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = AppText.Get("Save"), SecondaryButtonText = AppText.Get("Remove_c3812fc"), CloseButtonText = AppText.Get("Cancel"),
        };
        DialogButtonRoles.Apply(dialog);
        string ProviderId() => ((providers.SelectedItem as ComboBoxItem)?.Tag as AiByokPreset)?.Id ?? "custom";
        string? ChosenAdapter() => (searchAdapter.SelectedItem as ComboBoxItem)?.Tag as string;
        void UpdateSearch()
        {
            searchAdapter.Visibility = ProviderId() == "custom" ? Visibility.Visible : Visibility.Collapsed;
            bool supported = AiByokConfiguration.ResolveSearchAdapter(ProviderId(), ChosenAdapter()) is not null;
            webSearch.Visibility = searchHelp.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
            if (!supported) webSearch.IsOn = false;
        }
        searchAdapter.SelectionChanged += (_, _) => UpdateSearch();
        providers.SelectionChanged += (_, _) =>
        {
            var preset = (providers.SelectedItem as ComboBoxItem)?.Tag as AiByokPreset;
            endpoint.IsReadOnly = current is not null || preset is not null;
            endpoint.Text = current?.BaseUrl ?? preset?.BaseUrl ?? "";
            discovered.Visibility = Visibility.Collapsed;
            UpdateSearch();
        };
        connections.SelectionChanged += (_, _) =>
        {
            current = (connections.SelectedItem as ComboBoxItem)?.Tag as AiByokProfile;
            name.Text = current?.Name ?? ""; key.Password = ""; model.Text = current?.Model ?? "";
            providers.IsEnabled = current is null;
            int index = AiByokPreset.All.ToList().FindIndex(preset => preset.Id == current?.Provider);
            providers.SelectedIndex = current is null ? 0 : index >= 0 ? index : providers.Items.Count - 1;
            endpoint.IsReadOnly = current is not null || providers.SelectedIndex != providers.Items.Count - 1;
            endpoint.Text = current?.BaseUrl ?? ((providers.SelectedItem as ComboBoxItem)?.Tag as AiByokPreset)?.BaseUrl ?? "";
            dialog.IsSecondaryButtonEnabled = current is not null;
            searchAdapter.SelectedItem = searchAdapter.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (item.Tag as string) == current?.WebSearchAdapter);
            UpdateSearch();
            webSearch.IsOn = current?.WebSearchEnabled == true && webSearch.Visibility == Visibility.Visible;
            discovered.Visibility = Visibility.Collapsed; error.IsOpen = false;
        };
        connections.SelectedIndex = SelectedByokProfile is { } active ? Array.FindIndex(profiles, profile => profile.Id == active.Id) + 1 : 0;

        AiByokProfile Draft() => new(current?.Id ?? Guid.NewGuid().ToString("N"), name.Text.Trim(),
            ProviderId(), endpoint.Text.Trim(), model.Text.Trim(), webSearch.IsOn, ProviderId() == "custom" ? ChosenAdapter() : null);
        string Credential() => !string.IsNullOrWhiteSpace(key.Password) ? key.Password.Trim() : current is { } saved ? ByokKey(saved.Id) : "";
        using CancellationTokenSource closed = new();
        discovered.SelectionChanged += (_, _) => { if (discovered.SelectedItem is string id) model.Text = id; };
        discover.Click += async (_, _) =>
        {
            discover.IsEnabled = false; dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
            connections.IsEnabled = providers.IsEnabled = false;
            try
            {
                var choices = await new AiByokClient(byokHttp, new AiByokConfiguration(Draft())).ListModelsAsync(Credential(), closed.Token);
                if (closed.IsCancellationRequested) return;
                discovered.ItemsSource = choices; discovered.Visibility = Visibility.Visible; error.IsOpen = false;
            }
            catch (Exception exception)
            {
                if (!closed.IsCancellationRequested) { error.Message = exception.Message; error.IsOpen = true; }
            }
            finally
            {
                discover.IsEnabled = dialog.IsPrimaryButtonEnabled = connections.IsEnabled = true;
                providers.IsEnabled = current is null; dialog.IsSecondaryButtonEnabled = current is not null;
            }
        };

        AiByokProfile? selected = null;
        string? newKey = null;
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            try
            {
                AiByokProfile candidate = Draft();
                var config = new AiByokConfiguration(candidate);
                _ = config.ResolveModel(candidate.Model);
                string secret = AiByokConfiguration.ValidateKey(Credential());
                string title = candidate.Name.Length == 0 ? config.Preset?.Name ?? config.Endpoint.Host : candidate.Name;
                selected = candidate with { Name = title, BaseUrl = config.Endpoint.AbsoluteUri };
                newKey = string.IsNullOrWhiteSpace(key.Password) ? null : secret;
            }
            catch (Exception exception) { selected = null; error.Message = exception.Message; error.IsOpen = true; args.Cancel = true; }
        };
        dialog.SecondaryButtonClick += (_, _) => removed = current;
        ContentDialogResult action = await dialog.ShowAsync();
        await closed.CancelAsync();
        key.Password = "";
        if (action == ContentDialogResult.Primary && selected is not null)
        {
            string? originalSelection = preferences.SelectedAiByokProfile;
            bool originalMode = preferences.AiOptimizedByok;
            PasswordCredential? previousKey = null;
            if (newKey is not null)
            {
                try { previousKey = recoveryVault.Retrieve(ByokVault, selected.Id); previousKey.RetrievePassword(); }
                catch (System.Runtime.InteropServices.COMException) { previousKey = null; }
                recoveryVault.Add(new PasswordCredential(ByokVault, selected.Id, newKey));
            }
            preferences.AiByokProfiles = profiles.Where(profile => profile.Id != selected.Id).Append(selected).ToArray();
            if (preferences.SelectedAiByokProfile != selected.Id) preferences.AiOptimizedByok = false;
            preferences.SelectedAiByokProfile = selected.Id;
            await preferencesService.SaveAsync();
            if (preferencesService.ErrorMessage is { } errorMessage)
            {
                preferences.AiByokProfiles = profiles;
                preferences.SelectedAiByokProfile = originalSelection;
                preferences.AiOptimizedByok = originalMode;
                if (newKey is not null)
                {
                    if (previousKey is null) recoveryVault.Remove(recoveryVault.Retrieve(ByokVault, selected.Id));
                    else recoveryVault.Add(previousKey);
                }
                throw new IOException(errorMessage);
            }
            var mode = preferences.AiOptimizedByok ? OptimizedByok : BasicByok;
            if (aiChatStarted && aiConversation?.Route == ByokRoute(selected, mode)) UpdateAiImageCapability();
            else await StartByokAsync(selected);
        }
        else if (action == ContentDialogResult.Secondary && removed is not null &&
            await ConfirmDestructiveActionAsync(AppText.Get("ByokRemoveConnection"), removed.Name, AppText.Get("Remove_c3812fc")))
        {
            string? originalSelection = preferences.SelectedAiByokProfile;
            bool originalMode = preferences.AiOptimizedByok;
            preferences.AiByokProfiles = profiles.Where(profile => profile.Id != removed.Id).ToArray();
            bool wasSelected = originalSelection == removed.Id;
            if (wasSelected) { preferences.SelectedAiByokProfile = null; preferences.AiOptimizedByok = false; }
            await preferencesService.SaveAsync();
            if (preferencesService.ErrorMessage is { } errorMessage)
            {
                preferences.AiByokProfiles = profiles;
                preferences.SelectedAiByokProfile = originalSelection;
                preferences.AiOptimizedByok = originalMode;
                throw new IOException(errorMessage);
            }
            try { recoveryVault.Remove(recoveryVault.Retrieve(ByokVault, removed.Id)); }
            catch (System.Runtime.InteropServices.COMException) { }
            if (wasSelected) await StopAiChatAsync();
        }
    }

    private static JsonObject BasicByokPrompt() => new()
    {
        ["role"] = "system",
        ["content"] = """
            You are ExcalidrawZ's basic canvas assistant. Reply in the user's language.
            Use native local tools to inspect and edit the canvas. Call read_me before drawing to read
            the shared Basic MCP element guide. Its drawing examples apply to adjust_elements with
            {"ops":[{"op":"add","elements":[...]}]}; MCP-only tool names and pseudo-elements are not available here.
            Respect file access, tool approvals and proposal-canvas instructions. Do not claim a change
            succeeded before the tool succeeds. ExcalidrawZ's platform search, fetch and server agents
            are not part of Basic mode. This does not restrict search supplied by the model provider;
            follow the current request's provider capabilities separately from the local drawing tools.
            """,
    };
}
