using System.Windows.Threading;
using DPlayer.ViewModels;

namespace DPlayer.Views;

/// <summary>
/// 主窗口跨页面定位当前播放曲目的 UI 调度桥接（Phase 48）。
/// </summary>
public partial class MainWindow
{
    private bool _locateBridgeSubscribed;

    private void InitializeLocateBridge()
    {
        if (_locateBridgeSubscribed)
            return;

        _vm.LocateExecuted += OnLocateExecuted;
        _locateBridgeSubscribed = true;
    }

    private void DisposeLocateBridge()
    {
        if (!_locateBridgeSubscribed)
            return;

        _vm.LocateExecuted -= OnLocateExecuted;
        _locateBridgeSubscribed = false;
    }

    private void OnLocateExecuted(CurrentTrackLocateResult result)
    {
        if (_isClosing || result.Kind == CurrentTrackLocateKind.None)
            return;

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            () =>
            {
                if (_isClosing)
                    return;

                switch (result.Kind)
                {
                    case CurrentTrackLocateKind.PlaylistTrack:
                        if (!_vm.IsLibraryViewActive && ReferenceEquals(_vm.Playlists.ViewedPlaylist, result.Playlist))
                            PlaylistPanel.ScrollAndFlashQueueTrack(result.TrackIndex);
                        break;
                    case CurrentTrackLocateKind.LibraryAlbumTrack:
                        if (_vm.IsLibraryViewActive && _vm.Library.IsAlbumDetailPage && ReferenceEquals(_vm.Library.SelectedAlbum, result.Album))
                            LibraryPanel.ScrollAndFlashAlbumTrack(result.TrackIndex);
                        break;
                    case CurrentTrackLocateKind.OpenPlayQueueFallback:
                        if (_vm.IsPlayQueueOpen)
                            PlayQueueDrawerOverlay.FlashNowPlayingCard();
                        break;
                }
            });
    }
}
