using DPlayer.Models;
using DPlayer.Services.Audio;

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

    internal Task PendingNextTrackTask => _nextTrackPreparer.PendingTask;

    public event Action<Track>? GaplessTransitioned;

    public Task SetNextTrackAsync(Track? track)
    {
        bool nextPreferAlbum = track is not null && _replayGainBridge.ConsumeNextPlaybackContext(track.FilePath);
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

        return _nextTrackPreparer.PrepareAsync(chain, track, nextPreferAlbum, version);
    }

    private bool TryArmCandidateLocked(
        PlaybackChain targetChain,
        Track track,
        IAudioSource candidate,
        bool preferAlbumGain,
        long version,
        ReplayGainTrackData rgData,
        out ReplayGainConfigSnapshot? armedSnapshot)
    {
        lock (_chainGate)
        {
            if (_disposed
                || version != _nextTrackVersion
                || !ReferenceEquals(_current, targetChain)
                || targetChain.StopRequested)
            {
                armedSnapshot = null;
                return false;
            }

            armedSnapshot = EnsureLatestReplayGainConfigSnapshot();
            var effectivePreferAlbum = GaplessSampleProvider.PathsEqual(_desiredNextTrack?.FilePath, track.FilePath)
                ? _desiredNextPreferAlbumGain
                : preferAlbumGain;

            var armed = targetChain.Gapless.TryArmNext(
                track,
                candidate,
                version,
                armedSnapshot.Config,
                rgData,
                effectivePreferAlbum,
                armedSnapshot.Version);
            if (!armed)
                armedSnapshot = null;
            return armed;
        }
    }

    private ContiguousArmResult TryArmContiguousCandidateLocked(
        PlaybackChain targetChain,
        Track track,
        SharedAudioSourceHandle expectedHandle,
        long nextStartFrame,
        long? nextEndFrame,
        bool preferAlbumGain,
        long version,
        ReplayGainTrackData rgData,
        out ReplayGainConfigSnapshot? armedSnapshot)
    {
        lock (_chainGate)
        {
            if (_disposed
                || version != _nextTrackVersion
                || !ReferenceEquals(_current, targetChain)
                || targetChain.StopRequested)
            {
                armedSnapshot = null;
                return ContiguousArmResult.Stale;
            }

            if (!targetChain.Gapless.TrySnapshotActiveSlice(out var currentHandle, out var currentSlice, out _)
                || !ReferenceEquals(currentHandle, expectedHandle)
                || !currentSlice.EndFrame.HasValue
                || currentSlice.EndFrame.Value <= currentSlice.StartFrame
                || currentSlice.EndFrame.Value != nextStartFrame
                || !expectedHandle.TryAcquireRef())
            {
                armedSnapshot = null;
                return ContiguousArmResult.FallbackToOpen;
            }

            try
            {
                armedSnapshot = EnsureLatestReplayGainConfigSnapshot();
                var effectivePreferAlbum = GaplessSampleProvider.PathsEqual(_desiredNextTrack?.FilePath, track.FilePath)
                    ? _desiredNextPreferAlbumGain
                    : preferAlbumGain;

                var armed = targetChain.Gapless.TryArmContiguousNext(
                    track,
                    expectedHandle,
                    nextStartFrame,
                    nextEndFrame,
                    version,
                    armedSnapshot.Config,
                    rgData,
                    effectivePreferAlbum,
                    armedSnapshot.Version);
                if (!armed)
                {
                    armedSnapshot = null;
                    return ContiguousArmResult.FallbackToOpen;
                }

                return ContiguousArmResult.Armed;
            }
            finally
            {
                expectedHandle.ReleaseRef();
            }
        }
    }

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

        _ = _nextTrackPreparer.PrepareAsync(newChain, item.Track, item.PreferAlbumGain, item.Version);
    }

    private void OnChainGaplessTransitioned(
        PlaybackChain chain, Track actualNextTrack, long slotVersion, long transitionSeq)
    {
        Volatile.Write(ref _consumedNextTrackVersion, slotVersion);

        // 在音频线程切槽瞬间同步调用 Post，确保按 FIFO 严格先于后续同线程 OnPlaybackStopped；
        // UI 派发守卫刻意不过滤 StopRequested，保证切槽后用户才调用 Stop() 时 UI 与队列仍同步推进到新曲。
        _transitionPublisher.PostGaplessTransition(chain, actualNextTrack, transitionSeq);
    }
}
