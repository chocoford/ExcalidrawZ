using ExcalidrawZ.Canvas.Bridge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static ExcalidrawZ.App.AppText;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly List<(MenuFlyoutItemBase Item, Func<bool> Enabled)> windowMenuBindings = [];
    private MenuFlyoutSubItem? recentFilesMenu;
    private string? recentFilesMenuSignature;

    private bool CanUseCanvasMenuCommands => !isDisposed && !isApplyingCloudRefresh && securityLockedDocumentPath is null && currentPage == MainPage.Canvas && ViewModel.IsCanvasReady &&
        pendingDocumentLoad is null && activeFileOpenTransition is null && CurrentInsertContext is not null && !IsCollaborationLoading &&
        !isInsertDialogOpen && !historyActionRunning && exportDialog is null;

    private void InitializeWindowMenu()
    {
        MenuBarItem file = AddMenu(Get("MenuFile"), "F");
        file.Items.Add(MenuAction(Get("NewDrawing"), CreateNewFileAsync, "Ctrl+N", () => CanCreateDrawingHere));
        file.Items.Add(MenuAction(Get("Open"), PickAndOpenDocumentAsync, "Ctrl+O"));
        recentFilesMenu = new() { Text = Get("OpenRecent") }; file.Items.Add(recentFilesMenu);
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(MenuAction(Get("Save"), () => ExecuteWindowCommandAsync("save-file"), "Ctrl+S", () => CanUseCanvasMenuCommands));
        file.Items.Add(MenuAction(Get("PrintMenu"), () => ShowDrawingExportAsync(Views.DrawingExportRoute.Pdf), "Ctrl+P", () => CanUseCanvasMenuCommands));
        file.Items.Add(MenuAction(Get("CloseDrawing"), () => ExecuteWindowCommandAsync("close-file"), "Ctrl+W", () => currentPage == MainPage.Canvas && TitleBarBackButton.IsEnabled));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(MenuAction(Get("Exit"), RequestWindowCloseAsync, "Alt+F4"));

        MenuBarItem edit = AddMenu(Get("MenuEdit"), "E");
        edit.Items.Add(CanvasCommandMenu(Get("Undo"), "undo", "Ctrl+Z"));
        edit.Items.Add(CanvasCommandMenu(Get("Redo"), "redo", "Ctrl+Y"));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(CanvasCommandMenu(Get("SelectAll"), "select-all", "Ctrl+A"));
        edit.Items.Add(CanvasCommandMenu(Get("DeleteSelection"), "delete-selection", "Delete"));

        MenuBarItem view = AddMenu(Get("MenuView"), "V");
        view.Items.Add(MenuAction(Get("OpenViewer"), OpenCanvasViewerAsync, enabled: () => CanUseCanvasMenuCommands));
        view.Items.Add(CanvasCommandMenu(Get("ActualSize"), "zoom-reset"));
        view.Items.Add(CanvasCommandMenu(Get("FitDrawing"), "zoom-fit", "Shift+1"));

        MenuBarItem tools = AddMenu(Get("MenuTools"), "T");
        tools.Items.Add(MenuAction(Get("AnnotateScreen"), () => StartScreenAnnotationAsync(region: false)));
        tools.Items.Add(MenuAction(Get("AnnotateRegion"), () => StartScreenAnnotationAsync(region: true)));
        MenuBarItem help = AddMenu(Get("MenuHelp"), "H");
        help.Items.Add(MenuAction(Get("WhatsNewMenu"), ShowWhatsNewAsync));
        help.Items.Add(new MenuFlyoutSeparator());
        help.Items.Add(MenuAction(Get("Website"), async () => { await Launcher.LaunchUriAsync(new Uri("https://excalidrawz.chocoford.com/")); }));
        help.Items.Add(MenuAction(Get("About"), ShowAboutFromMenuAsync));
        UpdateWindowMenuState();
    }

    private MenuBarItem AddMenu(string title, string accessKey)
    {
        MenuBarItem menu = new() { Title = title, AccessKey = accessKey };
        menu.PointerEntered += (_, _) => UpdateWindowMenuState();
        menu.GettingFocus += (_, _) => UpdateWindowMenuState();
        AppMenuBar.Items.Add(menu);
        return menu;
    }

    private MenuFlyoutItem MenuAction(string title, Func<Task> execute, string? shortcut = null, Func<bool>? enabled = null)
    {
        MenuFlyoutItem item = new() { Text = title, KeyboardAcceleratorTextOverride = shortcut ?? string.Empty };
        item.Click += async (_, _) => await RunMenuActionAsync(title, execute);
        if (enabled is not null) windowMenuBindings.Add((item, enabled));
        return item;
    }

    private MenuFlyoutItem CanvasCommandMenu(string title, string command, string? shortcut = null) => MenuAction(title, () =>
    {
        if (CanUseCanvasMenuCommands && CurrentInsertContext is { } context)
        {
            CanvasWebView.Focus(FocusState.Programmatic);
            canvasHost!.Send(BridgeMessage.Create(BridgeEvents.PerformCanvasCommand, new { contextId = context, command }));
        }
        return Task.CompletedTask;
    }, shortcut, () => CanUseCanvasMenuCommands);

    private async Task RunMenuActionAsync(string title, Func<Task> action)
    {
        if (isDisposed) return;
        try { await action(); }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = $"{title}: {exception.Message}"; }
        finally { if (!isDisposed) UpdateWindowMenuState(); }
    }

    private void UpdateWindowMenuState()
    {
        if (isDisposed) return;
        UpdateViewerBinding();
        foreach (var (item, enabled) in windowMenuBindings) item.IsEnabled = enabled();
        if (recentFilesMenu is null) return;
        var documents = ViewModel.VisibleRecentDocuments.Take(10).ToArray();
        string signature = string.Join('\n', documents.Select(document => document.Path));
        if (recentFilesMenuSignature == signature) return;
        recentFilesMenuSignature = signature;
        recentFilesMenu.Items.Clear();
        foreach (var document in documents)
            recentFilesMenu.Items.Add(MenuAction(document.DisplayName, () => OpenDocumentAsync(document.Path)));
        recentFilesMenu.IsEnabled = documents.Length > 0;
    }

    private async Task ExecuteWindowCommandAsync(string command)
    {
        switch (command)
        {
            case "new-file": await CreateNewFileAsync(); break;
            case "open-file": await PickAndOpenDocumentAsync(); break;
            case "save-file" when CanUseCanvasMenuCommands:
                await FlushCurrentDocumentAsync(recoverMissing: true); break;
            case "print-file" when CanUseCanvasMenuCommands:
                await ShowDrawingExportAsync(Views.DrawingExportRoute.Pdf); break;
            case "close-file" when currentPage == MainPage.Canvas && TitleBarBackButton.IsEnabled:
                if (currentDocumentPath is { } temporary && temporaryDocuments.Contains(temporary))
                { await CloseTemporaryDocumentsAsync([temporary]); break; }
                await NavigateBackAsync(); break;
        }
    }

    private async void WindowMenuKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        string? command = sender.Key switch { VirtualKey.O => "open-file", VirtualKey.S => "save-file", VirtualKey.W => "close-file", VirtualKey.P => "print-file", _ => null };
        if (command is null) return;
        args.Handled = true;
        await RunMenuActionAsync(command, () => ExecuteWindowCommandAsync(command));
    }

    private async Task ShowAboutFromMenuAsync()
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Title = AppProfile.DisplayName,
            Content = AppText.Format("VersionANativeWindowsWorkspace_ce85e33", typeof(MainWindow).Assembly.GetName().Version?.ToString(3)), CloseButtonText = AppText.Get("Close"),
        };
        await dialog.ShowAsync();
    }
}
