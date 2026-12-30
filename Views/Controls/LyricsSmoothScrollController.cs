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
using DPlayer.Views.Animation;

namespace DPlayer.Views.Controls;

/// <summary>
/// 共享歌词平滑居中滚动控制器 —— 封装 Phase 49 的 280ms quartic ease-out 亚像素丝滑滚动、
/// 终帧 DPI 像素对齐、半视口垂直留白、4s 手动翻看让位及单击歌词行跳转恢复跟随逻辑。
/// </summary>
internal sealed class LyricsSmoothScrollController
{
    private static readonly TimeSpan SmoothScrollDuration = TimeSpan.FromMilliseconds(280);
    private static readonly TimeSpan ManualScrollPauseDuration = TimeSpan.FromSeconds(4);

    private readonly FrameworkElement _owner;
    private readonly ScrollViewer _scrollViewer;
    private readonly Border _contentHost;
    private readonly ItemsControl _itemsControl;
    private readonly double _horizontalPadding;
    private readonly double _defaultTopPadding;
    private readonly double _defaultBottomPadding;

    private PlayerViewModel? _vm;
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

    public LyricsSmoothScrollController(
        FrameworkElement owner,
        ScrollViewer scrollViewer,
        Border contentHost,
        ItemsControl itemsControl,
        double horizontalPadding = 14.0,
        double defaultTopPadding = 24.0,
        double defaultBottomPadding = 36.0)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(scrollViewer);
        ArgumentNullException.ThrowIfNull(contentHost);
        ArgumentNullException.ThrowIfNull(itemsControl);

        _owner = owner;
        _scrollViewer = scrollViewer;
        _contentHost = contentHost;
        _itemsControl = itemsControl;
        _horizontalPadding = horizontalPadding;
        _defaultTopPadding = defaultTopPadding;
        _defaultBottomPadding = defaultBottomPadding;

