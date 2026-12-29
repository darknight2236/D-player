using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using DPlayer.Models;
using DPlayer.ViewModels;

namespace DPlayer.Views.MiniPlayer;

/// <summary>
/// 迷你悬浮窗宿主：负责懒创建、主窗最小化/还原/托盘互斥接力、F11 真全屏退出最小化守卫、
/// 400ms 位置防抖落盘、多屏热插拔边界重钳制以及真实退出期确定性资源回收（严格隔离于 DPlayer.Views.MiniPlayer）。
/// </summary>
internal sealed class MiniPlayerWindowHost : IDisposable
{
    private readonly Window _mainWindow;
    private readonly MainViewModel _vm;
    private readonly Func<bool> _hasOpenModalChild;
    private readonly Action _restoreMainWindow;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _positionSaveTimer;

    private MiniPlayerWindow? _miniWindow;
    private (double Left, double Top)? _pendingPosition;
    private bool _isProgrammaticMinimize;
    private volatile bool _disposed;

    public MiniPlayerWindowHost(Window mainWindow, MainViewModel vm, Func<bool> hasOpenModalChild, Action restoreMainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(hasOpenModalChild);
        ArgumentNullException.ThrowIfNull(restoreMainWindow);

        _mainWindow = mainWindow;
        _vm = vm;
        _hasOpenModalChild = hasOpenModalChild;
        _restoreMainWindow = restoreMainWindow;
        _dispatcher = mainWindow.Dispatcher;

        _positionSaveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _positionSaveTimer.Tick += OnPositionSaveTimerTick;

        _mainWindow.StateChanged += OnMainWindowStateChanged;
        _vm.MiniPlayer.StateChanged += OnMiniPlayerStateChanged;
        _vm.MiniPlayer.BoundsResetRequested += OnBoundsResetRequested;
        _vm.MiniPlayer.MinimizeMainWindowRequested += OnMinimizeMainWindowRequested;
        _vm.MiniPlayer.RestoreMainWindowRequested += OnRestoreMainWindowRequested;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SyncVisibility();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _positionSaveTimer.Stop();
        _positionSaveTimer.Tick -= OnPositionSaveTimerTick;

        _mainWindow.StateChanged -= OnMainWindowStateChanged;
        _vm.MiniPlayer.StateChanged -= OnMiniPlayerStateChanged;
        _vm.MiniPlayer.BoundsResetRequested -= OnBoundsResetRequested;
        _vm.MiniPlayer.MinimizeMainWindowRequested -= OnMinimizeMainWindowRequested;
        _vm.MiniPlayer.RestoreMainWindowRequested -= OnRestoreMainWindowRequested;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        FlushPendingPosition();
        DisposeMiniWindow();
    }

