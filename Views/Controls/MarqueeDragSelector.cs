using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DPlayer.Views.Controls;

/// <summary>
/// 独立的可复用 ListBox 左键按住拖动框选控制器：
/// 支持框选视觉反馈（Adorner）、跨分组多选、反向收缩、Ctrl 增量、空白/分组头起拖及 24px 边缘自动滚动。
/// </summary>
internal sealed class MarqueeDragSelector : IDisposable
{
    private const double DragAutoScrollZonePx = 24.0;
    private const double DragAutoScrollPixelStep = 18.0;

    private readonly ListBox _listBox;
    private readonly Func<int> _getItemCount;
    private readonly Func<int, object> _getItemAt;
    private readonly Func<object?, int?> _getRowIndex;
    private readonly Func<MouseButtonEventArgs, ListBoxItem?, bool>? _canStartDrag;

    private bool _attached;
    private bool _dragPending;
    private bool _isDragSelecting;
    private bool _dragAdditive;
    private Point _dragStartPoint;
    private Point _dragCurrentPoint;
    private int _dragAnchorIndex = -1;
    private double _dragAnchorLocalY;
    private int _dragBlankAnchorIndex = -1;
    private HashSet<int>? _dragBaselineSelection;
    private DragSelectionAdorner? _dragSelectionAdorner;
    private DispatcherTimer? _dragAutoScrollTimer;
    private ScrollViewer? _scrollViewer;

