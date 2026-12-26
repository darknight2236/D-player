using DPlayer.Models;

namespace DPlayer.Services.PlayHistory;

/// <summary>
/// 订阅 <see cref="IPlaybackService"/> 事件流，按实际连续收听时长（含曲尾 500ms 轮询尾差补偿）
/// 达到曲目总时长 90% 的阈值判定单次完整播放，兼容无缝切歌事件顺序与单曲循环。
/// </summary>
internal sealed class PlayCompletionTracker : IDisposable
{
    private static readonly TimeSpan MaxContinuousPollDelta = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan TailCompensationLimit = TimeSpan.FromMilliseconds(500);
    private const double CompletionThresholdRatio = 0.90;
    private const double CompletionEpsilonSeconds = 1e-6;

    private readonly IPlaybackService _player;
    private readonly Action<string, DateTime> _onTrackCompleted;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();

    private PlaybackSession _activeSession;
    private PlaybackSession _previousSession;
    private TimeSpan _pendingDuration;
    private bool _disposed;

    public PlayCompletionTracker(
        IPlaybackService player,
        Action<string, DateTime> onTrackCompleted,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(onTrackCompleted);

        _player = player;
        _onTrackCompleted = onTrackCompleted;
        _clock = clock ?? TimeProvider.System;

        _player.PositionChanged += OnPositionChanged;
        _player.DurationChanged += OnDurationChanged;
        _player.TrackChanged += OnTrackChanged;
        _player.TrackEnded += OnTrackEnded;
        _player.GaplessTransitioned += OnGaplessTransitioned;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _activeSession = default;
            _previousSession = default;
            _pendingDuration = TimeSpan.Zero;
        }

        _player.PositionChanged -= OnPositionChanged;
        _player.DurationChanged -= OnDurationChanged;
        _player.TrackChanged -= OnTrackChanged;
        _player.TrackEnded -= OnTrackEnded;
        _player.GaplessTransitioned -= OnGaplessTransitioned;
    }

    private void OnPositionChanged(TimeSpan pos)
    {
        lock (_gate)
        {
            if (_disposed || _activeSession.Track is null)
                return;

            if (_activeSession.HasLastPosition)
            {
                var delta = pos - _activeSession.LastPosition;
                if (delta > TimeSpan.Zero && delta <= MaxContinuousPollDelta)
                    _activeSession.Listened += delta;
            }

            _activeSession.LastPosition = pos;
            _activeSession.HasLastPosition = true;
            if (pos > _activeSession.MaxPosition)
                _activeSession.MaxPosition = pos;
        }
    }

    private void OnDurationChanged(TimeSpan duration)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _pendingDuration = duration;
            if (_activeSession.Track is not null && _activeSession.Duration <= TimeSpan.Zero && duration > TimeSpan.Zero)
            {
                _activeSession.Duration = duration;
                _pendingDuration = TimeSpan.Zero;
            }
        }
    }

    private void OnTrackChanged(Track? track)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _previousSession = _activeSession;

            if (track is null)
            {
                _activeSession = default;
                _pendingDuration = TimeSpan.Zero;
                return;
            }

            var dur = track.Duration > TimeSpan.Zero
                ? track.Duration
                : (_pendingDuration > TimeSpan.Zero ? _pendingDuration : _player.Duration);

            _activeSession = new PlaybackSession(
                Track: track,
                Duration: dur,
                Listened: TimeSpan.Zero,
                LastPosition: TimeSpan.Zero,
                MaxPosition: TimeSpan.Zero,
                HasLastPosition: true,
                Counted: false);

            _pendingDuration = TimeSpan.Zero;
        }
    }

    private void OnTrackEnded()
    {
        string? completedPath = null;
        lock (_gate)
        {
            if (_disposed || _activeSession.Track is null || _activeSession.Counted)
                return;

            if (_activeSession.Duration <= TimeSpan.Zero)
            {
                var fallbackDuration = _player.Duration;
                if (fallbackDuration > TimeSpan.Zero)
                    _activeSession.Duration = fallbackDuration;
            }

            if (IsEligible(in _activeSession))
            {
                _activeSession.Counted = true;
                completedPath = _activeSession.Track.FilePath;
            }
        }

        if (completedPath is not null)
            _onTrackCompleted(completedPath, _clock.GetUtcNow().UtcDateTime);
    }

    private void OnGaplessTransitioned(Track _)
    {
        string? completedPath = null;
        lock (_gate)
        {
            if (_disposed)
                return;

            var prev = _previousSession;
            _previousSession = default;

            if (!prev.Counted && IsEligible(in prev))
                completedPath = prev.Track!.FilePath;
        }

        if (completedPath is not null)
            _onTrackCompleted(completedPath, _clock.GetUtcNow().UtcDateTime);
    }

    private static bool IsEligible(in PlaybackSession session)
    {
        if (session.Track is null
            || string.IsNullOrWhiteSpace(session.Track.FilePath)
            || session.Duration <= TimeSpan.Zero)
        {
            return false;
        }

        var tail = session.Duration - session.MaxPosition;
        var effectiveListened = session.Listened
            + (tail > TimeSpan.Zero && tail <= TailCompensationLimit ? tail : TimeSpan.Zero);

        return effectiveListened.TotalSeconds
            >= session.Duration.TotalSeconds * CompletionThresholdRatio - CompletionEpsilonSeconds;
    }

    private record struct PlaybackSession(
        Track? Track,
        TimeSpan Duration,
        TimeSpan Listened,
        TimeSpan LastPosition,
        TimeSpan MaxPosition,
        bool HasLastPosition,
        bool Counted);
}
