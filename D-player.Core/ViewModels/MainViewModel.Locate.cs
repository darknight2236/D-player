using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DPlayer.ViewModels;

public sealed partial class MainViewModel
{
    private bool _lastCanLocateCurrentTrack;
    private RelayCommand? _locateCurrentTrackCommand;

    public bool CanLocateCurrentTrack => Player.HasCurrentTrack;

    /// <summary>
    /// 供 XAML/快捷键绑定的命令；CommunityToolkit.Mvvm 的 [RelayCommand] 不支持同步非 void 返回值（MVVMTK0007），
    /// 因此显式暴露与源生成器等价的 IRelayCommand，同时保留 LocateCurrentTrack() 返回规划结果。
    /// </summary>
    public IRelayCommand LocateCurrentTrackCommand =>
        _locateCurrentTrackCommand ??= new RelayCommand(() => _ = LocateCurrentTrack());

    public event Action<CurrentTrackLocateResult>? LocateExecuted;

    private void InitializeLocateForwarding()
    {
        _lastCanLocateCurrentTrack = Player.HasCurrentTrack;
        Player.PropertyChanged += OnLocatePlayerPropertyChanged;
    }

    private void DisposeLocateForwarding()
    {
        Player.PropertyChanged -= OnLocatePlayerPropertyChanged;
    }

    private void OnLocatePlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayerViewModel.HasCurrentTrack) or null or ""))
            return;

        var current = Player.HasCurrentTrack;
        if (_lastCanLocateCurrentTrack == current)
            return;

        _lastCanLocateCurrentTrack = current;
        OnPropertyChanged(nameof(CanLocateCurrentTrack));
    }

    public CurrentTrackLocateResult LocateCurrentTrack()
    {
        var result = CurrentTrackLocatePlanner.Plan(
            Player.CurrentTrack,
            Playlists.IsPlayingUpNext,
            Playlists.ActiveUpNextTrack,
            Playlists.IsLibraryPlaybackActive,
            Playlists.CurrentPlaylist,
            Library.Albums);

        switch (result.Kind)
        {
            case CurrentTrackLocateKind.None:
                return result;

            case CurrentTrackLocateKind.PlaylistTrack when result.Playlist is { } playlist:
                ClosePlayQueue();
                CloseNowPlaying();
                ShowPlaylist();
                Playlists.ViewedPlaylist = playlist;
                if (playlist.IsFilterActive && playlist.MapQueueIndexToDisplayIndex(result.TrackIndex) < 0)
                    playlist.ClearAndCollapseFilter();
                LocateExecuted?.Invoke(result);
                return result;

            case CurrentTrackLocateKind.LibraryAlbumTrack when result.Album is { } album:
                ClosePlayQueue();
                CloseNowPlaying();
                if (Library.IsSearchPage)
                    Library.ClearSearchForNavigation();
                IsLibraryViewActive = true;
                Library.OpenAlbum(album, fromArtist: false);
                LocateExecuted?.Invoke(result);
                return result;

            case CurrentTrackLocateKind.OpenPlayQueueFallback:
                CloseNowPlaying();
                IsPlayQueueOpen = true;
                LocateExecuted?.Invoke(result);
                return result;

            default:
                return result;
        }
    }
}