    public void NotifyMainWindowHiddenToTray()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(NotifyMainWindowHiddenToTray);
            return;
        }

        _vm.SetMainWindowBackgrounded(true);
    }

    public void NotifyMainWindowRestored()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(NotifyMainWindowRestored);
            return;
        }

        _vm.SetMainWindowBackgrounded(false);
        _vm.MiniPlayer.NotifyMainWindowRestored();
    }

    private void OnMainWindowStateChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _vm.SetMainWindowBackgrounded(true);
            _vm.MiniPlayer.NotifyMainWindowMinimized(_isProgrammaticMinimize, _hasOpenModalChild());
            return;
        }

        if (!_isProgrammaticMinimize && _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
        {
            _vm.SetMainWindowBackgrounded(false);
            _vm.MiniPlayer.NotifyMainWindowRestored();
        }
    }

    private void OnMiniPlayerStateChanged()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed) SyncVisibility();
            });
            return;
        }

        SyncVisibility();
    }

    private void OnBoundsResetRequested()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed) ApplyBoundsReset();
            });
            return;
        }

        ApplyBoundsReset();
    }

    private void OnMinimizeMainWindowRequested()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(OnMinimizeMainWindowRequested);
            return;
        }

        _isProgrammaticMinimize = true;
        try
        {
            if (_vm.IsNowPlayingOpen)
                _vm.CloseNowPlaying();

            if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Minimized;

            _vm.SetMainWindowBackgrounded(!_mainWindow.IsVisible || _mainWindow.WindowState == WindowState.Minimized);
        }
        finally
        {
            _isProgrammaticMinimize = false;
        }
    }

    private void OnRestoreMainWindowRequested()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(OnRestoreMainWindowRequested);
            return;
        }

        _restoreMainWindow();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed) ReclampBounds();
            });
            return;
        }

        ReclampBounds();
    }

    private void SyncVisibility()
    {
        if (!_vm.MiniPlayer.IsOpen)
        {
            FlushPendingPosition();
            if (_miniWindow is { IsVisible: true })
                _miniWindow.Hide();
            return;
        }

        var isNewWindow = _miniWindow is null;
        var window = EnsureMiniWindow();
        window.AttachViewModel(_vm);

        if (isNewWindow || !window.IsVisible)
            ApplyResolvedBounds();

        if (!window.IsVisible)
            window.Show();
    }

    private MiniPlayerWindow EnsureMiniWindow()
    {
        if (_miniWindow is not null)
            return _miniWindow;

        var window = new MiniPlayerWindow();
        window.RestoreRequested += OnWindowRestoreRequested;
        window.DismissRequested += OnWindowDismissRequested;
        window.UserPositionChanged += OnUserPositionChanged;
        _miniWindow = window;
        return window;
    }

    private void DisposeMiniWindow()
    {
        if (_miniWindow is null)
            return;

        var window = _miniWindow;
        _miniWindow = null;
        window.RestoreRequested -= OnWindowRestoreRequested;
        window.DismissRequested -= OnWindowDismissRequested;
        window.UserPositionChanged -= OnUserPositionChanged;
        window.ApplyHostClose();
        window.Close();
    }

    private void OnPositionSaveTimerTick(object? sender, EventArgs e) => FlushPendingPosition();

    private void FlushPendingPosition()
    {
        _positionSaveTimer.Stop();
        if (_pendingPosition is not { } pending)
            return;

        _pendingPosition = null;

        var virtualScreen = GetVirtualScreen();
        if (virtualScreen.Width > 0.0 && virtualScreen.Height > 0.0)
        {
            var clamped = MiniPlayerLayoutPolicy.ResolveBounds(
                pending.Left,
                pending.Top,
                GetPrimaryWorkArea(),
                virtualScreen);

            if (!_disposed && _miniWindow is not null)
            {
                if (!double.IsFinite(_miniWindow.Left) || Math.Abs(_miniWindow.Left - clamped.Left) > 0.01)
                    _miniWindow.Left = clamped.Left;

                if (!double.IsFinite(_miniWindow.Top) || Math.Abs(_miniWindow.Top - clamped.Top) > 0.01)
                    _miniWindow.Top = clamped.Top;
            }

            _vm.MiniPlayer.UpdateSavedPosition(clamped.Left, clamped.Top, persist: true);
            return;
        }

        _vm.MiniPlayer.UpdateSavedPosition(pending.Left, pending.Top, persist: true);
    }

    private void ApplyBoundsReset()
    {
        _positionSaveTimer.Stop();
        _pendingPosition = null;
        ApplyResolvedBounds();
    }

    private void ApplyResolvedBounds()
    {
        if (_miniWindow is null)
            return;

        var virtualScreen = GetVirtualScreen();
        if (virtualScreen.Width <= 0.0 || virtualScreen.Height <= 0.0)
            return;

        var bounds = MiniPlayerLayoutPolicy.ResolveBounds(
            _vm.MiniPlayer.SavedLeft,
            _vm.MiniPlayer.SavedTop,
            GetPrimaryWorkArea(),
            virtualScreen);

        _miniWindow.Left = bounds.Left;
        _miniWindow.Top = bounds.Top;
    }

    private void ReclampBounds()
    {
        if (_miniWindow is null)
            return;

        var virtualScreen = GetVirtualScreen();
        if (virtualScreen.Width <= 0.0 || virtualScreen.Height <= 0.0)
            return;

        double? currentLeft = _pendingPosition?.Left
            ?? (double.IsFinite(_miniWindow.Left) ? _miniWindow.Left : _vm.MiniPlayer.SavedLeft);
        double? currentTop = _pendingPosition?.Top
            ?? (double.IsFinite(_miniWindow.Top) ? _miniWindow.Top : _vm.MiniPlayer.SavedTop);

        var bounds = MiniPlayerLayoutPolicy.ResolveBounds(
            currentLeft,
            currentTop,
            GetPrimaryWorkArea(),
            virtualScreen);

        _miniWindow.Left = bounds.Left;
        _miniWindow.Top = bounds.Top;
    }

    private void OnWindowRestoreRequested() => _vm.ExitMiniPlayerAndRestore();

    private void OnWindowDismissRequested() => _vm.DismissMiniPlayer();

    private void OnUserPositionChanged(double left, double top)
    {
        if (_disposed) return;
        _pendingPosition = (left, top);
        _positionSaveTimer.Stop();
        _positionSaveTimer.Start();
    }

    private static DesktopRect GetPrimaryWorkArea()
    {
        var area = SystemParameters.WorkArea;
        return new DesktopRect(area.Left, area.Top, area.Width, area.Height);
    }

    private static DesktopRect GetVirtualScreen()
        => new(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
}
