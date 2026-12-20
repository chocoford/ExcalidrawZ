using System.Numerics;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Storage.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView : UserControl, IAsyncDisposable
{
    private static readonly (string Id, string Title, string Description, string Glyph)[] Categories =
    [
        ("general", AppText.Get("General_c910d47"), AppText.Get("AppAndCanvasAppearanceFolders_8104ae5"), "\uE713"),
        ("excalidraw", "Excalidraw", AppText.Get("ToolbarOrderAndDefaultDrawing_c3e4e7c"), "\uE70F"),
        ("media", AppText.Get("Media_d357175"), AppText.Get("ImagesInYourDrawingsAnd_ef6964d"), "\uEB9F"),
        ("backups", AppText.Get("Backups_3334fee"), AppText.Get("BrowseExportAndManageLibrary_e2e6d0c"), "\uE81C"),
        ("security", AppText.Get("Security_8f6fb4e"), AppText.Get("LockedFilesAndRecoveryKeys_edc4970"), "\uEA18"),
        ("storage", AppText.Get("ConnectedAccounts_2fc385c"), AppText.Get("CloudStorageAccountsAndConnections_015a245"), "\uE753"),
        ("ai", "AI", AppText.Get("UsageModelsMCPAndAccount_8caa425"), "\uE945"),
        ("fonts", AppText.Get("Fonts_3680fca"), AppText.Get("FontsAddedToExcalidraw_f6c2994"), "\uE8D2"),
        ("about", AppText.Get("About_4efca0d"), AppText.Get("VersionDeveloperAndLegalInformation_46c2f49"), "\uE946"),
    ];

    private PreferencesService preferencesService = null!;
    private string? activeCategory;
    private bool isDisposed;

    private AppPreferences Preferences => preferencesService.Preferences;
    public Func<JsonObject?>? CaptureDrawingSettings { get; set; }
    public Func<string, FrameworkElement>? CreateManagementPage { get; set; }
    public Func<Task>? RecordAnnotationShortcut { get; set; }
    public event EventHandler? CloudSyncRequested;
    public event EventHandler? SubscriptionPlansRequested;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void InitializePreferences(PreferencesService service)
    {
        preferencesService = service;
        preferencesService.StatusChanged += PreferencesStatusChanged;
        PreferencesStatusChanged(this, EventArgs.Empty);
        ResetNavigation();
    }

    public void ResetNavigation() => Navigate(null);
#if DEBUG
    internal void ShowCategoryForDiagnostics(string category) => Navigate(category);
#endif

    public ValueTask DisposeAsync()
    {
        if (!isDisposed)
        {
            isDisposed = true;
            if (desktopUpdates is not null) desktopUpdates.Changed -= DesktopUpdates_Changed;
            preferencesService.StatusChanged -= PreferencesStatusChanged;
        }
        return ValueTask.CompletedTask;
    }

    public bool TryGoBack()
    {
        if (activeCategory is null) return false;
        Navigate(null);
        AnimateIn(forward: false);
        return true;
    }

    private void SettingsBreadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0 && TryGoBack()) SettingsBreadcrumb.Focus(FocusState.Programmatic);
    }

    private void Navigate(string? category)
    {
        activeCategory = category;
        updateNotice = null;
        updateStatus = null;
        updateAction = null;
        SettingsContent.Children.Clear();
        SettingsViewportContent.Children.Clear();
        SettingsScroll.Visibility = category == "backups" ? Visibility.Collapsed : Visibility.Visible;
        SettingsFixedViewport.Visibility = category == "backups" ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroll.ChangeView(null, 0, null, disableAnimation: true);
        SettingsBreadcrumb.ItemsSource = category is null
            ? new[] { AppText.Get("Settings") }
            : new[] { AppText.Get("Settings"), Categories.First(item => item.Id == category).Title };
        switch (category)
        {
            case null: BuildHome(); break;
            case "general": BuildGeneral(); break;
            case "excalidraw": BuildExcalidraw(); break;
            case "media": BuildMedia(); break;
            case "backups": BuildBackups(); break;
            case "security": BuildSecurity(); break;
            case "storage": BuildStorage(); break;
            case "ai": BuildAI(); break;
            case "fonts": BuildFonts(); break;
            case "about": BuildAbout(); break;
        }
    }

    private void BuildHome()
    {
        BuildUpdateNotice();
        var plan = Section(AppText.Get("Plan_fa8ed0b"));
        Row(plan, AppText.Get("Free_f411a1f"), AppText.Get("CompareStarterProAndMax_ffc802e"),
            Command(AppText.Get("ViewPlans_a72e2bd"), () => SubscriptionPlansRequested?.Invoke(this, EventArgs.Empty)));
        StackPanel list = new() { Spacing = 4 };
        foreach (var category in Categories)
        {
            if (category.Id == "security" && !AppFeatureAvailability.ContentEncryption) continue;
            Grid content = new() { ColumnSpacing = 12 };
            content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            content.Children.Add(new FontIcon { Glyph = category.Glyph, FontSize = 20, Width = 32 });
            StackPanel caption = Caption(category.Title, category.Description);
            Grid.SetColumn(caption, 1);
            content.Children.Add(caption);
            FontIcon chevron = new() { Glyph = "\uE76C", FontSize = 12 };
            Grid.SetColumn(chevron, 2);
            content.Children.Add(chevron);
            Button button = new() { Content = content, Style = Resource<Style>("SettingsNavigationCardStyle") };
            button.Click += (_, _) => { Navigate(category.Id); AnimateIn(forward: true); };
            list.Children.Add(button);
        }
        SettingsContent.Children.Add(list);
    }

    private void SavePreferences()
    {
        if (!isDisposed) _ = preferencesService.SaveAsync();
    }

    private void PreferencesStatusChanged(object? sender, EventArgs args)
    {
        if (isDisposed) return;
        SettingsStatus.Message = preferencesService.ErrorMessage ?? string.Empty;
        SettingsStatus.IsOpen = preferencesService.ErrorMessage is not null;
    }

    private void AnimateIn(bool forward)
    {
        UIElement content = activeCategory == "backups" ? SettingsViewportContent : SettingsContent;
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        var visual = ElementCompositionPreview.GetElementVisual(content);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new(0.1f, 0.9f), new(0.2f, 1f));
        var translation = compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(0, new Vector3(forward ? 24 : -24, 0, 0));
        translation.InsertKeyFrame(1, Vector3.Zero, easing);
        translation.Duration = TimeSpan.FromMilliseconds(180);
        // Offset belongs to XAML layout; animate relative to that position.
        visual.StartAnimation("Translation", translation);
    }
}
