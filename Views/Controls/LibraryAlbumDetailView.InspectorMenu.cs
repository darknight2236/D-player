using System.Windows;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryAlbumDetailView 右键曲目属性检视、资源管理器定位与 Alt+Enter 快捷键选曲支持（Phase 47）。
/// </summary>
public partial class LibraryAlbumDetailView
{
    private void RevealTrackInExplorer_Click(object sender, RoutedEventArgs e)
    {
        var selectedTracks = CollectSelectedAlbumTracks(sender);
        if (selectedTracks.Count == 0)
            return;

        var anchorTrack = ((sender as FrameworkElement)?.DataContext as LibraryAlbumTrackRow)?.Track;
        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), selectedTracks, anchorTrack);
    }

    private void OpenTrackProperties_Click(object sender, RoutedEventArgs e)
    {
        var selectedTracks = CollectSelectedAlbumTracks(sender);
        if (selectedTracks.Count > 0)
            TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this), selectedTracks);
    }

    private void RevealSelectedAlbumInExplorer_Click(object sender, RoutedEventArgs e)
    {
        var album = (sender as FrameworkElement)?.DataContext as LibraryAlbum ?? _vm?.SelectedAlbum;
        if (album is not null)
            TrackPropertiesDialogLauncher.RevealAlbum(Window.GetWindow(this), album.Tracks);
    }

    internal IReadOnlyList<MediaTrack> GetSelectedOrAlbumTracksForShortcut()
    {
        var selected = CollectSelectedAlbumTracks(this);
        return selected.Count > 0
            ? selected
            : _vm?.SelectedAlbum?.Tracks ?? [];
    }
}
