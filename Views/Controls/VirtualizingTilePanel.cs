using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DPlayer.Views.Controls;

/// <summary>
/// 定宽定高卡片网格虚拟化面板（替换 WrapPanel）：
/// 仅实例化可见行 + 上下各 1 行缓冲容器，支持 Recycling 回收、像素级平滑滚轮滚动、
/// MakeVisible 方向键滚入视口以及 BringIndexIntoView 索引定位。
/// </summary>
public sealed class VirtualizingTilePanel : VirtualizingPanel, IScrollInfo
{
    private const double DefaultTileWidth = 156.0;
    private const double DefaultTileHeight = 196.0;
    private const double WheelStepPx = 64.0;
    private const double LineStepPx = 48.0;

    public static readonly DependencyProperty TileWidthProperty =
        DependencyProperty.Register(
            nameof(TileWidth), typeof(double), typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(DefaultTileWidth,
                FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange),
            IsValidTileDimension);

    public static readonly DependencyProperty TileHeightProperty =
        DependencyProperty.Register(
            nameof(TileHeight), typeof(double), typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(DefaultTileHeight,
                FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange),
            IsValidTileDimension);

    private Size _extent;
    private Size _viewport;
    private Point _offset;
    private int _columns = 1;

    public double TileWidth { get => (double)GetValue(TileWidthProperty); set => SetValue(TileWidthProperty, value); }
    public double TileHeight { get => (double)GetValue(TileHeightProperty); set => SetValue(TileHeightProperty, value); }
    internal int Columns => _columns;

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    private static bool IsValidTileDimension(object value)
        => value is double d && double.IsFinite(d) && d > 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        // WPF 要求在访问 ItemContainerGenerator 前先触及 InternalChildren。
        var children = InternalChildren;
        var itemCount = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        var tileWidth = TileWidth;
        var tileHeight = TileHeight;

        var viewportWidth = double.IsFinite(availableSize.Width) && availableSize.Width > 0
            ? availableSize.Width
            : (_viewport.Width > 0 ? _viewport.Width : tileWidth);
        var viewportHeight = double.IsFinite(availableSize.Height) && availableSize.Height > 0
            ? availableSize.Height
            : (_viewport.Height > 0 ? _viewport.Height : tileHeight);

        var columns = Math.Max(1, (int)(viewportWidth / tileWidth));
        _columns = columns;

        var rowCount = itemCount == 0 ? 0 : (itemCount + columns - 1) / columns;
        var extent = new Size(viewportWidth, rowCount * tileHeight);
        UpdateScrollInfo(extent, new Size(viewportWidth, viewportHeight));

        var (firstIndex, lastIndex) = ComputeRealizedRange(itemCount, columns, rowCount, tileHeight, viewportHeight);
        CleanupItems(firstIndex, lastIndex);

