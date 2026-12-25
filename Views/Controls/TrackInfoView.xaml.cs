using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Controls;

/// <summary>
/// 当前播放曲目信息面板 —— 封面（可折叠为紧凑横条）、元数据、双语同步歌词与频谱图。
/// 负责 220ms cubic ease-out 平滑居中滚动、4s 手动翻看让位、单击跳转恢复跟随及矮窗头部限高。
/// </summary>
public partial class TrackInfoView : UserControl
{
    private const double LyricsHorizontalPadding = 14.0;
    private const double DefaultLyricsTopPadding = 24.0;
    private const double DefaultLyricsBottomPadding = 36.0;
    private static readonly TimeSpan SmoothScrollDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan ManualScrollPauseDuration = TimeSpan.FromSeconds(4);

    private PlayerViewModel? _vm;
    private bool _isThemeSubscribed;
    private bool _isRenderingHooked;
    private bool _isLayoutPendingHooked;
    private bool _isAnimating;
    private double _animStartOffset;
    private double _animTargetOffset;
    private long _animStartTimestamp;
    private DateTime _manualScrollResumeUtc = DateTime.MinValue;
    private int _pendingCenterIndex = -1;
    private bool _pendingCenterImmediate;
    private bool _snapNextCenter;

    public TrackInfoView()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        ContentHostGrid.SizeChanged += (_, _) => UpdateExpandedHeaderMaxHeight();
        LyricsScrollViewer.SizeChanged += OnLyricsScrollViewerSizeChanged;
        LyricsScrollViewer.ScrollChanged += OnLyricsScrollViewerScrollChanged;
        LyricsScrollViewer.PreviewMouseWheel += OnLyricsUserScrollStarted;
        LyricsScrollViewer.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler(OnLyricsScrollThumbDragStarted),
            handledEventsToo: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
            _isThemeSubscribed = true;
        }

        AttachViewModel(DataContext as PlayerViewModel);
        UpdateAmbientGlow();
        UpdateExpandedHeaderMaxHeight();
        UpdateLyricsVerticalPadding();

        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 } && !IsManualScrollPaused())
            QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
            _isThemeSubscribed = false;
        }

        _snapNextCenter = false;
        StopScrollAnimation();
        DetachLayoutUpdatedHook();
        DetachViewModel();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StopScrollAnimation();
        DetachLayoutUpdatedHook();
        AttachViewModel(e.NewValue as PlayerViewModel);
        UpdateAmbientGlow();
        UpdateExpandedHeaderMaxHeight();
        UpdateLyricsVerticalPadding();
    }

    private void OnEffectiveThemeChanged(AppThemeMode mode)
    {
        UpdateAmbientGlow();
    }

    private void UpdateAmbientGlow()
    {
        AmbientGlowOverlay.Background = AlbumAccentSampler.GetAmbientGlowBrush(
            _vm?.AlbumArtBytes,
            ThemeManager.IsDarkEffective);
    }

    private void AttachViewModel(PlayerViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm))
            return;

        DetachViewModel();
        _vm = vm;
        if (_vm is not null)
            _vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void DetachViewModel()
    {
        if (_vm is null)
            return;

        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
            return;

        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.AlbumArtBytes):
                UpdateAmbientGlow();
                break;

            case nameof(PlayerViewModel.LyricItems):
                HandleLyricItemsChanged();
                break;

            case nameof(PlayerViewModel.ActiveLyricIndex):
                if (_vm.HasLyrics && _vm.ActiveLyricIndex >= 0 && !IsManualScrollPaused())
                {
                    bool immediate = _snapNextCenter;
                    _snapNextCenter = false;
                    QueueCenterLine(_vm.ActiveLyricIndex, immediate: immediate);
                }
                break;

            case nameof(PlayerViewModel.HasLyrics):
                UpdateExpandedHeaderMaxHeight();
                UpdateLyricsVerticalPadding();
                if (!_vm.HasLyrics)
                {
                    StopScrollAnimation();
                    DetachLayoutUpdatedHook();
                }
                break;

            case nameof(PlayerViewModel.IsSyncedLyrics):
                UpdateLyricsVerticalPadding();
                if (_vm.HasLyrics && _vm.ActiveLyricIndex >= 0 && !IsManualScrollPaused())
                    QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
                break;

            case nameof(PlayerViewModel.IsCoverCollapsed):
                UpdateExpandedHeaderMaxHeight();
                break;
        }
    }

    private void HandleLyricItemsChanged()
    {
        StopScrollAnimation();
        _manualScrollResumeUtc = DateTime.MinValue;
        _pendingCenterIndex = -1;
        _snapNextCenter = true;
        LyricsScrollViewer.ScrollToVerticalOffset(0);
        UpdateExpandedHeaderMaxHeight();
        UpdateLyricsVerticalPadding();

        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 })
        {
            var index = _vm.ActiveLyricIndex;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_vm is { HasLyrics: true } && _vm.ActiveLyricIndex == index && !IsManualScrollPaused())
                {
                    _snapNextCenter = false;
                    QueueCenterLine(index, immediate: true);
                }
            });
        }
    }

    private void OnLyricsUserScrollStarted(object sender, MouseWheelEventArgs e)
    {
        EnterManualScrollPause();
    }

    private void OnLyricsScrollThumbDragStarted(object sender, DragStartedEventArgs e)
    {
        EnterManualScrollPause();
    }

    private void EnterManualScrollPause()
    {
        _snapNextCenter = false;
        StopScrollAnimation();
        _pendingCenterIndex = -1;
        DetachLayoutUpdatedHook();
        _manualScrollResumeUtc = DateTime.UtcNow + ManualScrollPauseDuration;
    }

    private bool IsManualScrollPaused()
        => DateTime.UtcNow < _manualScrollResumeUtc;

    private void LyricRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { DataContext: LyricLineItem item })
            return;

        if (!item.IsSynced)
            return;

        _manualScrollResumeUtc = DateTime.MinValue;
        _snapNextCenter = false;
        _vm.SeekToLyricLineCommand.Execute(item);
        if (item.Index == _vm.ActiveLyricIndex)
            QueueCenterLine(item.Index, immediate: false);
    }

    private void OnLyricsScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLyricsVerticalPadding();
        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 } && !IsManualScrollPaused())
            QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
    }

    private void OnLyricsScrollViewerScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        bool viewportChanged = Math.Abs(e.ViewportHeightChange) > 0.5;
        bool extentChanged = Math.Abs(e.ExtentHeightChange) > 0.5;
        if (!viewportChanged && !extentChanged)
            return;

        if (viewportChanged)
        {
            UpdateLyricsVerticalPadding();
            if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 } && !IsManualScrollPaused())
                QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
            return;
        }

        if (_pendingCenterIndex >= 0 && !IsManualScrollPaused())
            QueueCenterLine(_pendingCenterIndex, _pendingCenterImmediate);
    }

    private bool UpdateLyricsVerticalPadding()
    {
        double top;
        double bottom;
        double viewportHeight = LyricsScrollViewer.ActualHeight > 0.0
            ? LyricsScrollViewer.ActualHeight
            : LyricsScrollViewer.ViewportHeight;

        if (_vm is { HasLyrics: true, IsSyncedLyrics: true } && viewportHeight > 0.0)
        {
            double dpiScaleY = GetDpiScaleY();
            double halfViewport = Math.Round((viewportHeight / 2.0) * dpiScaleY, MidpointRounding.AwayFromZero) / dpiScaleY;
            double verticalPad = Math.Max(DefaultLyricsTopPadding, halfViewport);
            top = verticalPad;
            bottom = verticalPad;
        }
        else
        {
            top = DefaultLyricsTopPadding;
            bottom = DefaultLyricsBottomPadding;
        }

        if (Math.Abs(LyricsContentHost.Padding.Top - top) <= 0.5 &&
            Math.Abs(LyricsContentHost.Padding.Bottom - bottom) <= 0.5)
        {
            return false;
        }

        LyricsContentHost.Padding = new Thickness(LyricsHorizontalPadding, top, LyricsHorizontalPadding, bottom);
        return true;
    }

    private void UpdateExpandedHeaderMaxHeight()
    {
        double available = ContentHostGrid.ActualHeight;
        if (available <= 0)
            return;

        if (_vm is null || !_vm.HasLyrics || _vm.IsCoverCollapsed)
        {
            ExpandedHeaderScroll.MaxHeight = available;
            return;
        }

        // 矮窗（MinHeight=500）或宽右栏（Viewbox 最高 250px）时，保底保留数行歌词高度，
        // 避免头部挤没歌词区域，同时由外层 Grid Row 1 (Auto) 确保底部 SpectrumView 永不被裁切。
        ExpandedHeaderScroll.MaxHeight = available >= 220
            ? Math.Max(120.0, available - 104.0)
            : available * 0.62;
    }

    private void QueueCenterLine(int index, bool immediate)
    {
        if (TryCenterLine(index, immediate))
        {
            DetachLayoutUpdatedHook();
            return;
        }

        _pendingCenterIndex = index;
        _pendingCenterImmediate = immediate;
        AttachLayoutUpdatedHook();
    }

    private bool TryCenterLine(int index, bool immediate)
    {
        if (_vm is null || !_vm.HasLyrics || index < 0 || index >= _vm.LyricItems.Count)
            return true;

        if (LyricsScrollViewer.ViewportHeight <= 0)
            return false;

        if (LyricsScrollViewer.ActualHeight > 0.0 &&
            Math.Abs(LyricsScrollViewer.ViewportHeight - LyricsScrollViewer.ActualHeight) > 1.0)
        {
            return false;
        }

        if (UpdateLyricsVerticalPadding())
            return false;

        if (!LyricsContentHost.IsMeasureValid || !LyricsContentHost.IsArrangeValid)
            return false;

        double expectedExtent = LyricsContentHost.ActualHeight;
        if (expectedExtent > LyricsScrollViewer.ViewportHeight + 1.0 &&
            Math.Abs(LyricsScrollViewer.ExtentHeight - expectedExtent) > 1.0)
        {
            return false;
        }

        if (LyricsItemsControl.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
            return false;

        if (container.ActualHeight <= 0)
            return false;

        if (!LyricsContentHost.IsAncestorOf(container))
            return false;

        var topLeft = container.TransformToAncestor(LyricsContentHost).Transform(new Point(0, 0));
        double center = topLeft.Y + (container.ActualHeight / 2.0);
        double dpiScaleY = GetDpiScaleY();
        double target = SnapToDevicePixel(center - (LyricsScrollViewer.ViewportHeight / 2.0), dpiScaleY);
        double onePixel = 1.0 / dpiScaleY;

        if (immediate || Math.Abs(target - LyricsScrollViewer.VerticalOffset) < onePixel)
        {
            StopScrollAnimation();
            if (Math.Abs(target - LyricsScrollViewer.VerticalOffset) > 1e-4)
                LyricsScrollViewer.ScrollToVerticalOffset(target);
            return true;
        }

        _animStartOffset = LyricsScrollViewer.VerticalOffset;
        _animTargetOffset = target;
        _animStartTimestamp = Stopwatch.GetTimestamp();
        _isAnimating = true;
        AttachRenderingHook();
        return true;
    }

    private void AttachRenderingHook()
    {
        if (_isRenderingHooked)
            return;

        CompositionTarget.Rendering += OnRendering;
        _isRenderingHooked = true;
    }

    private void StopScrollAnimation()
    {
        _isAnimating = false;
        if (!_isRenderingHooked)
            return;

        CompositionTarget.Rendering -= OnRendering;
        _isRenderingHooked = false;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_isAnimating || _vm is null || !_vm.HasLyrics || IsManualScrollPaused())
        {
            StopScrollAnimation();
            return;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(_animStartTimestamp).TotalMilliseconds;
        double t = Math.Clamp(elapsedMs / SmoothScrollDuration.TotalMilliseconds, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
        double current = _animStartOffset + ((_animTargetOffset - _animStartOffset) * eased);
        double snapped = SnapToDevicePixel(t >= 1.0 ? _animTargetOffset : current, GetDpiScaleY());

        if (Math.Abs(snapped - LyricsScrollViewer.VerticalOffset) > 1e-4)
            LyricsScrollViewer.ScrollToVerticalOffset(snapped);

        if (t >= 1.0)
            StopScrollAnimation();
    }

    private double GetDpiScaleY()
    {
        double dpiScaleY = VisualTreeHelper.GetDpi(this).DpiScaleY;
        return dpiScaleY > 0.0 ? dpiScaleY : 1.0;
    }

    private double SnapToDevicePixel(double offset, double dpiScaleY)
    {
        double snapped = Math.Round(offset * dpiScaleY, MidpointRounding.AwayFromZero) / dpiScaleY;
        return Math.Clamp(snapped, 0.0, LyricsScrollViewer.ScrollableHeight);
    }

    private void AttachLayoutUpdatedHook()
    {
        if (_isLayoutPendingHooked)
            return;

        LayoutUpdated += OnPendingLayoutUpdated;
        _isLayoutPendingHooked = true;
    }

    private void DetachLayoutUpdatedHook()
    {
        _pendingCenterIndex = -1;
        if (!_isLayoutPendingHooked)
            return;

        LayoutUpdated -= OnPendingLayoutUpdated;
        _isLayoutPendingHooked = false;
    }

    private void OnPendingLayoutUpdated(object? sender, EventArgs e)
    {
        if (_pendingCenterIndex < 0 || _vm is null || !_vm.HasLyrics || IsManualScrollPaused())
        {
            DetachLayoutUpdatedHook();
            return;
        }

        int index = _pendingCenterIndex;
        bool immediate = _pendingCenterImmediate;
        if (TryCenterLine(index, immediate))
            DetachLayoutUpdatedHook();
    }
}
