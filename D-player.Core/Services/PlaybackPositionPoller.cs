namespace DPlayer.Services;

/// <summary>
/// 无锁的播放位置后台轮询器：
/// 通过原子递增的 <c>_playSession</c> 代际淘汰旧循环，使用 <see cref="PeriodicTimer"/>
/// 按固定周期（默认 33ms ≈ 30Hz）上报当前播放位置。
/// </summary>
internal sealed class PlaybackPositionPoller
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(33);

    private readonly Func<PlaybackChain?> _getCurrentChain;
    private readonly Func<bool> _isPlaying;
    private readonly Action<TimeSpan> _publishPosition;
    private readonly TimeSpan _pollInterval;

    /// <summary>播放会话代际：每次 Play 递增，轮询循环发现代际变化即退出，避免旧循环叠加。</summary>
    private long _playSession;

    public PlaybackPositionPoller(
        Func<PlaybackChain?> getCurrentChain,
        Func<bool> isPlaying,
        Action<TimeSpan> publishPosition,
        TimeSpan? pollInterval = null)
    {
        _getCurrentChain = getCurrentChain ?? throw new ArgumentNullException(nameof(getCurrentChain));
        _isPlaying = isPlaying ?? throw new ArgumentNullException(nameof(isPlaying));
        _publishPosition = publishPosition ?? throw new ArgumentNullException(nameof(publishPosition));
        _pollInterval = pollInterval ?? DefaultPollInterval;
    }

    public long NextSession() => Interlocked.Increment(ref _playSession);

    public void Start(long session) => _ = PollAsync(session);

    internal async Task PollAsync(long session)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                var chain = _getCurrentChain();
                if (session != Volatile.Read(ref _playSession) || chain is null || !_isPlaying())
                    break;

                var position = chain.Gapless.TryGetCurrentTime();
                _publishPosition(position);
            }
        }
        catch (ObjectDisposedException)
        {
            // 服务/轮询定时器已释放
        }
    }
}
