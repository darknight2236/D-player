using System.Linq;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

public partial class PlaylistViewModel
{
    /// <summary>
    /// 无缝预装独立会话代际：仅在 PlayTrackAtAsync 切歌或 UnloadCurrentTrack 时递增，
    /// 与 _playToken 解耦，防止曲中删改非当前曲目误杀合法的 GaplessTransitioned 事件。
    /// </summary>
    private int _gaplessSessionToken;

    /// <summary>单次预装刷新版本：覆盖在途异步封面预读，防止过期结果晚到回写。</summary>
    private long _gaplessRefreshVersion;

    /// <summary>批量队列变更嵌套深度；归零时统一触发一次 RefreshGaplessNextTrack。</summary>
    private int _queueBatchDepth;

    /// <summary>抑制元数据就地回写引发的 Queue.CollectionChanged 自激刷新。</summary>
    private bool _suppressCollectionRefresh;

    private readonly record struct GaplessCandidate(
        Track Track,
        bool IsFromUpNext,
        bool IsActiveUpNextRepeatOne,
        int PlaylistIndex,
        bool PreferAlbumGain);

    private Track? _armedQueueTrack;
    private string? _armedFilePath;
    private bool _armedIsFromUpNext;
    private bool _armedIsActiveUpNextRepeatOne;
    private bool _armedPreferAlbumGain;
    private int _armedAtSessionToken = -1;
    private Track? _plannedShuffleTrack;
    private bool _needsRearmOnPlay;
    private Task _pendingGaplessPreloadTask = Task.CompletedTask;

    internal Task PendingGaplessPreloadTask => _pendingGaplessPreloadTask;

    /// <summary>外部播放接管（如播放 UpNext 插队曲）前撤回旧歌单预装并推进会话代际，阻断迟到过渡事件。</summary>
    internal void CancelGaplessForExternalPlay(bool clearPlayer)
    {
        _gaplessSessionToken++;
        CancelArmedGaplessPlan(clearPlayer);
    }

    internal void BeginQueueBatch() => _queueBatchDepth++;

