using DPlayer.Models;

namespace DPlayer.Services;

public sealed partial class NAudioPlaybackService
{
    /// <summary>调用方期望在当前链（或热切/补挂后的新链）上预装载的下一曲。</summary>
    private Track? _desiredNextTrack;

    /// <summary>期望下一曲的专辑增益上下文，随热切/补挂重装保留，并支持 NextContextChanged 实时更新。</summary>
    private bool _desiredNextPreferAlbumGain;

    /// <summary>预装载代际：SetNextTrackAsync / LoadAsync / Stop / Unload / Dispose / 重装均递增。</summary>
    private long _nextTrackVersion;

    /// <summary>最近一次已被音频线程消费切入的预装载代际，避免切槽后热切输出重复重装已播曲目。</summary>
    private long _consumedNextTrackVersion;

    /// <summary>最近一次已向 UI 线程发布完成的无缝切槽序号，保证跨热切输出精确发布 1 次。</summary>
    private long _publishedTransitionSeq;

    /// <summary>最近一次后台预装载任务，供确定性单测无延时等待完成。</summary>
    private Task _pendingNextTrackTask = Task.CompletedTask;

    internal Task PendingNextTrackTask => Volatile.Read(ref _pendingNextTrackTask);

    public event Action<Track>? GaplessTransitioned;

    public Task SetNextTrackAsync(Track? track)
    {
        bool nextPreferAlbum = track is not null && (_replayGainService?.ConsumeNextPlaybackContext(track.FilePath) ?? false);
        if (track is null)
        {
            IDisposable? detached;
            lock (_chainGate)
            {
                ResetDesiredNextTrackLocked();
                detached = _current?.Gapless.DetachNext();
            }

            detached?.Dispose();
            return Task.CompletedTask;
        }

        PlaybackChain? chain;
        long version;
        lock (_chainGate)
        {
            if (_disposed)
                return Task.CompletedTask;

            _desiredNextTrack = track;
            _desiredNextPreferAlbumGain = nextPreferAlbum;
            version = ++_nextTrackVersion;
            chain = _current;
        }

        if (chain is null || chain.StopRequested)
            return Task.CompletedTask;

        var task = PrepareNextOnChainAsync(chain, track, nextPreferAlbum, version);
        Volatile.Write(ref _pendingNextTrackTask, task);
        return task;
    }

    private Task PrepareNextOnChainAsync(
        PlaybackChain targetChain,
        Track track,
        bool preferAlbumGain,
        long version) =>
        Task.Run(() =>
        {
            IAudioSource? candidate = null;
            ReplayGainTrackData rgData;
            try
            {
                candidate = _sourceFactory.Create(track.FilePath);
                if (!GaplessSampleProvider.IsFormatCompatible(
                        targetChain.Gapless.WaveFormat,
                        candidate.ToSampleProvider().WaveFormat))
                {
                    candidate.Dispose();
                    ClearNextIfVersionCurrent(targetChain, version);
                    return;
                }

                rgData = ResolveReplayGainData(track.FilePath);
            }
            catch
            {
                try { candidate?.Dispose(); } catch { }
                ClearNextIfVersionCurrent(targetChain, version);
                return;
            }

            bool armed = false;
            ReplayGainConfigSnapshot? armedSnapshot = null;
            lock (_chainGate)
            {
                if (!_disposed
                    && version == _nextTrackVersion
                    && ReferenceEquals(_current, targetChain)
                    && !targetChain.StopRequested)
                {
                    armedSnapshot = EnsureLatestReplayGainConfigSnapshot();
                    var effectivePreferAlbum = GaplessSampleProvider.PathsEqual(_desiredNextTrack?.FilePath, track.FilePath)
                        ? _desiredNextPreferAlbumGain
                        : preferAlbumGain;

                    armed = targetChain.Gapless.TryArmNext(
                        track,
                        candidate,
                        version,
                        armedSnapshot.Config,
                        rgData,
                        effectivePreferAlbum,
                        armedSnapshot.Version);
                }
            }

            if (armed)
            {
                var latestSnapshot = EnsureLatestReplayGainConfigSnapshot();
                if (latestSnapshot.Version > armedSnapshot!.Version)
                    targetChain.Gapless.UpdateReplayGainConfig(latestSnapshot.Config, latestSnapshot.Version);
            }
            else
            {
                try { candidate.Dispose(); } catch { }
            }
        });

