using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.Views.Animation;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlaylistView 的 A1 + A2 宽窄自适应过滤条与跨页定位脉冲高亮分部（Phase 48 / Phase 49 零重排合成动效升级）。
/// </summary>
public partial class PlaylistView
{
    private const double InlineFilterCollapsedClipX = 56.0;
    private const double InlineFilterCollapsedOffsetX = 8.0;
    private const double SlideDownFilterCollapsedOffsetY = -8.0;
    private const double FallbackEditSmartRuleWidth = 90.0;
    private static readonly Duration FilterFastFadeDuration = new(TimeSpan.FromMilliseconds(85));

    private bool _useInlineFilter;
    private bool _hasComputedFilterMode;
    private bool _lastExpandedVisualState;
    private bool _lastInlineVisualState;
    private bool _inlineFilterVisible;
    private bool _slideDownFilterVisible;
    private int _inlineFilterAnimationToken;
    private int _slideDownFilterAnimationToken;
    private bool _filterUnloadHooked;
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

        bool isCollapsingFromExpanded = !isExpanded && _lastExpandedVisualState;
        bool animateInlineExpand = showInline && (forceAnimate || !_lastInlineVisualState);
        bool animateInlineCollapse = !showInline && isCollapsingFromExpanded && _inlineFilterVisible;
        bool animateSlideExpand = showSlideDown && (forceAnimate || !(_lastExpandedVisualState && !_lastInlineVisualState));
        bool animateSlideCollapse = !showSlideDown && isCollapsingFromExpanded && _slideDownFilterVisible;

        ApplyInlineFilterState(showInline, animateInlineExpand || animateInlineCollapse);
        ApplySlideDownFilterState(showSlideDown, animateSlideExpand || animateSlideCollapse);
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

        EnsureFilterUnloadHooked();
        _inlineFilterVisible = visible;
        int token = ++_inlineFilterAnimationToken;

        bool wasCollapsed = InlineFilterBorder.Visibility != Visibility.Visible;
        double currentClipX = wasCollapsed ? InlineFilterCollapsedClipX : InlineFilterClipTransform.X;
        double currentOffsetX = wasCollapsed ? InlineFilterCollapsedOffsetX : InlineFilterTranslateTransform.X;
        double currentOpacity = wasCollapsed ? 0.0 : InlineFilterBorder.Opacity;

        InlineFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
        InlineFilterClipTransform.BeginAnimation(TranslateTransform.XProperty, null);
        InlineFilterTranslateTransform.BeginAnimation(TranslateTransform.XProperty, null);
        InlineFilterBorder.Width = PlaylistFilterMatcher.InlineFilterBoxWidth;

