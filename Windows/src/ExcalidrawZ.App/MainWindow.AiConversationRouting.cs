using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.AI;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool AiModelAllowsImages(AiConversationRoute? route, string? model)
    {
        if (route is { Mode: PlatformSchemeRoute })
            return aiChatScheme?.Profiles.FirstOrDefault(profile => profile.Id == model)?.SupportsImageInput == true;
        if (route is { Mode: BasicByok or OptimizedByok })
        {
            var profile = preferencesService.Preferences.AiByokProfiles.FirstOrDefault(item => item.Id == route.ConnectionId);
            if (profile is null) return false;
            try { return AiModelCapabilities.SupportsImages(model, new AiByokConfiguration(profile)); }
            catch (ArgumentException) { return false; }
        }
        return AiModelCapabilities.SupportsImages(model);
    }

    private void UpdateAiImageCapability() => CanvasAiChatPanel.SetImageCapability(AiModelAllowsImages(aiConversation?.Route, CanvasAiChatPanel.Model));

    private int? AiContextWindow(AiConversation conversation, string model)
    {
        if (conversation.Route is { Mode: PlatformSchemeRoute })
            return aiChatScheme?.Profiles.FirstOrDefault(profile => profile.Id == model)?.MaxContextTokens;
        if (conversation.Route is { Mode: BasicByok or OptimizedByok } route)
            return AiModelCapabilities.ContextWindow(model, new AiByokConfiguration(RequireByokProfile(route)));
        return AiModelCapabilities.ContextWindow(model);
    }

    private void RequireAiImageCapability()
    {
        if (!AiModelAllowsImages(aiConversation?.Route, CanvasAiChatPanel.Model))
            throw new IOException(AppText.Get("AiImagesUnsupported"));
    }

    private async Task AttachAiSnapshotAsync()
    {
        if (!aiRunning.IsCompleted || securityLockedConversationId is not null) return;
        var conversation = aiConversation;
        long generation = unlockGeneration;
        RequireAiImageCapability();
        if (aiImages.Count >= 4) throw new IOException(AppText.Get("AttachUpToFourImages_eac0293"));
        if (currentDocumentPath is not { } path || CurrentInsertContext is not { } context)
            throw new InvalidOperationException(AppText.Get("OpenADrawingFirst_8418aa2"));
        var token = securityAccessCancellation.Token;
        var image = await ReadAiCanvasImageAsync(path, context, "viewport", token);
        if (!ReferenceEquals(aiConversation, conversation) || generation != unlockGeneration || !aiRunning.IsCompleted) return;
        EnsureAiCanvasTarget(path, context, token);
        RequireAiImageCapability();
        if (aiImages.Count >= 4) throw new IOException(AppText.Get("AttachUpToFourImages_eac0293"));
        aiOrigins.Add(path);
        aiImages.Add(image["files"]![0]!.DeepClone());
        CanvasAiChatPanel.SetAttachments(aiImages.Count);
    }

    private void SetAiConversationModels(AiConversation conversation)
    {
        if (conversation.Route is { Mode: PlatformSchemeRoute, ProfileId: { } profile })
            CanvasAiChatPanel.SetModelOptions(SchemeModelOptions(profile), profile, selectFirst: false);
        else CanvasAiChatPanel.SetModels(string.IsNullOrEmpty(conversation.Model) ? [] : [conversation.Model], conversation.Model);
        CanvasAiChatPanel.UseByokModelPicker(conversation.Route is { Mode: BasicByok or OptimizedByok });
        UpdateAiImageCapability();
    }

    private sealed record AiRouteOption(string Label, AiConversationRoute Route, string Model);

    private async Task SwitchAiConversationRouteAsync()
    {
        if (!PrivateServiceConfiguration.AiConfigured || securityLockedConversationId is not null ||
            aiConversation is not { Route: { SchemeId: ChatSchemeId, Mode: PlatformSchemeRoute or OptimizedByok } } conversation) return;
        var token = securityAccessCancellation.Token;
        await StartAiServiceOnlyAsync();
        await EnsureManagedAiAccountAsync(token);
        var client = aiClient!;
        aiChatScheme = await client.GetSchemeAsync(ChatSchemeId, token);
        if (!ReferenceEquals(aiConversation, conversation) || systemSessionLocked) return;

        List<AiRouteOption> options = [];
        foreach (var profile in SchemeModelOptions(conversation.Route.ProfileId))
            options.Add(new($"{AppText.Get("ExcalidrawZAI_ee5f8ab")} · {profile.Name}",
                new(PlatformSchemeRoute, SchemeId: ChatSchemeId, ProfileId: profile.Id), profile.Id));
        if (subscriptionEntitlements.CanUseOptimizedByokServices)
        {
            foreach (var profile in preferencesService.Preferences.AiByokProfiles)
                options.Add(new($"{AppText.Get("AiOptimizedByok")} · {profile.Name} · {profile.Model}",
                    ByokRoute(profile, OptimizedByok), profile.Model));
        }
        if (options.Count == 0) throw new IOException(AppText.Get("NoAIModelsAreAvailable_5349a3b"));
        ComboBox choices = new() { ItemsSource = options, DisplayMemberPath = nameof(AiRouteOption.Label), HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        choices.SelectedItem = options.FirstOrDefault(option => option.Route == conversation.Route);
        StackPanel form = new() { Spacing = 12 };
        form.Children.Add(choices);
        form.Children.Add(SettingsFormLayout.Text(AppText.Get("AiSwitchRouteConsent")));
        if (!await ShowCloudFormAsync(AppText.Get("AIService_6c8652a"), form, AppText.Get("Save"), CanvasAiChatPanel.XamlRoot, token) ||
            choices.SelectedItem is not AiRouteOption selected || selected.Route == conversation.Route) return;
        token.ThrowIfCancellationRequested();
        string model = selected.Model;
        if (selected.Route.Mode == OptimizedByok)
        {
            var chosen = await PickAiConversationByokModelAsync(conversation, selected.Route, model, token);
            if (chosen is null) return;
            model = chosen;
        }
        EnsureAiConversationSupportsModel(conversation, selected.Route, model);
        await client.CheckSchemeAccessAsync(ChatSchemeId, selected.Route.ProfileId, selected.Route.Mode == OptimizedByok, token);
        await SaveAiConversationModelAsync(conversation, selected.Route, model, token);
    }

    private bool AiConversationNeedsImages(AiConversation conversation) =>
        aiImages.Count > 0 || AiConversationContext.ContainsImages(conversation.Messages);

    private void EnsureAiConversationSupportsModel(AiConversation conversation, AiConversationRoute route, string model)
    {
        if (AiConversationNeedsImages(conversation) && !AiModelAllowsImages(route, model))
            throw new IOException(AppText.Get("AiImagesUnsupported"));
    }

    private async Task SaveAiConversationModelAsync(AiConversation conversation, AiConversationRoute route, string model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(aiConversation, conversation) || systemSessionLocked) return;
        var changed = conversation with { Route = route, Model = model };
        if (aiConversations.IsSaved(conversation.Id)) await aiConversations.SaveAsync(changed, token);
        if (!ReferenceEquals(aiConversation, conversation) || systemSessionLocked) return;
        aiConversation = changed;
        SetAiConversationModels(changed);
        CanvasAiChatPanel.SetStatus(AiCreditText());
    }

    private async Task CompactCurrentAiConversationAsync()
    {
        if (securityLockedConversationId is not null || aiConversation is not { } conversation || CanvasAiChatPanel.Model is not { } model) return;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        aiTurn = cancellation;
        CanvasAiChatPanel.SetBusy(true);
        try
        {
            if (await CompactAiConversationAsync(conversation, model, cancellation.Token)) await RefreshAiHistoryAsync();
            CanvasAiChatPanel.SetStatus(AiCreditText());
        }
        catch (OperationCanceledException) { CanvasAiChatPanel.SetStatus(AppText.Get("Stopped_1a4f630")); }
        catch (Exception exception) { CanvasAiChatPanel.SetStatus(exception.Message); }
        finally { aiTurn = null; if (!isDisposed) CanvasAiChatPanel.SetBusy(false); }
    }

    private async Task<bool> CompactAiConversationAsync(AiConversation conversation, string model, CancellationToken token, bool overflow = false)
    {
        foreach (string origin in conversation.FileOrigins) await EnsureAiFileAllowedAsync(origin, token);
        CanvasAiChatPanel.SetStatus(AppText.Get("AiCompactContext"));
        async Task<JsonObject> Summarize(JsonArray messages, CancellationToken cancellation)
        {
            if (conversation.Route is { Mode: BasicByok or OptimizedByok } route)
            {
                var profile = RequireByokProfile(route);
                var configuration = new AiByokConfiguration(profile);
                string key = ByokKey(profile.Id);
                string auxiliary = configuration.AuxiliaryModel ?? model;
                if (route.Mode == BasicByok)
                    return await new AiByokClient(byokHttp, configuration).ChatAsync(key, auxiliary, messages, cancellation);
                await RequireOptimizedByokAsync();
                return await aiClient!.ChatByokAsync(auxiliary, configuration, key, new() { ["messages"] = messages }, cancellation);
            }
            await StartAiServiceOnlyAsync();
            string summaryModel = overflow
                ? aiChatScheme?.Profiles.FirstOrDefault(profile => profile.Id == model)?.ModelId ?? (conversation.Route is null ? model : "openai/gpt-4o-mini")
                : "openai/gpt-4o-mini";
            return await aiClient!.ChatAsync(new() { ["model"] = summaryModel, ["messages"] = messages }, cancellation);
        }

        var copy = conversation.Messages.DeepClone().AsArray();
        if (!await AiConversationContext.CompactAsync(copy, Summarize, token)) return false;
        var updated = conversation with { Messages = copy, UpdatedAt = DateTimeOffset.UtcNow };
        await aiConversations.SaveAsync(updated, token);
        // The running tool loop retains this array. Update it only after persistence succeeds.
        conversation.Messages.Clear();
        foreach (var message in copy) conversation.Messages.Add(message?.DeepClone());
        if (!isDisposed && !systemSessionLocked) CanvasAiChatPanel.ResetMessages(conversation.Messages);
        return true;
    }
}
