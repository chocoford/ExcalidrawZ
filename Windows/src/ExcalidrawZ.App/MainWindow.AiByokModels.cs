using ExcalidrawZ.Storage.AI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task ChangeAiConversationByokModelAsync()
    {
        if (securityLockedConversationId is not null || systemSessionLocked ||
            aiConversation is not { Route: { Mode: BasicByok or OptimizedByok } route } conversation) return;
        CancellationToken token = securityAccessCancellation.Token;
        string? chosen = await PickAiConversationByokModelAsync(conversation, route, conversation.Model, token);
        if (chosen is null || chosen == conversation.Model) return;
        if (route.Mode == OptimizedByok)
            await aiClient!.CheckSchemeAccessAsync(ChatSchemeId, null, byok: true, token);
        await SaveAiConversationModelAsync(conversation, route, chosen, token);
    }

    private async Task<string?> PickAiConversationByokModelAsync(AiConversation conversation, AiConversationRoute route,
        string initialModel, CancellationToken token)
    {
        if (route.Mode == OptimizedByok) await RequireOptimizedByokAsync();
        if (CanvasAiChatPanel.XamlRoot is not { } root) return null;
        var profile = RequireByokProfile(route);
        var configuration = new AiByokConfiguration(profile);
        string key = AiByokConfiguration.ValidateKey(ByokKey(profile.Id));
        TextBox model = new() { Header = AppText.Get("ByokModelId"), Text = initialModel, MaxLength = 512 };
        Button discover = new() { Content = AppText.Get("ByokModelDiscoveryEnabled") };
        ComboBox catalog = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        InfoBar error = new() { Severity = InfoBarSeverity.Error };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = profile.Name, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(model);
        panel.Children.Add(discover);
        panel.Children.Add(catalog);
        panel.Children.Add(error);
        ContentDialog dialog = new()
        {
            XamlRoot = root, Title = AppText.Get("ByokChooseModel"), Content = panel,
            PrimaryButtonText = AppText.Get("Save"), CloseButtonText = AppText.Get("Cancel"),
        };
        DialogButtonRoles.Apply(dialog);

        using CancellationTokenSource closed = CancellationTokenSource.CreateLinkedTokenSource(token);
        string? selected = null;
        catalog.SelectionChanged += (_, _) => { if (catalog.SelectedItem is string id) model.Text = id; };
        discover.Click += async (_, _) =>
        {
            discover.IsEnabled = false;
            error.IsOpen = false;
            try
            {
                var models = route.Mode == OptimizedByok
                    ? await aiClient!.ListByokModelsAsync(configuration, key, closed.Token)
                    : await new AiByokClient(byokHttp, configuration).ListModelsAsync(key, closed.Token);
                if (closed.IsCancellationRequested) return;
                bool imageRequired = AiConversationNeedsImages(conversation);
                catalog.ItemsSource = models.Where(id => !imageRequired || AiModelCapabilities.SupportsImages(id, configuration))
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                catalog.SelectedItem = model.Text.Trim();
                catalog.Visibility = Visibility.Visible;
            }
            catch (Exception exception)
            {
                if (!closed.IsCancellationRequested) { error.Message = exception.Message; error.IsOpen = true; }
            }
            finally { if (!closed.IsCancellationRequested) discover.IsEnabled = true; }
        };
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                string chosen = model.Text.Trim();
                _ = configuration.ResolveModel(chosen);
                EnsureAiConversationSupportsModel(conversation, route, chosen);
                selected = chosen;
            }
            catch (Exception exception)
            {
                args.Cancel = true;
                error.Message = exception.Message;
                error.IsOpen = true;
            }
        };
        ContentDialogResult result;
        try { result = await ShowCancellableDialogAsync(dialog, token); }
        finally { await closed.CancelAsync(); }
        if (result != ContentDialogResult.Primary || !ReferenceEquals(aiConversation, conversation) || systemSessionLocked) return null;
        token.ThrowIfCancellationRequested();
        return selected;
    }
}
