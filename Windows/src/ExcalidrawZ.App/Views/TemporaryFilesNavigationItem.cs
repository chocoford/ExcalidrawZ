using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

/// <summary>The per-window Temporary workspace, beside Home and Collaboration as in the macOS sidebar.</summary>
public sealed class TemporaryFilesNavigationItem : SidebarNavigationItem
{
    internal const string ClockGlyph = "\uE823";

    public TemporaryFilesNavigationItem()
    {
        Content = AppText.Get("Temporary_a29c13b");
        Tag = "Temporary";
        Icon = new FontIcon { Glyph = ClockGlyph };
        IsExpanded = true;
        Visibility = Visibility.Collapsed;
    }

    internal void RefreshVisibility(bool reveal = false)
    {
        Visibility = MenuItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (reveal && MenuItems.Count > 0) IsExpanded = true;
    }
}
