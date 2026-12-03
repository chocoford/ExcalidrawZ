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
        ("general", "General", "App and canvas appearance, folders, and help", "\uE713"),
        ("excalidraw", "Excalidraw", "Toolbar order and default drawing settings", "\uE70F"),
        ("media", "Media", "Images in your drawings and media cleanup", "\uEB9F"),
        ("backups", "Backups", "Browse, export, and manage library backups", "\uE81C"),
        ("security", "Security", "Locked files and recovery keys", "\uEA18"),
        ("storage", "Connected accounts", "Cloud storage accounts and connections", "\uE753"),
        ("ai", "AI", "Usage, models, MCP, and account information", "\uE945"),
        ("fonts", "Fonts", "Fonts added to Excalidraw", "\uE8D2"),
        ("about", "About", "Version, developer, and legal information", "\uE946"),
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
        SettingsContent.Children.Clear();
        SettingsViewportContent.Children.Clear();
        SettingsScroll.Visibility = category == "backups" ? Visibility.Collapsed : Visibility.Visible;
        SettingsFixedViewport.Visibility = category == "backups" ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroll.ChangeView(null, 0, null, disableAnimation: true);
        SettingsBreadcrumb.ItemsSource = category is null
            ? new[] { "Settings" }
            : new[] { "Settings", Categories.First(item => item.Id == category).Title };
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
        var plan = Section("Plan");
        Row(plan, "Free", "Compare Starter, Pro and Max plans.",
            Command("View plans", () => SubscriptionPlansRequested?.Invoke(this, EventArgs.Empty)));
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