    private void ClearNextIfVersionCurrent(PlaybackChain targetChain, long version)
    {
        IDisposable? detached = null;
        lock (_chainGate)
        {
            if (!_disposed
                && version == _nextTrackVersion
                && ReferenceEquals(_current, targetChain))
            {
                detached = targetChain.Gapless.DetachNext();
            }
        }

        detached?.Dispose();
    }

    private void ResetDesiredNextTrackLocked()
    {
        _desiredNextTrack = null;
        _desiredNextPreferAlbumGain = false;
        _nextTrackVersion++;
    }

    private (Track Track, bool PreferAlbumGain, long Version)? ScheduleReArmNextTrackLocked(PlaybackChain newChain)
    {
        if (_desiredNextTrack is not { } desired || newChain.StopRequested)
            return null;

        if (Volatile.Read(ref _consumedNextTrackVersion) == _nextTrackVersion)
            return null;

        var version = ++_nextTrackVersion;
        return (desired, _desiredNextPreferAlbumGain, version);
    }

    private void StartScheduledReArm(
        PlaybackChain newChain,
        (Track Track, bool PreferAlbumGain, long Version)? pendingReArm)
    {
        if (pendingReArm is not { } item)
            return;

        var task = PrepareNextOnChainAsync(newChain, item.Track, item.PreferAlbumGain, item.Version);
        Volatile.Write(ref _pendingNextTrackTask, task);
    }

    private void OnChainGaplessTransitioned(
        PlaybackChain chain, Track actualNextTrack, long slotVersion, long transitionSeq)
    {
        Volatile.Write(ref _consumedNextTrackVersion, slotVersion);

        // 在音频线程切槽瞬间直接 Post，确保按 FIFO 严格先于后续同线程 OnPlaybackStopped；
        // UI 派发守卫刻意不过滤 StopRequested：若切槽后用户才调用 Stop()，活跃槽已切到新曲并归零，
        // UI 与队列必须同步推进到新曲，避免再次 Play() 时画面与出声曲目错位。
        _syncContext.Post(_ =>
            PublishTransitionOnUiThread(
                chain,
                transitionSeq,
                actualNextTrack,
                TimeSpan.Zero,
                postPositionEvenIfAlreadyPublished: false),
            null);
    }

    private void PostChainResumedOnUiThread(
        PlaybackChain chain, long activeTransitionSeq, TimeSpan resumePos)
    {
        if (activeTransitionSeq <= 0)
        {
            PostPositionOnCurrentChain(chain, resumePos);
            return;
        }

        _syncContext.Post(_ =>
            PublishTransitionOnUiThread(
                chain,
                activeTransitionSeq,
                chain.Gapless.ActiveTrack,
                resumePos,
                postPositionEvenIfAlreadyPublished: true),
            null);
    }

    private void PublishTransitionOnUiThread(
        PlaybackChain expectedChain,
        long transitionSeq,
        Track actualTrack,
        TimeSpan position,
        bool postPositionEvenIfAlreadyPublished)
    {
        if (_disposed || !ReferenceEquals(Volatile.Read(ref _current), expectedChain))
            return;

        if (transitionSeq > 0 && transitionSeq > Volatile.Read(ref _publishedTransitionSeq))
        {
            Volatile.Write(ref _publishedTransitionSeq, transitionSeq);
            ReportChainActiveReplayGainState(expectedChain);
            PositionChanged?.Invoke(position);
            DurationChanged?.Invoke(actualTrack.Duration);
            TrackChanged?.Invoke(actualTrack);
            GaplessTransitioned?.Invoke(actualTrack);
            return;
        }

        if (postPositionEvenIfAlreadyPublished)
        {
            ReportChainActiveReplayGainState(expectedChain);
            PositionChanged?.Invoke(position);
        }
    }
}
