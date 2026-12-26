using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>PlaylistGaplessCoordinator 所需的轻量宿主视图（便于隔离单测，避免循环依赖）。</summary>
internal interface IPlaylistGaplessHost
{
    bool IsActivePlaylist { get; }
    IList<Track> Queue { get; }
    int CurrentIndex { get; set; }
    bool HasCurrentTrack { get; }
    bool ShuffleEnabled { get; }
    RepeatMode RepeatMode { get; }
    bool IsPlayingUpNext { get; }
    Track? ActiveUpNextTrack { get; }
    IReadOnlyList<Track>? UpNextTracks { get; }
    void ClearActiveUpNextTrack();
    void ConsumeArmedUpNextTrack(Track armedTrack, Track actualTrack);
    void UpdateActiveUpNextMetadata(Track actualTrack);
    bool ComputePreferAlbumGainForIndex(int index);
}

/// <summary>
/// 歌单级无缝预装协作者（取代 PlaylistViewModel.Gapless.cs）。
/// 独占 _gaplessSessionToken（与 PlaylistViewModel._playToken 严格解耦）、
/// _gaplessRefreshVersion、_armed* 与 _needsRearmOnPlay。
/// </summary>
internal sealed class PlaylistGaplessCoordinator
{
    private readonly record struct GaplessCandidate(
        Track Track,
        bool IsFromUpNext,
        bool IsActiveUpNextRepeatOne,
        int PlaylistIndex,
        bool PreferAlbumGain);

    private readonly IPlaylistGaplessHost _host;
    private readonly IPlaybackService _player;
    private readonly ITrackMetadataReader _metadataReader;
    private readonly PlaylistPlaybackOrder _playbackOrder;
    private readonly IReplayGainService? _replayGainService;

    private int _gaplessSessionToken;
    private long _gaplessRefreshVersion;
    private int _queueBatchDepth;
    private bool _suppressCollectionRefresh;

    private Track? _armedQueueTrack;
    private string? _armedFilePath;
    private bool _armedIsFromUpNext;
    private bool _armedIsActiveUpNextRepeatOne;
    private bool _armedPreferAlbumGain;
    private int _armedAtSessionToken = -1;
    private bool _needsRearmOnPlay;
    private Task _pendingPreloadTask = Task.CompletedTask;

