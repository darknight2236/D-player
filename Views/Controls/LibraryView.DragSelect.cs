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
/// 专辑详情页曲目列表的左键按住拖动多选（支持框选视觉反馈、跨多碟分组与边缘自动滚动）。
/// </summary>
public partial class LibraryView
{
    private const double DragAutoScrollZonePx = 24.0;
    private const double DragAutoScrollPixelStep = 18.0;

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
    private ScrollViewer? _albumTracksScrollViewer;

    private void AlbumTracksList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EndDragSelect();

        var source = e.OriginalSource as DependencyObject;
        if (VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null)
            return;

        // 双击交由 MouseDoubleClick 播放曲目，绝不进入拖动框选
        if (e.ClickCount >= 2)
            return;

        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(source);
        var modifiers = Keyboard.Modifiers;
        var isCtrl = (modifiers & ModifierKeys.Control) != 0;
        var isShift = (modifiers & ModifierKeys.Shift) != 0;

        // 点击列表空白处（非曲目行、非滚动条）时，非 Ctrl 态清空当前选区，同时仍允许从此按住拖入曲目
        if (item is null && !isCtrl && !isShift)
            AlbumTracksList.UnselectAll();

        // Shift+单击沿用 WPF 原生连续范围选区
        if (isShift || _albumTrackRows.Count == 0)
            return;

        _dragPending = true;
        _isDragSelecting = false;
        _dragAdditive = isCtrl;
        _dragStartPoint = e.GetPosition(AlbumTracksList);
        _dragCurrentPoint = _dragStartPoint;
        _dragBlankAnchorIndex = -1;

