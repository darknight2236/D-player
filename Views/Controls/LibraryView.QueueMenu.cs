using System.Windows;
using DPlayer.ViewModels;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryView 全场景右键临时插队菜单处理（Phase 38）：覆盖专辑、单曲、搜索结果与艺术家。
/// </summary>
public partial class LibraryView
{
    private void EnqueueNextFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveTracksForQueueMenu(sender);
        if (tracks.Count > 0)
            _vm.EnqueueNext(tracks);
    }

    private void EnqueueLastFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveTracksForQueueMenu(sender);
        if (tracks.Count > 0)
            _vm.EnqueueLast(tracks);
    }

    private IReadOnlyList<MediaTrack> ResolveTracksForQueueMenu(object sender)
    {
        var dataContext = (sender as FrameworkElement)?.DataContext;
        return dataContext switch
        {
            MediaTrack track => new[] { track },
            LibraryAlbumTrackRow => CollectSelectedAlbumTracks(sender),
            LibraryAlbum album => album.Tracks,
            LibraryArtist artist => artist.Tracks,
            _ when _vm?.SelectedAlbum is { Tracks.Count: > 0 } selectedAlbum => selectedAlbum.Tracks,
            _ => Array.Empty<MediaTrack>(),
        };
    }
}
