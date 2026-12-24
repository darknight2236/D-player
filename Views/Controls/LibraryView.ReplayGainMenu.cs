using System.Windows;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryView 全场景右键 ReplayGain 响度扫描菜单处理（Phase 39）：覆盖专辑、单曲、搜索结果与艺术家。
/// </summary>
public partial class LibraryView
{
    private void ScanReplayGainFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        var dataContext = (sender as FrameworkElement)?.DataContext;
        ReplayGainScanRequest? request = dataContext switch
        {
            LibraryAlbum album => ReplayGainContextHelper.BuildForAlbums([album]),
            LibraryArtist artist => ReplayGainContextHelper.BuildForAlbums(artist.Albums),
            LibraryAlbumTrackRow row => ReplayGainContextHelper.BuildForSingleTrack(row.Track),
            MediaTrack track => ReplayGainContextHelper.BuildForSingleTrack(track),
            _ when _vm?.SelectedAlbum is { Tracks.Count: > 0 } selected
                => ReplayGainContextHelper.BuildForAlbums([selected]),
            _ => null,
        };

        if (request is { Groups.Count: > 0 })
            App.GetService<IReplayGainService>().EnqueueScan(request);
    }
}
