using System.Windows;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryView 右键资源管理器定位与 Alt+Enter 快捷键选中曲目分发（Phase 47）。
/// </summary>
public partial class LibraryView
{
    private void RevealAlbumFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LibraryAlbum album)
            TrackPropertiesDialogLauncher.RevealAlbum(Window.GetWindow(this), album.Tracks);
    }

    internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()
        => _vm?.Page switch
        {
            LibraryPage.AlbumDetail => AlbumDetailView.GetSelectedOrAlbumTracksForShortcut(),
            LibraryPage.Search => SearchView.GetSelectedTracksForShortcut(),
            LibraryPage.Albums => (AlbumsList.SelectedItem as LibraryAlbum)?.Tracks ?? [],
            LibraryPage.ArtistDetail => (ArtistAlbumsList.SelectedItem as LibraryAlbum)?.Tracks ?? [],
            _ => [],
        };
}
