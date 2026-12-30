using System.ComponentModel;
using System.Windows;
using DPlayer.ViewModels;
using DPlayer.Views.Animation;

namespace DPlayer.Views;

/// <summary>
/// 主内容区页面切换（歌单 ↔ 音乐库）与歌单切换轻量进场动效（Phase 49）。
/// 动画仅作用于外层面板 RenderTransform，不干扰内部 ListBox 虚拟化滚动与定位脉冲高亮。
/// </summary>
public partial class MainWindow
{
    private static readonly Duration PlaylistSwitchEntranceDuration = new(TimeSpan.FromMilliseconds(140));
    private const double MainViewSwitchOffsetY = 8.0;
    private const double PlaylistSwitchOffsetY = 6.0;
    private const double PlaylistSwitchStartOpacity = 0.35;

    private bool _mainContentMotionSubscribed;
    private PlaylistViewModel? _lastViewedPlaylistForMotion;

    private void InitializeMainContentMotion()
    {
        if (_mainContentMotionSubscribed)
            return;

        _lastViewedPlaylistForMotion = _vm.Playlists.ViewedPlaylist;
        _vm.PropertyChanged += OnMainContentMotionViewModelPropertyChanged;
        _vm.Playlists.PropertyChanged += OnMainContentMotionPlaylistsPropertyChanged;
        _mainContentMotionSubscribed = true;
    }

    private void DisposeMainContentMotion()
    {
        if (!_mainContentMotionSubscribed)
            return;

        _vm.PropertyChanged -= OnMainContentMotionViewModelPropertyChanged;
        _vm.Playlists.PropertyChanged -= OnMainContentMotionPlaylistsPropertyChanged;
        _lastViewedPlaylistForMotion = null;
        _mainContentMotionSubscribed = false;
    }

    private void OnMainContentMotionViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosing)
            return;

        if (e.PropertyName == nameof(MainViewModel.IsInitialized))
        {
            _lastViewedPlaylistForMotion = _vm.Playlists.ViewedPlaylist;
            return;
        }

        if (e.PropertyName != nameof(MainViewModel.IsLibraryViewActive) || !_vm.IsInitialized)
            return;

        _lastViewedPlaylistForMotion = _vm.Playlists.ViewedPlaylist;
        FrameworkElement target = _vm.IsLibraryViewActive ? LibraryPanel : PlaylistPanel;
        FluentMotion.PlayEntrance(
            target,
            offsetX: 0.0,
            offsetY: MainViewSwitchOffsetY,
            duration: FluentMotion.PageEntranceDuration);
    }

    private void OnMainContentMotionPlaylistsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosing || e.PropertyName != nameof(PlaylistsViewModel.ViewedPlaylist))
            return;

        var next = _vm.Playlists.ViewedPlaylist;
        var previous = _lastViewedPlaylistForMotion;
        _lastViewedPlaylistForMotion = next;

        if (!_vm.IsInitialized || _vm.IsLibraryViewActive || previous is null || next is null || ReferenceEquals(previous, next))
            return;

        FluentMotion.PlayEntrance(
            PlaylistPanel,
            offsetX: 0.0,
            offsetY: PlaylistSwitchOffsetY,
            duration: PlaylistSwitchEntranceDuration,
            startOpacity: PlaylistSwitchStartOpacity);
    }
}
