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

    private readonly AppPreferencesStore preferencesStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ExcalidrawZ", "preferences", "settings.json"));
    private string? activeCategory;
    private bool preferencesReadable = true;
    private bool isDisposed;
    private Task pendingPreferenceSave = Task.CompletedTask;

    public AppPreferences Preferences { get; private set; } = new();
    public Func<JsonObject?>? CaptureDrawingSettings { get; set; }
    public event EventHandler? PreferencesChanged;

    public SettingsView()
    {
        InitializeComponent();
        try
        {
            Preferences = preferencesStore.Load();
        }
        catch (Exception exception)
        {
            preferencesReadable = false;
            ShowError($"Settings could not be loaded: {exception.Message}");
        }
        ResetNavigation();
    }

    public void ResetNavigation() => Navigate(null);

    public void SetFileSortField(string field)
    {
        string normalized = AppPreferences.NormalizeFileSortField(field);
        if (Preferences.FileSortField == normalized)
        {
            return;
        }

        Preferences.FileSortField = normalized;
        SavePreferences();
    }

    public void SetTrailingSidebarWidth(double width)
    {
        double normalized = double.IsFinite(width) ? Math.Clamp(width, 280, 400) : 350;
        if (Math.Abs(Preferences.TrailingSidebarWidth - normalized) < 0.5)
        {
            return;
        }
        Preferences.TrailingSidebarWidth = normalized;
        SavePreferences();
    }

    public void SetCustomFileOrders(IEnumerable<IReadOnlyList<string>> orderedGroups)
    {
        foreach (IReadOnlyList<string> orderedPaths in orderedGroups)
        {
            for (int index = 0; index < orderedPaths.Count; index++)
            {
                Preferences.FileRanks[Path.GetFullPath(orderedPaths[index])] = index;
            }
        }

        Preferences.FileSortField = "rank";
        SavePreferences();
    }

    public void TransferFileRank(string sourcePath, string destinationPath, bool append)
    {
        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(destinationPath);
        bool hadRank = Preferences.FileRanks.Remove(source, out long rank);
        if (append)
        {
            string? destinationDirectory = Path.GetDirectoryName(destination);
            rank = Preferences.FileRanks
                .Where(pair => string.Equals(
                    Path.GetDirectoryName(pair.Key),
                    destinationDirectory,
                    StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Value)
                .DefaultIfEmpty(-1)
                .Max() + 1;
            hadRank = true;
        }

        if (hadRank)
        {
            Preferences.FileRanks[destination] = rank;
            SavePreferences();
        }
    }

    public void TransferFileRanksUnder(string sourceDirectoryPath, string destinationDirectoryPath)
    {
        string source = Path.GetFullPath(sourceDirectoryPath);
        string destination = Path.GetFullPath(destinationDirectoryPath);
        Dictionary<string, long> moved = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, long rank) in Preferences.FileRanks.ToArray())
        {
            string relative = Path.GetRelativePath(source, path);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            Preferences.FileRanks.Remove(path);
            moved[Path.Combine(destination, relative)] = rank;
        }

        if (moved.Count > 0)
        {
            foreach ((string path, long rank) in moved)
            {
                Preferences.FileRanks[path] = rank;
            }
            SavePreferences();
        }
    }

    public void RemoveFileRanksUnder(string path)
    {
        string root = Path.GetFullPath(path);
        bool changed = false;
        foreach (string rankedPath in Preferences.FileRanks.Keys.ToArray())
        {
            string relative = Path.GetRelativePath(root, rankedPath);
            if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                changed |= Preferences.FileRanks.Remove(rankedPath);
            }
        }

        if (changed)
        {
            SavePreferences();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (isDisposed) return;
        isDisposed = true;
        try
        {
            await pendingPreferenceSave;
        }
        catch
        {
            // SavePreferences has already reported the write failure.
        }
        preferencesStore.Dispose();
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
        StackPanel list = new() { Spacing = 4 };
        foreach (var category in Categories)
        {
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

    private async void SavePreferences()
    {
        if (isDisposed) return;
        if (!preferencesReadable)
        {
            ShowError("The saved settings could not be read. Resolve the settings file error before saving changes.");
            return;
        }
        try
        {
            pendingPreferenceSave = preferencesStore.SaveAsync(Preferences);
            await pendingPreferenceSave;
            if (isDisposed) return;
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
            SettingsStatus.IsOpen = false;
        }
        catch (Exception exception)
        {
            if (!isDisposed) ShowError($"Settings could not be saved: {exception.Message}");
        }
    }

    private void ShowError(string message)
    {
        SettingsStatus.Message = message;
        SettingsStatus.IsOpen = true;
    }

    private void AnimateIn(bool forward)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(SettingsContent, true);
        var visual = ElementCompositionPreview.GetElementVisual(SettingsContent);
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
