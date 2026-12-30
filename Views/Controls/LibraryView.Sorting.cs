using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DPlayer.Models;

namespace DPlayer.Views.Controls;

/// <summary>
/// 音乐库三页 C1 紧凑玻璃排序菜单交互及跨页专辑曲目定位转发（Phase 48）。
/// </summary>
public partial class LibraryView
{
    public void ScrollAndFlashAlbumTrack(int trackIndex)
        => AlbumDetailView.ScrollAndFlashTrack(trackIndex);

    private void TopBarSortFieldButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Button button)
            return;

        if (_vm.IsArtistsPage)
        {
            OpenSortMenu(button, LibrarySortCatalog.ArtistOptions, _vm.ArtistSortBy, _vm.SetArtistSort);
        }
        else if (_vm.IsAlbumsPage)
        {
            OpenSortMenu(button, LibrarySortCatalog.AlbumOptions, _vm.AlbumSortBy, _vm.SetAlbumSort);
        }
    }

    private void TopBarSortDirectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;

        if (_vm.IsArtistsPage)
            _vm.ToggleArtistSortDirection();
        else if (_vm.IsAlbumsPage)
            _vm.ToggleAlbumSortDirection();
    }

    private void ArtistDetailSortFieldButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Button button)
            return;

        OpenSortMenu(
            button,
            LibrarySortCatalog.ArtistDetailOptions,
            _vm.ArtistDetailSortBy,
            _vm.SetArtistDetailSort);
    }

    private void ArtistDetailSortDirectionButton_Click(object sender, RoutedEventArgs e)
        => _vm?.ToggleArtistDetailSortDirection();

    private static void OpenSortMenu<TSortBy>(
        FrameworkElement target,
        IReadOnlyList<LibrarySortOption<TSortBy>> options,
        TSortBy current,
        Action<TSortBy> onSelected) where TSortBy : struct, Enum
    {
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
        };
        menu.SetResourceReference(StyleProperty, "SortContextMenuStyle");

        var comparer = EqualityComparer<TSortBy>.Default;
        foreach (var option in options)
        {
            var value = option.Value;
            var item = new MenuItem
            {
                Header = option.DisplayName,
                IsChecked = comparer.Equals(value, current),
            };
            item.Click += (_, _) => onSelected(value);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }
}
