using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ExcalidrawZ.App.Views;

/// <summary>Keeps native sidebar selection consistent with the displayed page.</summary>
internal sealed class SidebarPageSelection : IDisposable
{
    private readonly NavigationView sidebar;
    private readonly ToggleButton settings;
    private bool settingsActive, queued, disposed;

    internal SidebarPageSelection(NavigationView sidebar, ToggleButton settings)
    {
        this.sidebar = sidebar; this.settings = settings;
        sidebar.IsSettingsVisible = true;
        sidebar.Loaded += Loaded;
        sidebar.SelectionChanged += SelectionChanged;
    }

    internal void SelectPage(object? selected, bool settingsActive)
    {
        this.settingsActive = settingsActive;
        HideNativeSettingsRow();
        SidebarNavigation.SelectPage(sidebar, settings, selected, settingsActive);
        // A click can continue bubbling after page navigation has completed.
        if (settingsActive) QueueSettingsSelection();
    }

    private void SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (settingsActive && !ReferenceEquals(args.SelectedItem, sidebar.SettingsItem)) QueueSettingsSelection();
    }

    private void Loaded(object sender, RoutedEventArgs args)
    {
        HideNativeSettingsRow();
        if (settingsActive) SidebarNavigation.SelectPage(sidebar, settings, null, settingsActive: true);
    }

    private void HideNativeSettingsRow()
    {
        // Keep Settings in NavigationView's selection model; the existing
        // footer gear provides its visible and accessible representation.
        if (sidebar.SettingsItem is NavigationViewItem item) item.Visibility = Visibility.Collapsed;
    }

    private void QueueSettingsSelection()
    {
        if (queued || disposed) return;
        queued = true;
        if (!sidebar.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            queued = false;
            if (!disposed && settingsActive) SidebarNavigation.SelectPage(sidebar, settings, null, settingsActive: true);
        })) queued = false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; sidebar.SelectionChanged -= SelectionChanged; sidebar.Loaded -= Loaded;
    }
}