    internal PlaylistGaplessCoordinator(
        IPlaylistGaplessHost host,
        IPlaybackService player,
        ITrackMetadataReader metadataReader,
        PlaylistPlaybackOrder playbackOrder,
        IReplayGainService? replayGainService)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(playbackOrder);
        _host = host;
        _player = player;
        _metadataReader = metadataReader;
        _playbackOrder = playbackOrder;
        _replayGainService = replayGainService;
    }

    internal Task PendingPreloadTask => _pendingPreloadTask;
    internal Track? ArmedQueueTrack => _armedQueueTrack;
    internal bool NeedsRearmOnPlay => _needsRearmOnPlay;

    private bool HasEvictedActivePlayback =>
        _host.IsActivePlaylist
        && !_host.HasCurrentTrack
        && !_host.IsPlayingUpNext
        && _player.CurrentTrack is not null
        && _player.State is PlayState.Playing or PlayState.Paused;

    /// <summary>外部播放接管或切歌前推进独立会话代际并撤回旧预装，阻断迟到过渡事件。</summary>
    internal void CancelForExternalPlay(bool clearPlayer)
    {
        _gaplessSessionToken++;
        CancelArmedPlan(clearPlayer);
    }

    internal void BeginQueueBatch() => _queueBatchDepth++;

    internal void EndQueueBatch()
    {
        if (_queueBatchDepth <= 0)
            return;

        if (--_queueBatchDepth == 0)
            RefreshNextTrack();
    }

    internal void RunWithSuppressedCollectionRefresh(Action action)
    {
        bool previous = _suppressCollectionRefresh;
        _suppressCollectionRefresh = true;
        try
        {
            action();
        }
        finally
        {
            _suppressCollectionRefresh = previous;
        }
    }

    internal void OnQueueCollectionChanged()
    {
        if (!_suppressCollectionRefresh && _queueBatchDepth == 0)
            RefreshNextTrack();
    }

    internal void OnIsActivePlaylistChanged(bool value)
    {
        if (!value)
        {
            // 失活仅清理本地预装跟踪，绝不触碰全局 _player（可能已属于新活跃歌单）。
            ClearLocalTracking();
        }
    }

    internal void RefreshNextTrack()
    {
        if (!_host.IsActivePlaylist || _queueBatchDepth > 0 || _player.State == PlayState.Stopped)
            return;

        if (!_host.HasCurrentTrack && !_host.IsPlayingUpNext && !HasEvictedActivePlayback)
        {
            if (_armedFilePath is not null)
                CancelArmedPlan(clearPlayer: true);
            return;
        }

        var candidateOpt = PeekNextCandidate();
        if (candidateOpt is not { } candidate)
        {
            if (_armedFilePath is not null)
                CancelArmedPlan(clearPlayer: true);
            return;
        }

        if (_armedAtSessionToken == _gaplessSessionToken
            && _armedFilePath is not null
            && _armedIsFromUpNext == candidate.IsFromUpNext
            && _armedIsActiveUpNextRepeatOne == candidate.IsActiveUpNextRepeatOne
            && string.Equals(_armedFilePath, candidate.Track.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _armedQueueTrack = candidate.Track;
            if (_armedPreferAlbumGain != candidate.PreferAlbumGain)
            {
                _armedPreferAlbumGain = candidate.PreferAlbumGain;
                _replayGainService?.UpdateNextPlaybackContext(candidate.Track.FilePath, candidate.PreferAlbumGain);
            }
            return;
        }

        _armedQueueTrack = candidate.Track;
        _armedFilePath = candidate.Track.FilePath;
        _armedIsFromUpNext = candidate.IsFromUpNext;
        _armedIsActiveUpNextRepeatOne = candidate.IsActiveUpNextRepeatOne;
        _armedPreferAlbumGain = candidate.PreferAlbumGain;
        _armedAtSessionToken = _gaplessSessionToken;
        _needsRearmOnPlay = false;
        var sessionToken = _gaplessSessionToken;
        var refreshVersion = ++_gaplessRefreshVersion;

        _pendingPreloadTask = ArmCandidateAsync(candidate.Track, sessionToken, refreshVersion);
    }

    internal void HandleGaplessTransitioned(Track actualTrack)
    {
        if (!_host.IsActivePlaylist || _armedQueueTrack is null || _armedAtSessionToken != _gaplessSessionToken)
            return;

        if (_armedIsActiveUpNextRepeatOne)
        {
            _host.UpdateActiveUpNextMetadata(actualTrack);
            ClearLocalTracking();
            RefreshNextTrack();
            return;
        }

        if (_armedIsFromUpNext)
        {
            _host.ConsumeArmedUpNextTrack(_armedQueueTrack, actualTrack);
            ClearLocalTracking();
            RefreshNextTrack();
            return;
        }

        // 普通原歌单曲目（含从插队曲无缝切回原歌单）：先清除插队态
        _host.ClearActiveUpNextTrack();

        var queue = AsReadOnlyQueue();
        int nextIndex = PlaylistQueueEditor.FindTrackIndexByReference(queue, _armedQueueTrack);
        if (nextIndex < 0)
            nextIndex = PlaylistQueueEditor.FindTrackIndexByPathNearCurrent(queue, actualTrack.FilePath, _host.CurrentIndex);

        if (nextIndex < 0)
        {
            ClearLocalTracking();
            RefreshNextTrack();
            return;
        }

        _playbackOrder.RecordTransitionVisited(nextIndex, queue.Count, _host.ShuffleEnabled, _host.RepeatMode);

        var existing = _host.Queue[nextIndex];
        var merged = GaplessTrackMetadataHelper.MergeMissingFields(actualTrack, existing);
        if (merged != existing)
            RunWithSuppressedCollectionRefresh(() => _host.Queue[nextIndex] = merged);

        _host.CurrentIndex = nextIndex;
        ClearLocalTracking();
        RefreshNextTrack();
    }

    internal void HandlePlayerStateChanged(PlayState state)
    {
        if (state == PlayState.Playing)
        {
            bool hasPlayableContext = _host.HasCurrentTrack || _host.IsPlayingUpNext || HasEvictedActivePlayback;
            if (_host.IsActivePlaylist && hasPlayableContext && (_armedQueueTrack is null || _needsRearmOnPlay))
            {
                if (_needsRearmOnPlay)
                {
                    _needsRearmOnPlay = false;
                    _armedFilePath = null;
                }

                RefreshNextTrack();
            }
            return;
        }

        if (state == PlayState.Stopped)
        {
            // 保留 _armedQueueTrack 与 _armedAtSessionToken，使 Stop() 抢占窗口内晚到的
            // GaplessTransitioned 仍能推进 CurrentIndex；仅标记下次进入 Playing 强制重装。
            _gaplessRefreshVersion++;
            _needsRearmOnPlay = true;
        }
    }

    private void ClearLocalTracking()
    {
        _gaplessRefreshVersion++;
        _armedQueueTrack = null;
        _armedFilePath = null;
        _armedIsFromUpNext = false;
        _armedIsActiveUpNextRepeatOne = false;
        _armedPreferAlbumGain = false;
        _armedAtSessionToken = -1;
        _playbackOrder.ClearPlannedShuffleTrack();
        _needsRearmOnPlay = false;
    }

    private void CancelArmedPlan(bool clearPlayer)
    {
        ClearLocalTracking();
        if (clearPlayer)
            _pendingPreloadTask = _player.SetNextTrackAsync(null);
    }

    private async Task ArmCandidateAsync(Track candidate, int sessionToken, long refreshVersion)
    {
        var enriched = await GaplessTrackMetadataHelper.EnrichAsync(_metadataReader, candidate).ConfigureAwait(true);

        if (!_host.IsActivePlaylist
            || sessionToken != _gaplessSessionToken
            || refreshVersion != _gaplessRefreshVersion)
        {
            return;
        }

        // 去重短路更新 _armedPreferAlbumGain 时不递增 _gaplessRefreshVersion，此处须读取最新实时值
        _replayGainService?.StageNextPlaybackContext(enriched.FilePath, _armedPreferAlbumGain);
        await _player.SetNextTrackAsync(enriched).ConfigureAwait(true);
    }

    private GaplessCandidate? PeekNextCandidate()
    {
        bool evictedActive = HasEvictedActivePlayback;
        if (_host.RepeatMode == RepeatMode.One)
        {
            _playbackOrder.ClearPlannedShuffleTrack();
            if (_host.ActiveUpNextTrack is { } activeUpNext)
            {
                return new GaplessCandidate(
                    activeUpNext,
                    IsFromUpNext: false,
                    IsActiveUpNextRepeatOne: true,
                    PlaylistIndex: -1,
                    PreferAlbumGain: false);
            }

            if (_host.HasCurrentTrack)
            {
                return new GaplessCandidate(
                    _host.Queue[_host.CurrentIndex],
                    IsFromUpNext: false,
                    IsActiveUpNextRepeatOne: false,
                    PlaylistIndex: _host.CurrentIndex,
                    PreferAlbumGain: _host.ComputePreferAlbumGainForIndex(_host.CurrentIndex));
            }

            if (!evictedActive)
                return null;
        }

        if (_host.UpNextTracks is { Count: > 0 } upNext)
        {
            return new GaplessCandidate(
                upNext[0],
                IsFromUpNext: true,
                IsActiveUpNextRepeatOne: false,
                PlaylistIndex: -1,
                PreferAlbumGain: false);
        }

        var queue = AsReadOnlyQueue();
        int nextIndex = _playbackOrder.PeekNextIndex(
            queue,
            _host.CurrentIndex,
            _host.HasCurrentTrack,
            _host.IsPlayingUpNext,
            _host.ShuffleEnabled,
            _host.RepeatMode,
            allowEvictedCurrent: evictedActive);

        if (nextIndex < 0 || nextIndex >= queue.Count)
            return null;

        return new GaplessCandidate(
            queue[nextIndex],
            IsFromUpNext: false,
            IsActiveUpNextRepeatOne: false,
            PlaylistIndex: nextIndex,
            PreferAlbumGain: _host.ComputePreferAlbumGainForIndex(nextIndex));
    }

    private IReadOnlyList<Track> AsReadOnlyQueue()
        => _host.Queue as IReadOnlyList<Track> ?? _host.Queue.ToArray();
}