    public MarqueeDragSelector(
        ListBox listBox,
        Func<int> getItemCount,
        Func<int, object> getItemAt,
        Func<object?, int?> getRowIndex,
        Func<MouseButtonEventArgs, ListBoxItem?, bool>? canStartDrag = null)
    {
        _listBox = listBox ?? throw new ArgumentNullException(nameof(listBox));
        _getItemCount = getItemCount ?? throw new ArgumentNullException(nameof(getItemCount));
        _getItemAt = getItemAt ?? throw new ArgumentNullException(nameof(getItemAt));
        _getRowIndex = getRowIndex ?? throw new ArgumentNullException(nameof(getRowIndex));
        _canStartDrag = canStartDrag;
        Attach();
    }

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _listBox.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        _listBox.PreviewMouseMove += OnPreviewMouseMove;
        _listBox.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
        _listBox.LostMouseCapture += OnLostMouseCapture;
    }

    public void Dispose()
    {
        Cancel();
        if (!_attached) return;
        _attached = false;
        _listBox.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        _listBox.PreviewMouseMove -= OnPreviewMouseMove;
        _listBox.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
        _listBox.LostMouseCapture -= OnLostMouseCapture;
        if (_dragAutoScrollTimer is not null)
        {
            _dragAutoScrollTimer.Tick -= OnDragAutoScrollTick;
            _dragAutoScrollTimer = null;
        }
        _scrollViewer = null;
    }

    public void Cancel()
    {
        _dragPending = false;
        _isDragSelecting = false;
        _dragAdditive = false;
        _dragAnchorIndex = -1;
        _dragAnchorLocalY = 0;
        _dragBlankAnchorIndex = -1;
        _dragBaselineSelection = null;

        StopDragAutoScrollTimer();
        HideDragSelectionAdorner();
        if (_listBox.IsMouseCaptured) _listBox.ReleaseMouseCapture();
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Cancel();
        var source = e.OriginalSource as DependencyObject;
        if (VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null
            || VisualTreeHelpers.FindAncestor<ButtonBase>(source) is not null
            || e.ClickCount >= 2)
            return;

        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(source);
        if (_canStartDrag is not null && !_canStartDrag(e, item))
            return;

        var modifiers = Keyboard.Modifiers;
        var isCtrl = (modifiers & ModifierKeys.Control) != 0;
        var isShift = (modifiers & ModifierKeys.Shift) != 0;

        // 点击列表空白处（非曲目行、非滚动条、非按钮）时，非 Ctrl/Shift 态清空当前选区，同时仍允许从此按住拖入曲目
        if (item is null && !isCtrl && !isShift) _listBox.UnselectAll();
        // Shift+单击沿用 WPF 原生连续范围选区
        if (isShift || _getItemCount() == 0) return;

        _dragPending = true;
        _isDragSelecting = false;
        _dragAdditive = isCtrl;
        _dragStartPoint = e.GetPosition(_listBox);
        _dragCurrentPoint = _dragStartPoint;
        _dragBlankAnchorIndex = -1;

        if (item is not null && _getRowIndex(item.DataContext) is { } rowIndex)
        {
            _dragAnchorIndex = rowIndex;
            _dragAnchorLocalY = e.GetPosition(item).Y;
        }
        else
        {
            _dragAnchorIndex = -1;
            _dragAnchorLocalY = 0;
        }

        if (isCtrl)
        {
            _dragBaselineSelection = new HashSet<int>();
            foreach (var selected in _listBox.SelectedItems)
                if (_getRowIndex(selected) is { } selectedIndex) _dragBaselineSelection.Add(selectedIndex);
        }
        else
        {
            _dragBaselineSelection = null;
        }
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragPending) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Cancel(); return; }

        var pos = e.GetPosition(_listBox);
        if (!_isDragSelecting)
        {
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _isDragSelecting = true;
            _listBox.Focus();
            _listBox.CaptureMouse();
            StartDragAutoScrollTimer();
        }

        _dragCurrentPoint = pos;
        UpdateDragSelectionAndAdorner();
        e.Handled = true;
    }

    private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragPending) return;
        var wasDragSelecting = _isDragSelecting;
        Cancel();
        // 真正发生过拖动框选时吞掉 MouseUp，防止 ListBoxItem 松手时把多选塌回单选
        if (wasDragSelecting) e.Handled = true;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragSelecting) Cancel();
    }

    private void StartDragAutoScrollTimer()
    {
        _scrollViewer ??= VisualTreeHelpers.FindVisualChild<ScrollViewer>(_listBox);
        if (_scrollViewer is null) return;

        if (_dragAutoScrollTimer is null)
        {
            _dragAutoScrollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
            _dragAutoScrollTimer.Tick += OnDragAutoScrollTick;
        }

        if (!_dragAutoScrollTimer.IsEnabled) _dragAutoScrollTimer.Start();
    }

    private void StopDragAutoScrollTimer()
    {
        if (_dragAutoScrollTimer is { IsEnabled: true }) _dragAutoScrollTimer.Stop();
    }

    private void OnDragAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_isDragSelecting || Mouse.LeftButton != MouseButtonState.Pressed) { Cancel(); return; }
        var sv = _scrollViewer ??= VisualTreeHelpers.FindVisualChild<ScrollViewer>(_listBox);
        if (sv is null) return;

        var (viewportTop, _, viewportBottom) = GetViewportBounds();
        if (viewportBottom <= viewportTop) return;

        var scrolled = false;
        if (_dragCurrentPoint.Y < viewportTop + DragAutoScrollZonePx && sv.VerticalOffset > 0)
        {
            if (sv.CanContentScroll) sv.LineUp();
            else sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - DragAutoScrollPixelStep));
            scrolled = true;
        }
        else if (_dragCurrentPoint.Y > viewportBottom - DragAutoScrollZonePx && sv.VerticalOffset < sv.ScrollableHeight)
        {
            if (sv.CanContentScroll) sv.LineDown();
            else sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, sv.VerticalOffset + DragAutoScrollPixelStep));
            scrolled = true;
        }

        if (scrolled)
        {
            _listBox.UpdateLayout();
            UpdateDragSelectionAndAdorner();
        }
    }

    private void UpdateDragSelectionAndAdorner()
    {
        var (viewportTop, viewportWidth, viewportBottom) = GetViewportBounds();
        if (viewportWidth <= 0 || viewportBottom <= viewportTop) return;

        var visibleRows = CollectVisibleRowBounds(viewportTop, viewportBottom);
        var startY = ResolveDragStartY(visibleRows, viewportTop, viewportBottom);

        var left = Math.Clamp(Math.Min(_dragStartPoint.X, _dragCurrentPoint.X), 0, viewportWidth);
        var right = Math.Clamp(Math.Max(_dragStartPoint.X, _dragCurrentPoint.X), 0, viewportWidth);
        var top = Math.Clamp(Math.Min(startY, _dragCurrentPoint.Y), viewportTop, viewportBottom);
        var bottom = Math.Clamp(Math.Max(startY, _dragCurrentPoint.Y), viewportTop, viewportBottom);
        var marquee = new Rect(left, top, Math.Max(1.0, right - left), Math.Max(1.0, bottom - top));

        ShowDragSelectionAdorner(marquee);
        ApplySelection(ComputeDragTargetIndices(visibleRows, startY, marquee));
    }

    private (double Top, double Width, double Bottom) GetViewportBounds()
    {
        // 全局 ScrollViewer 采用悬浮叠层滚动条，不再占用内容区宽度；
        // 对含表头行的自定义 ListBox（如歌单 QueueList），按内部 ScrollViewer 实际纵向区间裁剪选框与自动滚动区。
        var sv = _scrollViewer ??= VisualTreeHelpers.FindVisualChild<ScrollViewer>(_listBox);
        if (sv is not null && sv.ActualHeight > 0 && sv.IsDescendantOf(_listBox))
        {
            var top = Math.Max(0.0, sv.TransformToAncestor(_listBox).Transform(new Point(0, 0)).Y);
            var bottom = Math.Min(_listBox.ActualHeight, top + sv.ActualHeight);
            if (bottom > top)
                return (top, _listBox.ActualWidth, bottom);
        }
        return (0.0, _listBox.ActualWidth, _listBox.ActualHeight);
    }

    private List<(int Index, double Top, double Bottom)> CollectVisibleRowBounds(double viewportTop, double viewportBottom)
    {
        var count = _getItemCount();
        var rows = new List<(int Index, double Top, double Bottom)>(Math.Min(count, 64));
        for (var i = 0; i < count; i++)
        {
            var item = _getItemAt(i);
            if (_listBox.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container
                || container.ActualHeight <= 0 || !container.IsVisible
                || _getRowIndex(item) is not { } rowIndex)
                continue;

            var top = container.TransformToAncestor(_listBox).Transform(new Point(0, 0)).Y;
            var bottom = top + container.ActualHeight;
            if (bottom > viewportTop && top < viewportBottom)
                rows.Add((rowIndex, top, bottom));
        }

        rows.Sort((a, b) => a.Index.CompareTo(b.Index));
        return rows;
    }

    private double ResolveDragStartY(
        List<(int Index, double Top, double Bottom)> visibleRows, double viewportTop, double viewportBottom)
    {
        if (_dragAnchorIndex >= 0)
        {
            foreach (var row in visibleRows)
                if (row.Index == _dragAnchorIndex)
                    return row.Top + Math.Clamp(_dragAnchorLocalY, 0, Math.Max(0, row.Bottom - row.Top));

            return visibleRows.Count > 0
                ? (_dragAnchorIndex < visibleRows[0].Index ? viewportTop : viewportBottom)
                : _dragStartPoint.Y;
        }

        if (_dragBlankAnchorIndex >= 0 && visibleRows.Count > 0)
        {
            if (_dragBlankAnchorIndex < visibleRows[0].Index) return viewportTop;
            if (_dragBlankAnchorIndex > visibleRows[^1].Index) return viewportBottom;
        }
        return _dragStartPoint.Y;
    }

    private HashSet<int> ComputeDragTargetIndices(
        List<(int Index, double Top, double Bottom)> visibleRows, double startY, Rect marquee)
    {
        var target = _dragAdditive && _dragBaselineSelection is not null
            ? new HashSet<int>(_dragBaselineSelection)
            : new HashSet<int>();
        if (visibleRows.Count == 0) return target;

        if (_dragAnchorIndex >= 0)
        {
            var currentIndex = ResolveCurrentRowIndex(visibleRows, startY, _dragCurrentPoint.Y);
            for (var i = Math.Min(_dragAnchorIndex, currentIndex); i <= Math.Max(_dragAnchorIndex, currentIndex); i++)
                target.Add(i);
            return target;
        }

        // 从空白区或分碟标题起拖：只选中选框实际扫过的曲目区间，跨滚屏时沿用首次触达行做锚点
        var firstHit = -1;
        var lastHit = -1;
        foreach (var row in visibleRows)
        {
            if (row.Bottom > marquee.Top && row.Top < marquee.Bottom)
            {
                if (firstHit < 0) firstHit = row.Index;
                lastHit = row.Index;
            }
        }

        if (firstHit < 0) { _dragBlankAnchorIndex = -1; return target; }

        int rangeMin, rangeMax;
        if (_dragBlankAnchorIndex >= 0 && _dragBlankAnchorIndex < visibleRows[0].Index)
        {
            rangeMin = _dragBlankAnchorIndex;
            rangeMax = lastHit;
        }
        else if (_dragBlankAnchorIndex > visibleRows[^1].Index)
        {
            rangeMin = firstHit;
            rangeMax = _dragBlankAnchorIndex;
        }
        else
        {
            rangeMin = firstHit;
            rangeMax = lastHit;
            _dragBlankAnchorIndex = _dragCurrentPoint.Y < startY ? lastHit : firstHit;
        }

        for (var i = rangeMin; i <= rangeMax; i++) target.Add(i);
        return target;
    }

    private static int ResolveCurrentRowIndex(
        List<(int Index, double Top, double Bottom)> visibleRows, double startY, double currentY)
    {
        if (currentY <= visibleRows[0].Top) return visibleRows[0].Index;
        if (currentY >= visibleRows[^1].Bottom) return visibleRows[^1].Index;

        for (var i = 0; i < visibleRows.Count; i++)
        {
            var row = visibleRows[i];
            if (currentY >= row.Top && currentY <= row.Bottom) return row.Index;
            if (i + 1 < visibleRows.Count && currentY > row.Bottom && currentY < visibleRows[i + 1].Top)
                return currentY >= startY ? row.Index : visibleRows[i + 1].Index;
        }
        return visibleRows[^1].Index;
    }

    private void ApplySelection(HashSet<int> targetIndices)
    {
        var toRemove = new List<object>();
        var existing = new HashSet<int>();
        foreach (var item in _listBox.SelectedItems)
        {
            if (_getRowIndex(item) is { } idx)
            {
                if (targetIndices.Contains(idx)) existing.Add(idx);
                else toRemove.Add(item);
            }
        }

        foreach (var item in toRemove) _listBox.SelectedItems.Remove(item);

        var count = _getItemCount();
        for (var i = 0; i < count; i++)
        {
            var item = _getItemAt(i);
            if (_getRowIndex(item) is { } idx && targetIndices.Contains(idx) && !existing.Contains(idx))
                _listBox.SelectedItems.Add(item);
        }
    }

    private void ShowDragSelectionAdorner(Rect rect)
    {
        var layer = AdornerLayer.GetAdornerLayer(_listBox);
        if (layer is null) return;
        if (_dragSelectionAdorner is null)
        {
            _dragSelectionAdorner = new DragSelectionAdorner(_listBox);
            layer.Add(_dragSelectionAdorner);
        }
        _dragSelectionAdorner.Update(rect);
    }

    private void HideDragSelectionAdorner()
    {
        if (_dragSelectionAdorner is null) return;
        AdornerLayer.GetAdornerLayer(_listBox)?.Remove(_dragSelectionAdorner);
        _dragSelectionAdorner = null;
    }

    private sealed class DragSelectionAdorner : Adorner
    {
        private Rect _rect;

        public DragSelectionAdorner(UIElement adornedElement) : base(adornedElement)
        {
            IsHitTestVisible = false;
        }

        public void Update(Rect rect)
        {
            if (_rect == rect) return;
            _rect = rect;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (_rect.Width <= 0 || _rect.Height <= 0) return;

            var accent = Application.Current?.TryFindResource("AccentPrimary") as SolidColorBrush;
            var baseColor = accent?.Color ?? Color.FromRgb(0xA9, 0x8C, 0xFF);
            var fillBrush = new SolidColorBrush(Color.FromArgb(40, baseColor.R, baseColor.G, baseColor.B));
            fillBrush.Freeze();
            var borderBrush = new SolidColorBrush(Color.FromArgb(200, baseColor.R, baseColor.G, baseColor.B));
            borderBrush.Freeze();
            var pen = new Pen(borderBrush, 1.0);
            pen.Freeze();

            // 半像素对齐让 1px 选框边框在 100% DPI 下也清晰锐利
            var aligned = new Rect(
                Math.Floor(_rect.X) + 0.5,
                Math.Floor(_rect.Y) + 0.5,
                Math.Max(1.0, Math.Floor(_rect.Width) - 1.0),
                Math.Max(1.0, Math.Floor(_rect.Height) - 1.0));
            drawingContext.DrawRectangle(fillBrush, pen, aligned);
        }
    }
}
