using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;
using Windows.Media;
using Windows.Storage.Streams;

namespace DPlayer.Views;

/// <summary>
/// Phase 36 WPF 壳 Windows SMTC 桥接器：通过桌面 HWND 获取系统媒体传输控制器，
/// 负责硬件多媒体键/系统浮层命令封送、曲目元数据与内嵌封面流更新、节流时间轴同步。
/// 归属 DPlayer.Views（不注册 DI 接口，满足 M2/M3/M6 架构边界）。
/// </summary>
internal sealed class WindowsSmtcBridge : IDisposable
{
    private const double TimelineDriftThresholdSeconds = 1.5;

    private readonly MainViewModel _vm;
    private readonly Dispatcher _dispatcher;
    private readonly SystemMediaTransportControls? _smtc;

    private PlaylistViewModel? _hookedCurrentPlaylist;
    private PlaylistViewModel? _hookedViewedPlaylist;
    private Track? _lastMetadataTrack;
    private byte[]? _lastAlbumArtBytes;
    private bool _metadataInitialized;
    private InMemoryRandomAccessStream? _thumbnailStream;
    private int _metadataVersion;

    private Track? _lastTimelineTrack;
    private TimeSpan _lastTimelineDuration = TimeSpan.MinValue;
    private TimeSpan _lastTimelinePosition = TimeSpan.MinValue;
    private DateTime _lastTimelineUtc = DateTime.MinValue;
    private bool _lastTimelinePlaying;
    private volatile bool _disposed;

    public WindowsSmtcBridge(nint hwnd, MainViewModel vm, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _vm = vm;
        _dispatcher = dispatcher;
        if (hwnd == 0) return;

        try
        {
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[SMTC] Failed to bind SystemMediaTransportControls for HWND 0x{hwnd:X}: {ex.Message}");
            _smtc = null;
            return;
        }

        _smtc.IsEnabled = true;
        _smtc.ButtonPressed += OnSmtcButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnSmtcPlaybackPositionChangeRequested;

        _vm.Player.PropertyChanged += OnPlayerPropertyChanged;
        _vm.Playlists.PropertyChanged += OnPlaylistsPropertyChanged;
        _vm.Playlists.StateChanged += OnPlaylistsStateChanged;
        RefreshPlaylistCommandHooks();

        SyncButtonsAndStatus();
        SyncMetadataIfChanged();
        SyncTimeline(force: true);
    }

