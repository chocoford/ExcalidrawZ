using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

internal static class SidebarDrawingIcon
{
    internal static Grid Create(SidebarDocumentItem document)
    {
        string path = document.Path;
        bool image = path.EndsWith(".excalidraw.png", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".excalidraw.svg", StringComparison.OrdinalIgnoreCase);
        string templateKey = image ? "SidebarDrawingImageIconTemplate" : "SidebarExcalidrawIconTemplate";
        var resources = Application.Current.Resources;
        var badges = (FrameworkElement)((DataTemplate)resources["SidebarDrawingLockBadgesTemplate"]).LoadContent();
        badges.DataContext = document;
        return new Grid
        {
            Width = 18,
            Height = 16,
            Children = { (UIElement)((DataTemplate)resources[templateKey]).LoadContent(), badges },
        };
    }
}