    internal void EndQueueBatch()
    {
        if (_queueBatchDepth <= 0)
            return;

        if (--_queueBatchDepth == 0)
            RefreshGaplessNextTrack();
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

    partial void OnIsActivePlaylistChanged(bool value)
    {
        if (!value)
        {
            // 失活仅清理本 VM 的本地预装跟踪，绝不触碰全局 _player（可能已属于新活跃歌单）。
            ClearLocalGaplessTracking();
        }
    }

    internal void RefreshGaplessNextTrack()
    {
        if (!IsActivePlaylist || _queueBatchDepth > 0 || _player.State == PlayState.Stopped)
            return;

        bool isPlayingUpNext = Container?.IsPlayingUpNext == true;
        if (!HasCurrentTrack && !isPlayingUpNext)
        {
            if (_armedFilePath is not null)
                CancelArmedGaplessPlan(clearPlayer: true);
            return;
        }

        var candidateOpt = PeekNextGaplessCandidate();
        if (candidateOpt is not { } candidate)
        {
            if (_armedFilePath is not null)
                CancelArmedGaplessPlan(clearPlayer: true);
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

        _pendingGaplessPreloadTask = ArmCandidateAsync(candidate.Track, sessionToken, refreshVersion);
    }

    private void ClearLocalGaplessTracking()
    {
        _gaplessRefreshVersion++;
        _armedQueueTrack = null;
        _armedFilePath = null;
        _armedIsFromUpNext = false;
        _armedIsActiveUpNextRepeatOne = false;
        _armedPreferAlbumGain = false;
        _armedAtSessionToken = -1;
        _plannedShuffleTrack = null;
        _needsRearmOnPlay = false;
    }

    private void CancelArmedGaplessPlan(bool clearPlayer)
    {
        ClearLocalGaplessTracking();
        if (clearPlayer)
            _pendingGaplessPreloadTask = _player.SetNextTrackAsync(null);
    }

    private async Task ArmCandidateAsync(Track candidate, int sessionToken, long refreshVersion)
    {
        Track enriched = candidate;
        try
        {
            var meta = await _metadataReader.ReadAsync(candidate.FilePath).ConfigureAwait(true);
            if (meta is not null)
            {
                enriched = meta.AlbumArt is { Length: > 0 } || candidate.AlbumArt is not { Length: > 0 }
                    ? meta
                    : meta with { AlbumArt = candidate.AlbumArt };
            }
        }
        catch
        {
            // 元数据预读失败不阻断预装，回退候选 Track 由播放服务按真实文件判定
        }

        if (!IsActivePlaylist
            || sessionToken != _gaplessSessionToken
            || refreshVersion != _gaplessRefreshVersion)
        {
            return;
        }

        // 去重短路更新 _armedPreferAlbumGain 时不递增 _gaplessRefreshVersion，此处须读取最新实时值
        _replayGainService?.StageNextPlaybackContext(enriched.FilePath, _armedPreferAlbumGain);
        await _player.SetNextTrackAsync(enriched).ConfigureAwait(true);
    }

    private GaplessCandidate? PeekNextGaplessCandidate()
    {
        if (RepeatMode == RepeatMode.One)
        {
            _plannedShuffleTrack = null;
            if (Container?.ActiveUpNextTrack is { } activeUpNext)
            {
                return new GaplessCandidate(
                    activeUpNext,
                    IsFromUpNext: false,
                    IsActiveUpNextRepeatOne: true,
                    PlaylistIndex: -1,
                    PreferAlbumGain: false);
            }

            if (HasCurrentTrack)
            {
                return new GaplessCandidate(
                    Queue[CurrentIndex],
                    IsFromUpNext: false,
                    IsActiveUpNextRepeatOne: false,
                    PlaylistIndex: CurrentIndex,
                    PreferAlbumGain: ComputePreferAlbumGainForIndex(CurrentIndex));
            }

            return null;
        }

        if (Container?.UpNextTracks is { Count: > 0 } upNext)
        {
            return new GaplessCandidate(
                upNext[0],
                IsFromUpNext: true,
                IsActiveUpNextRepeatOne: false,
                PlaylistIndex: -1,
                PreferAlbumGain: false);
        }

        int nextIndex = PeekNextIndex();
        if (nextIndex < 0 || nextIndex >= Queue.Count)
            return null;

        return new GaplessCandidate(
            Queue[nextIndex],
            IsFromUpNext: false,
            IsActiveUpNextRepeatOne: false,
            PlaylistIndex: nextIndex,
            PreferAlbumGain: ComputePreferAlbumGainForIndex(nextIndex));
    }

    private int PeekNextIndex()
    {
        bool isPlayingUpNext = Container?.IsPlayingUpNext == true;
        if (Queue.Count == 0 || (!HasCurrentTrack && !isPlayingUpNext))
        {
            _plannedShuffleTrack = null;
            return -1;
        }

        if (RepeatMode == RepeatMode.One)
        {
            _plannedShuffleTrack = null;
            return CurrentIndex;
        }

        if (!ShuffleEnabled)
        {
            _plannedShuffleTrack = null;
            var next = CurrentIndex + 1;
            if (next < Queue.Count) return next;
            return RepeatMode == RepeatMode.List ? 0 : -1;
        }

        if (_plannedShuffleTrack is { } planned)
        {
            int plannedIdx = FindTrackIndexByReference(planned);
            if (plannedIdx >= 0 && IsValidShuffleCandidate(plannedIdx, failedIndex: null))
                return plannedIdx;
            _plannedShuffleTrack = null;
        }

        var candidates = Enumerable.Range(0, Queue.Count)
            .Where(i => !_shuffleHistory.Contains(i))
            .ToList();

        if (candidates.Count == 0)
        {
            if (RepeatMode != RepeatMode.List)
                return -1;

            // 下一轮循环抽签：不提前清空 _shuffleHistory，待实际切歌时再重置
            candidates = Queue.Count > 1
                ? Enumerable.Range(0, Queue.Count).Where(i => i != CurrentIndex).ToList()
                : new List<int> { 0 };
        }

        int picked = candidates[_random.Next(candidates.Count)];
        _plannedShuffleTrack = Queue[picked];
        return picked;
    }

    private int TryConsumePlannedShuffleTrack(int? failedIndex)
    {
        var planned = _plannedShuffleTrack;
        _plannedShuffleTrack = null;
        if (planned is null)
            return -1;

        int plannedIdx = FindTrackIndexByReference(planned);
        if (plannedIdx < 0 || plannedIdx == failedIndex)
            return -1;

        if (!_shuffleHistory.Contains(plannedIdx))
            return plannedIdx;

        if (_shuffleHistory.Count >= Queue.Count && RepeatMode == RepeatMode.List)
        {
            _shuffleHistory.Clear();
            return plannedIdx;
        }

        return -1;
    }

    private void HandleGaplessTransitioned(Track actualTrack)
    {
        if (!IsActivePlaylist || _armedQueueTrack is null || _armedAtSessionToken != _gaplessSessionToken)
            return;

        if (_armedIsActiveUpNextRepeatOne)
        {
            Container?.UpdateActiveUpNextMetadata(actualTrack);
            ClearLocalGaplessTracking();
            RefreshGaplessNextTrack();
            return;
        }

        if (_armedIsFromUpNext)
        {
            Container?.ConsumeArmedUpNextTrack(_armedQueueTrack, actualTrack);
            ClearLocalGaplessTracking();
            RefreshGaplessNextTrack();
            return;
        }

        // 普通原歌单曲目（含从插队曲无缝切回原歌单）：先清除插队态
        Container?.ClearActiveUpNextTrack();

        int nextIndex = FindTrackIndexByReference(_armedQueueTrack);
        if (nextIndex < 0)
            nextIndex = FindTrackIndexByPathNearCurrent(actualTrack.FilePath);

        if (nextIndex < 0)
        {
            ClearLocalGaplessTracking();
            RefreshGaplessNextTrack();
            return;
        }

        if (ShuffleEnabled && _shuffleHistory.Count >= Queue.Count && RepeatMode == RepeatMode.List)
            _shuffleHistory.Clear();
        _shuffleHistory.Add(nextIndex);

        var existing = Queue[nextIndex];
        var merged = actualTrack with
        {
            AlbumArt = actualTrack.AlbumArt is { Length: > 0 } ? actualTrack.AlbumArt : existing.AlbumArt
        };
        if (merged != existing)
        {
            _suppressCollectionRefresh = true;
            try
            {
                Queue[nextIndex] = merged;
            }
            finally
            {
                _suppressCollectionRefresh = false;
            }
        }

        CurrentIndex = nextIndex;
        ClearLocalGaplessTracking();
        RefreshGaplessNextTrack();
    }

    private void HandlePlayerStateChangedForGapless(PlayState state)
    {
        if (state == PlayState.Playing)
        {
            bool hasPlayableContext = HasCurrentTrack || Container?.IsPlayingUpNext == true;
            if (IsActivePlaylist && hasPlayableContext && (_armedQueueTrack is null || _needsRearmOnPlay))
            {
                if (_needsRearmOnPlay)
                {
                    _needsRearmOnPlay = false;
                    _armedFilePath = null;
                }

                RefreshGaplessNextTrack();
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

    private bool IsValidShuffleCandidate(int index, int? failedIndex)
    {
        if (index == failedIndex) return false;
        if (!_shuffleHistory.Contains(index)) return true;
        return _shuffleHistory.Count >= Queue.Count
            && RepeatMode == RepeatMode.List
            && (Queue.Count == 1 || index != CurrentIndex);
    }

    private int FindTrackIndexByReference(Track target)
    {
        for (int i = 0; i < Queue.Count; i++)
        {
            if (ReferenceEquals(Queue[i], target))
                return i;
        }
        return -1;
    }

    private int FindTrackIndexByPathNearCurrent(string filePath)
    {
        int start = HasCurrentTrack ? CurrentIndex : 0;
        for (int offset = 0; offset < Queue.Count; offset++)
        {
            int idx = (start + offset) % Queue.Count;
            if (string.Equals(Queue[idx].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                return idx;
        }
        return -1;
    }
}