    private void OnSmtcButtonPressed(
        SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        if (_disposed) return;
        var button = args.Button;
        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: _vm.PlayFromTransport(); break;
                case SystemMediaTransportControlsButton.Pause: _vm.PauseFromTransport(); break;
                case SystemMediaTransportControlsButton.Stop: _vm.StopFromTransport(); break;
                case SystemMediaTransportControlsButton.Next: _vm.NextTrack(); break;
                case SystemMediaTransportControlsButton.Previous: _vm.PreviousTrack(); break;
            }
        });
    }

    private void OnSmtcPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        if (_disposed) return;
        var requested = args.RequestedPlaybackPosition;
        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _vm.Player.SeekTo(requested);
            SyncTimeline(force: true);
        });
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || _smtc is null) return;
        if (!_dispatcher.CheckAccess())
        {
            var propertyName = e.PropertyName;
            _ = _dispatcher.BeginInvoke(() => HandlePlayerPropertyChanged(propertyName));
            return;
        }
        HandlePlayerPropertyChanged(e.PropertyName);
    }

    private void HandlePlayerPropertyChanged(string? propertyName)
    {
        if (_disposed || _smtc is null) return;
        switch (propertyName)
        {
            case nameof(PlayerViewModel.CurrentTrack):
                SyncButtonsAndStatus();
                SyncMetadataIfChanged();
                SyncTimeline(force: true);
                break;
            case nameof(PlayerViewModel.AlbumArtBytes):
                SyncMetadataIfChanged();
                break;
            case nameof(PlayerViewModel.PlayState):
                SyncButtonsAndStatus();
                SyncTimeline(force: true);
                break;
            case nameof(PlayerViewModel.Duration):
                SyncTimeline(force: true);
                break;
            case nameof(PlayerViewModel.Position):
                SyncTimeline(force: false);
                break;
        }
    }

    private void OnPlaylistsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || _smtc is null) return;
        if (e.PropertyName is not (
            nameof(PlaylistsViewModel.CurrentPlaylistId)
            or nameof(PlaylistsViewModel.ViewedPlaylist)
            or nameof(PlaylistsViewModel.IsPlayingUpNext)
            or nameof(PlaylistsViewModel.HasUpNextTracks)))
            return;

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || _smtc is null) return;
                RefreshPlaylistCommandHooks();
                SyncButtonsAndStatus();
            });
            return;
        }
        RefreshPlaylistCommandHooks();
        SyncButtonsAndStatus();
    }

    private void OnPlaylistsStateChanged(object? sender, EventArgs e)
    {
        if (_disposed || _smtc is null) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || _smtc is null) return;
                RefreshPlaylistCommandHooks();
                SyncButtonsAndStatus();
            });
            return;
        }
        RefreshPlaylistCommandHooks();
        SyncButtonsAndStatus();
    }

    private void OnPlaylistCommandCanExecuteChanged(object? sender, EventArgs e)
    {
        if (_disposed || _smtc is null) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || _smtc is null) return;
                SyncButtonsAndStatus();
            });
            return;
        }
        SyncButtonsAndStatus();
    }

    private void RefreshPlaylistCommandHooks()
    {
        var nextCurrent = _vm.Playlists.CurrentPlaylist;
        var nextViewed = _vm.Playlists.ViewedPlaylist;
        if (ReferenceEquals(nextCurrent, _hookedCurrentPlaylist) && ReferenceEquals(nextViewed, _hookedViewedPlaylist))
            return;

        UnhookPlaylistCommands();
        _hookedCurrentPlaylist = nextCurrent;
        _hookedViewedPlaylist = nextViewed;

        HookPlaylist(_hookedCurrentPlaylist, subscribe: true);
        if (_hookedViewedPlaylist is not null && !ReferenceEquals(_hookedViewedPlaylist, _hookedCurrentPlaylist))
            HookPlaylist(_hookedViewedPlaylist, subscribe: true);
    }

    private void UnhookPlaylistCommands()
    {
        HookPlaylist(_hookedCurrentPlaylist, subscribe: false);
        if (_hookedViewedPlaylist is not null && !ReferenceEquals(_hookedViewedPlaylist, _hookedCurrentPlaylist))
            HookPlaylist(_hookedViewedPlaylist, subscribe: false);
        _hookedCurrentPlaylist = null;
        _hookedViewedPlaylist = null;
    }

    private void HookPlaylist(PlaylistViewModel? playlist, bool subscribe)
    {
        if (playlist is null) return;
        if (subscribe)
        {
            playlist.NextTrackCommand.CanExecuteChanged += OnPlaylistCommandCanExecuteChanged;
            playlist.PrevTrackCommand.CanExecuteChanged += OnPlaylistCommandCanExecuteChanged;
            playlist.PlayCurrentCommand.CanExecuteChanged += OnPlaylistCommandCanExecuteChanged;
        }
        else
        {
            playlist.NextTrackCommand.CanExecuteChanged -= OnPlaylistCommandCanExecuteChanged;
            playlist.PrevTrackCommand.CanExecuteChanged -= OnPlaylistCommandCanExecuteChanged;
            playlist.PlayCurrentCommand.CanExecuteChanged -= OnPlaylistCommandCanExecuteChanged;
        }
    }

    private void SyncButtonsAndStatus()
    {
        if (_smtc is null) return;
        var hasTrack = _vm.Player.CurrentTrack is not null;
        var canPlayOrPause = _vm.CanPlayOrPause;

        _smtc.IsPlayEnabled = canPlayOrPause;
        _smtc.IsPauseEnabled = hasTrack;
        _smtc.IsStopEnabled = hasTrack;
        _smtc.IsPreviousEnabled = _vm.CanPreviousTrack;
        _smtc.IsNextEnabled = _vm.CanNextTrack;

        _smtc.PlaybackStatus = !hasTrack
            ? (canPlayOrPause ? MediaPlaybackStatus.Stopped : MediaPlaybackStatus.Closed)
            : _vm.Player.PlayState switch
            {
                PlayState.Playing => MediaPlaybackStatus.Playing,
                PlayState.Paused => MediaPlaybackStatus.Paused,
                _ => MediaPlaybackStatus.Stopped,
            };
    }

    private void SyncMetadataIfChanged()
    {
        if (_smtc is null) return;
        var track = _vm.Player.CurrentTrack;
        var art = track?.AlbumArt;
        if (_metadataInitialized && ReferenceEquals(track, _lastMetadataTrack) && ReferenceEquals(art, _lastAlbumArtBytes))
            return;

        _metadataInitialized = true;
        _lastMetadataTrack = track;
        _lastAlbumArtBytes = art;
        var version = ++_metadataVersion;
        var updater = _smtc.DisplayUpdater;

        if (track is null)
        {
            ReplaceThumbnailStream(null);
            updater.ClearAll();
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = "D-player";
            updater.Update();
            return;
        }

        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title = track.Title ?? string.Empty;
        updater.MusicProperties.Artist = track.Artist ?? string.Empty;
        updater.MusicProperties.AlbumTitle = track.Album ?? string.Empty;

        if (art is not { Length: > 0 })
        {
            ReplaceThumbnailStream(null);
            updater.Thumbnail = null;
            updater.Update();
            return;
        }

        updater.Update();
        _ = UpdateThumbnailAsync(version, art);
    }

    private async Task UpdateThumbnailAsync(int version, byte[] albumArt)
    {
        InMemoryRandomAccessStream? stream = null;
        try
        {
            stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(albumArt.AsBuffer());
            stream.Seek(0);

            if (_disposed || _smtc is null || version != _metadataVersion)
            {
                stream.Dispose();
                return;
            }

            var updater = _smtc.DisplayUpdater;
            updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            updater.Update();
            ReplaceThumbnailStream(stream);
            stream = null;
        }
        catch (Exception ex)
        {
            stream?.Dispose();
            Trace.TraceWarning($"[SMTC] Failed to update album art thumbnail: {ex.Message}");
        }
    }

    private void ReplaceThumbnailStream(InMemoryRandomAccessStream? next)
    {
        var previous = _thumbnailStream;
        _thumbnailStream = next;
        previous?.Dispose();
    }

    private void SyncTimeline(bool force)
    {
        if (_smtc is null) return;
        var track = _vm.Player.CurrentTrack;
        var duration = _vm.Player.Duration;
        var position = _vm.Player.Position;
        var isPlaying = _vm.Player.PlayState == PlayState.Playing;
        var nowUtc = DateTime.UtcNow;

        if (track is null || duration <= TimeSpan.Zero)
        {
            if (!force && _lastTimelineTrack is null && _lastTimelineDuration == TimeSpan.Zero)
                return;
            PushTimeline(null, TimeSpan.Zero, TimeSpan.Zero, false, nowUtc);
            return;
        }

        var clampedPos = position < TimeSpan.Zero ? TimeSpan.Zero : position > duration ? duration : position;
        if (!force && ReferenceEquals(track, _lastTimelineTrack) && duration == _lastTimelineDuration && isPlaying == _lastTimelinePlaying)
        {
            var expected = _lastTimelinePlaying ? _lastTimelinePosition + (nowUtc - _lastTimelineUtc) : _lastTimelinePosition;
            if (Math.Abs((clampedPos - expected).TotalSeconds) < TimelineDriftThresholdSeconds)
                return;
        }

        PushTimeline(track, duration, clampedPos, isPlaying, nowUtc);
    }

    private void PushTimeline(Track? track, TimeSpan duration, TimeSpan position, bool isPlaying, DateTime nowUtc)
    {
        _lastTimelineTrack = track;
        _lastTimelineDuration = duration;
        _lastTimelinePosition = position;
        _lastTimelineUtc = nowUtc;
        _lastTimelinePlaying = isPlaying;

        _smtc!.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = duration,
            MaxSeekTime = duration,
            Position = position,
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _metadataVersion++;
        if (_smtc is null) return;

        _smtc.ButtonPressed -= OnSmtcButtonPressed;
        _smtc.PlaybackPositionChangeRequested -= OnSmtcPlaybackPositionChangeRequested;
        _vm.Player.PropertyChanged -= OnPlayerPropertyChanged;
        _vm.Playlists.PropertyChanged -= OnPlaylistsPropertyChanged;
        _vm.Playlists.StateChanged -= OnPlaylistsStateChanged;
        UnhookPlaylistCommands();

        try
        {
            _smtc.IsEnabled = false;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
        }
        catch (Exception ex) { Trace.TraceWarning($"[SMTC] Dispose cleanup warning: {ex.Message}"); }
        finally { ReplaceThumbnailStream(null); }
    }
}
