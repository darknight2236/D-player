using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DPlayer.Views.Animation;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayQueueDrawer 开合动效分部（Phase 49）：
/// 接入 FluentMotion 120 FPS 时间线与瞬态 BitmapCache，并将打开后的列表水化延后至 Background 优先级，消除起手卡顿。
/// </summary>
public partial class PlayQueueDrawer
{
    private const double DrawerShadowWidth = 10.0;
    private static readonly Duration OpenSlideDuration = TimeSpan.FromMilliseconds(240);
    private static readonly Duration OpenPanelFadeDuration = TimeSpan.FromMilliseconds(160);
    private static readonly Duration OpenScrimDuration = TimeSpan.FromMilliseconds(200);
    private static readonly Duration CloseSlideDuration = TimeSpan.FromMilliseconds(190);
    private static readonly Duration CloseScrimDuration = TimeSpan.FromMilliseconds(170);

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
        DrawerSlideContainer.BeginAnimation(OpacityProperty, null);
        BackdropScrim.BeginAnimation(OpacityProperty, null);
        FluentMotion.ClearTransientCache(DrawerSlideContainer);
    }

    private void AnimateOpen()
    {
        var token = ++_animationToken;
        var wasCollapsed = Visibility != Visibility.Visible;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;

        if (!FluentMotion.IsAnimationEnabled)
        {
            ClearDrawerAnimations();
            DrawerSlideTransform.X = 0.0;
            DrawerSlideContainer.Opacity = 1.0;
            BackdropScrim.Opacity = 1.0;
        }
        else
        {
            var startOffset = wasCollapsed ? GetHiddenSlideOffset() : DrawerSlideTransform.X;
            if (wasCollapsed)
            {
                ClearDrawerAnimations();
                DrawerSlideTransform.X = startOffset;
                DrawerSlideContainer.Opacity = 0.72;
                BackdropScrim.Opacity = 0.0;
            }

            FluentMotion.AttachTransientCache(DrawerSlideContainer);

            var slideIn = FluentMotion.CreateAnimation(
                startOffset,
                0.0,
                OpenSlideDuration,
                FluentMotion.EmphasizedDecelerateEase);
            slideIn.Completed += (_, _) =>
            {
                if (token != _animationToken || !IsOpen)
                    return;

                // 停靠到位后卸载动画时钟与瞬态缓存，确保抽屉内文字恢复 ClearType 锐度
                ClearDrawerAnimations();
                DrawerSlideTransform.X = 0.0;
                DrawerSlideContainer.Opacity = 1.0;
                BackdropScrim.Opacity = 1.0;
            };

            var panelFadeIn = FluentMotion.CreateAnimation(
                null,
                1.0,
                OpenPanelFadeDuration,
                FluentMotion.DecelerateEase);

            var scrimFadeIn = FluentMotion.CreateAnimation(
                null,
                1.0,
                OpenScrimDuration,
                FluentMotion.DecelerateEase);

            DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideIn, HandoffBehavior.SnapshotAndReplace);
            DrawerSlideContainer.BeginAnimation(OpacityProperty, panelFadeIn, HandoffBehavior.SnapshotAndReplace);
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
            DrawerSlideContainer.Opacity = 1.0;
            BackdropScrim.Opacity = 0.0;
            Visibility = Visibility.Collapsed;
            return;
        }

        FluentMotion.AttachTransientCache(DrawerSlideContainer);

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
            DrawerSlideContainer.Opacity = 1.0;
            BackdropScrim.Opacity = 0.0;
            Visibility = Visibility.Collapsed;
        };

        var panelFadeOut = FluentMotion.CreateAnimation(
            null,
            0.65,
            CloseSlideDuration,
            FluentMotion.AccelerateEase);

        var scrimFadeOut = FluentMotion.CreateAnimation(
            null,
            0.0,
            CloseScrimDuration,
            FluentMotion.DecelerateEase);

        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideOut, HandoffBehavior.SnapshotAndReplace);
        DrawerSlideContainer.BeginAnimation(OpacityProperty, panelFadeOut, HandoffBehavior.SnapshotAndReplace);
        BackdropScrim.BeginAnimation(OpacityProperty, scrimFadeOut, HandoffBehavior.SnapshotAndReplace);
    }
}
