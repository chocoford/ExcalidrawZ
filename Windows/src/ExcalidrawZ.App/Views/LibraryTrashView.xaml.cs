using System.Collections.ObjectModel;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ExcalidrawZ.App.Views;

public sealed record LibraryTrashCard(LibraryTrashItem Item, SidebarDocumentItem Document, string PlaceholderGlyph, bool HasRetainedContent);

public sealed partial class LibraryTrashView : UserControl
{
    private readonly ObservableCollection<LibraryTrashCard> cards = [];
    private bool busy;
    internal event Action<IReadOnlyList<Guid>>? RecoverRequested, DeleteRequested;
    internal event Action? EmptyRequested;
    internal event Action<Guid, GridViewItem>? OpenRequested;
    internal IReadOnlyList<LibraryTrashCard> Cards => cards;
    internal GridView DrawingGrid => ItemsGrid;
    internal IEnumerable<SidebarDocumentItem> CoverDocuments => cards.Where(card => card.HasRetainedContent && card.Item.Kind == LibraryItemKind.File).Select(card => card.Document);
    public LibraryTrashView()
    {
        InitializeComponent();
        TrashBreadcrumb.ItemsSource = new[] { AppText.Get("RecentlyDeleted") };
        ItemsGrid.ItemsSource = cards;
        ItemsGrid.OpenRequested += (item, container) =>
        {
            if (item is LibraryTrashCard { Item: { Kind: LibraryItemKind.File, IsPurging: false } drawing, HasRetainedContent: true })
                OpenRequested?.Invoke(drawing.Id, container);
        };
    }
    internal bool SetItems(IReadOnlyList<LibraryTrashItem> entries, Func<LibraryTrashItem, SidebarDocumentItem?>? document = null,
        string sortField = "updatedAt")
    {
        var selected = SelectedIds().ToHashSet();
        var existing = cards.ToDictionary(card => card.Item.Id);
        var resolved = entries.Select(item =>
        {
            existing.TryGetValue(item.Id, out var card);
            if (card?.Item == item && card.HasRetainedContent &&
                (item.Kind == LibraryItemKind.File ? File.Exists(card.Document.Path) : Directory.Exists(card.Document.Path)))
                return card;
            var retained = item.IsPurging ? null : document?.Invoke(item);
            bool hasRetainedContent = retained is not null;
            if (card?.Item == item && card.HasRetainedContent == hasRetainedContent)
                return card;
            return new LibraryTrashCard(item,
                retained ?? SidebarDocumentItem.FromPath(item.OriginalPath, modifiedAt: item.DeletedAt.UtcDateTime, displayName: item.Name),
                item.Kind == LibraryItemKind.Group ? "\uE8B7" : "\uE8A5", hasRetainedContent);
        });
        var desired = DrawingFileOrder.Sort(resolved, sortField,
            card => card.Item.Name, card => card.Document.ModifiedAtUtc, card => card.Item.Rank).ToArray();
        if (cards.SequenceEqual(desired)) return false;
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
        return true;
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
    private void Items_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (busy) return;
        if (args.Key == VirtualKey.Delete) { args.Handled = true; Delete_Click(sender, args); }
    }
}
