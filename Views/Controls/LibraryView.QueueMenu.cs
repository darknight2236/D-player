using System.Windows;
using DPlayer.ViewModels;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryView 右键临时插队菜单处理（Phase 38）：覆盖艺术家列表与专辑网格。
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

    private static IReadOnlyList<MediaTrack> ResolveTracksForQueueMenu(object sender)
        => (sender as FrameworkElement)?.DataContext switch
        {
            LibraryAlbum album => album.Tracks,
            LibraryArtist artist => artist.Tracks,
            _ => [],
        };
}
