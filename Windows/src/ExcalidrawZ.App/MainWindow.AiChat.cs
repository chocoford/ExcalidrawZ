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
    private const string ManagedAiVaultResource = AppProfile.Name + ".AI";
    private readonly AiConversationStore aiConversations = new(Path.Combine(AppProfile.DataRoot, "ai", "conversations"), new AtomicFileDocumentStore());
    private readonly HttpClient aiHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(5) };
    private AiServiceClient? aiClient;
    private readonly object aiAccountSync = new();
    private int aiAccountGeneration;
    private CancellationTokenSource? aiStartup;
    private CancellationTokenSource? aiTurn;
    private CancellationTokenSource? aiHistoryLoad;
    private Task aiRunning = Task.CompletedTask;
    private bool aiChatStarted;
    private Window? aiChatWindow;
    private Panel? aiChatParent;
    private AiConversation? aiConversation;
    private readonly JsonArray aiImages = [];
    private readonly HashSet<string> aiOrigins = new(StringComparer.OrdinalIgnoreCase);
    private const string ChatSchemeId = "excalidraw-canvas";
    private const string PlatformSchemeRoute = "platformScheme";
    private AiScheme? aiChatScheme;
    private JsonObject? aiCredits;
    private static string AiAgentId => PrivateServiceConfiguration.Read("AI_AGENT_ID", "excalidraw-canvas");
    private Guid? aiRevertCheckpoint;
    private string? aiRevertPath;
    private bool aiTurnHasRevertCheckpoint;

    private void InitializeAiChat()
    {
        CanvasAiChatPanel.SendRequested += () => BeginAiAction(SendAiMessageAsync);
        CanvasAiChatPanel.StopRequested += () => aiTurn?.Cancel();
        CanvasAiChatPanel.NewRequested += () => { if (aiRunning.IsCompleted) NewAiConversation(); };
        CanvasAiChatPanel.ConversationRequested += id => _ = RunMenuActionAsync(AppText.Get("Conversation_ccca181"), () => LoadAiConversationAsync(id));
        CanvasAiChatPanel.DeleteRequested += () => BeginAiAction(() => RunMenuActionAsync(AppText.Get("DeleteConversation_f60b953"), DeleteAiConversationAsync));
        CanvasAiChatPanel.AttachRequested += () => _ = RunMenuActionAsync(AppText.Get("AttachImage_2eacc5e"), AttachAiImagesAsync);
        CanvasAiChatPanel.SnapshotRequested += () => _ = RunMenuActionAsync(AppText.Get("AttachCanvas_a67546c"), AttachAiSnapshotAsync);
        CanvasAiChatPanel.ModelChanged += UpdateAiImageCapability;
        CanvasAiChatPanel.ByokModelRequested += () => BeginAiAction(() =>
            RunMenuActionAsync(AppText.Get("ByokChooseModel"), ChangeAiConversationByokModelAsync));
        CanvasAiChatPanel.ClearAttachmentsRequested += () => { aiImages.Clear(); CanvasAiChatPanel.SetAttachments(0); };
        CanvasAiChatPanel.ProposalRequested += (artifact, apply) => BeginAiAction(() =>
            RunMenuActionAsync(AppText.Get("AiProposalTitle"), () => ShowOrApplyAiProposalAsync(artifact, apply)));
        CanvasAiChatPanel.RevertRequested += () => BeginAiAction(() => RunMenuActionAsync(AppText.Get("RevertAIChanges_ad8e8f9"), RevertAiChangesAsync));
        if (PrivateServiceConfiguration.BasicByokConfigured || PrivateServiceConfiguration.AiConfigured)
            CanvasAiChatWelcomePanel.Configure(() => _ = RunMenuActionAsync(AppText.Get("AIChat_fe98f42"), async () =>
        {
            if (SelectedByokProfile is { } profile) await StartByokAsync(profile);
            else if (PrivateServiceConfiguration.AiConfigured) await StartAiChatAsync();
            else await ConfigureBasicByokAsync();
        }));
        {
            AiChatIslandHeaderButton.IsEnabled = true; ToolTipService.SetToolTip(AiChatIslandHeaderButton, AppText.Get("OpenAIChatInA_3ee1eba"));
            AiChatIslandHeaderButton.Click += (_, _) => DetachAiChat();
            AiChatMoreHeaderButton.IsEnabled = true;
            MenuFlyout menu = new(); MenuFlyoutItem item = new() { Text = AppText.Get("NewConversation_396c946") }; item.Click += (_, _) => { if (aiRunning.IsCompleted) NewAiConversation(); }; menu.Items.Add(item);
            MenuFlyoutItem compact = new() { Text = AppText.Get("AiCompactContext") };
            compact.Click += (_, _) => BeginAiAction(CompactCurrentAiConversationAsync);
            menu.Items.Add(compact);
            MenuFlyoutItem route = new() { Text = AppText.Get("AIService_6c8652a") };
            route.Click += (_, _) => BeginAiAction(() => RunMenuActionAsync(route.Text, SwitchAiConversationRouteAsync));
            menu.Items.Add(route);
            menu.Opening += (_, _) =>
            {
                compact.IsEnabled = aiRunning.IsCompleted && securityLockedConversationId is null && aiConversation?.Messages.Count > 0;
                route.IsEnabled = aiRunning.IsCompleted && securityLockedConversationId is null && PrivateServiceConfiguration.AiConfigured &&
                    aiConversation?.Route is { SchemeId: ChatSchemeId, Mode: PlatformSchemeRoute or OptimizedByok };
            };
            MenuFlyoutItem lockChat = new() { Text = AppText.Get("LockConversation_0b39a97") };
            lockChat.Click += (_, _) => BeginAiAction(() => RunMenuActionAsync(lockChat.Text, LockAiConversationAsync));
            menu.Items.Add(lockChat); AiChatMoreHeaderButton.Flyout = menu;
        }
    }

    private void BeginAiAction(Func<Task> action)
    {
        if (isDisposed || systemSessionLocked || !aiChatStarted || !aiRunning.IsCompleted) return;
        aiHistoryLoad?.Cancel();
        aiRunning = action();
    }

    private async Task<string> AiAccessTokenAsync(CancellationToken token)
    {
        string development = PrivateServiceConfiguration.DevelopmentAiAccessToken;
        if (development.Length > 0) return development;
        PasswordVault vault = new();
        CloudTokens tokens;
        int generation;
        lock (aiAccountSync)
        {
            generation = aiAccountGeneration;
            PasswordCredential credential;
            try { credential = vault.Retrieve(ManagedAiVaultResource, "account"); credential.RetrievePassword(); }
            catch (System.Runtime.InteropServices.COMException) { throw new IOException(AppText.Get("SignInToYourAI_3d410b4")); }
            tokens = JsonSerializer.Deserialize<CloudTokens>(credential.Password) ?? throw new IOException(AppText.Get("SignInToYourAI_99a281f"));
        }
        if (tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
        {
            tokens = await OAuthPkce.RefreshAsync(aiHttp, PrivateServiceConfiguration.AiOAuth(), tokens, token);
            SaveManagedAiTokens(vault, tokens, generation, token);
        }
        return tokens.AccessToken;
    }

    private Task StartAiChatAsync() => RunAiStartupAsync(async token =>
    {
        if (!PrivateServiceConfiguration.AiConfigured) return;
        await EnsureManagedAiAccountAsync(token);
        aiClient ??= new AiServiceClient(aiHttp, new Uri(PrivateServiceConfiguration.Read("AI_BASE_URL")), AiAccessTokenAsync);
        _ = await aiClient.UserInfoAsync(token);
        var scheme = await aiClient.GetSchemeAsync(ChatSchemeId, token);
        if (scheme.Kind != "conversation" || !scheme.Profiles.Any(profile => profile.Visible && profile.Allowed))
            throw new IOException(AppText.Get("NoAIModelsAreAvailable_5349a3b"));
        var credits = await aiClient.CreditsAsync(token);
        if (SelectedByokProfile is not null)
        {
            preferencesService.Preferences.SelectedAiByokProfile = null;
            await preferencesService.SaveAsync();
        }
        await aiRunning;
        if (isDisposed || systemSessionLocked || !aiRunning.IsCompleted) return;
        token.ThrowIfCancellationRequested();
        aiCredits = credits;
        aiChatScheme = scheme;
        aiChatStarted = true; NewAiConversation(); await RefreshAiHistoryAsync(); UpdateTrailingSidebarPresentation();
        CanvasAiChatPanel.SetStatus(AiCreditText());
    });

    private async Task RunAiStartupAsync(Func<CancellationToken, Task> start, bool replacePending = false)
    {
        if (isDisposed || systemSessionLocked || aiStartup is not null && !replacePending) return;
        aiStartup?.Cancel();
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        aiStartup = startup;
        try { await start(startup.Token); }
        catch (OperationCanceledException) when (startup.IsCancellationRequested) { }
        finally { if (ReferenceEquals(aiStartup, startup)) aiStartup = null; }
    }

    private async Task StopAiChatAsync()
    {
        aiChatStarted = false;
        aiStartup?.Cancel();
        aiHistoryLoad?.Cancel();
        aiTurn?.Cancel();
        aiProposalPreview?.Close();
        aiChatWindow?.Close();
        UpdateTrailingSidebarPresentation();
        await aiRunning;
        aiCredits = null;
        aiChatScheme = null;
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
    {
        if (aiConversation?.Route is { Mode: BasicByok }) return AppText.Get("ByokModelBillingNote");
        var credits = aiCredits?["data"] as JsonObject ?? aiCredits;
        return credits?["balance"] is { } balance ? $"AI credits: {balance}" : "Ctrl+Enter to send";
    }

    private AIChatView.ModelOption[] SchemeModelOptions(string? existingProfile = null) =>
        aiChatScheme?.Profiles.Where(profile => profile.Allowed && (profile.Visible || profile.Id == existingProfile))
            .Select(profile => new AIChatView.ModelOption(profile.Id, profile.Name)).ToArray() ?? [];

    private void NewAiConversation()
    {
        aiHistoryLoad?.Cancel();
        aiProposalPreview?.Close();
        securityLockedConversationId = null; CanvasAiChatPanel.SetPrivacyShield(false);
        var direct = SelectedByokProfile;
        AiConversationRoute? route = null;
        if (direct is not null)
        {
            CanvasAiChatPanel.SetModels([direct.Model], direct.Model);
            route = ByokRoute(direct, preferencesService.Preferences.AiOptimizedByok ? OptimizedByok : BasicByok);
        }
        else if (aiChatScheme is { } scheme)
        {
            CanvasAiChatPanel.SetModelOptions(SchemeModelOptions(), preferencesService.Preferences.AiSchemeDefaultProfile ?? scheme.DefaultProfileId);
            route = new(PlatformSchemeRoute, SchemeId: scheme.Id, ProfileId: CanvasAiChatPanel.Model);
        }
        else CanvasAiChatPanel.SetModels([], null);
        aiConversation = new(Guid.NewGuid().ToString("N"), "New conversation", DateTimeOffset.UtcNow,
            CanvasAiChatPanel.Model ?? "", [], [], route);
        aiOrigins.Clear(); aiImages.Clear(); aiFileIds.Clear(); aiRevertCheckpoint = null; aiRevertPath = null;
        CanvasAiChatPanel.ResetMessages([]); CanvasAiChatPanel.SetAttachments(0); CanvasAiChatPanel.SetStatus(AiCreditText());
        CanvasAiChatPanel.UseByokModelPicker(route is { Mode: BasicByok or OptimizedByok });
        UpdateAiImageCapability();
    }
    private async Task RefreshAiHistoryAsync() => CanvasAiChatPanel.SetHistory(await aiConversations.ListAsync());
    private async Task LoadAiConversationAsync(string id)
    {
        if (isDisposed || systemSessionLocked || !aiChatStarted || !aiRunning.IsCompleted) return;
        aiHistoryLoad?.Cancel();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        aiHistoryLoad = operation;
        var token = operation.Token;
        try
        {
            AiConversation? conversation = null;
            try { conversation = await aiConversations.LoadAsync(id, token: token); }
            catch (LockedConversationException)
            {
                token.ThrowIfCancellationRequested();
                string? key = await RequestRecoveryKeyAsync(AppText.Get("UnlockConversation_db11d17"), AppText.Get("UnlockThisConversationToContinue_9c2bcbc"), validate: async recovery =>
                {
                    conversation = await aiConversations.LoadAsync(id, recovery, token) ?? throw new IOException(AppText.Get("TheConversationIsNoLonger_88fea84"));
                    token.ThrowIfCancellationRequested();
                    SaveRecoveryKey(recovery);
                }, xamlRoot: CanvasAiChatPanel.XamlRoot,
                    authenticationOwner: aiChatWindow is { } window ? WinRT.Interop.WindowNative.GetWindowHandle(window) : null,
                    cancellationToken: token);
                if (key is null) return;
            }
            token.ThrowIfCancellationRequested();
            if (conversation is null || systemSessionLocked || isDisposed) return;
            aiProposalPreview?.Close();
            securityLockedConversationId = null; CanvasAiChatPanel.SetPrivacyShield(false);
            aiConversation = conversation; aiOrigins.Clear(); foreach (string path in conversation.FileOrigins) aiOrigins.Add(path);
            aiImages.Clear(); aiRevertCheckpoint = null; CanvasAiChatPanel.ResetMessages(conversation.Messages); CanvasAiChatPanel.SetAttachments(0);
            SetAiConversationModels(conversation);
            if (aiChatScheme is null && conversation.Route is { Mode: PlatformSchemeRoute } && PrivateServiceConfiguration.AiConfigured)
            {
                await StartAiServiceOnlyAsync();
                var scheme = await aiClient!.GetSchemeAsync(ChatSchemeId, token);
                if (!ReferenceEquals(aiConversation, conversation) || systemSessionLocked || isDisposed) return;
                token.ThrowIfCancellationRequested();
                aiChatScheme = scheme;
                SetAiConversationModels(conversation);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(aiHistoryLoad, operation)) aiHistoryLoad = null;
        }
    }

    private async Task LockAiConversationAsync()
    {
        if (securityLockedConversationId is not null || aiConversation is not { } conversation) return;
        var token = securityAccessCancellation.Token;
        string? key = await EnsureRecoveryKeyAsync();
        if (key is null || !ReferenceEquals(aiConversation, conversation) || systemSessionLocked) return;
        await aiConversations.SaveAsync(conversation, token);
        await aiConversations.LockAsync(conversation.Id, key, token);
        if (ReferenceEquals(aiConversation, conversation)) NewAiConversation();
        await RefreshAiHistoryAsync();
    }

    private async Task DeleteAiConversationAsync()
    {
        if (aiConversation is not { } conversation) return;
        var token = securityAccessCancellation.Token;
        if (!await ShowCloudFormAsync(AppText.Get("DeleteConversation_44801fe"), new TextBlock { Text = AppText.Get("ThisRemovesTheConversationFrom_df4c297"), TextWrapping = TextWrapping.Wrap },
            AppText.Get("Delete_e2d0a54"), CanvasAiChatPanel.XamlRoot, token)) return;
        if (!ReferenceEquals(aiConversation, conversation) || systemSessionLocked) return;
        await aiConversations.DeleteAsync(conversation.Id, token);
        if (ReferenceEquals(aiConversation, conversation)) NewAiConversation();
        await RefreshAiHistoryAsync();
    }

    private async Task SendAiMessageAsync()
    {
        if (CanvasAiChatPanel.Prompt.Length == 0 || CanvasAiChatPanel.Model is not { } model || aiTurn is not null) return;
        aiConversation ??= new(Guid.NewGuid().ToString("N"), "New conversation", DateTimeOffset.UtcNow, model, [], []);
        string? path = currentDocumentPath, context = CurrentInsertContext;
        bool edits = CanvasAiChatPanel.AllowEdits, files = CanvasAiChatPanel.AllowFiles;
        bool hasFileContext = path is not null && context is not null && IsAutomationFileAllowed(path) && !IsProtectedDrawing(path);
        bool proposalTarget = aiConversation.Route is not null && (!edits || !hasFileContext);
        using AiProposalTurn? proposal = proposalTarget ? new(this) : null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        aiTurn = cancellation; CanvasAiChatPanel.SetBusy(true);
        aiTurnHasRevertCheckpoint = false;
        bool turnStarted = false;
        try
        {
            AiAgentSession agent;
            JsonArray tools;
            bool isDirect = aiConversation.Route is { Mode: BasicByok };
            bool imagesSupported = AiModelAllowsImages(aiConversation.Route, model);
            if (!imagesSupported && (aiImages.Count > 0 || AiConversationContext.ContainsImages(aiConversation.Messages)))
                throw new IOException(AppText.Get("AiImagesUnsupported"));
            bool advertiseWrites = edits || proposalTarget;
            Task<bool> CompactAfterOverflow(CancellationToken token) =>
                OnUiAsync(() => CompactAiConversationAsync(aiConversation!, model, token, overflow: true), token);
            if (isDirect)
            {
                if (!PrivateServiceConfiguration.BasicByokConfigured || !aiChatStarted)
                    throw new IOException(AppText.Get("ByokServiceUnavailable"));
                var profile = RequireByokProfile(aiConversation.Route!);
                string key = ByokKey(profile.Id);
                var configuration = new AiByokConfiguration(profile);
                var direct = new AiByokClient(byokHttp, configuration);
                tools = AiToolContracts.LoadBasic(PrivateServiceConfiguration.ToolContractsDirectory, advertiseWrites, files && hasFileContext);
                agent = new((request, token) =>
                {
                    JsonArray wireMessages = [BasicByokPrompt()];
                    if (configuration.WebSearchPrompt is { } capability)
                        wireMessages.Add(new JsonObject { ["role"] = "system", ["content"] = $"Provider-hosted web search is enabled.\n{capability}\nUse provider search for current information and cite the sources actually returned." });
                    foreach (var message in request["messages"]!.AsArray()) wireMessages.Add(message?.DeepClone());
                    return direct.StreamAsync(key, model, wireMessages, request["tools"]!.AsArray(), token);
                }, maxSteps: 30, compact: CompactAfterOverflow);
            }
            else
            {
                await StartAiServiceOnlyAsync();
                tools = AiToolContracts.LoadAi(PrivateServiceConfiguration.ToolContractsDirectory, advertiseWrites, files && hasFileContext);
                if (aiConversation.Route is { Mode: OptimizedByok, SchemeId: ChatSchemeId } byok)
                {
                    var profile = RequireByokProfile(byok);
                    await RequireOptimizedByokAsync();
                    var config = new AiByokConfiguration(profile);
                    string key = ByokKey(profile.Id);
                    agent = new((request, token) => aiClient!.StreamByokSchemeAsync(ChatSchemeId, model, config, key, request, token), maxSteps: 30, compact: CompactAfterOverflow);
                }
                else if (aiConversation.Route is { Mode: PlatformSchemeRoute, SchemeId: ChatSchemeId } route)
                {
                    if (!SchemeModelOptions(route.ProfileId).Any(option => option.Id == model))
                        throw new IOException(AppText.Get("NoAIModelsAreAvailable_5349a3b"));
                    aiConversation = aiConversation with { Route = route with { ProfileId = model } };
                    agent = new((request, token) => aiClient!.StreamSchemeAsync(ChatSchemeId, model, request, token), maxSteps: 30, compact: CompactAfterOverflow);
                }
                else if (aiConversation.Route is null && SelectedByokProfile is null)
                    agent = new(aiClient!.StreamAsync, compact: CompactAfterOverflow);
                else throw new IOException("Select this conversation's AI service to continue.");
            }
            tools = new JsonArray(tools.OfType<JsonObject>().Where(tool =>
            {
                string name = tool["name"]!.GetValue<string>();
                return ((imagesSupported && hasFileContext) || name != "read_canvas_image") &&
                    (!proposalTarget || (ProposalCanvasTools.Contains(name) || (hasFileContext ?
                        name is not ("set_canvas_preferences" or "add_library_item_to_canvas" or "rename_file" or "restore_file_history" or "export") :
                        NoFileContextTools.Contains(name))));
            }).Select(tool => tool.DeepClone()).ToArray());
            foreach (string source in aiOrigins) await EnsureAiFileAllowedAsync(source, cancellation.Token);
            if (hasFileContext && !aiOrigins.Contains(path!))
            {
                await EnsureAiFileAllowedAsync(path!, cancellation.Token);
                aiOrigins.Add(path!);
            }
            if (AiConversationContext.ShouldCompact(aiConversation.Messages, AiContextWindow(aiConversation, model)))
            {
                try { await CompactAiConversationAsync(aiConversation, model, cancellation.Token); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Keep the pending prompt and try the normal send if preventive compaction fails.
                    CanvasAiChatPanel.SetStatus(exception.Message);
                }
            }
            JsonObject user = new() { ["id"] = Guid.NewGuid().ToString("N"), ["role"] = "user", ["content"] = CanvasAiChatPanel.Prompt };
            if (aiImages.Count > 0) user["files"] = aiImages.DeepClone(); aiImages.Clear(); CanvasAiChatPanel.SetAttachments(0); CanvasAiChatPanel.ClearPrompt();
            aiConversation.Messages.Add(user);
            turnStarted = true;
            CanvasAiChatPanel.UpdateMessage(user);
            string title = aiConversation.Title == "New conversation" ? user["content"]!.GetValue<string>()[..Math.Min(60, user["content"]!.GetValue<string>().Length)] : aiConversation.Title;
            aiConversation = aiConversation with { Title = title, UpdatedAt = DateTimeOffset.UtcNow, Model = model, FileOrigins = aiOrigins.ToArray() };
            await aiConversations.SaveAsync(aiConversation, cancellation.Token);
            await agent.RunAsync(model, AiAgentId, aiConversation.Messages, tools,
                (name, arguments, token) => OnUiAsync(() =>
                {
                    if (name == "read_me" && isDirect)
                        return Task.FromResult(new JsonObject { ["guide"] = preferencesService.Preferences.McpReadMe ?? DefaultMcpReadMe });
                    if (proposal is not null && ProposalCanvasTools.Contains(name)) return proposal.ExecuteAsync(name, arguments, token);
                    if (!hasFileContext && name is ("file_access_status" or "get_current_file"))
                        return Task.FromResult(new JsonObject { ["currentFile"] = false, ["otherFiles"] = false, ["editCanvas"] = false });
                    return ExecuteAiToolAsync(name, arguments, path, context, edits, files, mcp: false, token);
                }, finishDispatchedWork: name is "adjust_elements" or "insert_math" or "add_library_item_to_canvas", token),
                message => OnUiAsync(() => { CanvasAiChatPanel.UpdateMessage(message); return Task.FromResult(true); }, cancellation.Token), cancellation.Token);
            if (!isDirect) aiCredits = await aiClient!.CreditsAsync(cancellation.Token);
            CanvasAiChatPanel.SetStatus(AiCreditText());
        }
        catch (OperationCanceledException) { CanvasAiChatPanel.SetStatus(AppText.Get("Stopped_1a4f630")); }
        catch (Exception exception) { CanvasAiChatPanel.SetStatus(exception.Message); }
        finally
        {
            if (turnStarted && aiConversation is not null)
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
        RequireAiImageCapability();
        var conversation = aiConversation;
        var token = securityAccessCancellation.Token;
        FileOpenPicker picker = new() { ViewMode = PickerViewMode.Thumbnail };
        foreach (string type in new[] { ".png", ".jpg", ".jpeg", ".webp" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var picked = await picker.PickMultipleFilesAsync();
        if (!CanAttach()) return;
        RequireAiImageCapability();
        JsonArray pending = [];
        foreach (var file in picked)
        {
            if (aiImages.Count + pending.Count >= 4) throw new IOException(AppText.Get("AttachUpToFourImages_eac0293"));
            if ((await file.GetBasicPropertiesAsync()).Size > 8 * 1024 * 1024) throw new IOException(AppText.Get("ChooseImagesSmallerThanMB_3833f81"));
            byte[] bytes = await File.ReadAllBytesAsync(file.Path, token);
            if (bytes.Length > 8 * 1024 * 1024) throw new IOException(AppText.Get("ChooseImagesSmallerThanMB_3833f81"));
            string mime = Path.GetExtension(file.Path).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
            pending.Add(new JsonObject { ["type"] = "base64EncodedImage", ["data"] = $"data:{mime};base64,{Convert.ToBase64String(bytes)}" });
        }
        if (!CanAttach()) return;
        RequireAiImageCapability();
        if (aiImages.Count + pending.Count > 4) throw new IOException(AppText.Get("AttachUpToFourImages_eac0293"));
        foreach (var image in pending) aiImages.Add(image?.DeepClone());
        CanvasAiChatPanel.SetAttachments(aiImages.Count);

        bool CanAttach() => !isDisposed && !systemSessionLocked && !token.IsCancellationRequested &&
            ReferenceEquals(aiConversation, conversation) && aiRunning.IsCompleted && securityLockedConversationId is null;
    }

    private void DetachAiChat()
    {
        if (!aiChatStarted) return;
        if (aiChatWindow is not null) { aiChatWindow.Activate(); return; }
        aiChatParent = CanvasAiChatPanel.Parent as Panel; if (aiChatParent is null) return;
        aiChatParent.Children.Remove(CanvasAiChatPanel); aiChatWindow = new Window { Title = AppText.Get("AIChatExcalidrawZ_f8bf18b"), Content = CanvasAiChatPanel };
        aiChatWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(480, 760)); CanvasAiChatPanel.Visibility = Visibility.Visible;
        aiChatWindow.Closed += (_, _) => { aiChatWindow.Content = null; aiChatWindow = null; aiChatParent.Children.Add(CanvasAiChatPanel); UpdateTrailingSidebarPresentation(); };
        aiChatWindow.Activate(); UpdateTrailingSidebarPresentation();
    }

    private Task StartAiServiceOnlyAsync()
    { if (!PrivateServiceConfiguration.AiConfigured) throw new IOException(AppText.Get("AIIsComingSoon_8c5fdba")); aiClient ??= new(aiHttp, new Uri(PrivateServiceConfiguration.Read("AI_BASE_URL")), AiAccessTokenAsync); return Task.CompletedTask; }
    private async Task DisposeAiAsync()
    { aiTurn?.Cancel(); aiProposalPreview?.Close(); aiChatWindow?.Close(); await aiRunning; aiConversations.Dispose(); aiHttp.Dispose(); byokHttp.Dispose(); }
}