        if (item?.DataContext is LibraryAlbumTrackRow row)
        {
            _dragAnchorIndex = row.Index;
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
            foreach (var selected in AlbumTracksList.SelectedItems)
            {
                if (selected is LibraryAlbumTrackRow selectedRow)
                    _dragBaselineSelection.Add(selectedRow.Index);
            }
        }
        else
        {
            _dragBaselineSelection = null;
        }
    }

    private void AlbumTracksList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragPending)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDragSelect();
            return;
        }

        var pos = e.GetPosition(AlbumTracksList);
        if (!_isDragSelecting)
        {
            var dx = Math.Abs(pos.X - _dragStartPoint.X);
            var dy = Math.Abs(pos.Y - _dragStartPoint.Y);
            if (dx < SystemParameters.MinimumHorizontalDragDistance &&
                dy < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _isDragSelecting = true;
            AlbumTracksList.Focus();
            AlbumTracksList.CaptureMouse();
            StartDragAutoScrollTimer();
        }

        _dragCurrentPoint = pos;
        UpdateDragSelectionAndAdorner();
        e.Handled = true;
    }

    private void AlbumTracksList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragPending)
            return;

        var wasDragSelecting = _isDragSelecting;
        EndDragSelect();

        // 真正发生过拖动框选时吞掉 MouseUp，防止 ListBoxItem 松手时把多选塌回单选
        if (wasDragSelecting)
            e.Handled = true;
    }

    private void AlbumTracksList_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragSelecting)
            EndDragSelect();
    }

    private void EndDragSelect()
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

        if (AlbumTracksList.IsMouseCaptured)
            AlbumTracksList.ReleaseMouseCapture();
    }

    private void StartDragAutoScrollTimer()
    {
        _albumTracksScrollViewer ??= FindVisualChild<ScrollViewer>(AlbumTracksList);
        if (_albumTracksScrollViewer is null)
            return;

        if (_dragAutoScrollTimer is null)
        {
            _dragAutoScrollTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(30),
            };
            _dragAutoScrollTimer.Tick += OnDragAutoScrollTick;
        }

        if (!_dragAutoScrollTimer.IsEnabled)
            _dragAutoScrollTimer.Start();
    }

    private void StopDragAutoScrollTimer()
    {
        if (_dragAutoScrollTimer is { IsEnabled: true })
            _dragAutoScrollTimer.Stop();
    }

    private void OnDragAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_isDragSelecting || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            EndDragSelect();
            return;
        }

        var sv = _albumTracksScrollViewer ??= FindVisualChild<ScrollViewer>(AlbumTracksList);
        if (sv is null)
            return;

        var (_, viewportHeight) = GetAlbumTracksViewportSize();
        if (viewportHeight <= 0)
            return;

        var scrolled = false;
        if (_dragCurrentPoint.Y < DragAutoScrollZonePx && sv.VerticalOffset > 0)
        {
            if (sv.CanContentScroll)
                sv.LineUp();
            else
                sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - DragAutoScrollPixelStep));
            scrolled = true;
        }
        else if (_dragCurrentPoint.Y > viewportHeight - DragAutoScrollZonePx && sv.VerticalOffset < sv.ScrollableHeight)
        {
            if (sv.CanContentScroll)
                sv.LineDown();
            else
                sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, sv.VerticalOffset + DragAutoScrollPixelStep));
            scrolled = true;
        }

        if (scrolled)
        {
            AlbumTracksList.UpdateLayout();
            UpdateDragSelectionAndAdorner();
        }
    }

    private void UpdateDragSelectionAndAdorner()
    {
        var (viewportWidth, viewportHeight) = GetAlbumTracksViewportSize();
        if (viewportWidth <= 0 || viewportHeight <= 0)
            return;

        var visibleRows = CollectVisibleAlbumRowBounds(viewportHeight);
        var startY = ResolveDragStartY(visibleRows, viewportHeight);

        var left = Math.Clamp(Math.Min(_dragStartPoint.X, _dragCurrentPoint.X), 0, viewportWidth);
        var right = Math.Clamp(Math.Max(_dragStartPoint.X, _dragCurrentPoint.X), 0, viewportWidth);
        var top = Math.Clamp(Math.Min(startY, _dragCurrentPoint.Y), 0, viewportHeight);
        var bottom = Math.Clamp(Math.Max(startY, _dragCurrentPoint.Y), 0, viewportHeight);
        var marquee = new Rect(left, top, Math.Max(1.0, right - left), Math.Max(1.0, bottom - top));

        ShowDragSelectionAdorner(marquee);

        var targetIndices = ComputeDragTargetIndices(visibleRows, startY, marquee);
        ApplyAlbumTrackSelection(targetIndices);
    }

    private (double Width, double Height) GetAlbumTracksViewportSize()
    {
        var sv = _albumTracksScrollViewer ??= FindVisualChild<ScrollViewer>(AlbumTracksList);
        if (sv is not null && sv.ViewportWidth > 0 && sv.ViewportHeight > 0)
        {
            var width = sv.ComputedVerticalScrollBarVisibility == Visibility.Visible
                ? Math.Max(0, AlbumTracksList.ActualWidth - SystemParameters.VerticalScrollBarWidth)
                : AlbumTracksList.ActualWidth;
            return (width, AlbumTracksList.ActualHeight);
        }

        return (AlbumTracksList.ActualWidth, AlbumTracksList.ActualHeight);
    }

    private List<(int Index, double Top, double Bottom)> CollectVisibleAlbumRowBounds(double viewportHeight)
    {
        var rows = new List<(int Index, double Top, double Bottom)>(_albumTrackRows.Count);
        foreach (var row in _albumTrackRows)
        {
            if (AlbumTracksList.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem container)
                continue;
            if (container.ActualHeight <= 0 || !container.IsVisible)
                continue;

            var topLeft = container.TransformToAncestor(AlbumTracksList).Transform(new Point(0, 0));
            var top = topLeft.Y;
            var bottom = top + container.ActualHeight;
            if (bottom <= 0 || top >= viewportHeight)
                continue;

            rows.Add((row.Index, top, bottom));
        }

        rows.Sort((a, b) => a.Index.CompareTo(b.Index));
        return rows;
    }

    private double ResolveDragStartY(
        List<(int Index, double Top, double Bottom)> visibleRows,
        double viewportHeight)
    {
        if (_dragAnchorIndex >= 0)
        {
            foreach (var row in visibleRows)
            {
                if (row.Index == _dragAnchorIndex)
                    return row.Top + Math.Clamp(_dragAnchorLocalY, 0, Math.Max(0, row.Bottom - row.Top));
            }

            if (visibleRows.Count > 0)
                return _dragAnchorIndex < visibleRows[0].Index ? 0.0 : viewportHeight;

            return _dragStartPoint.Y;
        }

        if (_dragBlankAnchorIndex >= 0 && visibleRows.Count > 0)
        {
            if (_dragBlankAnchorIndex < visibleRows[0].Index)
                return 0.0;
            if (_dragBlankAnchorIndex > visibleRows[^1].Index)
                return viewportHeight;
        }

        return _dragStartPoint.Y;
    }

    private HashSet<int> ComputeDragTargetIndices(
        List<(int Index, double Top, double Bottom)> visibleRows,
        double startY,
        Rect marquee)
    {
        var target = _dragAdditive && _dragBaselineSelection is not null
            ? new HashSet<int>(_dragBaselineSelection)
            : new HashSet<int>();

        if (visibleRows.Count == 0)
            return target;

        if (_dragAnchorIndex >= 0)
        {
            var currentIndex = ResolveCurrentRowIndex(visibleRows, startY, _dragCurrentPoint.Y);
            var min = Math.Min(_dragAnchorIndex, currentIndex);
            var max = Math.Max(_dragAnchorIndex, currentIndex);
            for (var i = min; i <= max; i++)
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

        if (firstHit < 0)
        {
            _dragBlankAnchorIndex = -1;
            return target;
        }

        var firstVisible = visibleRows[0].Index;
        var lastVisible = visibleRows[^1].Index;
        int rangeMin;
        int rangeMax;
        if (_dragBlankAnchorIndex >= 0 && _dragBlankAnchorIndex < firstVisible)
        {
            rangeMin = _dragBlankAnchorIndex;
            rangeMax = lastHit;
        }
        else if (_dragBlankAnchorIndex > lastVisible)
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

        for (var i = rangeMin; i <= rangeMax; i++)
            target.Add(i);

        return target;
    }

    private static int ResolveCurrentRowIndex(
        List<(int Index, double Top, double Bottom)> visibleRows,
        double startY,
        double currentY)
    {
        if (currentY <= visibleRows[0].Top)
            return visibleRows[0].Index;

        if (currentY >= visibleRows[^1].Bottom)
            return visibleRows[^1].Index;

        for (var i = 0; i < visibleRows.Count; i++)
        {
            var row = visibleRows[i];
            if (currentY >= row.Top && currentY <= row.Bottom)
                return row.Index;

            if (i + 1 < visibleRows.Count && currentY > row.Bottom && currentY < visibleRows[i + 1].Top)
                return currentY >= startY ? row.Index : visibleRows[i + 1].Index;
        }

        return visibleRows[^1].Index;
    }

    private void ApplyAlbumTrackSelection(HashSet<int> targetIndices)
    {
        var toRemove = new List<LibraryAlbumTrackRow>();
        var existing = new HashSet<int>();
        foreach (var item in AlbumTracksList.SelectedItems)
        {
            if (item is LibraryAlbumTrackRow row)
            {
                if (targetIndices.Contains(row.Index))
                    existing.Add(row.Index);
                else
                    toRemove.Add(row);
            }
        }

        foreach (var row in toRemove)
            AlbumTracksList.SelectedItems.Remove(row);

        foreach (var row in _albumTrackRows)
        {
            if (targetIndices.Contains(row.Index) && !existing.Contains(row.Index))
                AlbumTracksList.SelectedItems.Add(row);
        }
    }

    private void ShowDragSelectionAdorner(Rect rect)
    {
        var layer = AdornerLayer.GetAdornerLayer(AlbumTracksList);
        if (layer is null)
            return;

        if (_dragSelectionAdorner is null)
        {
            _dragSelectionAdorner = new DragSelectionAdorner(AlbumTracksList);
            layer.Add(_dragSelectionAdorner);
        }

        _dragSelectionAdorner.Update(rect);
    }

    private void HideDragSelectionAdorner()
    {
        if (_dragSelectionAdorner is null)
            return;

        var layer = AdornerLayer.GetAdornerLayer(AlbumTracksList);
        layer?.Remove(_dragSelectionAdorner);
        _dragSelectionAdorner = null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;

            if (FindVisualChild<T>(child) is { } nested)
                return nested;
        }

        return null;
    }

    private sealed class DragSelectionAdorner : Adorner
    {
        private readonly Brush _fill;
        private readonly Pen _pen;
        private Rect _rect;

        public DragSelectionAdorner(UIElement adornedElement) : base(adornedElement)
        {
            IsHitTestVisible = false;

            var accent = Application.Current?.TryFindResource("AccentPrimary") as SolidColorBrush;
            var baseColor = accent?.Color ?? Color.FromRgb(0x9A, 0x6B, 0xFF);

            var fillBrush = new SolidColorBrush(Color.FromArgb(40, baseColor.R, baseColor.G, baseColor.B));
            fillBrush.Freeze();
            _fill = fillBrush;

            var borderBrush = new SolidColorBrush(Color.FromArgb(200, baseColor.R, baseColor.G, baseColor.B));
            borderBrush.Freeze();
            _pen = new Pen(borderBrush, 1.0);
            _pen.Freeze();
        }

        public void Update(Rect rect)
        {
            if (_rect == rect)
                return;

            _rect = rect;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (_rect.Width <= 0 || _rect.Height <= 0)
                return;

            // 半像素对齐让 1px 选框边框在 100% DPI 下也清晰锐利
            var aligned = new Rect(
                Math.Floor(_rect.X) + 0.5,
                Math.Floor(_rect.Y) + 0.5,
                Math.Max(1.0, Math.Floor(_rect.Width) - 1.0),
                Math.Max(1.0, Math.Floor(_rect.Height) - 1.0));
            drawingContext.DrawRectangle(_fill, _pen, aligned);
        }
    }
}