        _scrollViewer.SizeChanged += OnScrollViewerSizeChanged;
        _scrollViewer.ScrollChanged += OnScrollViewerScrollChanged;
        _scrollViewer.PreviewMouseWheel += OnUserScrollStarted;
        _scrollViewer.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler(OnScrollThumbDragStarted),
            handledEventsToo: true);
    }

    public void Attach(PlayerViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm))
            return;

        Detach();
        _vm = vm;
        if (_vm is not null)
            _vm.PropertyChanged += OnViewModelPropertyChanged;

        UpdateVerticalPadding();
    }

    public void Detach()
    {
        _snapNextCenter = false;
        StopScrollAnimation();
        DetachLayoutUpdatedHook();

        if (_vm is null)
            return;

        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = null;
    }

    public void OnLoaded()
    {
        UpdateVerticalPadding();
        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 } && !IsManualScrollPaused())
            QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
    }

    public void OnUnloaded()
    {
        Detach();
    }

    public void HandleLyricRowClicked(LyricLineItem item)
    {
        if (_vm is null || !item.IsSynced)
            return;

        _manualScrollResumeUtc = DateTime.MinValue;
        _snapNextCenter = false;
        _vm.SeekToLyricLineCommand.Execute(item);
        if (item.Index == _vm.ActiveLyricIndex)
            QueueCenterLine(item.Index, immediate: false);
    }

    public void SnapToCurrentLine()
    {
        _manualScrollResumeUtc = DateTime.MinValue;
        _snapNextCenter = false;
        StopScrollAnimation();
        UpdateVerticalPadding();

        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 })
            QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
        else
            DetachLayoutUpdatedHook();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
            return;

        switch (e.PropertyName)
        {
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
                UpdateVerticalPadding();
                if (!_vm.HasLyrics)
                {
                    StopScrollAnimation();
                    DetachLayoutUpdatedHook();
                }
                break;

            case nameof(PlayerViewModel.IsSyncedLyrics):
                UpdateVerticalPadding();
                if (_vm.HasLyrics && _vm.ActiveLyricIndex >= 0 && !IsManualScrollPaused())
                    QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
                break;
        }
    }

    private void HandleLyricItemsChanged()
    {
        StopScrollAnimation();
        DetachLayoutUpdatedHook();
        _manualScrollResumeUtc = DateTime.MinValue;
        _snapNextCenter = true;
        _scrollViewer.ScrollToVerticalOffset(0);
        UpdateVerticalPadding();

        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 })
        {
            var index = _vm.ActiveLyricIndex;
            _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_vm is { HasLyrics: true } && _vm.ActiveLyricIndex == index && !IsManualScrollPaused())
                {
                    _snapNextCenter = false;
                    QueueCenterLine(index, immediate: true);
                }
            });
        }
    }

    private void OnUserScrollStarted(object sender, MouseWheelEventArgs e)
        => EnterManualScrollPause();

    private void OnScrollThumbDragStarted(object sender, DragStartedEventArgs e)
        => EnterManualScrollPause();

    private void EnterManualScrollPause()
    {
        _snapNextCenter = false;
        StopScrollAnimation();
        DetachLayoutUpdatedHook();
        _manualScrollResumeUtc = DateTime.UtcNow + ManualScrollPauseDuration;
    }

    private bool IsManualScrollPaused()
        => DateTime.UtcNow < _manualScrollResumeUtc;

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateVerticalPadding();
        if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 } && !IsManualScrollPaused())
            QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
    }

    private void OnScrollViewerScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        bool viewportChanged = Math.Abs(e.ViewportHeightChange) > 0.5;
        bool extentChanged = Math.Abs(e.ExtentHeightChange) > 0.5;
        if (!viewportChanged && !extentChanged)
            return;

        if (viewportChanged)
        {
            UpdateVerticalPadding();
            if (_vm is { HasLyrics: true, ActiveLyricIndex: >= 0 } && !IsManualScrollPaused())
                QueueCenterLine(_vm.ActiveLyricIndex, immediate: true);
            return;
        }

        if (_pendingCenterIndex >= 0 && !IsManualScrollPaused())
            QueueCenterLine(_pendingCenterIndex, _pendingCenterImmediate);
    }

    private bool UpdateVerticalPadding()
    {
        double top;
        double bottom;
        double viewportHeight = _scrollViewer.ActualHeight > 0.0
            ? _scrollViewer.ActualHeight
            : _scrollViewer.ViewportHeight;

        if (_vm is { HasLyrics: true, IsSyncedLyrics: true } && viewportHeight > 0.0)
        {
            double dpiScaleY = GetDpiScaleY();
            double halfViewport = Math.Round((viewportHeight / 2.0) * dpiScaleY, MidpointRounding.AwayFromZero) / dpiScaleY;
            double verticalPad = Math.Max(_defaultTopPadding, halfViewport);
            top = verticalPad;
            bottom = verticalPad;
        }
        else
        {
            top = _defaultTopPadding;
            bottom = _defaultBottomPadding;
        }

        if (Math.Abs(_contentHost.Padding.Top - top) <= 0.5 &&
            Math.Abs(_contentHost.Padding.Bottom - bottom) <= 0.5)
        {
            return false;
        }

        _contentHost.Padding = new Thickness(_horizontalPadding, top, _horizontalPadding, bottom);
        return true;
    }

    private void QueueCenterLine(int index, bool immediate)
    {
        if (_owner.Visibility != Visibility.Visible)
        {
            DetachLayoutUpdatedHook();
            return;
        }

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
        if (_owner.Visibility != Visibility.Visible)
        {
            DetachLayoutUpdatedHook();
            return false;
        }

        if (_vm is null || !_vm.HasLyrics || index < 0 || index >= _vm.LyricItems.Count)
            return true;

        if (_scrollViewer.ViewportHeight <= 0)
            return false;

        if (_scrollViewer.ActualHeight > 0.0 &&
            Math.Abs(_scrollViewer.ViewportHeight - _scrollViewer.ActualHeight) > 1.0)
        {
            return false;
        }

        if (UpdateVerticalPadding())
            return false;

        if (!_contentHost.IsMeasureValid || !_contentHost.IsArrangeValid)
            return false;

        double expectedExtent = _contentHost.ActualHeight;
        if (expectedExtent > _scrollViewer.ViewportHeight + 1.0 &&
            Math.Abs(_scrollViewer.ExtentHeight - expectedExtent) > 1.0)
        {
            return false;
        }

        if (_itemsControl.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
            return false;

        if (container.ActualHeight <= 0)
            return false;

        if (!_contentHost.IsAncestorOf(container))
            return false;

        var topLeft = container.TransformToAncestor(_contentHost).Transform(new Point(0, 0));
        double center = topLeft.Y + (container.ActualHeight / 2.0);
        double dpiScaleY = GetDpiScaleY();
        double target = SnapToDevicePixel(center - (_scrollViewer.ViewportHeight / 2.0), dpiScaleY);
        double onePixel = 1.0 / dpiScaleY;

        if (immediate || !FluentMotion.IsAnimationEnabled || Math.Abs(target - _scrollViewer.VerticalOffset) < onePixel)
        {
            StopScrollAnimation();
            if (Math.Abs(target - _scrollViewer.VerticalOffset) > 1e-4)
                _scrollViewer.ScrollToVerticalOffset(target);
            return true;
        }

        _animStartOffset = _scrollViewer.VerticalOffset;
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
        double nextOffset = MotionTransitionPlanner.ComputeLyricScrollOffset(
            _animStartOffset,
            _animTargetOffset,
            t,
            GetDpiScaleY(),
            _scrollViewer.ScrollableHeight);

        if (Math.Abs(nextOffset - _scrollViewer.VerticalOffset) > 1e-4)
            _scrollViewer.ScrollToVerticalOffset(nextOffset);

        if (t >= 1.0)
            StopScrollAnimation();
    }

    private double GetDpiScaleY()
    {
        double dpiScaleY = VisualTreeHelper.GetDpi(_owner).DpiScaleY;
        return dpiScaleY > 0.0 ? dpiScaleY : 1.0;
    }

    private double SnapToDevicePixel(double offset, double dpiScaleY)
        => MotionTransitionPlanner.SnapToDevicePixel(offset, dpiScaleY, _scrollViewer.ScrollableHeight);

    private void AttachLayoutUpdatedHook()
    {
        if (_isLayoutPendingHooked)
            return;

        _owner.LayoutUpdated += OnPendingLayoutUpdated;
        _isLayoutPendingHooked = true;
    }

    private void DetachLayoutUpdatedHook()
    {
        _pendingCenterIndex = -1;
        if (!_isLayoutPendingHooked)
            return;

        _owner.LayoutUpdated -= OnPendingLayoutUpdated;
        _isLayoutPendingHooked = false;
    }

    private void OnPendingLayoutUpdated(object? sender, EventArgs e)
    {
        if (_owner.Visibility != Visibility.Visible || _pendingCenterIndex < 0 || _vm is null || !_vm.HasLyrics || IsManualScrollPaused())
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
