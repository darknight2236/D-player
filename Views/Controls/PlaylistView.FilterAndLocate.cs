using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DPlayer.Models;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlaylistView 的 A1 + A2 宽窄自适应过滤条与跨页定位脉冲高亮分部（Phase 48）。
/// </summary>
public partial class PlaylistView
{
    private const double FilterAnimationDurationMs = 150.0;
    private const double FallbackEditSmartRuleWidth = 90.0;

    private bool _useInlineFilter;
    private bool _hasComputedFilterMode;
    private bool _lastExpandedVisualState;
    private bool _lastInlineVisualState;
    private bool _inlineFilterVisible;
    private bool _slideDownFilterVisible;
    private double _lastToolbarActualWidth;
    private double _cachedEditSmartRuleWidth;

    /// <summary>展开并聚焦当前生效的过滤输入框（内联或滑出），全选已有文本。</summary>
    public void FocusFilter()
    {
        if (_vm is null)
            return;

        _vm.ExpandFilterBox();
        if (!_lastExpandedVisualState)
            UpdateFilterResponsiveLayout(forceAnimate: false);

        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (_vm?.IsFilterBoxExpanded != true)
                    return;

                var targetBox = _useInlineFilter ? InlineFilterTextBox : SlideDownFilterTextBox;
                targetBox.Focus();
                Keyboard.Focus(targetBox);
                targetBox.SelectAll();
            }));
    }

    /// <summary>响应 Esc / 内嵌 × 按钮的两段式清空或收起过滤栏。</summary>
    public void ClearOrCloseFilterFromShortcut()
    {
        if (_vm is null)
            return;

        bool stillExpanded = _vm.ClearOrCollapseFilter();
        UpdateFilterResponsiveLayout(forceAnimate: false);

        if (stillExpanded)
        {
            var targetBox = _useInlineFilter ? InlineFilterTextBox : SlideDownFilterTextBox;
            targetBox.Focus();
            Keyboard.Focus(targetBox);
        }
        else
        {
            QueueList.Focus();
            Keyboard.Focus(QueueList);
        }
    }

    /// <summary>将真实队列下标映射为当前投影行，滚入视口并播放柔和双脉冲边框高亮。</summary>
    public void ScrollAndFlashQueueTrack(int queueIndex)
    {
        if (_vm is null)
            return;

        int displayIndex = _vm.MapQueueIndexToDisplayIndex(queueIndex);
        if (displayIndex < 0 || displayIndex >= _vm.DisplayTracks.Count)
            return;

        LocateHighlightAnimator.ScrollAndPulseListBoxIndex(QueueList, displayIndex);
    }

    private void ToolbarGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _lastToolbarActualWidth = e.NewSize.Width;
        UpdateFilterResponsiveLayout(forceAnimate: false);
    }

    private void ToggleFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;

        if (_vm.IsFilterBoxExpanded && !_useInlineFilter)
        {
            _vm.ClearAndCollapseFilter();
            UpdateFilterResponsiveLayout(forceAnimate: false);
            QueueList.Focus();
            Keyboard.Focus(QueueList);
            return;
        }

        FocusFilter();
    }

    private void FilterClearButton_Click(object sender, RoutedEventArgs e)
        => ClearOrCloseFilterFromShortcut();

    private void ClearFilterEmptyStateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;

        _vm.ClearAndCollapseFilter();
        UpdateFilterResponsiveLayout(forceAnimate: false);
        QueueList.Focus();
        Keyboard.Focus(QueueList);
    }

    private void FilterTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        if (e.IsRepeat)
        {
            e.Handled = true;
            return;
        }

        ClearOrCloseFilterFromShortcut();
        e.Handled = true;
    }

    private void UpdateFilterResponsiveLayout(bool forceAnimate)
    {
        double toolbarWidth = ToolbarGrid.ActualWidth > 0
            ? ToolbarGrid.ActualWidth
            : _lastToolbarActualWidth;

        bool isSmart = _vm?.IsSmartPlaylist == true;
        double leftExpandedRequiredWidth = GetExpandedToolbarThreshold(isSmart, GetToolbarItems());
        double rightAuxiliaryWidth = MeasureRightAuxiliaryWidth();

        // 仅依据整体 ToolbarGrid.ActualWidth 与静态展开需求宽度判定，避免内联展开导致振荡死循环。
        bool useInline = PlaylistFilterMatcher.ShouldUseInlineFilter(
            toolbarWidth,
            leftExpandedRequiredWidth,
            rightAuxiliaryWidth);

        bool isExpanded = _vm?.IsFilterBoxExpanded == true;
        bool modeFlipped = _hasComputedFilterMode && useInline != _useInlineFilter;

        bool hadInlineFocus = InlineFilterTextBox.IsKeyboardFocusWithin;
        bool hadSlideFocus = SlideDownFilterTextBox.IsKeyboardFocusWithin;
        bool shouldMigrateFocus = isExpanded && modeFlipped && (
            (useInline && hadSlideFocus) ||
            (!useInline && hadInlineFocus));

        int savedCaretIndex = 0;
        int savedSelectionLength = 0;
        if (shouldMigrateFocus)
        {
            var sourceBox = hadInlineFocus ? InlineFilterTextBox : SlideDownFilterTextBox;
            savedCaretIndex = sourceBox.CaretIndex;
            savedSelectionLength = sourceBox.SelectionLength;
        }

        _useInlineFilter = useInline;
        _hasComputedFilterMode = true;

        bool showInline = isExpanded && useInline;
        bool showSlideDown = isExpanded && !useInline;
        bool animateTransition = forceAnimate
            || showInline != _lastInlineVisualState
            || (isExpanded != _lastExpandedVisualState && (showInline || showSlideDown));

        ApplyInlineFilterState(showInline, animateTransition && showInline && !_lastInlineVisualState);
        ApplySlideDownFilterState(showSlideDown, animateTransition && showSlideDown && (!(_lastExpandedVisualState && !_lastInlineVisualState)));
        ApplyToggleFilterButtonState(isExpanded, useInline);

        _lastExpandedVisualState = isExpanded;
        _lastInlineVisualState = showInline;

        if (shouldMigrateFocus)
        {
            var targetBox = useInline ? InlineFilterTextBox : SlideDownFilterTextBox;
            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() =>
                {
                    if (_vm?.IsFilterBoxExpanded != true || _useInlineFilter != useInline)
                        return;

                    targetBox.Focus();
                    Keyboard.Focus(targetBox);
                    int maxLen = targetBox.Text?.Length ?? 0;
                    int caret = Math.Clamp(savedCaretIndex, 0, maxLen);
                    int selLen = Math.Clamp(savedSelectionLength, 0, maxLen - caret);
                    targetBox.Select(caret, selLen);
                }));
        }
    }

    private void ApplyInlineFilterState(bool visible, bool animate)
    {
        if (!animate && visible == _inlineFilterVisible)
            return;

        _inlineFilterVisible = visible;
        InlineFilterBorder.BeginAnimation(FrameworkElement.WidthProperty, null);
        InlineFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);

        if (!visible)
        {
            InlineFilterBorder.Visibility = Visibility.Collapsed;
            InlineFilterBorder.Width = PlaylistFilterMatcher.InlineFilterBoxWidth;
            InlineFilterBorder.Opacity = 1.0;
            return;
        }

        InlineFilterBorder.Visibility = Visibility.Visible;
        InlineFilterBorder.Width = PlaylistFilterMatcher.InlineFilterBoxWidth;
        InlineFilterBorder.Opacity = 1.0;

        if (!animate || !IsLoaded)
            return;

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(FilterAnimationDurationMs);
        InlineFilterBorder.BeginAnimation(
            FrameworkElement.WidthProperty,
            new DoubleAnimation(0, PlaylistFilterMatcher.InlineFilterBoxWidth, duration) { EasingFunction = easing });
        InlineFilterBorder.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = easing });
    }

    private void ApplySlideDownFilterState(bool visible, bool animate)
    {
        if (!animate && visible == _slideDownFilterVisible)
            return;

        _slideDownFilterVisible = visible;
        SlideDownFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
        var translate = SlideDownFilterBorder.RenderTransform as TranslateTransform;
        translate?.BeginAnimation(TranslateTransform.YProperty, null);

        if (!visible)
        {
            SlideDownFilterBorder.Visibility = Visibility.Collapsed;
            SlideDownFilterBorder.Opacity = 1.0;
            if (translate is not null)
                translate.Y = 0;
            return;
        }

        SlideDownFilterBorder.Visibility = Visibility.Visible;
        SlideDownFilterBorder.Opacity = 1.0;
        if (translate is not null)
            translate.Y = 0;

        if (!animate || !IsLoaded)
            return;

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(FilterAnimationDurationMs);
        SlideDownFilterBorder.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = easing });
        translate?.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(-8, 0, duration) { EasingFunction = easing });
    }

    private void ApplyToggleFilterButtonState(bool isExpanded, bool useInline)
    {
        if (isExpanded && useInline)
        {
            ToggleFilterButton.Visibility = Visibility.Collapsed;
            return;
        }

        ToggleFilterButton.Visibility = Visibility.Visible;
        if (isExpanded)
        {
            ToggleFilterIcon.SetResourceReference(Shape.StrokeProperty, "AccentPrimary");
            ToggleFilterButton.ToolTip = "清空并收起过滤";
        }
        else
        {
            ToggleFilterIcon.SetResourceReference(Shape.StrokeProperty, "ForegroundSecondary");
            ToggleFilterButton.ToolTip = "在歌单中搜索过滤 (Ctrl+F)";
        }
    }

    private double MeasureRightAuxiliaryWidth()
    {
        if (_vm is null)
            return 0;

        double width = 0;
        if (_vm.HasSourceFolder)
            width += RefreshFolderButton.Width + RefreshFolderButton.Margin.Left + RefreshFolderButton.Margin.Right;

        if (_vm.IsSmartPlaylist)
        {
            width += RefreshSmartButton.Width + RefreshSmartButton.Margin.Left + RefreshSmartButton.Margin.Right;
            width += ResolveEditSmartRuleButtonWidth()
                + EditSmartRuleButton.Margin.Left
                + EditSmartRuleButton.Margin.Right;
        }

        return Math.Ceiling(width);
    }

    private double ResolveEditSmartRuleButtonWidth()
    {
        if (EditSmartRuleButton.ActualWidth > 0)
        {
            _cachedEditSmartRuleWidth = EditSmartRuleButton.ActualWidth;
            return _cachedEditSmartRuleWidth;
        }

        if (_cachedEditSmartRuleWidth > 0)
            return _cachedEditSmartRuleWidth;

        if (EditSmartRuleButton.Visibility == Visibility.Visible)
        {
            EditSmartRuleButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (EditSmartRuleButton.DesiredSize.Width > 0)
            {
                _cachedEditSmartRuleWidth = EditSmartRuleButton.DesiredSize.Width;
                return _cachedEditSmartRuleWidth;
            }
        }

        return FallbackEditSmartRuleWidth;
    }
}