        if (firstIndex >= 0 && lastIndex >= firstIndex && ItemContainerGenerator is { } generator)
        {
            var startPos = generator.GeneratorPositionFromIndex(firstIndex);
            var childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;
            var cellSize = new Size(tileWidth, tileHeight);

            using (generator.StartAt(startPos, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
            {
                for (var itemIndex = firstIndex; itemIndex <= lastIndex; itemIndex++, childIndex++)
                {
                    if (generator.GenerateNext(out var newlyRealized) is not UIElement child)
                        continue;

                    var needsInsert = childIndex >= children.Count || !ReferenceEquals(children[childIndex], child);
                    if (needsInsert)
                    {
                        if (childIndex >= children.Count)
                            AddInternalChild(child);
                        else
                            InsertInternalChild(childIndex, child);
                    }

                    // 回收池复用的容器 GenerateNext 可能返回 newlyRealized=false，重新插入时也必须 PrepareItemContainer。
                    if (newlyRealized || needsInsert)
                        generator.PrepareItemContainer(child);

                    child.Measure(cellSize);
                }
            }

            // 仍留存的焦点项（如滚出视口时保留）也需完成 Measure。
            for (var i = 0; i < children.Count; i++)
            {
                if (!children[i].IsMeasureValid)
                    children[i].Measure(cellSize);
            }
        }

        return new Size(
            double.IsFinite(availableSize.Width) ? availableSize.Width : Math.Min(columns * tileWidth, viewportWidth),
            double.IsFinite(availableSize.Height) ? availableSize.Height : extent.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var tileWidth = TileWidth;
        var tileHeight = TileHeight;
        var columns = Math.Max(1, (int)(finalSize.Width / tileWidth));
        _columns = columns;

        var itemCount = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        var rowCount = itemCount == 0 ? 0 : (itemCount + columns - 1) / columns;
        UpdateScrollInfo(new Size(finalSize.Width, rowCount * tileHeight), finalSize);

        var generator = ItemContainerGenerator;
        var children = InternalChildren;
        if (generator is not null)
        {
            for (var i = 0; i < children.Count; i++)
            {
                var itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
                if (itemIndex < 0)
                    continue;

                var row = itemIndex / columns;
                var col = itemIndex % columns;
                children[i].Arrange(new Rect(col * tileWidth - _offset.X, row * tileHeight - _offset.Y, tileWidth, tileHeight));
            }
        }

        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        if (args.Action is NotifyCollectionChangedAction.Remove
                or NotifyCollectionChangedAction.Replace
                or NotifyCollectionChangedAction.Move
            && args.ItemUICount > 0
            && args.Position.Index >= 0
            && args.Position.Index + args.ItemUICount <= InternalChildren.Count)
        {
            RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
        }

        base.OnItemsChanged(sender, args);

        if (args.Action == NotifyCollectionChangedAction.Reset)
        {
            if (Math.Abs(_offset.Y) >= 0.001)
            {
                _offset.Y = 0;
                ScrollOwner?.InvalidateScrollInfo();
                InvalidateMeasure();
            }
            return;
        }

        var maxOffsetY = ComputeMaxVerticalOffset();
        if (_offset.Y > maxOffsetY + 0.001)
        {
            _offset.Y = maxOffsetY;
            ScrollOwner?.InvalidateScrollInfo();
            InvalidateMeasure();
        }
    }

    private double ComputeMaxVerticalOffset()
    {
        var itemCount = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        var columns = Math.Max(1, _columns);
        var rowCount = itemCount == 0 ? 0 : (itemCount + columns - 1) / columns;
        return Math.Max(0, rowCount * TileHeight - _viewport.Height);
    }

    protected override void BringIndexIntoView(int index)
    {
        var itemCount = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        if (index < 0 || index >= itemCount || _columns <= 0)
            return;

        var itemTop = (index / _columns) * TileHeight;
        var itemBottom = itemTop + TileHeight;
        var targetOffset = _offset.Y;
        if (itemTop < targetOffset)
            targetOffset = itemTop;
        else if (_viewport.Height > 0 && itemBottom > targetOffset + _viewport.Height)
            targetOffset = itemBottom - _viewport.Height;

        SetVerticalOffset(targetOffset);
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is null || ReferenceEquals(visual, this))
            return rectangle;

        var itemContainer = FindDirectChild(visual);
        if (itemContainer is not null && ItemContainerGenerator is { } generator && _columns > 0)
        {
            var childIndex = InternalChildren.IndexOf(itemContainer);
            var itemIndex = childIndex >= 0
                ? generator.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0))
                : -1;
            if (itemIndex >= 0)
            {
                var tileWidth = TileWidth;
                var tileHeight = TileHeight;
                var itemTop = (itemIndex / _columns) * tileHeight;
                var itemBottom = itemTop + tileHeight;

                var newOffsetY = _offset.Y;
                if (itemTop < newOffsetY)
                    newOffsetY = itemTop;
                else if (_viewport.Height > 0 && itemBottom > newOffsetY + _viewport.Height)
                    newOffsetY = itemBottom - _viewport.Height;

                SetVerticalOffset(newOffsetY);
                return new Rect((itemIndex % _columns) * tileWidth - _offset.X, itemTop - _offset.Y, tileWidth, tileHeight);
            }
        }

        if (IsAncestorOf(visual))
        {
            var bounds = visual.TransformToAncestor(this).TransformBounds(rectangle);
            var newOffsetY = _offset.Y;
            if (bounds.Top < 0)
                newOffsetY += bounds.Top;
            else if (_viewport.Height > 0 && bounds.Bottom > _viewport.Height)
                newOffsetY += bounds.Bottom - _viewport.Height;

            SetVerticalOffset(newOffsetY);
        }

