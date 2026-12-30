using System;
using System.Windows;
using System.Windows.Media.Animation;
using DPlayer.Views.Animation;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Controls;

/// <summary>
/// Phase 49 右栏曲目信息动效分部类：
/// 1) 氛围微光 240ms 120 FPS 交叉淡入（主题热切与 Unloaded 确定性归零清空，杜绝残留画刷/时钟）；
/// 2) 切歌封面 200ms 柔和显现（0.35 → 1.0）；
/// 3) IsCoverCollapsed 切换时 155ms 方向性收折/展开进场（CollapsedHeaderGrid -8px / ExpandedHeaderScroll +8px）。
/// </summary>
public partial class TrackInfoView
{
    private static readonly Duration AmbientGlowCrossfadeDuration = new(TimeSpan.FromMilliseconds(240));
    private static readonly Duration CoverArtSettleDuration = new(TimeSpan.FromMilliseconds(200));
    private static readonly Duration HeaderFoldDuration = new(TimeSpan.FromMilliseconds(155));

    private int _ambientGlowToken;
    private int _coverFadeToken;
    private byte[]? _lastCoverArtBytes;
    private bool? _lastIsCoverCollapsed;
    private bool _hasInitialGlowApplied;

    private void SyncMotionBaseline()
    {
        _lastCoverArtBytes = _vm?.AlbumArtBytes;
        _lastIsCoverCollapsed = _vm?.IsCoverCollapsed;
    }

    private void ResetMotionVisuals()
    {
        ResetAmbientGlowCrossfade();
        _coverFadeToken++;
        ClearCoverFadeClocks();
        _hasInitialGlowApplied = false;
        _lastCoverArtBytes = null;
        _lastIsCoverCollapsed = null;
    }

    private void ResetAmbientGlowCrossfade()
    {
        _ambientGlowToken++;
        AmbientGlowFadeOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        AmbientGlowFadeOverlay.Opacity = 0.0;
        AmbientGlowFadeOverlay.Background = null;
    }

    private void UpdateAmbientGlow(bool animate)
    {
        var targetBrush = AlbumAccentSampler.GetAmbientGlowBrush(
            _vm?.AlbumArtBytes,
            ThemeManager.IsDarkEffective);

        if (!animate || !_hasInitialGlowApplied || !IsLoaded || !IsVisible || !FluentMotion.IsAnimationEnabled)
        {
            ResetAmbientGlowCrossfade();
            AmbientGlowOverlay.Background = targetBrush;
            _hasInitialGlowApplied = true;
            return;
        }

        if (AmbientGlowFadeOverlay.Background is { } previousFadeBrush && AmbientGlowFadeOverlay.Opacity >= 0.5)
            AmbientGlowOverlay.Background = previousFadeBrush;

        int token = ++_ambientGlowToken;
        AmbientGlowFadeOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        AmbientGlowFadeOverlay.Background = targetBrush;
        AmbientGlowFadeOverlay.Opacity = 0.0;

        var fadeIn = FluentMotion.CreateAnimation(0.0, 1.0, AmbientGlowCrossfadeDuration, FluentMotion.DecelerateEase);
        fadeIn.Completed += (_, _) =>
        {
            if (token != _ambientGlowToken)
                return;

            AmbientGlowOverlay.Background = targetBrush;
            AmbientGlowFadeOverlay.BeginAnimation(UIElement.OpacityProperty, null);
            AmbientGlowFadeOverlay.Opacity = 0.0;
            AmbientGlowFadeOverlay.Background = null;
        };

        AmbientGlowFadeOverlay.BeginAnimation(UIElement.OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
        _hasInitialGlowApplied = true;
    }

    private void HandleAlbumArtChanged()
    {
        var nextBytes = _vm?.AlbumArtBytes;
        if (ReferenceEquals(nextBytes, _lastCoverArtBytes))
            return;

        _lastCoverArtBytes = nextBytes;
        UpdateAmbientGlow(animate: true);
        AnimateCoverArtSettle();
    }

    private void AnimateCoverArtSettle()
    {
        if (!IsLoaded || !IsVisible || _vm?.CurrentTrack is null)
            return;

        FrameworkElement target = _vm.IsCoverCollapsed
            ? CollapsedCoverArtBorder
            : ExpandedCoverArtHost;

        int token = ++_coverFadeToken;
        ClearCoverFadeClocks();

        if (!FluentMotion.IsAnimationEnabled)
            return;

        target.Opacity = 0.35;
        var fade = FluentMotion.CreateAnimation(0.35, 1.0, CoverArtSettleDuration, FluentMotion.DecelerateEase);
        fade.Completed += (_, _) =>
        {
            if (token != _coverFadeToken)
                return;

            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1.0;
        };

        target.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void ClearCoverFadeClocks()
    {
        ExpandedCoverArtHost.BeginAnimation(UIElement.OpacityProperty, null);
        ExpandedCoverArtHost.Opacity = 1.0;
        CollapsedCoverArtBorder.BeginAnimation(UIElement.OpacityProperty, null);
        CollapsedCoverArtBorder.Opacity = 1.0;
    }

    private void HandleCoverCollapsedChanged()
    {
        if (_vm is null)
            return;

        bool isCollapsed = _vm.IsCoverCollapsed;
        if (_lastIsCoverCollapsed == isCollapsed)
            return;

        _lastIsCoverCollapsed = isCollapsed;
        if (!IsLoaded || !IsVisible || _vm.CurrentTrack is null)
            return;

        if (isCollapsed)
        {
            FluentMotion.PlayEntrance(CollapsedHeaderGrid, 0.0, -8.0, HeaderFoldDuration);
        }
        else
        {
            FluentMotion.PlayEntrance(ExpandedHeaderScroll, 0.0, 8.0, HeaderFoldDuration);
        }
    }
}
