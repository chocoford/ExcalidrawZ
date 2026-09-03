using System.ComponentModel;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    private readonly string libraryRootPath;
    private readonly string collaborationRoomsPath;
    private readonly string collaborationProfilePath;
    private readonly string defaultGroupPath;
    private readonly Dictionary<string, NavigationViewItem> groupNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavigationViewItem> documentNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly long paneOpenCallbackToken;
    private WebViewCanvasHost? canvasHost;
    private string? currentDocumentPath;
    private CollaborationRoomItem? currentCollaborationRoom;
    private string activeGroupPath;
    private string? startupDocumentPath;
    private bool isCreatingDocument;
    private bool isDisposed;
    private bool isClosingAfterFlush;
    private bool allowWindowClose;
    private MainPage currentPage = MainPage.Home;
    private MainPage settingsReturnPage = MainPage.Home;
    private string activeToolbarTool = "selection";
    private string selectedTheme = "system";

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
        activeGroupPath = defaultGroupPath;
        defaultLibraryDocuments = new DefaultLibraryDocumentService(documentStore, defaultGroupPath);
        libraryWorkspace = new LibraryWorkspaceService(libraryRootPath);

        InitializeComponent();
        LoadDefaultLibraryDocuments();
        LoadCollaborationRooms();
        LoadCollaborationProfile();

        RootGrid.SizeChanged += RootGrid_SizeChanged;
        RootGrid.ActualThemeChanged += RootGrid_ActualThemeChanged;
        paneOpenCallbackToken = ShellNavigationView.RegisterPropertyChangedCallback(
            NavigationView.IsPaneOpenProperty,
            (_, _) => UpdateCanvasToolbarLayout());
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        RootGrid.Loaded += RootGrid_Loaded;
        Closed += MainWindow_Closed;
        AppWindow.Closing += AppWindow_Closing;

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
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
        RootGrid.Loaded -= RootGrid_Loaded;
        RootGrid.SizeChanged -= RootGrid_SizeChanged;
        RootGrid.ActualThemeChanged -= RootGrid_ActualThemeChanged;
        ShellNavigationView.UnregisterPropertyChangedCallback(
            NavigationView.IsPaneOpenProperty,
            paneOpenCallbackToken);
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        Closed -= MainWindow_Closed;
        AppWindow.Closing -= AppWindow_Closing;
        CancelScheduledAutosave();
        CancelScheduledAppStateAutosave();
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

        try
        {
            if (startupDocumentPath is not null)
            {
                ShowPage(MainPage.Canvas);
            }

            canvasHost = new WebViewCanvasHost(CanvasWebView);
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

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (allowWindowClose || !documentSyncSession.IsDirty)
        {
            return;
        }

        args.Cancel = true;
        if (isClosingAfterFlush)
        {
            return;
        }

        isClosingAfterFlush = true;
        bool saved = await FlushCurrentDocumentAsync("windowClosing");
        isClosingAfterFlush = false;
        if (saved)
        {
            allowWindowClose = true;
            Close();
        }
    }
}
