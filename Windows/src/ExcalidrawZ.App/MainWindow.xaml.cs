using System.ComponentModel;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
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
        set => activeCanvasSession.DocumentPath = value;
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
        defaultGroupPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ExcalidrawZ",
            "documents",
            "default");
        libraryRootPath = Directory.GetParent(defaultGroupPath)?.FullName ??
            throw new InvalidOperationException("The default group must have a library root.");
        collaborationRoomsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ExcalidrawZ",
            "collaboration",
            "rooms.json");
        collaborationProfilePath = Path.Combine(
            Path.GetDirectoryName(collaborationRoomsPath) ??
                throw new InvalidOperationException("The collaboration folder is unavailable."),
            "profile.txt");
        collaborationPreviewStore = new CollaborationPreviewStore(Path.Combine(
            Path.GetDirectoryName(collaborationRoomsPath)!, "previews"));
        linkedStoragePlaceholderDismissedPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ExcalidrawZ",
            "preferences",
            "linked-storage-placeholder.dismissed");
        linkedFolderCatalogStore = new LinkedFolderCatalogStore(Path.Combine(
            Path.GetDirectoryName(linkedStoragePlaceholderDismissedPath)!, "local-folders.json"));
        activeGroupPath = defaultGroupPath;
        preferencesService = new PreferencesService(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ExcalidrawZ", "preferences", "settings.json"));
        libraryCatalog = new LibraryCatalog(libraryRootPath, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "library", "catalog.sqlite3"));
        preferencesService.Catalog = libraryCatalog;
        defaultLibraryDocuments = new DefaultLibraryDocumentService(documentStore, defaultGroupPath, libraryCatalog);
        libraryWorkspace = new LibraryWorkspaceService(libraryRootPath, libraryCatalog);
        InitializeComponent();
        sidebarPageSelection = new(ShellNavigationView, SettingsButton);
        activeCanvasSession = localCanvasSession = CreateCanvasSession(LocalCanvasWebView);
        SettingsViewControl.InitializePreferences(preferencesService);
        SettingsViewControl.RecordAnnotationShortcut = () => RunMenuActionAsync("Screen annotation shortcut", RecordAnnotationShortcutAsync);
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
        Title = ViewModel.WindowTitle;

        MyFilesHeader.ContextFlyout = CreateLibraryHeaderContextFlyout();
        LinkedStorageHeader.ContextFlyout = CreateLinkedStorageAddFlyout();
        LinkedStorageAddButton.Flyout = CreateLinkedStorageAddFlyout();
        LinkedStorageEmptyAddButton.Flyout = CreateLinkedStorageAddFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom);
        UpdateSidebarSelection();
        InitializeLockedContentSession();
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
        CompleteActiveFileCover();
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
        pendingDocumentLoad?.Completion.TrySetCanceled();
        pendingDocumentSnapshot?.Completion.TrySetCanceled();
        documentSyncSession.Reset();

        foreach (CanvasSession session in CanvasSessions.ToArray()) DisposeCanvasSession(session);
        collaborationSessions.Clear();

        GC.SuppressFinalize(this);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        try { await ResumePendingFileLockAsync(); await ResumeRecoveryMigrationAsync(); }
        catch (Exception exception) { RootGrid.IsHitTestVisible = false; ViewModel.StatusText = "Recovery-key update could not finish: " + exception.Message; return; }
        UpdateWindowHeader();
        QueueTitleBarRegions();
        SetActiveToolbarTool(activeToolbarTool);
        UpdateCanvasToolbarLayout();
        _ = RevalidateLinkedFoldersAsync();
        _ = RestoreCloudStorageAsync();
        _ = UpdateMcpAsync();
        InitializeAnnotationShortcut();
        QueueAutomaticBackup();

        try
        {
            string? firstDocument = startupDocumentPath ?? (externalFileRequests.TryPeek(out string? queued) ? queued : null);
            if (firstDocument is not null)
            {
                ShowFileOpenCover(firstDocument);
                ShowPage(MainPage.Canvas);
            }

            string contentRoot = Path.Combine(AppContext.BaseDirectory, "CanvasContent");
            await localCanvasSession.Host.InitializeAsync(contentRoot);
        }
        catch (Exception exception)
        {
            canvasStartupFailed = true;
            CancelFileOpenTransition(activeFileOpenTransition);
            ShowPage(MainPage.Home);
            ViewModel.StatusText = $"Canvas startup failed: {exception.Message}";
            await ShowErrorDialogAsync("Couldn’t start the canvas", exception.Message);
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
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
        if (allowWindowClose)
        {
            return;
        }

        if (isClosingAfterFlush)
        {
            args.Cancel = true;
            return;
        }
        if (!HasPendingWindowCloseWork)
        {
            return;
        }

        args.Cancel = true;
        _ = RunMenuActionAsync("Close window", RequestWindowCloseAsync);
    }

    private bool HasPendingWindowCloseWork => CanvasSessions.Any(session => session.Sync.IsDirty) ||
        !automaticRelockTask.IsCompleted || cloudConflictSheetOpen ||
        pendingPresentationConfigurations.Count > 0 || presentationSaveTasks.Count > 0 || HasPendingLinkedFolderSave ||
        HasPendingCollaborationPreview || annotationClipboard.HasPendingPersistence;

    private async Task RequestWindowCloseAsync()
    {
        if (isDisposed || isClosingAfterFlush) return;
        if (!HasPendingWindowCloseWork) { CloseWindowAfterFlush(); return; }
        isClosingAfterFlush = true;
        CanvasPresentationPanel.IsEnabled = false;
        bool saved;
        try
        {
            await automaticRelockTask;
            cloudConflictCancellation?.Cancel(); if (cloudConflictIdle is { } idle) await idle.Task;
            bool drawingSaved = await FlushCanvasSessionsAsync("windowClosing");
            bool presentationSaved = await FlushPresentationSettingsAsync();
            bool foldersSaved = await FlushLinkedFolderCatalogAsync();
            bool clipboardSaved = await FlushAnnotationClipboardForExitAsync();
            saved = drawingSaved && presentationSaved && foldersSaved && clipboardSaved;
        }
        finally
        {
            isClosingAfterFlush = false;
            CanvasPresentationPanel.IsEnabled = true;
        }
        if (saved)
        {
            CloseWindowAfterFlush();
        }
    }

    private void CloseWindowAfterFlush()
    {
        allowWindowClose = true;
        // Do not destroy the window reentrantly while AppWindow.Closing is still dispatching.
        if (!DispatcherQueue.TryEnqueue(() => { if (!isDisposed) Close(); })) Close();
    }

    private async Task<bool> FlushAnnotationClipboardForExitAsync()
    {
        try
        {
            if (await annotationClipboard.FlushForExitAsync()) return true;
            await ShowErrorDialogAsync("Couldn’t finish copying",
                "The Clipboard is still busy. ExcalidrawZ will stay open to keep your copied image available. Close the app again to retry.");
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t finish copying", "Your copied content is being kept available. " + exception.Message);
        }
        return false;
    }
}
