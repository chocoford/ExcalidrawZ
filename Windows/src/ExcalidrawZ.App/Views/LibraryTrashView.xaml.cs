using System.Collections.ObjectModel;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace ExcalidrawZ.App.Views;

public sealed record LibraryTrashCard(LibraryTrashItem Item, SidebarDocumentItem Document, string PlaceholderGlyph, bool HasRetainedContent);

public sealed partial class LibraryTrashView : UserControl
{
    private readonly ObservableCollection<LibraryTrashCard> cards = [];
    private bool busy;
    internal event Action<IReadOnlyList<Guid>>? RecoverRequested, DeleteRequested;
    internal event Action? EmptyRequested;
    internal IEnumerable<SidebarDocumentItem> CoverDocuments => cards.Where(card => card.HasRetainedContent && card.Item.Kind == LibraryItemKind.File).Select(card => card.Document);
    public LibraryTrashView()
    {
        InitializeComponent(); ItemsGrid.ItemsSource = cards;
        SizeChanged += (_, _) => PageContent.Padding = ActualWidth < 500 ? new Thickness(24, 32, 24, 40) : new Thickness(48, 42, 48, 56);
    }
    internal void SetItems(IReadOnlyList<LibraryTrashItem> entries, Func<LibraryTrashItem, SidebarDocumentItem?>? document = null)
    {
        var selected = SelectedIds().ToHashSet();
        var existing = cards.ToDictionary(card => card.Item.Id);
        var desired = entries.Select(item =>
        {
            var retained = item.IsPurging ? null : document?.Invoke(item);
            bool hasRetainedContent = retained is not null;
            if (existing.TryGetValue(item.Id, out var card) && card.Item == item && card.HasRetainedContent == hasRetainedContent)
                return card;
            return new LibraryTrashCard(item,
                retained ?? SidebarDocumentItem.FromPath(item.OriginalPath, modifiedAt: item.DeletedAt.UtcDateTime, displayName: item.Name),
                item.Kind == LibraryItemKind.Group ? "\uE8B7" : "\uE8A5", hasRetainedContent);
        }).ToArray();
        for (int index = 0; index < desired.Length; index++)
        {
            int previous = cards.IndexOf(desired[index]);
            if (previous < 0) cards.Insert(index, desired[index]); else if (previous != index) cards.Move(previous, index);
        }
        while (cards.Count > desired.Length) cards.RemoveAt(cards.Count - 1);
        ItemsGrid.SelectedItems.Clear();
        foreach (var card in cards.Where(card => selected.Contains(card.Item.Id))) ItemsGrid.SelectedItems.Add(card);
        EmptyState.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
    }
    internal void SetBusy(bool value) { busy = value; ItemsGrid.IsEnabled = MoreButton.IsEnabled = !value; UpdateActions(); }
    private Guid[] SelectedIds() => ItemsGrid.SelectedItems.OfType<LibraryTrashCard>().Select(card => card.Item.Id).ToArray();
    private void UpdateActions()
    {
        int count = ItemsGrid.SelectedItems.Count;
        RecoverMenuItem.Text = count > 1 ? AppText.Format("RecoverItems_3f030c8", count) : AppText.Get("Recover_0c5327f");
        DeleteMenuItem.Text = count > 1 ? AppText.Format("DeleteItemsPermanently_a1a08f1", count) : AppText.Get("DeletePermanently_280b10c");
        DeleteMenuItem.IsEnabled = !busy && count > 0;
        RecoverMenuItem.IsEnabled = DeleteMenuItem.IsEnabled && ItemsGrid.SelectedItems.OfType<LibraryTrashCard>().All(card => !card.Item.IsPurging);
        EmptyMenuItem.IsEnabled = !busy && cards.Count > 0;
    }
    private void Items_SelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateActions();
    private void Recover_Click(object sender, RoutedEventArgs args) { if (RecoverMenuItem.IsEnabled && SelectedIds() is { Length: > 0 } ids) RecoverRequested?.Invoke(ids); }
    private void Delete_Click(object sender, RoutedEventArgs args) { if (!busy && SelectedIds() is { Length: > 0 } ids) DeleteRequested?.Invoke(ids); }
    private void Empty_Click(object sender, RoutedEventArgs args) { if (!busy && cards.Count > 0) EmptyRequested?.Invoke(); }
    private void Items_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (busy) return;
        LibraryTrashCard? card = null;
        for (DependencyObject? source = args.OriginalSource as DependencyObject; source is not null && !ReferenceEquals(source, ItemsGrid); source = VisualTreeHelper.GetParent(source))
            if (source is GridViewItem { Content: LibraryTrashCard found }) { card = found; break; }
        if (card is not null && !ItemsGrid.SelectedItems.Contains(card))
        { ItemsGrid.SelectedItems.Clear(); ItemsGrid.SelectedItems.Add(card); }
        UpdateActions(); args.Handled = true;
        if (ItemsGrid.ContextFlyout is not MenuFlyout menu) return;
        if (args.TryGetPosition(ItemsGrid, out var point)) menu.ShowAt(ItemsGrid, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(ItemsGrid);
    }
    private void Items_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (busy) return;
        if (args.Key == VirtualKey.Delete) { args.Handled = true; Delete_Click(sender, args); }
        else if (args.Key == VirtualKey.A && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
        { args.Handled = true; ItemsGrid.SelectAll(); }
    }
}
