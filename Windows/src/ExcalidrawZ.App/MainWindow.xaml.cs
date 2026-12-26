using System.ComponentModel;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Preferences;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow : Window, IDisposable
{
    private enum MainPage
    {
        Home,
        FileHome,
        Collaboration,
        Settings,
        Canvas,
        Trash,
    }

    private readonly ProtectedDocumentStore documentStore = new(new AtomicFileDocumentStore());
    private readonly DefaultLibraryDocumentService defaultLibraryDocuments;
    private readonly LibraryWorkspaceService libraryWorkspace;
    private readonly LibraryCatalog libraryCatalog;
    private readonly PreferencesService preferencesService;
    private readonly Views.SidebarPageSelection sidebarPageSelection;
    private readonly string libraryRootPath;
    private readonly string collaborationRoomsPath;
    private readonly string collaborationProfilePath;
    private readonly string linkedStoragePlaceholderDismissedPath;
    private readonly string defaultGroupPath;
    private readonly Dictionary<string, NavigationViewItem> groupNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavigationViewItem> documentNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private string? currentDocumentPath
    {
        get => activeCanvasSession.DocumentPath;
        set
        {
            activeCanvasSession.DocumentPath = value;
            UpdateCloudEditorPath();
        }
    }
    private string activeGroupPath;
    private string? startupDocumentPath;
    private bool isCreatingDocument;
    private bool isDisposed;
    private bool isClosingAfterFlush;
    private bool allowWindowClose;
    private bool isToolbarLayoutQueued;
    private bool isNavigationPaneTransitioning;
    private string? appliedCanvasToolbarLayout;
    private bool isLinkedStoragePlaceholderDismissed;
    private MainPage currentPage = MainPage.Home;
    private MainPage settingsReturnPage = MainPage.Home;
    private string activeToolbarTool = "selection";

    public MainWindowViewModel ViewModel { get; } = new();

    public MainWindow(string? startupDocumentPath = null)
    {
        this.startupDocumentPath = startupDocumentPath;
        defaultGroupPath = Path.Combine(AppProfile.DataRoot, "documents", "default");
        libraryRootPath = Directory.GetParent(defaultGroupPath)?.FullName ??
            throw new InvalidOperationException(AppText.Get("TheDefaultGroupMustHave_171c31a"));
        collaborationRoomsPath = Path.Combine(AppProfile.DataRoot, "collaboration", "rooms.json");
        collaborationProfilePath = Path.Combine(
            Path.GetDirectoryName(collaborationRoomsPath) ??
                throw new InvalidOperationException(AppText.Get("TheCollaborationFolderIsUnavailable_005d709")),
            "profile.txt");
        collaborationPreviewStore = new CollaborationPreviewStore(Path.Combine(
            Path.GetDirectoryName(collaborationRoomsPath)!, "previews"));
        linkedStoragePlaceholderDismissedPath = Path.Combine(AppProfile.DataRoot, "preferences", "linked-storage-placeholder.dismissed");
        linkedFolderCatalogStore = new LinkedFolderCatalogStore(Path.Combine(
            Path.GetDirectoryName(linkedStoragePlaceholderDismissedPath)!, "local-folders.json"));
        activeGroupPath = defaultGroupPath;
        preferencesService = new PreferencesService(Path.Combine(AppProfile.DataRoot, "preferences", "settings.json"));
        libraryCatalog = new LibraryCatalog(libraryRootPath, Path.Combine(AppProfile.DataRoot, "library", "catalog.sqlite3"));
        preferencesService.Catalog = libraryCatalog;
        defaultLibraryDocuments = new DefaultLibraryDocumentService(documentStore, defaultGroupPath, libraryCatalog);
        libraryWorkspace = new LibraryWorkspaceService(libraryRootPath, libraryCatalog);
        InitializeComponent();
        DebugBuildLabel.Visibility = AppProfile.IsDevelopment ? Visibility.Visible : Visibility.Collapsed;
        sidebarPageSelection = new(ShellNavigationView, SettingsButton);
        activeCanvasSession = localCanvasSession = CreateCanvasSession(LocalCanvasWebView);
        InitializeDesktopUpdates();
        SettingsViewControl.InitializePreferences(preferencesService);
        SettingsViewControl.RecordAnnotationShortcut = () => RunMenuActionAsync(AppText.Get("ScreenAnnotationShortcut_8850e12"), RecordAnnotationShortcutAsync);
        InitializeAdministrationSettings();
        SettingsViewControl.SubscriptionPlansRequested += SettingsView_SubscriptionPlansRequested;
        preferencesService.Changed += SettingsPage_PreferencesChanged;
        InitializeCanvasLibraries();
        InitializeFileHistory();
        fileHistoryStore.Catalog = libraryCatalog;
        presentationStore.Catalog = libraryCatalog;
        fileHistoryStore.EncodeSnapshot = (path, bytes, id) => documentStore.EncodeRelated(path, bytes, "checkpoint", id.ToString());
        fileHistoryStore.DecodeSnapshot = (path, bytes, id) => documentStore.DecodeRelated(path, bytes, "checkpoint", id.ToString());
        presentationStore.EncodeConfiguration = (path, bytes) => documentStore.EncodeRelated(path, bytes, "presentation", Guid.NewGuid().ToString());
        presentationStore.DecodeConfiguration = documentStore.DecodePresentation;
        InitializePresentation();
        InitializeTrailingSidebar();
        InitializeWindowMenu();
        SettingsViewControl.CaptureDrawingSettings = CaptureCurrentDrawingSettings;
        ApplySettings();
        systemSettings.ColorValuesChanged += SystemSettings_ColorValuesChanged;
        isLinkedStoragePlaceholderDismissed =
            File.Exists(linkedStoragePlaceholderDismissedPath);
        LoadDefaultLibraryDocuments();
        RestoreLinkedFolders();
        LoadCollaborationRooms();
        LoadCollaborationProfile();
        UpdateLinkedStorageEmptyState();

        RootGrid.ActualThemeChanged += RootGrid_ActualThemeChanged;
        RootGrid.AddHandler(
            UIElement.TappedEvent,
            (TappedEventHandler)RootGrid_Tapped,
            handledEventsToo: true);
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        RootGrid.Loaded += RootGrid_Loaded;
        Closed += MainWindow_Closed;
        AppWindow.Closing += AppWindow_Closing;

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        // QueueTitleBarRegions owns the caption and interactive regions for the shared toolbar.
        string appIconPath = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "AppIcon.ico");
        if (File.Exists(appIconPath))
        {
            AppWindow.SetIcon(appIconPath);
        }
        AppWindow.Resize(new SizeInt32(1280, 820));
        Title = AppProfile.DisplayName;

        MyFilesHeader.ContextFlyout = CreateLibraryHeaderContextFlyout();
        LinkedStorageHeader.ContextFlyout = CreateLinkedStorageAddFlyout();
        LinkedStorageAddButton.Flyout = CreateLinkedStorageAddFlyout();
        LinkedStorageEmptyAddButton.Flyout = CreateLinkedStorageAddFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom);
        UpdateSidebarSelection();
        InitializeLockedContentSession();
        InitializeFileHomeCards();
        InitializeLibraryTrash();
        InitializeViewerPeer();
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        DisposeDesktopUpdates();
        tipModalCompletion?.TrySetResult(false);
        sidebarPageSelection.Dispose();
        lockedContentMonitor?.Dispose();
        unlockSession.End();
        securityAccessCancellation.Cancel(); securityAccessCancellation.Dispose();
        DisposeAuthorization();
        annotationShortcut?.Dispose();
        annotationWindow?.Close();
        annotationClipboard.Dispose();
        featureTipDelay?.Stop();
        if (featureTip is not null) featureTip.IsOpen = false;
        _ = DisposeViewerPeerAsync();
        documentStore.Dispose();
        _ = DisposeCloudStorageAsync();
        _ = DisposeMcpAsync();
        _ = DisposeAiAsync();
        _ = DisposeAutomaticBackupsAsync();
        DisposeTitleBarInput();
        DisposeLinkedFolderMonitors();
        HideCollaborationLoading();
        DisposeCollaborationPreviews();
        linkedFolderReads.Cancel();
        linkedFolderReads.Dispose();
        _ = DisposeLinkedFolderPersistenceAsync();
        mermaidInsertDialog?.Hide();
        pdfInsertDialog?.Hide();
        nativeDropDialog?.Hide();
        mathInsertDialog?.Hide();
        DisposeDrawingExport();
        ClearSidebarDragState();
        StopSidebarReorderAnimations();
        StopTrailingSidebarAnimation();
        StopFileReturnTransition();
        CancelActiveFileCover();
        _ = SettingsViewControl.DisposeAsync().AsTask();
        SettingsViewControl.SubscriptionPlansRequested -= SettingsView_SubscriptionPlansRequested;
        preferencesService.Changed -= SettingsPage_PreferencesChanged;
        _ = preferencesService.DisposeAsync().AsTask();
        systemSettings.ColorValuesChanged -= SystemSettings_ColorValuesChanged;
        RootGrid.Loaded -= RootGrid_Loaded;
        RootGrid.ActualThemeChanged -= RootGrid_ActualThemeChanged;
        RootGrid.RemoveHandler(
            UIElement.TappedEvent,
            (TappedEventHandler)RootGrid_Tapped);
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        Closed -= MainWindow_Closed;
        AppWindow.Closing -= AppWindow_Closing;
        CancelScheduledAutosave();
        CancelScheduledAppStateAutosave();
        canvasSearchDebounceTimer?.Stop();
        libraryPreviewCancellation.Cancel();
        libraryPreviewCancellation.Dispose();
        importLibraryCancellation?.Cancel();
        collaborationSourceDialog?.Hide();
        subscriptionUpgradeDialog?.Hide();
        historyPreviewCancellation.Cancel();
        _ = DisposeFileHistoryAsync();
        _ = DisposePresentationAsync();
        foreach (CanvasSession session in CanvasSessions.ToArray()) DisposeCanvasSession(session);
        DisposeGeneratedTemporaryDrawings();
        collaborationSessions.Clear();

        GC.SuppressFinalize(this);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        try { await ResumeSecurityChangesAsync(); }
        catch (OperationCanceledException) when (isDisposed) { return; }
        catch (Exception exception) { RootGrid.IsHitTestVisible = false; ViewModel.StatusText = AppText.Get("RecoveryKeyUpdateCouldNot_4f1f310") + exception.Message; return; }
        QueueTrashHistoryCleanup();
        UpdateWindowHeader();
        QueueTitleBarRegions();
        SetActiveToolbarTool(activeToolbarTool);
        UpdateCanvasToolbarLayout();
        _ = RevalidateLinkedFoldersAsync();
        _ = RestoreCloudStorageAsync();
        _ = UpdateMcpAsync();
        InitializeAnnotationShortcut();
        QueueAutomaticBackup();
        _ = RunAutomaticUpdateChecksAsync();

        try
        {
            string? firstDocument = startupDocumentPath;
            if (firstDocument is null && externalFileRequests.TryPeek(out var queued) && queued.Kind == ExternalOpenKind.Drawing)
                firstDocument = startupExternalDrawingPath = queued.Value;
            if (firstDocument is not null)
            {
                ShowFileOpenCover(firstDocument);
                ShowPage(MainPage.Canvas);
            }

            string contentRoot = Path.Combine(AppContext.BaseDirectory, "CanvasContent");
            await localCanvasSession.Host.InitializeAsync(contentRoot, language: AppText.CanvasLanguage);
        }
        catch (Exception exception)
        {
            canvasStartupFailed = true;
            startupExternalDrawingPath = null;
            CancelFileOpenTransition(activeFileOpenTransition);
            ShowPage(MainPage.Home);
            ViewModel.StatusText = AppText.Format("CanvasStartupFailed_30c0922", exception.Message);
            await ShowErrorDialogAsync(AppText.Get("CouldnTStartTheCanvas_6dcf411"), exception.Message);
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.IsDirty)) cloudEditorIsDirty = ViewModel.IsDirty;
        if (args.PropertyName is nameof(MainWindowViewModel.IsDirty) or nameof(MainWindowViewModel.DocumentName)) QueueCloudStatusRefresh();
        if (args.PropertyName is nameof(MainWindowViewModel.WindowTitle))
        {
            UpdateWindowHeader();
        }
        UpdateWindowMenuState();
    }

    private void RootGrid_Tapped(object sender, TappedRoutedEventArgs args)
    {
        if (RootGrid.XamlRoot is null ||
            FocusManager.GetFocusedElement(RootGrid.XamlRoot) is not DependencyObject focused ||
            args.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (IsVisualDescendantOf(focused, HomeSearchBox) &&
            !IsVisualDescendantOf(source, HomeSearchBox))
        {
            HomeSearchBox.IsSuggestionListOpen = false;
            if (currentPage == MainPage.Home && IsVisualDescendantOf(source, HomePage))
                MovePointerFocusToPage(HomePage, HomeNavigationItem);
            return;
        }

        if (currentPage == MainPage.Collaboration && IsVisualDescendantOf(source, CollaborationPage) &&
            IsVisualDescendantOf(focused, CollaborationNameTextBox) &&
            !IsVisualDescendantOf(source, CollaborationNameTextBox))
        {
            MovePointerFocusToPage(CollaborationPage, CollaborationNavigationItem);
        }
    }

    private static void MovePointerFocusToPage(
        Control page,
        Control fallback)
    {
        // ScrollViewer is excluded from the tab order by default, and WinUI can
        // reject a programmatic focus request while that is true. Make it a
        // focus target only for this operation, then immediately restore the
        // normal tab order.
        page.IsTabStop = true;
        bool focusMoved = page.Focus(FocusState.Pointer);
        page.IsTabStop = false;
        if (!focusMoved)
        {
            fallback.Focus(FocusState.Pointer);
        }
    }

    private static bool IsVisualDescendantOf(
        DependencyObject candidate,
        DependencyObject ancestor)
    {
        for (DependencyObject? current = candidate;
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (allowWindowClose) return;
        args.Cancel = true;
        if (!isClosingAfterFlush)
            _ = RunMenuActionAsync(AppText.Get("CloseWindow_8b9de9c"), RequestWindowCloseAsync);
    }

    private bool HasPendingWindowWrites => CanvasSessions.Any(session => session.Sync.IsDirty && (session.Room is null || !session.IsFaulted)) ||
        !automaticRelockTask.IsCompleted || cloudConflictSheetOpen ||
        pendingPresentationConfigurations.Count > 0 || presentationSaveTasks.Count > 0 || HasPendingLinkedFolderSave ||
        !preferencesService.FlushAsync().IsCompleted || annotationClipboard.HasPendingPersistence;

    private Task RequestWindowCloseAsync() => CloseWindowAfterSavingAsync();

    private async Task CloseWindowAfterSavingAsync(Action? beforeClose = null)
    {
        if (isDisposed || isClosingAfterFlush || isSavingDrawingDeparture || isApplyingCloudRefresh) return;
        isClosingAfterFlush = true;
        bool presentationWasEnabled = CanvasPresentationPanel.IsEnabled;
        CanvasPresentationPanel.IsEnabled = false;
        try
        {
            // Leave the AppWindow.Closing callback before trying to close the window again.
            await Task.Yield();
            if (isDisposed) return;
            do
            {
                if ((HasPendingWindowWrites || HasPendingCollaborationPreview) &&
                    (!await FlushWindowWritesAsync() || isDisposed)) return;
                await FileCoverDiskCache.FlushAsync();
                if (isDisposed) return;
            }
            while (HasPendingWindowWrites);

            // WebView messages can arrive during any of the writes above. Close in the
            // same dispatcher turn as the final check so a newer revision cannot be skipped.
            beforeClose?.Invoke();
            allowWindowClose = true;
            Close();
        }
        finally
        {
            isClosingAfterFlush = false;
            if (!isDisposed)
            {
                allowWindowClose = false;
                CanvasPresentationPanel.IsEnabled = presentationWasEnabled;
            }
        }
    }

    private async Task<bool> FlushWindowWritesAsync()
    {
        await automaticRelockTask;
        cloudConflictCancellation?.Cancel();
        if (cloudConflictIdle is { } idle) await idle.Task;
        bool drawingSaved = await WithDrawingDepartureFeedbackAsync(FlushCanvasSessionsAsync);
        bool presentationSaved = await FlushPresentationSettingsAsync();
        bool foldersSaved = await FlushLinkedFolderCatalogAsync();
        await preferencesService.FlushAsync();
        bool clipboardSaved = await FlushAnnotationClipboardForExitAsync();
        return drawingSaved && presentationSaved && foldersSaved && clipboardSaved;
    }

    private async Task<bool> FlushAnnotationClipboardForExitAsync()
    {
        try
        {
            if (await annotationClipboard.FlushForExitAsync()) return true;
            await ShowErrorDialogAsync(AppText.Get("CouldnTFinishCopying_51ee049"),
                AppText.Get("TheClipboardIsStillBusy_2c9dd84"));
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTFinishCopying_51ee049"), AppText.Get("YourCopiedContentIsBeing_ce6b040") + exception.Message);
        }
        return false;
    }
}
