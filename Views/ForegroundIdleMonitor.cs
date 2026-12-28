using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;

namespace DPlayer.Views;

/// <summary>
/// 前台播放闲置监控器：仅在自动进入启用且沉浸页关闭时运行 1s UI 计时器，并转发指针与键鼠输入到会话状态机。
/// </summary>
internal sealed class ForegroundIdleMonitor : IDisposable
{
    private readonly Window _window;
    private readonly NowPlayingSessionController _session;
    private readonly Func<(bool HasModalOrPopupBlocking, bool IsPlayQueueOpen, bool IsPlayingWithTrack)> _hostStateProvider;
    private readonly DispatcherTimer _timer;
    private NowPlayingOpenMode _lastOpenMode;
    private bool _disposed;

    public ForegroundIdleMonitor(
        Window window,
        NowPlayingSessionController session,
        Func<(bool HasModalOrPopupBlocking, bool IsPlayQueueOpen, bool IsPlayingWithTrack)> hostStateProvider)
    {
        _window = window;
        _session = session;
        _hostStateProvider = hostStateProvider;
        _lastOpenMode = _session.OpenMode;

        _timer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += OnTimerTick;

        _window.Activated += OnWindowStateOrFocusChanged;
        _window.Deactivated += OnWindowStateOrFocusChanged;
        _window.StateChanged += OnWindowStateOrFocusChanged;
        _window.IsVisibleChanged += OnWindowIsVisibleChanged;
        _window.PreviewMouseMove += OnPreviewMouseMove;
        _window.PreviewMouseDown += OnPreviewMouseDown;
        _window.PreviewMouseWheel += OnPreviewMouseWheel;
        _window.PreviewKeyDown += OnPreviewKeyDown;
        _window.PreviewTouchDown += OnPreviewTouchDown;
        _session.StateChanged += OnSessionStateChanged;

        RefreshEligibility();
    }

    public void RefreshEligibility()
    {
        if (_disposed)
            return;

        var (hasModalOrPopupBlocking, isPlayQueueOpen, isPlayingWithTrack) = _hostStateProvider();
        var isWindowActiveAndVisible =
            _window.IsActive && _window.IsVisible && _window.WindowState != WindowState.Minimized;

        _session.UpdateHostEligibility(
            isWindowActiveAndVisible,
            hasModalOrPopupBlocking,
            isPlayQueueOpen,
            isPlayingWithTrack);

        SyncTimer();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;

        _window.Activated -= OnWindowStateOrFocusChanged;
        _window.Deactivated -= OnWindowStateOrFocusChanged;
        _window.StateChanged -= OnWindowStateOrFocusChanged;
        _window.IsVisibleChanged -= OnWindowIsVisibleChanged;
        _window.PreviewMouseMove -= OnPreviewMouseMove;
        _window.PreviewMouseDown -= OnPreviewMouseDown;
        _window.PreviewMouseWheel -= OnPreviewMouseWheel;
        _window.PreviewKeyDown -= OnPreviewKeyDown;
        _window.PreviewTouchDown -= OnPreviewTouchDown;
        _session.StateChanged -= OnSessionStateChanged;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        RefreshEligibility();
        if (_session.EvaluateIdleTick() && _session.OpenMode == NowPlayingOpenMode.AutoIdle)
            SeedPointerAnchorIfNeeded(force: false);

        SyncTimer();
    }

    private void OnWindowStateOrFocusChanged(object? sender, EventArgs e) => RefreshEligibility();

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshEligibility();

    private void OnSessionStateChanged()
    {
        if (_disposed)
            return;

        var currentMode = _session.OpenMode;
        var enteredAutoIdle = _lastOpenMode != NowPlayingOpenMode.AutoIdle && currentMode == NowPlayingOpenMode.AutoIdle;
        _lastOpenMode = currentMode;

        if (enteredAutoIdle)
            SeedPointerAnchorIfNeeded(force: true);

        SyncTimer();
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_disposed)
            return;

        var pos = e.GetPosition(_window);
        _session.NotifyPointerMoved(pos.X, pos.Y);
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_disposed && _session.NotifyUserInput(isMediaTransportKey: false))
            e.Handled = true;
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_disposed && _session.NotifyUserInput(isMediaTransportKey: false))
            e.Handled = true;
    }

    private void OnPreviewTouchDown(object? sender, TouchEventArgs e)
    {
        if (!_disposed && _session.NotifyUserInput(isMediaTransportKey: false))
            e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_disposed)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var isMediaTransportKey = key is
            Key.MediaPlayPause
            or Key.MediaNextTrack
            or Key.MediaPreviousTrack
            or Key.MediaStop
            or Key.VolumeUp
            or Key.VolumeDown
            or Key.VolumeMute;

        if (_session.NotifyUserInput(isMediaTransportKey))
            e.Handled = true;
    }

    private void SeedPointerAnchorIfNeeded(bool force)
    {
        if (!force && _lastOpenMode == NowPlayingOpenMode.AutoIdle)
            return;

        _lastOpenMode = NowPlayingOpenMode.AutoIdle;
        if (PresentationSource.FromVisual(_window) is null)
            return;

        var pos = Mouse.GetPosition(_window);
        _session.SetAutoIdlePointerAnchor(pos.X, pos.Y);
    }

    private void SyncTimer()
    {
        var shouldRun = !_disposed
                        && _session.AutoOpenEnabled
                        && !_session.IsOpen
                        && _window.IsVisible
                        && _window.IsActive
                        && _window.WindowState != WindowState.Minimized;
        if (shouldRun && !_timer.IsEnabled)
            _timer.Start();
        else if (!shouldRun && _timer.IsEnabled)
            _timer.Stop();
    }
}
