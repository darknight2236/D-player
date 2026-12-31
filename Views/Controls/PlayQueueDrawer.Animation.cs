using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DPlayer.Views.Animation;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayQueueDrawer 开合动效分部（Phase 49 清晰文字加固）：
/// 接入 FluentMotion 120 FPS 时间线与递归 TextHintingMode.Fixed 锁定，不挂载 BitmapCache、不对抽屉本体叠透离屏层，
/// 并将打开后的列表水化延后至 Background 优先级，兼顾起手流畅与全程 ClearType 锐度。
/// </summary>
public partial class PlayQueueDrawer
{
    private const double DrawerShadowWidth = 10.0;
    private static readonly Duration OpenSlideDuration = TimeSpan.FromMilliseconds(230);
    private static readonly Duration OpenScrimDuration = TimeSpan.FromMilliseconds(180);
    private static readonly Duration CloseSlideDuration = TimeSpan.FromMilliseconds(180);
    private static readonly Duration CloseScrimDuration = TimeSpan.FromMilliseconds(160);

    private int _animationToken;

    private double GetHiddenSlideOffset()
    {
        var panelWidth = DrawerPanel.ActualWidth > 0 ? DrawerPanel.ActualWidth : DrawerPanel.Width;
        if (double.IsNaN(panelWidth) || panelWidth <= 0)
            panelWidth = 340.0;
        return panelWidth + DrawerShadowWidth;
    }

    private void ClearDrawerAnimations()
    {
        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        BackdropScrim.BeginAnimation(OpacityProperty, null);
        DrawerSlideContainer.Opacity = 1.0;
        FluentMotion.ClearTransientCache(DrawerSlideContainer);
    }

    private void AnimateOpen()
    {
        var token = ++_animationToken;
        var wasCollapsed = Visibility != Visibility.Visible;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        FluentMotion.LockCrispTextSubtree(DrawerSlideContainer);

        if (!FluentMotion.IsAnimationEnabled)
        {
            ClearDrawerAnimations();
            DrawerSlideTransform.X = 0.0;
            BackdropScrim.Opacity = 1.0;
        }
        else
        {
            var startOffset = wasCollapsed ? GetHiddenSlideOffset() : DrawerSlideTransform.X;
            if (wasCollapsed)
            {
                ClearDrawerAnimations();
                DrawerSlideTransform.X = startOffset;
                BackdropScrim.Opacity = 0.0;
            }

            var slideIn = FluentMotion.CreateAnimation(
                startOffset,
                0.0,
                OpenSlideDuration,
                FluentMotion.EmphasizedDecelerateEase);
            slideIn.Completed += (_, _) =>
            {
                if (token != _animationToken || !IsOpen)
                    return;

                ClearDrawerAnimations();
                DrawerSlideTransform.X = 0.0;
                BackdropScrim.Opacity = 1.0;
            };

            var scrimFadeIn = FluentMotion.CreateAnimation(
                null,
                1.0,
                OpenScrimDuration,
                FluentMotion.DecelerateEase);

            DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideIn, HandoffBehavior.SnapshotAndReplace);
            BackdropScrim.BeginAnimation(OpacityProperty, scrimFadeIn, HandoffBehavior.SnapshotAndReplace);
        }

        if (_vm is not null)
        {
            RefreshSectionVisibilitiesAndHeaders();
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsOpen)
                    return;

                RefreshUpNextIndices();
                ScrollCurrentTrackIntoView();
                RefreshCurrentPlaylistRows();
                FluentMotion.LockCrispTextSubtree(DrawerSlideContainer);
            }, DispatcherPriority.Background);
        }
    }

    private void AnimateClose()
    {
        var token = ++_animationToken;
        IsHitTestVisible = false;
        VisualTreeHelpers.HideAdorner(UpNextList, ref _upNextAdorner);
        VisualTreeHelpers.HideAdorner(CurrentPlaylistList, ref _currentAdorner);

        var targetOffset = GetHiddenSlideOffset();
        if (Visibility != Visibility.Visible || !FluentMotion.IsAnimationEnabled)
        {
            ClearDrawerAnimations();
            DrawerSlideTransform.X = targetOffset;
            BackdropScrim.Opacity = 0.0;
            Visibility = Visibility.Collapsed;
            return;
        }

        var slideOut = FluentMotion.CreateAnimation(
            null,
            targetOffset,
            CloseSlideDuration,
            FluentMotion.AccelerateEase);
        slideOut.Completed += (_, _) =>
        {
            if (token != _animationToken || IsOpen)
                return;

            ClearDrawerAnimations();
            DrawerSlideTransform.X = targetOffset;
            BackdropScrim.Opacity = 0.0;
            Visibility = Visibility.Collapsed;
        };

        var scrimFadeOut = FluentMotion.CreateAnimation(
            null,
            0.0,
            CloseScrimDuration,
            FluentMotion.DecelerateEase);

        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideOut, HandoffBehavior.SnapshotAndReplace);
        BackdropScrim.BeginAnimation(OpacityProperty, scrimFadeOut, HandoffBehavior.SnapshotAndReplace);
    }
}
