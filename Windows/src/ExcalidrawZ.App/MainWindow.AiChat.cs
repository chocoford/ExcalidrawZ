using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.AI;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly AiConversationStore aiConversations = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "ai", "conversations"), new AtomicFileDocumentStore());
    private readonly HttpClient aiHttp = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
    private AiServiceClient? aiClient;
    private CancellationTokenSource? aiTurn;
    private Task aiRunning = Task.CompletedTask;
    private bool aiChatStarted;
    private Window? aiChatWindow;
    private Panel? aiChatParent;
    private AiConversation? aiConversation;
    private readonly JsonArray aiImages = [];
    private readonly HashSet<string> aiOrigins = new(StringComparer.OrdinalIgnoreCase);
    private JsonObject? aiModelConfiguration;
    private JsonObject? aiCredits;
    private static string AiAgentId => PrivateServiceConfiguration.Read("AI_AGENT_ID", "excalidraw-canvas");
    private Guid? aiRevertCheckpoint;
    private string? aiRevertPath;

    private void InitializeAiChat()
    {
        CanvasAiChatPanel.SendRequested += () => { if (aiRunning.IsCompleted) aiRunning = SendAiMessageAsync(); };
        CanvasAiChatPanel.StopRequested += () => aiTurn?.Cancel();
        CanvasAiChatPanel.NewRequested += () => { if (aiRunning.IsCompleted) NewAiConversation(); };
        CanvasAiChatPanel.ConversationRequested += id => _ = RunMenuActionAsync("Conversation", () => LoadAiConversationAsync(id));
        CanvasAiChatPanel.DeleteRequested += () => _ = RunMenuActionAsync("Delete conversation", DeleteAiConversationAsync);
        CanvasAiChatPanel.AttachRequested += () => _ = RunMenuActionAsync("Attach image", AttachAiImagesAsync);
        CanvasAiChatPanel.SnapshotRequested += () => _ = RunMenuActionAsync("Attach canvas", async () => { var image = await ReadAiCanvasImageAsync("viewport", CancellationToken.None); aiImages.Add(image["files"]![0]!.DeepClone()); CanvasAiChatPanel.SetAttachments(aiImages.Count); });
        CanvasAiChatPanel.RevertRequested += () => _ = RunMenuActionAsync("Revert AI changes", RevertAiChangesAsync);
        if (PrivateServiceConfiguration.AiConfigured)
        {
            CanvasAiChatWelcomePanel.Configure(() => _ = RunMenuActionAsync("AI Chat", StartAiChatAsync));
            AiChatIslandHeaderButton.IsEnabled = true; ToolTipService.SetToolTip(AiChatIslandHeaderButton, "Open AI Chat in a window");
            AiChatIslandHeaderButton.Click += (_, _) => DetachAiChat();
            AiChatMoreHeaderButton.IsEnabled = true;
            MenuFlyout menu = new(); MenuFlyoutItem item = new() { Text = "New conversation" }; item.Click += (_, _) => { if (aiRunning.IsCompleted) NewAiConversation(); }; menu.Items.Add(item);
            MenuFlyoutItem lockChat = new() { Text = "Lock conversation" }; lockChat.Click += async (_, _) => await RunMenuActionAsync("Lock conversation", async () =>
            {
                if (!aiRunning.IsCompleted || aiConversation is null) return;
                string? key = await EnsureRecoveryKeyAsync(); if (key is null) return;
                await aiConversations.SaveAsync(aiConversation); await aiConversations.LockAsync(aiConversation.Id, key); NewAiConversation(); await RefreshAiHistoryAsync();
            }); menu.Items.Add(lockChat); AiChatMoreHeaderButton.Flyout = menu;
        }
    }

    private async Task<string> AiAccessTokenAsync(CancellationToken token)
    {
        string development = PrivateServiceConfiguration.DevelopmentAiAccessToken;
        if (development.Length > 0) return development;
        PasswordVault vault = new(); PasswordCredential credential;
        try { credential = vault.Retrieve("ExcalidrawZ.AI", "account"); credential.RetrievePassword(); }
        catch (System.Runtime.InteropServices.COMException) { throw new IOException("Sign in to your AI account in Settings."); }
        var tokens = JsonSerializer.Deserialize<CloudTokens>(credential.Password) ?? throw new IOException("Sign in to your AI account again.");
        if (tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
        {
            tokens = await OAuthPkce.RefreshAsync(aiHttp, PrivateServiceConfiguration.AiOAuth(), tokens, token);
            vault.Add(new PasswordCredential("ExcalidrawZ.AI", "account", JsonSerializer.Serialize(tokens)));
        }
        return tokens.AccessToken;
    }

    private async Task StartAiChatAsync()
    {
        if (!PrivateServiceConfiguration.AiConfigured) return;
        aiClient ??= new AiServiceClient(aiHttp, new Uri(PrivateServiceConfiguration.Read("AI_BASE_URL")), AiAccessTokenAsync);
        _ = await aiClient.UserInfoAsync();
        aiModelConfiguration = await aiClient.AgentConfigurationAsync(AiAgentId);
        aiCredits = await aiClient.CreditsAsync();
        var config = aiModelConfiguration["data"] as JsonObject ?? aiModelConfiguration;
        string[] models;
        if (config["modelProfiles"] is JsonArray profiles && profiles.Count > 0)
            models = profiles.OfType<JsonObject>().Where(profile => profile["isVisible"]?.GetValue<bool>() != false && AiModelAllowed(profile))
                .Select(profile => profile["model"]?.GetValue<string>()).OfType<string>().Distinct().ToArray();
        else models = config["allowedModels"]?.AsArray().Select(model => model?.GetValue<string>()).OfType<string>().ToArray() ?? [];
        if (models.Length == 0) throw new IOException("No AI models are available for the current plan.");
        CanvasAiChatPanel.SetModels(models, config["defaultModel"]?.GetValue<string>());
        aiChatStarted = true; NewAiConversation(); await RefreshAiHistoryAsync(); UpdateTrailingSidebarPresentation();
        CanvasAiChatPanel.SetStatus(AiCreditText());
    }

    private static bool AiModelAllowed(JsonObject profile)
    {
        // Windows v1 has no verified paid entitlement. Requirements can only narrow access.
        var requirements = profile["requirements"] as JsonObject;
        string? plan = requirements?["plan"]?.GetValue<string>();
        return (string.IsNullOrEmpty(plan) || plan.Equals("free", StringComparison.OrdinalIgnoreCase)) &&
            (requirements?["accessRequirementIDs"] is not JsonArray ids || ids.Count == 0);
    }
    private string AiCreditText()
    { var credits = aiCredits?["data"] as JsonObject ?? aiCredits; return credits?["balance"] is { } balance ? $"AI credits: {balance}" : "Ctrl+Enter to send"; }
    private void NewAiConversation()
    {
        securityLockedConversationId = null; CanvasAiChatPanel.SetPrivacyShield(false);
        aiConversation = new(Guid.NewGuid().ToString("N"), "New conversation", DateTimeOffset.UtcNow, CanvasAiChatPanel.Model ?? "", [], []);
        aiOrigins.Clear(); aiImages.Clear(); aiFileIds.Clear(); aiRevertCheckpoint = null; aiRevertPath = null;
        CanvasAiChatPanel.ResetMessages([]); CanvasAiChatPanel.SetAttachments(0); CanvasAiChatPanel.SetStatus(AiCreditText());
    }
    private async Task RefreshAiHistoryAsync() => CanvasAiChatPanel.SetHistory(await aiConversations.ListAsync());
    private async Task LoadAiConversationAsync(string id)
    {
        if (!aiRunning.IsCompleted) return;
        long generation = unlockGeneration;
        AiConversation? conversation;
        try { conversation = await aiConversations.LoadAsync(id); }
        catch (LockedConversationException)
        {
            conversation = null;
            using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
            string? key = await RequestRecoveryKeyAsync("Unlock conversation", "Unlock this conversation to continue.", validate: async recovery =>
            {
                operation.Token.ThrowIfCancellationRequested();
                conversation = await aiConversations.LoadAsync(id, recovery, operation.Token) ?? throw new IOException("The conversation is no longer available.");
                operation.Token.ThrowIfCancellationRequested();
                if (generation != unlockGeneration || systemSessionLocked) throw new OperationCanceledException();
                SaveRecoveryKey(recovery);
            });
            if (key is null) return;
        }
        if (conversation is null || generation != unlockGeneration || systemSessionLocked) return;
        securityLockedConversationId = null; CanvasAiChatPanel.SetPrivacyShield(false);
        aiConversation = conversation; aiOrigins.Clear(); foreach (string path in conversation.FileOrigins) aiOrigins.Add(path);
        aiImages.Clear(); aiRevertCheckpoint = null; CanvasAiChatPanel.ResetMessages(conversation.Messages); CanvasAiChatPanel.SetAttachments(0);
    }
    private async Task DeleteAiConversationAsync()
    {
        if (!aiRunning.IsCompleted || aiConversation is null) return;
        if (!await ShowCloudFormAsync("Delete conversation?", new TextBlock { Text = "This removes the conversation from this device.", TextWrapping = TextWrapping.Wrap }, "Delete")) return;
        await aiConversations.DeleteAsync(aiConversation.Id); NewAiConversation(); await RefreshAiHistoryAsync();
    }

    private async Task SendAiMessageAsync()
    {
        if (aiClient is null || CanvasAiChatPanel.Prompt.Length == 0 || CanvasAiChatPanel.Model is not { } model || aiTurn is not null) return;
        aiConversation ??= new(Guid.NewGuid().ToString("N"), "New conversation", DateTimeOffset.UtcNow, model, [], []);
        string? path = currentDocumentPath, context = CurrentInsertContext;
        bool edits = CanvasAiChatPanel.AllowEdits, files = CanvasAiChatPanel.AllowFiles;
        using CancellationTokenSource cancellation = new(); aiTurn = cancellation; CanvasAiChatPanel.SetBusy(true);
        try
        {
            if (path is not null) aiOrigins.Add(path);
            foreach (string source in aiOrigins) await EnsureAiFileAllowedAsync(source, cancellation.Token);
            JsonObject user = new() { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "user", ["content"] = CanvasAiChatPanel.Prompt };
            if (aiImages.Count > 0) user["files"] = aiImages.DeepClone(); aiImages.Clear(); CanvasAiChatPanel.SetAttachments(0); CanvasAiChatPanel.ClearPrompt();
            aiConversation.Messages.Add(user); CanvasAiChatPanel.UpdateMessage(user);
            string title = aiConversation.Title == "New conversation" ? user["content"]!.GetValue<string>()[..Math.Min(60, user["content"]!.GetValue<string>().Length)] : aiConversation.Title;
            aiConversation = aiConversation with { Title = title, UpdatedAt = DateTimeOffset.UtcNow, Model = model, FileOrigins = aiOrigins.ToArray() };
            await aiConversations.SaveAsync(aiConversation, cancellation.Token);
            await new AiAgentSession(aiClient).RunAsync(model, AiAgentId, aiConversation.Messages, AiToolContracts.LoadAi(PrivateServiceConfiguration.ToolContractsDirectory, edits, files),
                (name, arguments, token) => OnUiAsync(() => ExecuteAiToolAsync(name, arguments, path, context, edits, files, mcp: false, token), token),
                message => OnUiAsync(() => { CanvasAiChatPanel.UpdateMessage(message); return Task.FromResult(true); }, cancellation.Token), cancellation.Token);
            aiCredits = await aiClient.CreditsAsync(cancellation.Token); CanvasAiChatPanel.SetStatus(AiCreditText());
        }
        catch (OperationCanceledException) { CanvasAiChatPanel.SetStatus("Stopped"); }
        catch (Exception exception) { CanvasAiChatPanel.SetStatus(exception.Message); }
        finally
        {
            if (aiConversation is not null)
            {
                try { aiConversation = aiConversation with { UpdatedAt = DateTimeOffset.UtcNow, FileOrigins = aiOrigins.ToArray() }; await aiConversations.SaveAsync(aiConversation); await RefreshAiHistoryAsync(); }
                catch (Exception exception) { if (!isDisposed) CanvasAiChatPanel.SetStatus(exception.Message); }
            }
            aiTurn = null; if (!isDisposed) CanvasAiChatPanel.SetBusy(false);
        }
    }

    private async Task AttachAiImagesAsync()
    {
        if (!aiRunning.IsCompleted) return;
        FileOpenPicker picker = new() { ViewMode = PickerViewMode.Thumbnail };
        foreach (string type in new[] { ".png", ".jpg", ".jpeg", ".webp" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        foreach (var file in await picker.PickMultipleFilesAsync())
        {
            if (aiImages.Count >= 4) throw new IOException("Attach up to four images per message.");
            if ((await file.GetBasicPropertiesAsync()).Size > 8 * 1024 * 1024) throw new IOException("Choose images smaller than 8 MB.");
            byte[] bytes = await File.ReadAllBytesAsync(file.Path); string mime = Path.GetExtension(file.Path).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
            aiImages.Add(new JsonObject { ["type"] = "base64EncodedImage", ["data"] = $"data:{mime};base64,{Convert.ToBase64String(bytes)}" });
        }
        CanvasAiChatPanel.SetAttachments(aiImages.Count);
    }

    private void DetachAiChat()
    {
        if (!aiChatStarted) return;
        if (aiChatWindow is not null) { aiChatWindow.Activate(); return; }
        aiChatParent = CanvasAiChatPanel.Parent as Panel; if (aiChatParent is null) return;
        aiChatParent.Children.Remove(CanvasAiChatPanel); aiChatWindow = new Window { Title = "AI Chat — ExcalidrawZ", Content = CanvasAiChatPanel };
        aiChatWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(480, 760)); CanvasAiChatPanel.Visibility = Visibility.Visible;
        aiChatWindow.Closed += (_, _) => { aiChatWindow.Content = null; aiChatWindow = null; aiChatParent.Children.Add(CanvasAiChatPanel); UpdateTrailingSidebarPresentation(); };
        aiChatWindow.Activate(); UpdateTrailingSidebarPresentation();
    }

    private Task StartAiServiceOnlyAsync()
    { if (!PrivateServiceConfiguration.AiConfigured) throw new IOException("AI is coming soon."); aiClient ??= new(aiHttp, new Uri(PrivateServiceConfiguration.Read("AI_BASE_URL")), AiAccessTokenAsync); return Task.CompletedTask; }
    private async Task DisposeAiAsync()
    { aiTurn?.Cancel(); aiChatWindow?.Close(); await aiRunning; aiConversations.Dispose(); aiHttp.Dispose(); }
}
