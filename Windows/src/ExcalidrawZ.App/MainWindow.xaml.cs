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
    }

    private readonly AtomicFileDocumentStore documentStore = new();
    private readonly DefaultLibraryDocumentService defaultLibraryDocuments;
    private readonly LibraryWorkspaceService libraryWorkspace;
    private readonly PreferencesService preferencesService;
    private readonly string libraryRootPath;
    private readonly string collaborationRoomsPath;
    private readonly string collaborationProfilePath;
    private readonly string linkedStoragePlaceholderDismissedPath;
    private readonly string defaultGroupPath;
    private readonly Dictionary<string, NavigationViewItem> groupNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavigationViewItem> documentNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private WebViewCanvasHost? canvasHost;
    private string? currentDocumentPath;
    private CollaborationRoomItem? currentCollaborationRoom;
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
        defaultLibraryDocuments = new DefaultLibraryDocumentService(documentStore, defaultGroupPath);
        libraryWorkspace = new LibraryWorkspaceService(libraryRootPath);

        preferencesService = new PreferencesService(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ExcalidrawZ", "preferences", "settings.json"));
        InitializeComponent();
        SettingsViewControl.InitializePreferences(preferencesService);
        preferencesService.Changed += SettingsPage_PreferencesChanged;
        InitializeCanvasLibraries();
        InitializeFileHistory();
        InitializePresentation();
        InitializeTrailingSidebar();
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
        SetTitleBar(AppTitleBar);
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
        LinkedStorageHeader.ContextFlyout = CreateLinkedStorageHeaderContextFlyout();
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        HideCollaborationLoading();
        DisposeCollaborationPreviews();
        linkedFolderReads.Cancel();
        linkedFolderReads.Dispose();
        _ = DisposeLinkedFolderPersistenceAsync();
        mermaidInsertDialog?.Hide();
        pdfInsertDialog?.Hide();
        mathInsertDialog?.Hide();
        foreach (var request in contentInsertRequests.Values) request.TrySetCanceled();
        DisposeDrawingExport();
        ClearSidebarDragState();
        StopSidebarReorderAnimations();
        StopTrailingSidebarAnimation();
        CompleteActiveFileCover();
        _ = SettingsViewControl.DisposeAsync().AsTask();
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
        historyPreviewCancellation.Cancel();
        _ = DisposeFileHistoryAsync();
        _ = DisposePresentationAsync();
        pendingDocumentLoad?.Completion.TrySetCanceled();
        pendingDocumentSnapshot?.Completion.TrySetCanceled();
        documentSyncSession.Reset();

        if (canvasHost is not null)
        {
            canvasHost.MessageReceived -= CanvasHost_MessageReceived;
            canvasHost.Dispose();
            canvasHost = null;
        }

        GC.SuppressFinalize(this);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        SetActiveToolbarTool(activeToolbarTool);
        UpdateCanvasToolbarLayout();
        _ = RevalidateLinkedFoldersAsync();

        try
        {
            if (startupDocumentPath is not null)
            {
                ShowPage(MainPage.Canvas);
            }

            canvasHost = new WebViewCanvasHost(CanvasWebView, () => CanvasEndpointConfiguration.Load(
                Path.Combine(AppContext.BaseDirectory, "Config", "Secrets.json")).RequireCollaborationPage());
            canvasHost.MessageReceived += CanvasHost_MessageReceived;
            canvasHost.MessageRejected += (_, reason) => ViewModel.StatusText = reason;
            canvasHost.ExternalNavigationBlocked += (_, uri) =>
                ViewModel.StatusText = $"Blocked external navigation: {uri.Host}";

            string contentRoot = Path.Combine(AppContext.BaseDirectory, "CanvasContent");
            await canvasHost.InitializeAsync(contentRoot);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Canvas startup failed: {exception.Message}";
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.WindowTitle))
        {
            Title = ViewModel.WindowTitle;
        }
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
            MovePointerFocusToPage(HomePage, HomeNavigationItem);
            return;
        }

        if (IsVisualDescendantOf(focused, CollaborationNameTextBox) &&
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

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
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
        if (!documentSyncSession.IsDirty && pendingPresentationConfigurations.Count == 0 && presentationSaveTasks.Count == 0 &&
            !HasPendingLinkedFolderSave && !HasPendingCollaborationPreview)
        {
            return;
        }

        args.Cancel = true;
        isClosingAfterFlush = true;
        CanvasPresentationPanel.IsEnabled = false;
        bool saved;
        try
        {
            bool drawingSaved = await FlushCurrentDocumentAsync("windowClosing");
            bool presentationSaved = await FlushPresentationSettingsAsync();
            bool foldersSaved = await FlushLinkedFolderCatalogAsync();
            saved = drawingSaved && presentationSaved && foldersSaved;
        }
        finally
        {
            isClosingAfterFlush = false;
            CanvasPresentationPanel.IsEnabled = true;
        }
        if (saved)
        {
            allowWindowClose = true;
            Close();
        }
    }
}