        return rectangle;
    }

    public void LineUp() => SetVerticalOffset(_offset.Y - LineStepPx);
    public void LineDown() => SetVerticalOffset(_offset.Y + LineStepPx);
    public void LineLeft() => SetHorizontalOffset(_offset.X - LineStepPx);
    public void LineRight() => SetHorizontalOffset(_offset.X + LineStepPx);
    public void PageUp() => SetVerticalOffset(_offset.Y - Math.Max(TileHeight, _viewport.Height));
    public void PageDown() => SetVerticalOffset(_offset.Y + Math.Max(TileHeight, _viewport.Height));
    public void PageLeft() => SetHorizontalOffset(_offset.X - _viewport.Width);
    public void PageRight() => SetHorizontalOffset(_offset.X + _viewport.Width);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - WheelStepPx);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + WheelStepPx);
    public void MouseWheelLeft() => SetHorizontalOffset(_offset.X - WheelStepPx);
    public void MouseWheelRight() => SetHorizontalOffset(_offset.X + WheelStepPx);

    public void SetHorizontalOffset(double offset)
    {
        var clamped = Math.Clamp(offset, 0, Math.Max(0, _extent.Width - _viewport.Width));
        if (Math.Abs(clamped - _offset.X) < 0.001) return;
        _offset.X = clamped;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateArrange();
    }

    public void SetVerticalOffset(double offset)
    {
        var clamped = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (Math.Abs(clamped - _offset.Y) < 0.001) return;
        _offset.Y = clamped;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    private (int FirstIndex, int LastIndex) ComputeRealizedRange(
        int itemCount, int columns, int rowCount, double tileHeight, double viewportHeight)
    {
        if (itemCount == 0 || rowCount == 0 || viewportHeight <= 0)
            return (-1, -1);

        var firstVisibleRow = Math.Max(0, (int)Math.Floor(_offset.Y / tileHeight));
        var lastVisibleRow = Math.Min(rowCount - 1, (int)Math.Floor((_offset.Y + viewportHeight - 0.001) / tileHeight));

        // 上下各预留 1 行缓冲，确保键盘方向键跨行导航始终有目标容器可命中。
        var firstRow = Math.Max(0, firstVisibleRow - 1);
        var lastRow = Math.Min(rowCount - 1, lastVisibleRow + 1);
        return (firstRow * columns, Math.Min(itemCount - 1, (lastRow + 1) * columns - 1));
    }

    private void CleanupItems(int minDesiredIndex, int maxDesiredIndex)
    {
        if (ItemContainerGenerator is not { } generator)
            return;

        var recyclingGen = generator as IRecyclingItemContainerGenerator;
        var children = InternalChildren;

        for (var i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            var itemIndex = generator.IndexFromGeneratorPosition(position);

            if (itemIndex < 0)
            {
                RemoveInternalChildRange(i, 1);
                continue;
            }

            if (minDesiredIndex >= 0 && itemIndex >= minDesiredIndex && itemIndex <= maxDesiredIndex)
                continue;

            // 保留当前持有键盘焦点的容器，防止滚动期间键盘方向键失去焦点锚点。
            if (children[i].IsKeyboardFocusWithin)
                continue;

            if (recyclingGen is not null)
                recyclingGen.Recycle(position, 1);
            else
                generator.Remove(position, 1);

            RemoveInternalChildRange(i, 1);
        }
    }

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        var changed = false;
        if (extent != _extent) { _extent = extent; changed = true; }
        if (viewport != _viewport) { _viewport = viewport; changed = true; }

        var clampedY = Math.Clamp(_offset.Y, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (Math.Abs(clampedY - _offset.Y) >= 0.001) { _offset.Y = clampedY; changed = true; }

        var clampedX = Math.Clamp(_offset.X, 0, Math.Max(0, _extent.Width - _viewport.Width));
        if (Math.Abs(clampedX - _offset.X) >= 0.001) { _offset.X = clampedX; changed = true; }

        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    private UIElement? FindDirectChild(DependencyObject descendant)
    {
        var current = descendant;
        while (current is not null && !ReferenceEquals(current, this))
        {
            var parent = VisualTreeHelper.GetParent(current);
            if (ReferenceEquals(parent, this))
                return current as UIElement;
            current = parent;
        }
        return null;
    }
}
