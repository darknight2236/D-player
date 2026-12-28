using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// 沉浸播放页（Now Playing）纯同步会话状态机（无后台计时器，由宿主 UI 线程显式调用 EvaluateIdleTick 驱动）。
/// </summary>
public sealed class NowPlayingSessionController
{
    private readonly TimeProvider _clock;
    private long? _idleOriginTimestamp;
    private (double X, double Y)? _lastKnownPointerPosition;
    private (double X, double Y)? _autoIdleAnchor;
    private bool _isWindowActiveAndVisible;
    private bool _hasModalOrPopupBlocking;
    private bool _isPlayQueueOpen;
    private bool _isPlayingWithTrack;
    private bool _enteredDirectlyInFullscreen;

    public NowPlayingSessionController(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public NowPlayingOpenMode OpenMode { get; private set; }

    public bool IsOpen => OpenMode != NowPlayingOpenMode.Closed;

    public bool IsFullscreen { get; private set; }

    public bool AutoOpenEnabled { get; private set; }

    public int AutoOpenIdleSeconds { get; private set; } = NowPlayingIdleCatalog.DefaultIdleSeconds;

    public event Action? StateChanged;

    private bool IsEligibleForIdleCountdown =>
        AutoOpenEnabled
        && OpenMode == NowPlayingOpenMode.Closed
        && _isWindowActiveAndVisible
        && !_hasModalOrPopupBlocking
        && !_isPlayQueueOpen
        && _isPlayingWithTrack;

    public void ConfigureAutoOpen(bool enabled, int idleSeconds)
    {
        var normalized = NowPlayingIdleCatalog.NormalizeSeconds(idleSeconds);
        var changed = AutoOpenEnabled != enabled || AutoOpenIdleSeconds != normalized;
        AutoOpenEnabled = enabled;
        AutoOpenIdleSeconds = normalized;
        _idleOriginTimestamp = null;

        if (!enabled && OpenMode == NowPlayingOpenMode.AutoIdle)
        {
            OpenMode = NowPlayingOpenMode.Closed;
            IsFullscreen = false;
            _enteredDirectlyInFullscreen = false;
            _autoIdleAnchor = null;
            changed = true;
        }

        SyncIdleClock();

        if (changed)
            StateChanged?.Invoke();
    }

    public void UpdateHostEligibility(
        bool isWindowActiveAndVisible,
        bool hasModalOrPopupBlocking,
        bool isPlayQueueOpen,
        bool isPlayingWithTrack)
    {
        _isWindowActiveAndVisible = isWindowActiveAndVisible;
        _hasModalOrPopupBlocking = hasModalOrPopupBlocking;
        _isPlayQueueOpen = isPlayQueueOpen;
        _isPlayingWithTrack = isPlayingWithTrack;

        var stateChanged = false;
        if (OpenMode == NowPlayingOpenMode.AutoIdle && hasModalOrPopupBlocking)
        {
            OpenMode = NowPlayingOpenMode.Closed;
            IsFullscreen = false;
            _enteredDirectlyInFullscreen = false;
            _autoIdleAnchor = null;
            stateChanged = true;
        }

        SyncIdleClock();

        if (stateChanged)
            StateChanged?.Invoke();
    }

    public void OpenManual(bool fullscreen = false)
    {
        var wasClosed = OpenMode == NowPlayingOpenMode.Closed;
        var changed = OpenMode != NowPlayingOpenMode.Manual || IsFullscreen != fullscreen;
        OpenMode = NowPlayingOpenMode.Manual;
        IsFullscreen = fullscreen;
        _enteredDirectlyInFullscreen = fullscreen && (wasClosed || _enteredDirectlyInFullscreen);
        _autoIdleAnchor = null;
        _idleOriginTimestamp = null;

        if (changed)
            StateChanged?.Invoke();
    }

    public void ToggleManual()
    {
        if (OpenMode == NowPlayingOpenMode.Closed)
            OpenManual(fullscreen: false);
        else
            Close();
    }

    public void ToggleFullscreen()
    {
        switch (OpenMode)
        {
            case NowPlayingOpenMode.Closed:
                OpenManual(fullscreen: true);
                break;
            case NowPlayingOpenMode.Manual:
                if (IsFullscreen && _enteredDirectlyInFullscreen)
                {
                    Close();
                }
                else
                {
                    IsFullscreen = !IsFullscreen;
                    StateChanged?.Invoke();
                }
                break;
            case NowPlayingOpenMode.AutoIdle:
                Close();
                break;
        }
    }

    public void Close()
    {
        var changed = OpenMode != NowPlayingOpenMode.Closed || IsFullscreen;
        OpenMode = NowPlayingOpenMode.Closed;
        IsFullscreen = false;
        _enteredDirectlyInFullscreen = false;
        _autoIdleAnchor = null;
        ResetIdleClockIfEligible();

        if (changed)
            StateChanged?.Invoke();
    }

    public void SetAutoIdlePointerAnchor(double xDip, double yDip)
    {
        var point = (xDip, yDip);
        _lastKnownPointerPosition = point;
        if (OpenMode == NowPlayingOpenMode.AutoIdle)
            _autoIdleAnchor = point;
    }

    public bool NotifyPointerMoved(double xDip, double yDip)
    {
        var current = (xDip, yDip);
        switch (OpenMode)
        {
            case NowPlayingOpenMode.Closed:
                if (_lastKnownPointerPosition is not { } last
                    || Distance(current, last) >= NowPlayingIdleCatalog.ActivityJitterThresholdDip)
                {
                    _lastKnownPointerPosition = current;
                    ResetIdleClockIfEligible();
                }
                return false;

            case NowPlayingOpenMode.AutoIdle:
                if (_autoIdleAnchor is not { } anchor)
                {
                    _autoIdleAnchor = current;
                    _lastKnownPointerPosition = current;
                    return false;
                }
                if (Distance(current, anchor) >= NowPlayingIdleCatalog.AutoIdleWakeMoveThresholdDip)
                {
                    _lastKnownPointerPosition = current;
                    Close();
                }
                return false;

            case NowPlayingOpenMode.Manual:
                _lastKnownPointerPosition = current;
                return false;

            default:
                return false;
        }
    }

    public bool NotifyUserInput(bool isMediaTransportKey = false)
    {
        if (isMediaTransportKey)
            return false;

        switch (OpenMode)
        {
            case NowPlayingOpenMode.AutoIdle:
                Close();
                return true;

            case NowPlayingOpenMode.Closed:
                ResetIdleClockIfEligible();
                return false;

            default:
                return false;
        }
    }

    public bool EvaluateIdleTick()
    {
        if (!IsEligibleForIdleCountdown || _idleOriginTimestamp is not long origin)
            return false;

        if (_clock.GetElapsedTime(origin) < TimeSpan.FromSeconds(AutoOpenIdleSeconds))
            return false;

        OpenMode = NowPlayingOpenMode.AutoIdle;
        IsFullscreen = false;
        _enteredDirectlyInFullscreen = false;
        _idleOriginTimestamp = null;
        _autoIdleAnchor = _lastKnownPointerPosition;
        StateChanged?.Invoke();
        return true;
    }

    private void SyncIdleClock()
    {
        if (IsEligibleForIdleCountdown)
            _idleOriginTimestamp ??= _clock.GetTimestamp();
        else
            _idleOriginTimestamp = null;
    }

    private void ResetIdleClockIfEligible()
    {
        _idleOriginTimestamp = IsEligibleForIdleCountdown ? _clock.GetTimestamp() : null;
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
