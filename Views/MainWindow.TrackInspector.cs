using DPlayer.Models;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views;

/// <summary>
/// 主窗口 Alt+Enter 曲目属性检视快捷键目标解析与弹窗路由（Phase 47）。
/// </summary>
public partial class MainWindow
{
    private void OpenTrackPropertiesFromShortcut()
    {
        IReadOnlyList<Track> selected = _vm.IsPlayQueueOpen
            ? PlayQueueDrawerOverlay.GetSelectedTracksForShortcut()
            : _vm.IsNowPlayingOpen
                ? []
                : _vm.IsLibraryViewActive
                    ? LibraryPanel.GetSelectedTracksForShortcut()
                    : PlaylistPanel.GetSelectedTracksInOrder();

        IReadOnlyList<Track> targets = selected.Count > 0
            ? selected
            : _vm.Player.CurrentTrack is { } currentTrack && !string.IsNullOrWhiteSpace(currentTrack.FilePath)
                ? [currentTrack]
                : [];

        if (targets.Count == 0)
            return;

        TrackPropertiesDialogLauncher.ShowForTracks(this, targets);
    }
}
