using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 无锁的播放链切换与 UI 事件发布器：
/// 独占无缝切槽发布去重序号 <c>_publishedTransitionSeq</c>（Volatile 读写），
/// 严格在调用线程同步执行 <see cref="SynchronizationContext.Post"/> 以保留音频线程 FIFO 顺序，
/// 绝不引入异步跳转或任何锁。
/// </summary>
internal sealed class GaplessTransitionPublisher
{
    private readonly SynchronizationContext _syncContext;
    private readonly Func<PlaybackChain?> _getCurrentChain;
    private readonly Func<bool> _isHostDisposed;
    private readonly Func<long> _getLoadCancelVersion;
    private readonly Action<PlaybackChain> _reportActiveReplayGain;
    private readonly Action _clearActiveReplayGainIfNoCurrentChain;
    private readonly Action<TimeSpan> _raisePositionChanged;
    private readonly Action<TimeSpan> _raiseDurationChanged;
    private readonly Action<Track?> _raiseTrackChanged;
    private readonly Action<Track> _raiseGaplessTransitioned;
    private readonly Action<string> _raisePlaybackError;

    /// <summary>最近一次已向 UI 线程发布完成的无缝切槽序号，保证跨热切输出精确发布 1 次。</summary>
    private long _publishedTransitionSeq;

    public GaplessTransitionPublisher(
        SynchronizationContext syncContext,
        Func<PlaybackChain?> getCurrentChain,
        Func<bool> isHostDisposed,
        Func<long> getLoadCancelVersion,
        Action<PlaybackChain> reportActiveReplayGain,
        Action clearActiveReplayGainIfNoCurrentChain,
        Action<TimeSpan> raisePositionChanged,
        Action<TimeSpan> raiseDurationChanged,
        Action<Track?> raiseTrackChanged,
        Action<Track> raiseGaplessTransitioned,
        Action<string> raisePlaybackError)
    {
        _syncContext = syncContext ?? throw new ArgumentNullException(nameof(syncContext));
        _getCurrentChain = getCurrentChain ?? throw new ArgumentNullException(nameof(getCurrentChain));
        _isHostDisposed = isHostDisposed ?? throw new ArgumentNullException(nameof(isHostDisposed));
        _getLoadCancelVersion = getLoadCancelVersion ?? throw new ArgumentNullException(nameof(getLoadCancelVersion));
        _reportActiveReplayGain = reportActiveReplayGain ?? throw new ArgumentNullException(nameof(reportActiveReplayGain));
        _clearActiveReplayGainIfNoCurrentChain = clearActiveReplayGainIfNoCurrentChain ?? throw new ArgumentNullException(nameof(clearActiveReplayGainIfNoCurrentChain));
        _raisePositionChanged = raisePositionChanged ?? throw new ArgumentNullException(nameof(raisePositionChanged));
        _raiseDurationChanged = raiseDurationChanged ?? throw new ArgumentNullException(nameof(raiseDurationChanged));
        _raiseTrackChanged = raiseTrackChanged ?? throw new ArgumentNullException(nameof(raiseTrackChanged));
        _raiseGaplessTransitioned = raiseGaplessTransitioned ?? throw new ArgumentNullException(nameof(raiseGaplessTransitioned));
        _raisePlaybackError = raisePlaybackError ?? throw new ArgumentNullException(nameof(raisePlaybackError));
    }

    public void PostChainLoaded(PlaybackChain chain)
    {
        // 先归零 Position，再广播新 Duration / Track，合成一次封送并核对链身份，
        // 避免切到更短曲目时出现越界显示，也避免在 Unload/Dispose 之后回写旧曲目。
        _syncContext.Post(_ =>
        {
            if (_isHostDisposed() || !ReferenceEquals(_getCurrentChain(), chain))
                return;

            var activeTrack = chain.Gapless.ActiveTrack;
            _reportActiveReplayGain(chain);
            _raisePositionChanged(TimeSpan.Zero);
            _raiseDurationChanged(activeTrack.Duration);
            _raiseTrackChanged(activeTrack);
        }, null);
    }

    public void PostGaplessTransition(PlaybackChain chain, Track actualNextTrack, long transitionSeq)
    {
        // 在音频线程切槽瞬间直接 Post，确保按 FIFO 严格先于后续同线程 OnPlaybackStopped；
        // 守卫刻意不过滤 StopRequested，保证切槽后用户才调用 Stop() 时 UI 与队列仍同步推进到新曲。
        _syncContext.Post(_ =>
            PublishTransitionOnUiThread(
                chain,
                transitionSeq,
                actualNextTrack,
                TimeSpan.Zero,
                postPositionEvenIfAlreadyPublished: false),
            null);
    }

    public void PostChainResumed(PlaybackChain chain, long activeTransitionSeq, TimeSpan resumePos)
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

    public void PostPositionOnCurrentChain(PlaybackChain chain, TimeSpan position)
    {
        _syncContext.Post(_ =>
        {
            if (_isHostDisposed() || !ReferenceEquals(_getCurrentChain(), chain))
                return;

            _reportActiveReplayGain(chain);
            _raisePositionChanged(position);
        }, null);
    }

    public void PostTrackClearedWithError(long cancelVersion, string errorMessage)
    {
        _syncContext.Post(_ =>
        {
            if (_isHostDisposed() || cancelVersion != _getLoadCancelVersion())
                return;

            _clearActiveReplayGainIfNoCurrentChain();
            _raiseTrackChanged(null);
            _raiseDurationChanged(TimeSpan.Zero);
            _raisePositionChanged(TimeSpan.Zero);
            _raisePlaybackError(errorMessage);
        }, null);
    }

    private void PublishTransitionOnUiThread(
        PlaybackChain expectedChain,
        long transitionSeq,
        Track actualTrack,
        TimeSpan position,
        bool postPositionEvenIfAlreadyPublished)
    {
        if (_isHostDisposed() || !ReferenceEquals(_getCurrentChain(), expectedChain))
            return;

        if (transitionSeq > 0 && transitionSeq > Volatile.Read(ref _publishedTransitionSeq))
        {
            Volatile.Write(ref _publishedTransitionSeq, transitionSeq);
            _reportActiveReplayGain(expectedChain);
            _raisePositionChanged(position);
            _raiseDurationChanged(actualTrack.Duration);
            _raiseTrackChanged(actualTrack);
            _raiseGaplessTransitioned(actualTrack);
            return;
        }

        if (postPositionEvenIfAlreadyPublished)
        {
            _reportActiveReplayGain(expectedChain);
            _raisePositionChanged(position);
        }
    }
}
