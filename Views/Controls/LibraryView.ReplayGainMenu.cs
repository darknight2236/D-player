using System.Windows;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryView 右键 ReplayGain 响度扫描分发：覆盖艺术家列表、专辑网格，并统一接收子视图发起的扫描请求。
/// </summary>
public partial class LibraryView
{
    private void ScanReplayGainFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        var request = (sender as FrameworkElement)?.DataContext switch
        {
            LibraryAlbum album => ReplayGainContextHelper.BuildForAlbums([album]),
            LibraryArtist artist => ReplayGainContextHelper.BuildForAlbums(artist.Albums),
            _ => _vm?.SelectedAlbum is { Tracks.Count: > 0 } selected
                ? ReplayGainContextHelper.BuildForAlbums([selected])
                : null,
        };

        if (request is { Groups.Count: > 0 })
            OnReplayGainScanRequested(request);
    }

    private static void OnReplayGainScanRequested(ReplayGainScanRequest request)
    {
        if (request.Groups.Count > 0)
            App.GetService<IReplayGainService>().EnqueueScan(request);
    }
}
