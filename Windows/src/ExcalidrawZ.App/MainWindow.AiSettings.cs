using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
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
        page = new(PrivateServiceConfiguration.AiConfigured, aiChatStarted,
            ChangeAiServiceAsync, CreateAiUsageSettings, CreateAiModelSettings, CreateMcpSettings,
            () => CreateAiAccountSettings(async () =>
            {
                await ChangeAiServiceAsync(false);
                try { var vault = new PasswordVault(); vault.Remove(vault.Retrieve("ExcalidrawZ.AI", "account")); }
                catch (System.Runtime.InteropServices.COMException) { }
                page!.SetServiceEnabled(false);
            }));
        return page;
    }

    private async Task<bool> ChangeAiServiceAsync(bool enabled)
    {
        if (!enabled)
        {
            aiTurn?.Cancel(); await aiRunning; aiChatStarted = false; aiCredits = null;
            UpdateTrailingSidebarPresentation(); return false;
        }
        if (!PrivateServiceConfiguration.AiConfigured) return false;
        if (!await ShowCloudFormAsync("Enable ExcalidrawZ AI?", SettingsFormLayout.Text("AI requests are processed online. Your prompt, relevant canvas content, tool calls and results, selected model, and attached images may be sent to ExcalidrawZ and the selected model provider."), "Enable")) return aiChatStarted;
        if (PrivateServiceConfiguration.DevelopmentAiAccessToken.Length == 0)
        {
            var tokens = await AuthorizeAccountAsync(aiHttp, PrivateServiceConfiguration.AiOAuth(), "AI account");
            new PasswordVault().Add(new PasswordCredential("ExcalidrawZ.AI", "account", JsonSerializer.Serialize(tokens)));
        }
        await StartAiChatAsync(); return aiChatStarted;
    }

    private Border CreateAiModelSettings()
    {
        JsonObject? config = aiModelConfiguration?["data"] as JsonObject ?? aiModelConfiguration;
        string[] models = config?["modelProfiles"] is JsonArray profiles && profiles.Count > 0
            ? profiles.OfType<JsonObject>().Where(profile => profile["isVisible"]?.GetValue<bool>() != false && AiModelAllowed(profile))
                .Select(profile => profile["model"]?.GetValue<string>()).OfType<string>().Distinct().ToArray()
            : config?["allowedModels"] is JsonArray allowed ? allowed.Select(value => value?.GetValue<string>()).OfType<string>().ToArray() : [];
        ComboBox model = new() { ItemsSource = models, SelectedItem = CanvasAiChatPanel.Model, MinWidth = 180, PlaceholderText = "Model", IsEnabled = models.Length > 0 };
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string selected) CanvasAiChatPanel.SetModels(models, selected); };
        return SettingsFormLayout.Row("Default model", "", model);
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
                    throw new IOException("The AI credits response contains no valid balance.");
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
                    if (history.Transactions.Count == 0 && collected.Count < total) throw new IOException("The AI service returned an incomplete activity history.");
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
        StackPanel account = SettingsFormLayout.Section("Account", "This identifier helps support look up your AI credits and requests.");
        TextBlock provider = SettingsFormLayout.Text("Loading…", "SettingsCardValueStyle");
        TextBlock id = SettingsFormLayout.Text("Loading…", "SettingsCardValueStyle"); id.FontFamily = new("Cascadia Mono"); id.IsTextSelectionEnabled = true;
        Grid value = new() { ColumnSpacing = 8, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, MaxWidth = 400 };
        value.Children.Add(id);
        Button copy = new() { Content = "Copy", IsEnabled = false }; Grid.SetColumn(copy, 1); value.Children.Add(copy);
        account.Children.Add(new SettingsFormGroup(SettingsFormLayout.Row("Identity source", "", provider), SettingsFormLayout.Row("Account ID", "", value)));
        InfoBar failure = new() { IsOpen = false, Severity = InfoBarSeverity.Error }; account.Children.Add(failure);
        Button retry = new() { Content = "Retry", Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left }; account.Children.Add(retry);
        string? accountId = null; bool loading = false;
        copy.Click += (_, _) =>
        {
            if (accountId is null) return;
            try { DataPackage data = new(); data.SetText(accountId); Clipboard.SetContent(data); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.COMException) { failure.Message = "Select the account ID and press Ctrl+C to copy it."; failure.IsOpen = true; }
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
                provider.Text = source switch { "anonID" => "Anonymous", "device" => "Device", "appStore" => "App Store", "weixinMiniProgram" => "Weixin Mini Program", "" => "Unavailable", _ => source };
                accountId = (identity?["userId"] ?? identity?["id"])?.ToString();
                id.Text = accountId ?? "Unavailable"; copy.IsEnabled = accountId is not null; retry.Visibility = Visibility.Collapsed;
            }
            catch (Exception exception) { provider.Text = id.Text = "Unable to load account"; failure.Message = exception.Message; failure.IsOpen = true; retry.Visibility = Visibility.Visible; }
            finally { loading = false; retry.IsEnabled = true; }
        }
        Button disconnect = new() { Content = "Sign out", HorizontalAlignment = HorizontalAlignment.Left };
        disconnect.Click += async (_, _) => await RunMenuActionAsync("Sign out", signOut); account.Children.Add(disconnect);
        account.Loaded += async (_, _) => await LoadAsync(); retry.Click += async (_, _) => await LoadAsync(); return account;
    }
}
