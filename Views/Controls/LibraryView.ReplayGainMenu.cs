using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// LibraryView 全场景右键 ReplayGain 响度扫描菜单与专辑详情页多选支持（Phase 39）：
/// 覆盖专辑、艺术家、搜索结果，以及专辑详情页的单选/多选/全选与整张专辑扫描。
/// </summary>
public partial class LibraryView
{
    private void AlbumTrackItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item) return;

        // 未选中项右键时自动单选该行；已处于多选集合内则保留多选不塌选
        if (!item.IsSelected)
        {
            AlbumTracksList.SelectedItems.Clear();
            item.IsSelected = true;
        }
    }

    private void TrackRowContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        var selectedTracks = CollectSelectedAlbumTracks(menu);
        var album = _vm?.SelectedAlbum;
        var count = selectedTracks.Count;
        var isFullNamedAlbum = ReplayGainContextHelper.IsFullNamedAlbumSelection(album, selectedTracks);
        var isFullAnyAlbum = count >= 2 && ReplayGainContextHelper.IsFullAlbumTrackSelection(album, selectedTracks);

        foreach (var item in menu.Items)
        {
            if (item is not MenuItem menuItem) continue;

            switch (menuItem.Tag as string)
            {
                case "ScanSelected":
                    menuItem.Header = count <= 1
                        ? "扫描曲目响度"
                        : isFullNamedAlbum
                            ? $"扫描所选专辑响度 (全部 {count} 首)"
                            : isFullAnyAlbum
                                ? $"扫描所选曲目响度 (全部 {count} 首)"
                                : $"扫描所选曲目响度 ({count} 首)";
                    break;
                case "ScanAlbum":
                    menuItem.Visibility = album is { Tracks.Count: > 0 } && !isFullAnyAlbum
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
            }
        }
    }

    private void ScanReplayGainFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        var dataContext = (sender as FrameworkElement)?.DataContext;
        ReplayGainScanRequest? request;

        switch (dataContext)
        {
            case LibraryAlbum album:
                request = ReplayGainContextHelper.BuildForAlbums([album]);
                break;
            case LibraryArtist artist:
                request = ReplayGainContextHelper.BuildForAlbums(artist.Albums);
                break;
            case LibraryAlbumTrackRow row:
            {
                var selectedTracks = CollectSelectedAlbumTracks(sender);
                request = _vm?.SelectedAlbum is { } currentAlbum && selectedTracks.Count > 0
                    ? ReplayGainContextHelper.BuildForAlbumSelection(currentAlbum, selectedTracks)
                    : ReplayGainContextHelper.BuildForSingleTrack(row.Track);
                break;
            }
            case MediaTrack track:
                request = ReplayGainContextHelper.BuildForSingleTrack(track);
                break;
            default:
                request = _vm?.SelectedAlbum is { Tracks.Count: > 0 } selected
                    ? ReplayGainContextHelper.BuildForAlbums([selected])
                    : null;
                break;
        }

        if (request is { Groups.Count: > 0 })
            App.GetService<IReplayGainService>().EnqueueScan(request);
    }

    private void ScanCurrentAlbumReplayGain_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.SelectedAlbum is not { Tracks.Count: > 0 } album)
            return;

        var request = ReplayGainContextHelper.BuildForAlbums([album]);
        if (request.Groups.Count > 0)
            App.GetService<IReplayGainService>().EnqueueScan(request);
    }

    private IReadOnlyList<MediaTrack> CollectSelectedAlbumTracks(object sender)
    {
        if (AlbumTracksList.SelectedItems.Count > 0)
        {
            var ordered = AlbumTracksList.SelectedItems
                .OfType<LibraryAlbumTrackRow>()
                .OrderBy(r => r.Index)
                .Select(r => r.Track)
                .ToList();
            if (ordered.Count > 0)
                return ordered;
        }

        if ((sender as FrameworkElement)?.DataContext is LibraryAlbumTrackRow row)
            return new[] { row.Track };

        return Array.Empty<MediaTrack>();
    }
}