        if (!visible)
        {
            InlineFilterBorder.IsHitTestVisible = false;
            if (!animate || wasCollapsed || !IsLoaded || !FluentMotion.IsAnimationEnabled)
            {
                InlineFilterBorder.Visibility = Visibility.Collapsed;
                ResetInlineFilterRestVisuals();
                return;
            }

            InlineFilterClipTransform.X = currentClipX;
            InlineFilterTranslateTransform.X = currentOffsetX;
            InlineFilterBorder.Opacity = currentOpacity;

            var collapseDuration = FluentMotion.FilterCollapseDuration;
            var clipOut = FluentMotion.CreateAnimation(currentClipX, InlineFilterCollapsedClipX, collapseDuration, FluentMotion.AccelerateEase);
            var slideOut = FluentMotion.CreateAnimation(currentOffsetX, InlineFilterCollapsedOffsetX, collapseDuration, FluentMotion.AccelerateEase);
            var fadeOut = FluentMotion.CreateAnimation(currentOpacity, 0.0, collapseDuration, FluentMotion.AccelerateEase);
            fadeOut.Completed += (_, _) =>
            {
                if (token != _inlineFilterAnimationToken || _inlineFilterVisible)
                    return;

                ClearInlineFilterAnimations();
                InlineFilterBorder.Visibility = Visibility.Collapsed;
                ResetInlineFilterRestVisuals();
                ApplyToggleFilterButtonState(_vm?.IsFilterBoxExpanded == true, _useInlineFilter);
            };

            InlineFilterClipTransform.BeginAnimation(TranslateTransform.XProperty, clipOut, HandoffBehavior.SnapshotAndReplace);
            InlineFilterTranslateTransform.BeginAnimation(TranslateTransform.XProperty, slideOut, HandoffBehavior.SnapshotAndReplace);
            InlineFilterBorder.BeginAnimation(UIElement.OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
            return;
        }

        InlineFilterBorder.Visibility = Visibility.Visible;
        InlineFilterBorder.IsHitTestVisible = true;
        FluentMotion.LockCrispTextSubtree(InlineFilterBorder);

        if (!animate || !IsLoaded || !FluentMotion.IsAnimationEnabled)
        {
            ResetInlineFilterRestVisuals();
            return;
        }

        InlineFilterClipTransform.X = currentClipX;
        InlineFilterTranslateTransform.X = currentOffsetX;
        InlineFilterBorder.Opacity = currentOpacity;

        var expandDuration = FluentMotion.FilterExpandDuration;
        var clipIn = FluentMotion.CreateAnimation(currentClipX, 0.0, expandDuration, FluentMotion.DecelerateEase);
        var slideIn = FluentMotion.CreateAnimation(currentOffsetX, 0.0, expandDuration, FluentMotion.DecelerateEase);
        var fadeIn = FluentMotion.CreateAnimation(currentOpacity, 1.0, FilterFastFadeDuration, FluentMotion.DecelerateEase);
        fadeIn.Completed += (_, _) =>
        {
            if (token != _inlineFilterAnimationToken || !_inlineFilterVisible)
                return;

            InlineFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
            InlineFilterBorder.Opacity = 1.0;
        };
        slideIn.Completed += (_, _) =>
        {
            if (token != _inlineFilterAnimationToken || !_inlineFilterVisible)
                return;

            ClearInlineFilterAnimations();
            ResetInlineFilterRestVisuals();
        };

        InlineFilterClipTransform.BeginAnimation(TranslateTransform.XProperty, clipIn, HandoffBehavior.SnapshotAndReplace);
        InlineFilterTranslateTransform.BeginAnimation(TranslateTransform.XProperty, slideIn, HandoffBehavior.SnapshotAndReplace);
        InlineFilterBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
    }

    private void ApplySlideDownFilterState(bool visible, bool animate)
    {
        if (!animate && visible == _slideDownFilterVisible)
            return;

        EnsureFilterUnloadHooked();
        _slideDownFilterVisible = visible;
        int token = ++_slideDownFilterAnimationToken;

        bool wasCollapsed = SlideDownFilterBorder.Visibility != Visibility.Visible;
        double currentOffsetY = wasCollapsed ? SlideDownFilterCollapsedOffsetY : SlideDownFilterTranslateTransform.Y;
        double currentOpacity = wasCollapsed ? 0.0 : SlideDownFilterBorder.Opacity;

        SlideDownFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
        SlideDownFilterTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);

