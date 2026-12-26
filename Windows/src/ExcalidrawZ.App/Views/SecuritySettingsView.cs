using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class SecuritySettingsView : StackPanel
{
    private IReadOnlyList<LockedLibraryFile> files;
    private readonly SettingsFormGroup content = new();
    private readonly StackPanel headerActions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock error = SettingsFormLayout.Text("");
    private bool managementUnlocked, loading, busy, systemAvailable;
    public event Action<bool>? UnlockRequested;
    public event Action? LockRequested;
    public event Action? ResetKeyRequested;
    public event Action? LostKeyRequested;
    public event Action<LockedLibraryFile>? UnlockFileRequested;
    public event Action<LockedLibraryFile>? RemoveLockRequested;
    public bool HasFiles => files.Count > 0;

    public SecuritySettingsView(IReadOnlyList<LockedLibraryFile>? files = null)
    {
        this.files = files ?? [];
        Spacing = 8;
        Button relock = new() { Content = AppText.Get("Lock_db44b8d"), Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        relock.Click += (_, _) => LockRequested?.Invoke();
        Button reset = new() { Content = AppText.Get("ResetRecoveryKey_77c8063"), Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        reset.Click += (_, _) => ResetKeyRequested?.Invoke();
        headerActions.Children.Add(relock); headerActions.Children.Add(reset);
        Children.Add(SettingsFormLayout.Header("Locked Content", "", null, headerActions, compact: true));
        Children.Add(content);
        error.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        error.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Children.Add(error);
        Children.Add(SettingsFormLayout.Text(AppText.Get("KeepYourRecoveryKeyAs_01cacee")));
        Render();
    }

    public void SetFiles(IReadOnlyList<LockedLibraryFile> value)
    {
        files = value; managementUnlocked = files.Any(file => file.IsUnlocked); Render();
    }
    public void SetManagementUnlocked(bool unlocked)
    {
        managementUnlocked = unlocked;
        if (!unlocked) files = files.Select(file => file with { IsUnlocked = false }).ToArray();
        Render();
    }
    public void SetLoading(bool value) { loading = value; Render(); }
    public void SetBusy(bool value) { busy = value; Render(); }
    public void SetSystemUnlockAvailable(bool value) { systemAvailable = value; Render(); }
    public void SetError(string? message) { error.Text = message ?? ""; error.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible; }

    private void Render()
    {
        content.Clear();
        headerActions.Visibility = managementUnlocked && files.Any(file => file.IsUnlocked) ? Visibility.Visible : Visibility.Collapsed;
        headerActions.IsHitTestVisible = !busy;
        foreach (Button button in headerActions.Children) button.IsEnabled = !busy;
        if (loading && files.Count == 0)
        {
            StackPanel progress = new() { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new(12) };
            progress.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
            progress.Children.Add(SettingsFormLayout.Text(AppText.Get("LoadingLockedContent_dc2faa6"))); content.Add(progress); return;
        }
        if (files.Count == 0) { content.Add(SettingsFormLayout.Row(AppText.Get("NoLockedContent_3833c7d"), AppText.Get("FilesYouLockWillAppear_ac83000"), glyph: "\uE72E")); return; }
        if (!managementUnlocked) { content.Add(UnlockGate()); return; }
        foreach (var file in files)
        {
            MenuFlyout menu = new();
            MenuFlyoutItem action = new() { Text = file.IsUnlocked ? AppText.Get("RemoveLock_0a84b04") : AppText.Get("Unlock_4ac709a"), Icon = new FontIcon { Glyph = file.IsUnlocked ? "\uE785" : "\uE72E" } };
            if (file.IsUnlocked) action.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
            action.Click += (_, _) => { if (file.IsUnlocked) RemoveLockRequested?.Invoke(file); else UnlockFileRequested?.Invoke(file); };
            menu.Items.Add(action);
            Button more = new() { Content = new FontIcon { Glyph = "\uE712", FontSize = 16 }, Flyout = menu,
                IsEnabled = !busy, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            AutomationProperties.SetName(more, AppText.Get("ActionsFor_2225766") + file.Name);
            string status = AppText.Get(file.IsUnlocked ? "TemporarilyUnlocked_84b7c17" : "DrawingLockedStatus");
            string description = status + " · " + file.File.UpdatedAt.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
            if (file.File.TrashEntryId is not null) description += " · " + AppText.Get("RecentlyDeleted");
            Grid row = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = new(24) }, new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
            FontIcon icon = new() { Glyph = file.IsUnlocked ? "\uE785" : "\uE72E", FontSize = 20 };
            if (file.IsUnlocked) icon.Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
            row.Children.Add(icon);
            StackPanel labels = new() { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var name = SettingsFormLayout.Text(file.Name, "SettingsFormLabelStyle"); name.MaxLines = 1; name.TextTrimming = TextTrimming.CharacterEllipsis;
            labels.Children.Add(name); labels.Children.Add(SettingsFormLayout.Text(description)); Grid.SetColumn(labels, 1); row.Children.Add(labels);
            Grid.SetColumn(more, 2); row.Children.Add(more);
            content.Add(new Border { Style = (Style)Application.Current.Resources["SettingsFormRowStyle"], Child = row });
        }
    }

    private StackPanel UnlockGate()
    {
        StackPanel gate = new() { Spacing = 14, Margin = new(12) };
        Grid heading = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } } };
        heading.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 36, Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"] });
        StackPanel caption = new() { Spacing = 4 };
        caption.Children.Add(SettingsFormLayout.Text(AppText.Get("LockedContentIsProtected_5ad803b"), "SettingsCardTitleStyle"));
        caption.Children.Add(SettingsFormLayout.Text(AppText.Get("UnlockToViewAndManage_9598d8f"))); Grid.SetColumn(caption, 1); heading.Children.Add(caption); gate.Children.Add(heading);
        Grid actions = new() { ColumnSpacing = 12, RowSpacing = 10,
            ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        HyperlinkButton lost = new() { Content = AppText.Get("LostRecoveryKey_9b95846"), Padding = new(0), IsEnabled = !busy,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        lost.Click += (_, _) => LostKeyRequested?.Invoke(); actions.Children.Add(lost);
        StackPanel unlockActions = new() { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right };
        HyperlinkButton recovery = new() { Content = AppText.Get("UseRecoveryKey_b10a76e"), Padding = new(0), IsEnabled = !busy };
        recovery.Click += (_, _) => UnlockRequested?.Invoke(false); unlockActions.Children.Add(recovery);
        Button system = new() { IsEnabled = systemAvailable && !busy, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        if (busy) system.Content = new ProgressRing { IsActive = true, Width = 18, Height = 18 };
        else system.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = "\uE72E", FontSize = 16 }, new TextBlock { Text = AppText.Get("Unlock_4ac709a") } } };
        AutomationProperties.SetName(system, AppText.Get("UnlockWithWindowsHello_c7ae2ff"));
        ToolTipService.SetToolTip(system, systemAvailable ? AppText.Get("UnlockWithWindowsHello_c7ae2ff") : AppText.Get("WindowsHelloAndASaved_18a8720"));
        system.Click += (_, _) => UnlockRequested?.Invoke(true); unlockActions.Children.Add(system);
        Grid.SetColumn(unlockActions, 1); actions.Children.Add(unlockActions);
        actions.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < 480;
            Grid.SetColumnSpan(lost, narrow ? 2 : 1);
            Grid.SetRow(unlockActions, narrow ? 1 : 0); Grid.SetColumn(unlockActions, narrow ? 0 : 1); Grid.SetColumnSpan(unlockActions, narrow ? 2 : 1);
            unlockActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        };
        gate.Children.Add(actions); return gate;
    }
}
