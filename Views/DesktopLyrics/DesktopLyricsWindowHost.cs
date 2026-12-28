using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using DPlayer.Models;
using DPlayer.ViewModels;

namespace DPlayer.Views.DesktopLyrics;

/// <summary>
/// 桌面歌词双浮窗宿主：负责懒创建、状态快照与边界同步、锁定态 250ms 物理像素悬停监控、
/// 400ms 防抖落盘以及退出期确定性资源回收（严格隔离于 DPlayer.Views.DesktopLyrics）。
/// </summary>
internal sealed class DesktopLyricsWindowHost : IDisposable
{
    private const double WindowChromeVerticalOverheadDip = 68.0;

    private readonly MainViewModel _vm;
    private readonly Dispatcher _dispatcher;
    private readonly LockedHoverProbeState _hoverProbeState = new();
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _boundsSaveTimer;

    private DesktopLyricsWindow? _lyricsWindow;
    private DesktopLyricsUnlockWindow? _unlockWindow;
    private INotifyCollectionChanged? _lyricItemsCollection;
    private (double Left, double Top, double Width)? _pendingBounds;
    private PhysicalRect? _lastUnlockAnchorRect;
    private bool _needsInitialHeightClamp;
    private volatile bool _disposed;

    public DesktopLyricsWindowHost(MainViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        _vm = vm;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(80),
        };
        _hoverTimer.Tick += OnHoverTimerTick;

        _boundsSaveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _boundsSaveTimer.Tick += OnBoundsSaveTimerTick;

        _vm.DesktopLyrics.StateChanged += OnDesktopLyricsStateChanged;
        _vm.DesktopLyrics.BoundsResetRequested += OnBoundsResetRequested;
        _vm.Player.PropertyChanged += OnPlayerPropertyChanged;
        AttachLyricItemsCollection(_vm.Player.LyricItems);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SyncVisibilityAndContent();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _hoverTimer.Stop();
        _hoverTimer.Tick -= OnHoverTimerTick;
        _boundsSaveTimer.Stop();
        _boundsSaveTimer.Tick -= OnBoundsSaveTimerTick;
        _hoverProbeState.Reset();