        if (!visible)
        {
            SlideDownFilterBorder.IsHitTestVisible = false;
            if (!animate || wasCollapsed || !IsLoaded || !FluentMotion.IsAnimationEnabled)
            {
                SlideDownFilterBorder.Visibility = Visibility.Collapsed;
                ResetSlideDownFilterRestVisuals();
                return;
            }

            SlideDownFilterTranslateTransform.Y = currentOffsetY;
            SlideDownFilterBorder.Opacity = currentOpacity;

            var collapseDuration = FluentMotion.FilterCollapseDuration;
            var slideOut = FluentMotion.CreateAnimation(currentOffsetY, SlideDownFilterCollapsedOffsetY, collapseDuration, FluentMotion.AccelerateEase);
            var fadeOut = FluentMotion.CreateAnimation(currentOpacity, 0.0, collapseDuration, FluentMotion.AccelerateEase);
            fadeOut.Completed += (_, _) =>
            {
                if (token != _slideDownFilterAnimationToken || _slideDownFilterVisible)
                    return;

                ClearSlideDownFilterAnimations();
                SlideDownFilterBorder.Visibility = Visibility.Collapsed;
                ResetSlideDownFilterRestVisuals();
            };

            SlideDownFilterTranslateTransform.BeginAnimation(TranslateTransform.YProperty, slideOut, HandoffBehavior.SnapshotAndReplace);
            SlideDownFilterBorder.BeginAnimation(UIElement.OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
            return;
        }

        SlideDownFilterBorder.Visibility = Visibility.Visible;
        SlideDownFilterBorder.IsHitTestVisible = true;
        FluentMotion.LockCrispTextSubtree(SlideDownFilterBorder);

        if (!animate || !IsLoaded || !FluentMotion.IsAnimationEnabled)
        {
            ResetSlideDownFilterRestVisuals();
            return;
        }

        SlideDownFilterTranslateTransform.Y = currentOffsetY;
        SlideDownFilterBorder.Opacity = currentOpacity;

        var expandDuration = FluentMotion.FilterExpandDuration;
        var slideIn = FluentMotion.CreateAnimation(currentOffsetY, 0.0, expandDuration, FluentMotion.DecelerateEase);
        var fadeIn = FluentMotion.CreateAnimation(currentOpacity, 1.0, FilterFastFadeDuration, FluentMotion.DecelerateEase);
        fadeIn.Completed += (_, _) =>
        {
            if (token != _slideDownFilterAnimationToken || !_slideDownFilterVisible)
                return;

            SlideDownFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
            SlideDownFilterBorder.Opacity = 1.0;
        };
        slideIn.Completed += (_, _) =>
        {
            if (token != _slideDownFilterAnimationToken || !_slideDownFilterVisible)
                return;

            ClearSlideDownFilterAnimations();
            ResetSlideDownFilterRestVisuals();
        };

        SlideDownFilterTranslateTransform.BeginAnimation(TranslateTransform.YProperty, slideIn, HandoffBehavior.SnapshotAndReplace);
        SlideDownFilterBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
    }

    private void EnsureFilterUnloadHooked()
    {
        if (_filterUnloadHooked)
            return;

        _filterUnloadHooked = true;
        Unloaded += OnFilterUnloaded;
    }

    private void OnFilterUnloaded(object sender, RoutedEventArgs e)
    {
        _inlineFilterAnimationToken++;
        _slideDownFilterAnimationToken++;
        ClearInlineFilterAnimations();
        ClearSlideDownFilterAnimations();
        ResetInlineFilterRestVisuals();
        ResetSlideDownFilterRestVisuals();

        if (!_inlineFilterVisible)
            InlineFilterBorder.Visibility = Visibility.Collapsed;
        if (!_slideDownFilterVisible)
            SlideDownFilterBorder.Visibility = Visibility.Collapsed;
        ApplyToggleFilterButtonState(_vm?.IsFilterBoxExpanded == true, _useInlineFilter);
    }

    private void ClearInlineFilterAnimations()
    {
        InlineFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
        InlineFilterClipTransform.BeginAnimation(TranslateTransform.XProperty, null);
        InlineFilterTranslateTransform.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private void ResetInlineFilterRestVisuals()
    {
        InlineFilterBorder.Opacity = 1.0;
        InlineFilterClipTransform.X = 0.0;
        InlineFilterTranslateTransform.X = 0.0;
    }

    private void ClearSlideDownFilterAnimations()
    {
        SlideDownFilterBorder.BeginAnimation(UIElement.OpacityProperty, null);
        SlideDownFilterTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private void ResetSlideDownFilterRestVisuals()
    {
        SlideDownFilterBorder.Opacity = 1.0;
        SlideDownFilterTranslateTransform.Y = 0.0;
    }

    private void ApplyToggleFilterButtonState(bool isExpanded, bool useInline)
    {
        if ((isExpanded && useInline) || (!isExpanded && InlineFilterBorder.Visibility == Visibility.Visible))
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
