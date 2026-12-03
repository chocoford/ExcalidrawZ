#if DEBUG
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    private static readonly string[] SettingsCategories = ["general", "excalidraw", "media", "backups", "security", "storage", "ai", "fonts", "about"];
    private static readonly string[] DiagnosticFonts = ["Arial", "Consolas", "Segoe UI"];
    private static async Task CheckAllSettingsAsync(Grid root)
    {
        await using PreferencesService preferences = new(Path.Combine(AppContext.BaseDirectory, "settings-diagnostic-preferences.json"));
        SettingsView settings = new(); settings.InitializePreferences(preferences);
        var thumbnail = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png"));
        var mediaItem = new EmbeddedMediaItem("synthetic", "image/png", [1, 2, 3], [new("C:\\Synthetic\\Drawing.excalidraw", "image-1", true)]);
        LibraryBackupRecord backup = new("20261116", DateTimeOffset.Now, [new("Group/Drawing.excalidraw", 102400, "fixture"), new("Group/Second.excalidraw", 225280, "fixture")]);
        FrameworkElement Page(string category) => category switch
        {
            "fonts" => new FontsSettingsView(DiagnosticFonts, DiagnosticFonts.Take(2), _ => Task.CompletedTask, () => Task.CompletedTask),
            "media" => Media(), "backups" => Backups(), "security" => new SecuritySettingsView([]),
            "storage" => new ConnectedAccountsSettingsView(new[] { ("onedrive", "OneDrive", false) }),
            "ai" => new AISettingsView(false, false, _ => Task.FromResult(false), tabs => tabs, () => new Grid(), () => new McpSettingsView(false, false, 8490), () => new Grid()),
            _ => throw new InvalidOperationException("Unknown management page."),
        };
        MediaSettingsView Media() { MediaSettingsView view = new(); view.SetItems([new(mediaItem, thumbnail), new(mediaItem with { Id = "second" }, thumbnail)]); return view; }
        BackupSettingsView Backups() { BackupSettingsView view = new(); view.Browser.SetBackups([backup, backup with { Id = "previous", CreatedAt = backup.CreatedAt.AddDays(-1) }, backup with { Id = "older", CreatedAt = backup.CreatedAt.AddDays(-3) }]); return view; }
        settings.CreateManagementPage = Page;
        root.Children.Clear(); root.Children.Add(settings);
        await WaitSettingsLoadedAsync(root, settings);
        Check(Descendants<TextBlock>(settings).Any(label => label.Text == "Security") == AppFeatureAvailability.ContentEncryption,
            "The Security entry must follow encryption availability; its internal diagnostic page remains available.");
        foreach (string category in SettingsCategories)
        {
            settings.ShowCategoryForDiagnostics(category); await Task.Delay(20); await Layout(root);
            CheckButtonsInside(root, "Settings / " + category);
            var crumbLabels = Descendants<TextBlock>(Descendants<BreadcrumbBar>(settings).Single()).ToArray();
            Check(crumbLabels.Any(text => text.FontSize == 24), $"Settings page headings must use the compact 24-DIP breadcrumb style ({category}, loaded={settings.IsLoaded}): {string.Join("; ", crumbLabels.Select(text => text.Text + ":" + text.FontSize))}.");
            if (category == "fonts")
            {
                var list = Descendants<ListView>(settings).Single(); Check(list.SelectionMode == ListViewSelectionMode.Extended, "Added fonts must support native Ctrl/Shift multi-selection.");
                Check(Descendants<TextBlock>(list).Any(text => text.Text == "Consolas" && text.FontSize == 14 && text.FontFamily.Source == "Consolas"), "Each added-font row must preview its own face at the macOS 14-DIP size.");
                Check(list.ActualHeight < 120, "A short added-font list must size to its rows; the 200-DIP placeholder belongs only to the empty state.");
            }
            if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, $"Settings-{category}-dark.png");
        }
        settings.ShowCategoryForDiagnostics("media"); await Layout(root);
        var gallery = Descendants<GridView>(settings).Single(); gallery.SelectedIndex = 0; await Layout(root);
        Check(Descendants<Button>(settings).Any(button => Equals(button.Content, "Save image…")), "Selecting media must reveal its inspector actions."); CheckButtonsInside(root, "Media inspector");
        Check(Descendants<Image>(gallery).Any(image => ReferenceEquals(image.Source, thumbnail)), "Media thumbnail bindings did not resolve.");
        settings.ShowCategoryForDiagnostics("backups"); await Layout(root);
        var browser = Descendants<BackupBrowserView>(settings).Single(); int previewRequests = 0; browser.PreviewRequested += (_, _) => previewRequests++;
        var backupDates = Descendants<ListView>(browser).Single(list => AutomationProperties.GetName(list) == "Backup dates");
        double browserHeight = browser.ActualHeight;
        double browserTop = browser.TransformToVisual(root).TransformPoint(new(0, 0)).Y;
        var backupPage = Descendants<BackupSettingsView>(settings).Single();
        CheckBackupViewportPadding(settings, backupPage);
        Check(!Descendants<Button>(settings).Any(button => AutomationProperties.GetName(button) is "Back up now" or "Backup settings" or "Browse files") && !Descendants<ToggleSwitch>(browser).Any(),
            "The macOS backup browser has no manual-backup action, backup toggle or extra browse step.");
        Invoke(Descendants<Button>(backupDates).First()); await Task.Delay(20); await Layout(root);
        Check(browser.ActualHeight == browserHeight && browser.TransformToVisual(root).TransformPoint(new(0, 0)).Y == browserTop, "Entering a snapshot must not move or resize the backup browser.");
        CheckButtonsInside(root, "Backup overview");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-backup-overview-dark.png");
        var renderedTree = Descendants<TreeView>(browser).Single();
        Check(Descendants<TextBlock>(renderedTree).Any(text => text.Text == "Drawing.excalidraw"), $"Backup file-tree labels did not render at width {root.Width}: roots={renderedTree.RootNodes.Count}, height={renderedTree.ActualHeight}, visible={renderedTree.Visibility}, labels={string.Join(';', Descendants<TextBlock>(renderedTree).Select(text => text.Text))}.");
        var fileTree = Descendants<TreeView>(browser).Single(); fileTree.SelectedNode = fileTree.RootNodes[0].Children[0]; await Task.Delay(20); await Layout(root);
        browser.SetPreview(backup.Id, backup.Files[0].RelativePath, thumbnail); await Layout(root);
        Check(previewRequests == 1 && Descendants<Image>(browser).Any(image => ReferenceEquals(image.Source, thumbnail)), "Backup file selection must load a matching preview.");
        Check(browser.ActualHeight == browserHeight && browser.TransformToVisual(root).TransformPoint(new(0, 0)).Y == browserTop, "Opening a file preview must not move or resize the backup browser.");
        backupPage.SetBusy(true); await Layout(root);
        Check(Descendants<Button>(browser).Where(button => AutomationProperties.GetName(button) is "Restore copy" or "Backup actions").All(button => !button.IsEnabled) && fileTree.IsEnabled,
            "Backup operations must disable mutations without disabling or clearing the content browser.");
        backupPage.SetBusy(false);
        Check(browser.ActualHeight == browserHeight, "Backup progress must not change the browser height.");
        fileTree.SelectedNode = fileTree.RootNodes[0].Children[1]; await Task.Delay(20); await Layout(root); browser.SetPreview(backup.Id, backup.Files[0].RelativePath, thumbnail); await Layout(root);
        Check(Descendants<Image>(browser).All(image => image.Source is null), "A stale backup preview must not replace the newly selected file."); CheckButtonsInside(root, "Backup detail");
        browser.ShowPreviewError(backup.Id, backup.Files[0].RelativePath, "Stale error");
        Check(!Descendants<TextBlock>(browser).Any(text => text.Text == "Stale error"), "A stale error must not replace the active preview state.");
        browser.ShowPreviewError(backup.Id, backup.Files[1].RelativePath, "This drawing is locked. Restore a copy to unlock it."); await Layout(root);
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-backup-error-dark.png");
        ImageSource drawingPreview = await CreateBackupPreviewAsync(); browser.SetPreview(backup.Id, backup.Files[1].RelativePath, drawingPreview); await Layout(root);
        var retainedNode = fileTree.SelectedNode;
        browser.SetBackups([backup with { }, backup with { Id = "previous", CreatedAt = backup.CreatedAt.AddDays(-1) }]); await Layout(root);
        Check(previewRequests == 2 && ReferenceEquals(fileTree.SelectedNode, retainedNode) && Descendants<Image>(browser).Any(image => ReferenceEquals(image.Source, drawingPreview)),
            "Refreshing immutable snapshots must preserve the selected file and its completed preview.");
        double originalHeight = root.Height;
        foreach (double resizedHeight in BackupWindowHeights)
        {
            root.Height = resizedHeight; await Layout(root);
            CheckBackupViewportPadding(settings, backupPage);
            Check(Math.Abs(browser.ActualHeight - browserHeight - (resizedHeight - originalHeight)) <= 1, "The backup browser must grow and shrink with the window height.");
            Check(previewRequests == 2 && ReferenceEquals(fileTree.SelectedNode, retainedNode) && Descendants<Image>(browser).Any(image => ReferenceEquals(image.Source, drawingPreview)), "Window resizing must preserve the selected file and completed preview.");
            CheckButtonsInside(root, "Resized backup viewport");
            if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, $"Settings-backup-resized-{resizedHeight:0}-dark.png");
        }
        root.Height = originalHeight; await Layout(root);
        LibraryBackupFile? restored = null; browser.RestoreRequested += (_, file) => restored = file;
        Invoke(Descendants<Button>(browser).Single(button => AutomationProperties.GetName(button) == "Restore copy"));
        Check(restored?.RelativePath == backup.Files[1].RelativePath, "Restore must target the previewed file.");
        LibraryBackupRecord? deletedBackup = null; browser.DeleteRequested += record => deletedBackup = record;
        var backupActions = (MenuFlyout)Descendants<Button>(browser).Single(button => AutomationProperties.GetName(button) == "Backup actions").Flyout;
        Invoke(backupActions.Items.OfType<MenuFlyoutItem>().Single());
        Check(deletedBackup?.Id == backup.Id, "The destructive menu must target the snapshot, not a current library file.");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-backup-detail-dark.png");
        if (root.Width == 360)
        {
            await RenderSettingsPageAsync(root, $"Settings-backup-detail-narrow-{root.RequestedTheme}.png");
            var pageScroll = Descendants<ScrollViewer>(browser).Single(scroll => scroll.Content is BackupDetailView); pageScroll.ChangeView(null, pageScroll.ScrollableHeight, null, disableAnimation: true); await Layout(root);
            await RenderSettingsPageAsync(root, $"Settings-backup-preview-narrow-{root.RequestedTheme}.png"); pageScroll.ChangeView(null, 0, null, disableAnimation: true);
        }
        int systemPreviewUnlocks = 0, recoveryPreviewUnlocks = 0;
        browser.ShowLockedPreview(backup.Id, backup.Files[1].RelativePath, () => systemPreviewUnlocks++, () => recoveryPreviewUnlocks++);
        await Layout(root);
        var lockedPreview = Descendants<LockedDrawingUnlockView>(browser).Single();
        Check(!Descendants<Image>(browser).Any(image => image.Source is not null), "Relocking a backup must clear preview pixels.");
        Invoke(lockedPreview.SystemUnlock); Invoke(lockedPreview.Recovery);
        Check(systemPreviewUnlocks == 1 && recoveryPreviewUnlocks == 1, "Backup preview unlock actions must route separately.");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800)
            await RenderSettingsPageAsync(root, "Settings-backup-locked-dark.png");
        LibraryBackupRecord large = backup with { Id = "large", Files = Enumerable.Range(0, 60).Select(index => new LibraryBackupFile($"Group/Drawing-{index:D2}.excalidraw", 100, "fixture")).ToArray() };
        browser.SetBackups(Enumerable.Range(0, 30).Select(index => large with { Id = index == 0 ? "large" : $"older-{index}", CreatedAt = backup.CreatedAt.AddDays(-index) }).ToArray()); await Layout(root);
        Check(browser.ActualHeight == browserHeight, "A long date list must scroll within the same browser height.");
        Invoke(Descendants<Button>(backupDates).First()); await Layout(root);
        Check(browser.ActualHeight == browserHeight && Descendants<TreeView>(browser).Single().ActualHeight <= browserHeight, "A large file tree must remain within the same viewport.");
        browser.SetBackups([]); browser.SetPreview(backup.Id, backup.Files[1].RelativePath, drawingPreview); await Layout(root);
        Check(!Descendants<Image>(browser).Any() && Descendants<TextBlock>(browser).Any(text => text.Text == "No backups yet"), "Deleting the selected snapshot must clear its details and reject late previews.");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-backup-empty-dark.png");
        settings.ShowCategoryForDiagnostics("security");
        LockedLibraryFile privateFile = new(new(Guid.NewGuid(), "C:\\Synthetic\\Private.excalidraw", "Private drawing", DateTimeOffset.Now), "synthetic", false);
        SecuritySettingsView protectedView = new([privateFile]);
        root.Children.Clear(); root.Children.Add(new ScrollViewer { Content = protectedView, HorizontalContentAlignment = HorizontalAlignment.Stretch }); await WaitSettingsLoadedAsync(root, protectedView);
        Check(!Descendants<TextBlock>(protectedView).Any(text => text.Text == "Private drawing"), "Locked management must not display its list before authentication.");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-security-protected-dark.png");
        protectedView.SetFiles([privateFile with { IsUnlocked = true }]); await Layout(root); Check(Descendants<TextBlock>(protectedView).Any(text => text.Text == "Private drawing"), "Authenticated management did not expose the file list.");
        protectedView.SetManagementUnlocked(false); await Layout(root); Check(!Descendants<TextBlock>(protectedView).Any(text => text.Text == "Private drawing"), "Relocking must cover the management list again.");
        await CheckSecurityManagementAsync(root, protectedView, privateFile);
        await settings.DisposeAsync();

        string[]? saved = null;
        FontsSettingsView fontsPage = new(DiagnosticFonts, DiagnosticFonts.Take(2), values => { saved = values.ToArray(); return Task.CompletedTask; }, () => Task.CompletedTask);
        root.Children.Clear(); root.Children.Add(new ScrollViewer { Content = fontsPage, HorizontalContentAlignment = HorizontalAlignment.Stretch }); await WaitSettingsLoadedAsync(root, fontsPage);
        var added = Descendants<ListView>(fontsPage).Single(); added.SelectAll(); Invoke(Descendants<Button>(fontsPage).Single(button => AutomationProperties.GetName(button) == "Remove selected fonts")); await Layout(root);
        Check(saved is { Length: 0 } && fontsPage.AddedFonts.Count == 0, "The footer minus action must remove the selected set, rather than expose per-row Remove buttons.");
        Check(Descendants<TextBlock>(fontsPage).Any(text => text.Text == "Add your custom fonts here..."), "The font empty state is missing.");
        Check(SystemFontCatalog.Families().Length > 0, "Native Windows family enumeration returned no available families.");
        FontSelectionView picker = new(DiagnosticFonts, ["Arial"]); bool cancelled = false, committed = false;
        picker.CancelRequested += () => cancelled = true; picker.DoneRequested += () => committed = true;
        root.Children.Clear(); root.Children.Add(picker); await WaitSettingsLoadedAsync(root, picker);
        var choices = Descendants<ListView>(picker).Single();
        Check(Descendants<TextBlock>(choices).Any(text => text.Text == "Consolas" && text.FontSize == 16 && text.FontFamily.Source == "Consolas"), "The font picker must render live family previews at 16 DIP.");
        var family = choices.Items.OfType<FontSelectionItem>().Single(item => item.Name == "Consolas"); Invoke((ListViewItem)choices.ContainerFromItem(family)); await Task.Delay(20); await Layout(root);
        Check(picker.SelectedFonts.Count == 2, "Font choices must maintain a draft set.");
        Descendants<TextBox>(picker).Single().Text = "con"; await Task.Delay(20); await Layout(root); Check(choices.Items.Count == 1, $"Font search must filter by family name: {choices.Items.Count} items, query={Descendants<TextBox>(picker).Single().Text}.");
        Descendants<SettingsSegmentedControl>(picker).Single().SelectedIndex = 1; await Task.Delay(20); await Layout(root); Check(choices.Items.Count == 1, "Selected font filtering must preserve the search.");
        Invoke(Descendants<Button>(picker).Single(button => Equals(button.Content, "Cancel"))); Check(cancelled && !committed, "Cancel must not commit font choices.");
        Invoke(Descendants<Button>(picker).Single(button => Equals(button.Content, "Done"))); Check(committed, "Done must commit font choices.");
        CheckButtonsInside(root, "Font picker");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-font-picker-dark.png");
    }
    private static async Task WaitSettingsLoadedAsync(Grid root, FrameworkElement view)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        do { await Task.Delay(20); await Layout(root); } while (!view.IsLoaded && DateTimeOffset.UtcNow < deadline);
        Check(view.IsLoaded, "The Settings diagnostic view did not join the native visual tree.");
    }
    private static readonly double[] BackupWindowHeights = [560, 900];
    private static async Task CheckSidebarSettingsSelectionAsync(Grid root)
    {
        NavigationView sidebar = new() { IsSettingsVisible = true, IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed, AlwaysShowHeader = false, PaneDisplayMode = NavigationViewPaneDisplayMode.Left, IsPaneOpen = true, OpenPaneLength = 286 };
        ToggleButton settings = new() { Style = (Style)Application.Current.Resources["SidebarSettingsButtonStyle"], Content = new FontIcon { Glyph = "\uE713", FontSize = 16 }, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(settings, "Settings");
        using SidebarPageSelection selection = new(sidebar, settings);
        Grid footer = new() { Style = (Style)Application.Current.Resources["SidebarPaneFooterStyle"], ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        footer.Children.Add(new Button { Content = new FontIcon { Glyph = "\uE8CB", FontSize = 16 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] });
        Grid.SetColumn(settings, 1); footer.Children.Add(settings); sidebar.PaneFooter = footer;
        // Reproduce the former XAML initialization, before NavigationView loads.
        NavigationViewItem home = new() { Content = "Home", IsSelected = true }, group = new() { Content = "Folder", IsExpanded = true }, file = new() { Content = "Drawing" };
        NavigationViewItem sibling = new() { Content = "Another drawing" };
        group.MenuItems.Add(file); group.MenuItems.Add(sibling);
        sidebar.MenuItems.Add(home); sidebar.MenuItems.Add(group);
        selection.SelectPage(home, settingsActive: false);
        Grid shell = new() { RowDefinitions = { new() { Height = new(44) }, new() { Height = new(1, GridUnitType.Star) } } };
        Grid.SetRow(sidebar, 1); shell.Children.Add(sidebar);
        root.Children.Clear(); root.Children.Add(shell); await WaitSettingsLoadedAsync(root, sidebar);
        SidebarNavigation.AlignFooterInsets(sidebar, footer); await Layout(root);
        selection.SelectPage(file, settingsActive: false); await Layout(root);
        int selectionChanges = 0;
        void CountSelectionChange(NavigationView sender, NavigationViewSelectionChangedEventArgs args) => selectionChanges++;
        sidebar.SelectionChanged += CountSelectionChange;
        SidebarNavigation.PlaceItem(group.MenuItems, file, 1, sidebar.SelectedItem);
        await Layout(root);
        Check(ReferenceEquals(group.MenuItems[1], file) && file.IsSelected, "Moving a selected row during rename must retain its selection.");
        SidebarNavigation.ReconcileItems(group.MenuItems, [file, sibling], sidebar.SelectedItem);
        await Layout(root);
        Check(ReferenceEquals(group.MenuItems[0], file) && file.IsSelected && selectionChanges == 0,
            "Reordering a retained drawing must not change the native selection.");
        sidebar.SelectionChanged -= CountSelectionChange;
        selection.SelectPage(home, settingsActive: false);
        Check(sidebar.SettingsItem is NavigationViewItem { Visibility: Visibility.Collapsed }, $"Native Settings must remain registered while the footer gear provides its visible representation: type={sidebar.SettingsItem?.GetType().Name}, visibility={(sidebar.SettingsItem as NavigationViewItem)?.Visibility}, loaded={sidebar.IsLoaded}, enabled={sidebar.IsSettingsVisible}.");
        bool nativeSettingsSelected = false;
        sidebar.SelectionChanged += (_, args) => nativeSettingsSelected = args.IsSettingsSelected;
        selection.SelectPage(null, settingsActive: true); await Layout(root);
        selection.SelectPage(home, settingsActive: false); await Task.Delay(750); await Layout(root);
        var homeIndicators = Descendants<FrameworkElement>(home).Where(element => element.Name == "SelectionIndicator").ToArray();
        Check(homeIndicators.Length > 0 && homeIndicators.Any(IsVisibleSelectionIndicator), "The baseline must actually display Home's native selection indicator before testing Settings.");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-sidebar-home-dark.png");
        // Compare the former empty-selection approach on a fully loaded sidebar.
        // Older WinUI versions can retain the indicator despite both public
        // SelectedItem and the old row's IsSelected having been cleared.
        settings.IsChecked = true; sidebar.SelectedItem = null; home.IsSelected = false;
        await Task.Delay(750); await Layout(root);
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800)
        {
            await RenderSettingsPageAsync(root, "Settings-sidebar-legacy-empty-dark.png");
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "settings-selection-comparison.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                homeIndicatorBaselineVisible = true, legacySelectedItemIsNull = sidebar.SelectedItem is null,
                legacyHomeIsSelected = home.IsSelected, legacyHomeIndicatorVisible = homeIndicators.Any(IsVisibleSelectionIndicator),
            }));
        }
        foreach (var target in new[] { home, group, file })
        {
            selection.SelectPage(target, settingsActive: false); await Layout(root);
            Check(settings.IsChecked == false && ReferenceEquals(sidebar.SelectedItem, target), "Ordinary pages must select their sidebar item and clear the Settings highlight.");
            selection.SelectPage(target, settingsActive: true); await Layout(root);
            Check(settings.IsChecked == true && ReferenceEquals(sidebar.SelectedItem, sidebar.SettingsItem) && nativeSettingsSelected && !home.IsSelected && !group.IsSelected && !file.IsSelected,
                "Opening Settings must highlight the gear and clear the previous sidebar row, including nested drawing selections.");
            selection.SelectPage(null, settingsActive: true); await Layout(root);
            Check(settings.IsChecked == true && ReferenceEquals(sidebar.SelectedItem, sidebar.SettingsItem) && group.IsExpanded, "Repeated Settings updates must preserve its highlight without changing folder expansion.");
            // Simulate selection being restored after the Settings click bubbles.
            sidebar.SelectedItem = home; await Layout(root);
            Check(ReferenceEquals(sidebar.SelectedItem, sidebar.SettingsItem) && nativeSettingsSelected && !home.IsSelected && settings.IsChecked == true,
                "A late native selection update must not leave Home active over Settings.");
            // A queued correction must not erase a subsequent real navigation.
            sidebar.SelectedItem = home;
            selection.SelectPage(target, settingsActive: false); await Layout(root);
            Check(settings.IsChecked == false && target.IsSelected, "Leaving Settings must restore the page selection and clear the gear.");
        }
        selection.SelectPage(null, settingsActive: true); await Layout(root);
        CheckButtonsInside(root, "Settings footer");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-sidebar-active-dark.png");
        else { await Task.Delay(500); await Layout(root); }
        var indicators = sidebar.MenuItems.OfType<NavigationViewItem>().SelectMany(item => Descendants<FrameworkElement>(item)).Where(element => element.Name == "SelectionIndicator").ToArray();
        Check(indicators.Length > 0 && indicators.All(indicator => !IsVisibleSelectionIndicator(indicator)), "Settings must clear the same native indicators that were visible on Home; an empty indicator query must not pass.");
        var bounds = settings.TransformToVisual(root).TransformBounds(new(0, 0, settings.ActualWidth, settings.ActualHeight));
        Check(Math.Abs(sidebar.OpenPaneLength - bounds.Right - 8) <= 1 && Math.Abs(root.ActualHeight - bounds.Bottom - 8) <= 1,
            $"The Settings gear must have equal 8-DIP right and bottom insets: pane={sidebar.OpenPaneLength}, bounds={bounds}, height={root.ActualHeight}.");
    }
    private static bool IsVisibleSelectionIndicator(FrameworkElement indicator) => indicator.Visibility == Visibility.Visible && indicator.Opacity * ElementCompositionPreview.GetElementVisual(indicator).Opacity > 0.01;
    private static void CheckBackupViewportPadding(SettingsView settings, BackupSettingsView page)
    {
        var bounds = page.TransformToVisual(settings).TransformBounds(new(0, 0, page.ActualWidth, page.ActualHeight));
        Check(Math.Abs(settings.ActualHeight - bounds.Bottom - 40) <= 1, $"The backup viewport must retain 40 DIP of bottom padding: height={settings.ActualHeight}, bounds={bounds}.");
    }
    private static async Task<SvgImageSource> CreateBackupPreviewAsync()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="360" height="220" viewBox="0 0 360 220">
              <rect width="360" height="220" fill="#f8f9fc"/>
              <g fill="none" stroke="#534c78" stroke-width="2" stroke-linecap="round">
                <rect x="24" y="76" width="94" height="62" rx="12"/><rect x="240" y="28" width="94" height="62" rx="12"/>
                <rect x="240" y="142" width="94" height="54" rx="12"/>
                <path d="M118 108 L174 108 L174 60 L230 60 M222 54 L230 60 L222 66 M174 108 L174 168 L230 168 M222 162 L230 168 L222 174"/>
              </g>
              <g fill="#38334f" font-family="Segoe UI" font-size="13" text-anchor="middle">
                <text x="71" y="113">Workspace</text><text x="287" y="65">Drawings</text><text x="287" y="174">Backups</text>
              </g>
            </svg>
            """;
        using InMemoryRandomAccessStream stream = new();
        using (DataWriter writer = new(stream)) { writer.WriteBytes(System.Text.Encoding.UTF8.GetBytes(svg)); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0); SvgImageSource image = new(); await image.SetSourceAsync(stream); return image;
    }
}
#endif
