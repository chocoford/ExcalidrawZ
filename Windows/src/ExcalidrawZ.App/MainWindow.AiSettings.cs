using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Security.Credentials;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private AISettingsView CreateAiSettings()
    {
        AISettingsView? page = null;
        page = new(PrivateServiceConfiguration.AiConfigured, aiChatStarted && SelectedByokProfile is null,
            ChangeAiServiceAsync, CreateAiUsageSettings, CreateAiModelSettings, CreateMcpSettings,
            () => CreateAiAccountSettings(async () =>
            {
                await ChangeAiServiceAsync(false);
                lock (aiAccountSync)
                {
                    aiAccountGeneration++;
                    try { var vault = new PasswordVault(); vault.Remove(vault.Retrieve(ManagedAiVaultResource, "account")); }
                    catch (System.Runtime.InteropServices.COMException) { }
                }
                page!.SetServiceEnabled(false);
            }), PrivateServiceConfiguration.BasicByokConfigured ? ConfigureBasicByokAsync : null, () => SelectedByokProfile is not null,
            PrivateServiceConfiguration.AiConfigured ? CreateByokIntegrationSettings : null, ChangeByokIntegrationAsync);
        return page;
    }

    private async Task<bool> ChangeAiServiceAsync(bool enabled)
    {
        if (!enabled)
        {
            await StopAiChatAsync();
            if (SelectedByokProfile is not null)
            {
                preferencesService.Preferences.SelectedAiByokProfile = null;
                await preferencesService.SaveAsync();
            }
            UpdateTrailingSidebarPresentation(); return false;
        }
        if (!PrivateServiceConfiguration.AiConfigured) return false;
        if (!await ShowCloudFormAsync(AppText.Get("EnableExcalidrawZAI_ae7aa20"), SettingsFormLayout.Text(AppText.Get("AIRequestsAreProcessedOnline_9a63c5e")), AppText.Get("Enable_5342e09"))) return aiChatStarted;
        await StartAiChatAsync(); return aiChatStarted;
    }

    private async Task EnsureManagedAiAccountAsync(CancellationToken token = default)
    {
        if (PrivateServiceConfiguration.DevelopmentAiAccessToken.Length != 0) return;
        PasswordVault vault = new();
        int generation;
        lock (aiAccountSync)
        {
            generation = aiAccountGeneration;
            try { _ = vault.Retrieve(ManagedAiVaultResource, "account"); return; }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        var tokens = await AuthorizeAccountAsync(aiHttp, PrivateServiceConfiguration.AiOAuth(), "AI account", token);
        SaveManagedAiTokens(vault, tokens, generation, token);
    }

    private void SaveManagedAiTokens(PasswordVault vault, CloudTokens tokens, int generation, CancellationToken token)
    {
        lock (aiAccountSync)
        {
            token.ThrowIfCancellationRequested();
            if (generation != aiAccountGeneration) throw new OperationCanceledException("The AI account has been disconnected.");
            vault.Add(new PasswordCredential(ManagedAiVaultResource, "account", JsonSerializer.Serialize(tokens)));
        }
    }

    private Border CreateByokIntegrationSettings(Func<bool, Task> change)
    {
        ComboBox mode = new() { MinWidth = 180 };
        mode.Items.Add(AppText.Get("McpModeBasic"));
        mode.Items.Add(AppText.Get("McpModeOptimized"));
        mode.SelectedIndex = preferencesService.Preferences.AiOptimizedByok ? 1 : 0;
        mode.SelectionChanged += async (_, _) =>
        {
            mode.IsEnabled = false;
            await change(mode.SelectedIndex == 1);
        };
        return SettingsFormLayout.Row(AppText.Get("ByokIntegrationTitle"), "", mode);
    }

    private Border CreateAiModelSettings()
    {
        var models = SchemeModelOptions();
        ComboBox model = new()
        {
            ItemsSource = models, DisplayMemberPath = nameof(AIChatView.ModelOption.Name),
            SelectedItem = models.FirstOrDefault(option => option.Id == (preferencesService.Preferences.AiSchemeDefaultProfile ?? aiChatScheme?.DefaultProfileId)),
            MinWidth = 180, PlaceholderText = AppText.Get("Model_5e2c614"), IsEnabled = models.Length > 0,
        };
        model.SelectionChanged += async (_, _) =>
        {
            preferencesService.Preferences.AiSchemeDefaultProfile = (model.SelectedItem as AIChatView.ModelOption)?.Id;
            await preferencesService.SaveAsync();
        };
        return SettingsFormLayout.Row(AppText.Get("DefaultModel_3840d9d"), "", model);
    }

    private AIUsageSettingsView CreateAiUsageSettings(FrameworkElement tabs)
    {
        AIUsageSettingsView view = new(tabs, () => ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.Manual));
        CancellationTokenSource? pending = null;
        bool loading = false;
        async Task LoadAsync()
        {
            if (loading || view.IsComplete || !aiChatStarted) return;
            loading = true;
            using CancellationTokenSource cancellation = new(); pending = cancellation;
            try
            {
                await StartAiServiceOnlyAsync();
                aiCredits = await aiClient!.CreditsAsync(cancellation.Token); cancellation.Token.ThrowIfCancellationRequested();
                if (!aiChatStarted) return;
                JsonObject credits = aiCredits["data"] as JsonObject ?? aiCredits;
                if (!double.TryParse(credits["balance"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double balance) || !double.IsFinite(balance))
                    throw new IOException(AppText.Get("TheAICreditsResponseContains_0e2b945"));
                double Number(JsonNode? node) => double.TryParse(node?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : 0;
                JsonObject? periodic = credits["periodicCredits"] as JsonObject;
                DateTimeOffset? reset = DateTimeOffset.TryParse(periodic?["resetDate"]?.ToString(), out var resetDate) ? resetDate : null;
                view.SetCredits(balance, periodic is null ? null : Number(periodic["quota"]), Number(credits["purchasedCredits"]), Number(periodic?["used"]), reset);
                List<ViewModels.AIUsageTransaction> collected = [];
                int page = 1, total;
                do
                {
                    cancellation.Token.ThrowIfCancellationRequested(); if (!aiChatStarted) return;
                    var history = ViewModels.AIUsagePage.Parse(await aiClient.ActivityAsync(page, 100, cancellation.Token));
                    cancellation.Token.ThrowIfCancellationRequested();
                    total = history.TotalCount;
                    if (history.Transactions.Count == 0 && collected.Count < total) throw new IOException(AppText.Get("TheAIServiceReturnedAn_0fadb05"));
                    collected.AddRange(history.Transactions);
                    view.SetTransactions(collected.ToArray(), total, collected.Count >= total);
                    page++;
                } while (collected.Count < total);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { if (view.IsLoaded) view.ShowError(exception.Message); }
            finally { pending = null; loading = false; }
        }
        view.Loaded += async (_, _) => await LoadAsync();
        view.Unloaded += (_, _) => pending?.Cancel();
        view.RetryRequested += async () => await LoadAsync();
        return view;
    }
    private StackPanel CreateAiAccountSettings(Func<Task> signOut)
    {
        StackPanel account = SettingsFormLayout.Section(AppText.Get("Account_7e1b0d5"), "This identifier helps support look up your AI credits and requests.");
        TextBlock provider = SettingsFormLayout.Text(AppText.Get("Loading_ba3bbbe"), "SettingsCardValueStyle");
        TextBlock id = SettingsFormLayout.Text(AppText.Get("Loading_ba3bbbe"), "SettingsCardValueStyle"); id.FontFamily = new("Cascadia Mono"); id.IsTextSelectionEnabled = true;
        Grid value = new() { ColumnSpacing = 8, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, MaxWidth = 400 };
        value.Children.Add(id);
        Button copy = new() { Content = AppText.Get("Copy"), IsEnabled = false }; Grid.SetColumn(copy, 1); value.Children.Add(copy);
        account.Children.Add(new SettingsFormGroup(SettingsFormLayout.Row(AppText.Get("IdentitySource_037baf3"), "", provider), SettingsFormLayout.Row(AppText.Get("AccountID_919bb4c"), "", value)));
        InfoBar failure = new() { IsOpen = false, Severity = InfoBarSeverity.Error }; account.Children.Add(failure);
        Button retry = new() { Content = AppText.Get("Retry"), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left }; account.Children.Add(retry);
        string? accountId = null; bool loading = false;
        copy.Click += (_, _) =>
        {
            if (accountId is null) return;
            try { DataPackage data = new(); data.SetText(accountId); Clipboard.SetContent(data); copy.Content = AppText.Get("Copied_8d525e5"); }
            catch (System.Runtime.InteropServices.COMException) { failure.Message = AppText.Get("SelectTheAccountIDAnd_0d24436"); failure.IsOpen = true; }
        };
        async Task LoadAsync()
        {
            if (loading || !aiChatStarted) return;
            loading = true; retry.IsEnabled = false; failure.IsOpen = false;
            try
            {
                await StartAiServiceOnlyAsync(); JsonObject response = await aiClient!.UserInfoAsync();
                if (!aiChatStarted) return;
                JsonObject data = response["data"] as JsonObject ?? response;
                JsonObject? identity = data["identity"] as JsonObject;
                string source = identity?["provider"]?.ToString() ?? "";
                provider.Text = source switch { "anonID" => AppText.Get("Anonymous_e7a8aa2"), "device" => AppText.Get("Device_6ba0bde"), "appStore" => AppText.Get("AppStore_c4424d1"), "weixinMiniProgram" => AppText.Get("WeixinMiniProgram_447711c"), "" => AppText.Get("Unavailable_ca18449"), _ => source };
                accountId = (identity?["userId"] ?? identity?["id"])?.ToString();
                id.Text = accountId ?? "Unavailable"; copy.IsEnabled = accountId is not null; retry.Visibility = Visibility.Collapsed;
            }
            catch (Exception exception) { provider.Text = id.Text = AppText.Get("UnableToLoadAccount_fdab597"); failure.Message = exception.Message; failure.IsOpen = true; retry.Visibility = Visibility.Visible; }
            finally { loading = false; retry.IsEnabled = true; }
        }
        Button disconnect = new() { Content = AppText.Get("SignOut_48f0d3d"), HorizontalAlignment = HorizontalAlignment.Left };
        disconnect.Click += async (_, _) => await RunMenuActionAsync(AppText.Get("SignOut_48f0d3d"), signOut); account.Children.Add(disconnect);
        account.Loaded += async (_, _) => await LoadAsync(); retry.Click += async (_, _) => await LoadAsync(); return account;
    }
}