        _vm.DesktopLyrics.StateChanged -= OnDesktopLyricsStateChanged;
        _vm.DesktopLyrics.BoundsResetRequested -= OnBoundsResetRequested;
        _vm.Player.PropertyChanged -= OnPlayerPropertyChanged;
        DetachLyricItemsCollection();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        FlushPendingBounds();
        DisposeUnlockWindow();
        DisposeLyricsWindow();
    }

    private void OnDesktopLyricsStateChanged()
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed) SyncVisibilityAndContent();
            });
            return;
        }

        SyncVisibilityAndContent();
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

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;

        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.LyricItems):
                if (!_dispatcher.CheckAccess())
                {
                    _ = _dispatcher.BeginInvoke(() =>
                    {
                        if (_disposed) return;
                        AttachLyricItemsCollection(_vm.Player.LyricItems);
                        RefreshSnapshotIfActive();
                    });
                    return;
                }

                AttachLyricItemsCollection(_vm.Player.LyricItems);
                RefreshSnapshotIfActive();
                break;

            case nameof(PlayerViewModel.CurrentTrack):
            case nameof(PlayerViewModel.PlayState):
            case nameof(PlayerViewModel.ActiveLyricIndex):
            case nameof(PlayerViewModel.HasLyrics):
            case nameof(PlayerViewModel.IsSyncedLyrics):
                if (!_dispatcher.CheckAccess())
                {
                    _ = _dispatcher.BeginInvoke(() =>
                    {
                        if (!_disposed) RefreshSnapshotIfActive();
                    });
                    return;
                }

                RefreshSnapshotIfActive();
                break;
        }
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

    private void OnLyricItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed) RefreshSnapshotIfActive();
            });
            return;
        }

        RefreshSnapshotIfActive();
    }

    private void SyncVisibilityAndContent()
    {
        if (!_vm.DesktopLyrics.IsEffectiveVisible)
        {
            StopHoverMonitorAndHideUnlock();
            _lyricsWindow?.Hide();
            return;
        }

        var isNewWindow = _lyricsWindow is null;
        var window = EnsureLyricsWindow();
        ApplyCurrentSnapshot();

        if (isNewWindow)
            ApplyResolvedBounds();
        else if (!window.IsVisible)
            ReclampBounds();

        if (!window.IsVisible)
            window.Show();

        if (_vm.DesktopLyrics.IsEffectiveVisible && _vm.DesktopLyrics.IsLocked)
        {
            if (!_hoverTimer.IsEnabled)
                _hoverTimer.Start();
        }
        else
        {
            StopHoverMonitorAndHideUnlock();
        }
    }

    private DesktopLyricsWindow EnsureLyricsWindow()
    {
        if (_lyricsWindow is not null)
            return _lyricsWindow;

        var window = new DesktopLyricsWindow();
        window.SizeChanged += OnLyricsWindowSizeChanged;
        window.PrevRequested += OnPrevRequested;
        window.PlayPauseRequested += OnPlayPauseRequested;
        window.NextRequested += OnNextRequested;
        window.FontSizeStepRequested += OnFontSizeStepRequested;
        window.LockRequested += OnLockRequested;
        window.CloseLyricsRequested += OnCloseLyricsRequested;
        window.UserBoundsChanged += OnUserBoundsChanged;

        _lyricsWindow = window;
        _needsInitialHeightClamp = true;
        return window;
    }

    private DesktopLyricsUnlockWindow EnsureUnlockWindow()
    {
        if (_unlockWindow is not null)
            return _unlockWindow;

        var window = new DesktopLyricsUnlockWindow();
        window.UnlockRequested += OnUnlockRequested;
        _unlockWindow = window;
        return window;
    }

    private void StopHoverMonitorAndHideUnlock()
    {
        _hoverTimer.Stop();
        _hoverProbeState.Reset();
        HideUnlockWindow();
    }

    private void HideUnlockWindow()
    {
        _lastUnlockAnchorRect = null;
        if (_unlockWindow is { IsVisible: true })
            _unlockWindow.Hide();
    }

    private void OnHoverTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || !_vm.DesktopLyrics.IsEffectiveVisible || !_vm.DesktopLyrics.IsLocked)
        {
            StopHoverMonitorAndHideUnlock();
            return;
        }

        if (_lyricsWindow is null || !_lyricsWindow.IsVisible || _lyricsWindow.Hwnd == 0)
        {
            _hoverProbeState.Reset();
            HideUnlockWindow();
            return;
        }

        if (!DesktopLyricsWin32Interop.TryGetCursorPhysicalPoint(out var cx, out var cy)
            || !DesktopLyricsWin32Interop.TryGetWindowPhysicalRect(_lyricsWindow.Hwnd, out var lyricsRect))
        {
            _hoverProbeState.Reset();
            HideUnlockWindow();
            return;
        }

        PhysicalRect? visibleUnlockRect = null;
        if (_unlockWindow is { IsVisible: true } && _unlockWindow.Hwnd != 0
            && DesktopLyricsWin32Interop.TryGetWindowPhysicalRect(_unlockWindow.Hwnd, out var unlockRect))
        {
            visibleUnlockRect = unlockRect;
        }

        var dpiScaleY = VisualTreeHelper.GetDpi(_lyricsWindow).DpiScaleY;
        var bridgePadPx = Math.Max(8, (int)Math.Ceiling(8.0 * dpiScaleY));
        var isInside = PhysicalRect.IsPointInHoverZone(cx, cy, lyricsRect, visibleUnlockRect, bridgePadPx);
        var shouldShowUnlock = _hoverProbeState.EvaluateTick(isInside, Stopwatch.GetTimestamp(), Stopwatch.Frequency);

        if (shouldShowUnlock)
        {
            var unlockWindow = EnsureUnlockWindow();
            if (!unlockWindow.IsVisible || _lastUnlockAnchorRect != lyricsRect)
            {
                unlockWindow.PositionAbove(_lyricsWindow);
                _lastUnlockAnchorRect = lyricsRect;
            }

            if (!unlockWindow.IsVisible)
                unlockWindow.Show();
        }
        else
        {
            HideUnlockWindow();
        }
    }

    private void OnBoundsSaveTimerTick(object? sender, EventArgs e) => FlushPendingBounds();

    private void FlushPendingBounds()
    {
        _boundsSaveTimer.Stop();
        if (_pendingBounds is not { } pending)
            return;

        _pendingBounds = null;

        var virtualScreen = GetVirtualScreen();
        if (virtualScreen.Width > 0.0 && virtualScreen.Height > 0.0)
        {
            var height = _lyricsWindow is not null ? ResolveWindowHeight(_lyricsWindow) : 0.0;
            var clamped = DesktopLyricsLayoutPolicy.ResolveBounds(
                pending.Left,
                pending.Top,
                pending.Width,
                height,
                GetPrimaryWorkArea(),
                virtualScreen);
            if (!_disposed && _lyricsWindow is not null)
            {
                var changed = false;
                if (!double.IsFinite(_lyricsWindow.Left) || Math.Abs(_lyricsWindow.Left - clamped.Left) > 0.01)
                {
                    _lyricsWindow.Left = clamped.Left;
                    changed = true;
                }

                if (!double.IsFinite(_lyricsWindow.Top) || Math.Abs(_lyricsWindow.Top - clamped.Top) > 0.01)
                {
                    _lyricsWindow.Top = clamped.Top;
                    changed = true;
                }

                if (!double.IsFinite(_lyricsWindow.Width) || Math.Abs(_lyricsWindow.Width - clamped.Width) > 0.01)
                {
                    _lyricsWindow.Width = clamped.Width;
                    changed = true;
                }

                if (changed)
                    RepositionUnlockIfVisible();
            }

            _vm.DesktopLyrics.UpdateSavedBounds(clamped.Left, clamped.Top, clamped.Width, persist: true);
            return;
        }

        _vm.DesktopLyrics.UpdateSavedBounds(pending.Left, pending.Top, pending.Width, persist: true);
    }

    private void ApplyBoundsReset()
    {
        _boundsSaveTimer.Stop();
        _pendingBounds = null;
        _needsInitialHeightClamp = _lyricsWindow is null || _lyricsWindow.ActualHeight <= 0.0;
        ApplyResolvedBounds();
    }

    private void ApplyResolvedBounds()
    {
        if (_lyricsWindow is null)
            return;

        var virtualScreen = GetVirtualScreen();
        if (virtualScreen.Width <= 0.0 || virtualScreen.Height <= 0.0)
            return;

        var bounds = DesktopLyricsLayoutPolicy.ResolveBounds(
            _vm.DesktopLyrics.SavedLeft,
            _vm.DesktopLyrics.SavedTop,
            _vm.DesktopLyrics.SavedWidth,
            ResolveWindowHeight(_lyricsWindow),
            GetPrimaryWorkArea(),
            virtualScreen);

        _lyricsWindow.Left = bounds.Left;
        _lyricsWindow.Top = bounds.Top;
        _lyricsWindow.Width = bounds.Width;
        RepositionUnlockIfVisible();
    }

    private void ReclampBounds()
    {
        if (_lyricsWindow is null)
            return;

        var virtualScreen = GetVirtualScreen();
        if (virtualScreen.Width <= 0.0 || virtualScreen.Height <= 0.0)
            return;

        var currentLeft = double.IsFinite(_lyricsWindow.Left) ? _lyricsWindow.Left : _vm.DesktopLyrics.SavedLeft;
        var currentTop = double.IsFinite(_lyricsWindow.Top) ? _lyricsWindow.Top : _vm.DesktopLyrics.SavedTop;
        var currentWidth = double.IsFinite(_lyricsWindow.Width) && _lyricsWindow.Width > 0.0
            ? _lyricsWindow.Width
            : _vm.DesktopLyrics.SavedWidth;

        var bounds = DesktopLyricsLayoutPolicy.ResolveBounds(
            currentLeft,
            currentTop,
            currentWidth,
            ResolveWindowHeight(_lyricsWindow),
            GetPrimaryWorkArea(),
            virtualScreen);

        _lyricsWindow.Left = bounds.Left;
        _lyricsWindow.Top = bounds.Top;
        _lyricsWindow.Width = bounds.Width;
        RepositionUnlockIfVisible();
    }

    private void RepositionUnlockIfVisible()
    {
        if (_unlockWindow is { IsVisible: true } && _lyricsWindow is not null)
        {
            _unlockWindow.PositionAbove(_lyricsWindow);
            _lastUnlockAnchorRect = null;
        }
    }

    private void RefreshSnapshotIfActive()
    {
        if (_lyricsWindow is not null && _vm.DesktopLyrics.IsEffectiveVisible)
            ApplyCurrentSnapshot();
    }

    private void ApplyCurrentSnapshot()
    {
        if (_lyricsWindow is null)
            return;

        var snapshot = ResolveCurrentSnapshot();
        _lyricsWindow.ApplySnapshot(
            snapshot,
            _vm.Player.PlayState == PlayState.Playing,
            _vm.DesktopLyrics.FontSize,
            _vm.DesktopLyrics.PaletteKey,
            _vm.DesktopLyrics.IsLocked);
    }

    private void AttachLyricItemsCollection(IReadOnlyList<LyricLineItem>? items)
    {
        if (ReferenceEquals(_lyricItemsCollection, items))
            return;

        DetachLyricItemsCollection();
        if (items is INotifyCollectionChanged notify)
        {
            _lyricItemsCollection = notify;
            _lyricItemsCollection.CollectionChanged += OnLyricItemsCollectionChanged;
        }
    }

    private void DetachLyricItemsCollection()
    {
        if (_lyricItemsCollection is null)
            return;

        _lyricItemsCollection.CollectionChanged -= OnLyricItemsCollectionChanged;
        _lyricItemsCollection = null;
    }

    private void DisposeUnlockWindow()
    {
        _lastUnlockAnchorRect = null;
        if (_unlockWindow is null)
            return;

        var window = _unlockWindow;
        _unlockWindow = null;
        window.UnlockRequested -= OnUnlockRequested;
        window.ApplyHostClose();
        window.Close();
    }

    private void DisposeLyricsWindow()
    {
        if (_lyricsWindow is null)
            return;

        var window = _lyricsWindow;
        _lyricsWindow = null;
        window.SizeChanged -= OnLyricsWindowSizeChanged;
        window.PrevRequested -= OnPrevRequested;
        window.PlayPauseRequested -= OnPlayPauseRequested;
        window.NextRequested -= OnNextRequested;
        window.FontSizeStepRequested -= OnFontSizeStepRequested;
        window.LockRequested -= OnLockRequested;
        window.CloseLyricsRequested -= OnCloseLyricsRequested;
        window.UserBoundsChanged -= OnUserBoundsChanged;
        window.ApplyHostClose();
        window.Close();
    }

    private DesktopLyricsSnapshot ResolveCurrentSnapshot()
    {
        var items = _vm.Player.LyricItems;
        return DesktopLyricsLineResolver.Resolve(
            _vm.Player.CurrentTrack,
            items.Count,
            i => (items[i].PrimaryText, items[i].SecondaryText),
            _vm.Player.ActiveLyricIndex,
            _vm.Player.HasLyrics,
            _vm.Player.IsSyncedLyrics);
    }

    private double ResolveWindowHeight(DesktopLyricsWindow window)
    {
        if (window.ActualHeight > 0.0)
            return window.ActualHeight;

        var clampedPrimary = DesktopLyricsLayoutPolicy.ClampFontSize(_vm.DesktopLyrics.FontSize);
        var primarySlotHeight = Math.Ceiling(clampedPrimary * 1.48);
        var secondarySlotHeight = Math.Ceiling(Math.Max(15, (int)Math.Round(clampedPrimary * 0.78)) * 1.48);
        return WindowChromeVerticalOverheadDip + primarySlotHeight + secondarySlotHeight;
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

    private void OnLyricsWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed || _lyricsWindow is null || _lyricsWindow.ActualHeight <= 0.0)
            return;

        if (_needsInitialHeightClamp)
        {
            _needsInitialHeightClamp = false;
            ApplyResolvedBounds();
            return;
        }

        if (e.HeightChanged)
            ReclampBounds();
    }

    private void OnPrevRequested() => _vm.PreviousTrack();
    private void OnPlayPauseRequested() => _vm.TogglePlayPause();
    private void OnNextRequested() => _vm.NextTrack();
    private void OnFontSizeStepRequested(int delta) => _vm.DesktopLyrics.StepFontSize(delta);
    private void OnLockRequested() => _vm.DesktopLyrics.SetLocked(true);
    private void OnUnlockRequested() => _vm.DesktopLyrics.SetLocked(false);
    private void OnCloseLyricsRequested() => _vm.DesktopLyrics.SetEnabled(false);

    private void OnUserBoundsChanged(double left, double top, double width)
    {
        if (_disposed) return;
        _pendingBounds = (left, top, width);
        _boundsSaveTimer.Stop();
        _boundsSaveTimer.Start();
    }
}
