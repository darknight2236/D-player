using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using DPlayer.Models;
using DPlayer.Views.Animation;

namespace DPlayer.Views.Controls;

/// <summary>
/// NowPlayingOverlayView 分部类：处理顶部控栏动作、底部悬浮玻璃播控栏的单击/拖拽 Seek 与滚轮音量，
/// 以及 Manual / AutoIdle 两种模式下的控栏自动隐显逻辑。
/// </summary>
public partial class NowPlayingOverlayView
{
    private const double WheelVolumeStep = 0.05;

    private void AttachSeekSliderHandler()
    {
        // 隐式 Slider 样式启用了 IsMoveToPointEnabled，须以 handledEventsToo:true 捕获轨道单击跳转。
        DockSeekBar.AddHandler(
            PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(DockSeekBar_PreviewMouseLeftButtonDown),
            handledEventsToo: true);
    }

    private void UpdateTrackSubtitle()
    {
        var track = _playerVm?.CurrentTrack;
        var text = track is null ? string.Empty
            : string.Join(" · ", new[] { track.Artist, track.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var vis = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        DualSubtitleText.Text = FocusSubtitleText.Text = text;
        DualSubtitleText.Visibility = FocusSubtitleText.Visibility = vis;
    }

    private void LyricRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DPlayer.ViewModels.LyricLineItem item })
            _lyricsScroll.HandleLyricRowClicked(item);
    }

    private void ToggleFullscreenButton_Click(object sender, RoutedEventArgs e)
    {
        _vm?.ToggleNowPlayingFullscreen();
        RestartChromeHideTimerIfManual();
    }

    private void CloseOverlayButton_Click(object sender, RoutedEventArgs e)
    {
        _vm?.ClosePlayQueue();
        _vm?.CloseNowPlaying();
    }

    private void DockSeekBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (VisualTreeHelpers.FindAncestor<Thumb>(e.OriginalSource as DependencyObject) is not null)
            return;

        if (sender is not Slider slider)
            return;

        if (slider.Template.FindName("PART_Track", slider) is not System.Windows.Controls.Primitives.Track track)
            return;

        var pos = e.GetPosition(track);
        var ratio = track.ActualWidth > 0 ? Math.Clamp(pos.X / track.ActualWidth, 0.0, 1.0) : 0.0;
        _playerVm?.SeekCompletedCommand.Execute(ratio);
        RestartChromeHideTimerIfManual();
        e.Handled = true;
    }

    private void DockSeekBar_DragStarted(object sender, DragStartedEventArgs e)
    {
        _isSeekingDock = true;
        _chromeHideTimer.Stop();
        _playerVm?.SeekStartedCommand.Execute(null);
    }

    private void DockSeekBar_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isSeekingDock = false;
        _playerVm?.SeekCompletedCommand.Execute(DockSeekBar.Value);
        RestartChromeHideTimerIfManual();
    }

    private void DockVolume_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0)
            return;

        _playerVm?.AdjustVolumeByStep((float)((e.Delta / 120.0) * WheelVolumeStep));
        RestartChromeHideTimerIfManual();
        e.Handled = true;
    }

    private void Chrome_MouseEnter(object sender, MouseEventArgs e)
    {
        _isPointerOverChrome = true;
        _chromeHideTimer.Stop();

        if (_vm?.NowPlayingOpenMode == NowPlayingOpenMode.Manual)
            SetChromeVisibility(visible: true, animate: true);
    }

    private void Chrome_MouseLeave(object sender, MouseEventArgs e)
    {
        _isPointerOverChrome = false;
        RestartChromeHideTimerIfManual();
    }

    private void OnOverlayPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!IsOpen || _vm?.NowPlayingOpenMode != NowPlayingOpenMode.Manual)
            return;

        var pos = e.GetPosition(this);
        if (_lastPointerPosition is { } last && (pos - last).Length < PointerWakeThresholdDip)
            return;

        _lastPointerPosition = pos;
        SetChromeVisibility(visible: true, animate: true);
        RestartChromeHideTimerIfManual();
    }

    private void ApplyInitialChromeState()
    {
        _chromeHideTimer.Stop();
        _isPointerOverChrome = false;
        _lastPointerPosition = PresentationSource.FromVisual(this) is not null
            ? Mouse.GetPosition(this)
            : null;

        if (_vm?.NowPlayingOpenMode == NowPlayingOpenMode.AutoIdle)
        {
            SetChromeVisibility(visible: false, animate: false);
            return;
        }

        SetChromeVisibility(visible: true, animate: false);
        RestartChromeHideTimerIfManual();
    }

    private void RestartChromeHideTimerIfManual()
    {
        _chromeHideTimer.Stop();
        if (!IsOpen || _vm is null || _vm.NowPlayingOpenMode != NowPlayingOpenMode.Manual)
            return;

        if (_isPointerOverChrome || _isSeekingDock || _vm.IsPlayQueueOpen)
            return;

        _chromeHideTimer.Start();
    }

    private void OnChromeHideTimerTick(object? sender, EventArgs e)
    {
        _chromeHideTimer.Stop();
        if (!IsOpen || _vm is null || _vm.NowPlayingOpenMode != NowPlayingOpenMode.Manual)
            return;

        if (_isPointerOverChrome || _isSeekingDock || _vm.IsPlayQueueOpen)
            return;

        SetChromeVisibility(visible: false, animate: true);
    }

    private void SetChromeVisibility(bool visible, bool animate)
    {
        var token = ++_chromeToken;
        var targetOpacity = visible ? 1.0 : 0.0;

        TopChromeBar.IsHitTestVisible = visible;
        GlassDock.IsHitTestVisible = visible;
        Cursor = visible ? null : Cursors.None;

        if (!animate || !FluentMotion.IsAnimationEnabled)
        {
            ClearChromeAnimations();
            TopChromeBar.Opacity = targetOpacity;
            GlassDock.Opacity = targetOpacity;
            return;
        }

        if (Math.Abs(TopChromeBar.Opacity - targetOpacity) < 0.01
            && Math.Abs(GlassDock.Opacity - targetOpacity) < 0.01)
        {
            return;
        }

        var duration = visible ? TransitionDuration : ChromeHideDuration;
        var ease = visible ? FluentMotion.DecelerateEase : FluentMotion.AccelerateEase;
        FluentMotion.LockCrispTextSubtree(TopChromeBar);
        FluentMotion.LockCrispTextSubtree(GlassDock);
        var topAnim = FluentMotion.CreateAnimation(TopChromeBar.Opacity, targetOpacity, duration, ease);
        var dockAnim = FluentMotion.CreateAnimation(GlassDock.Opacity, targetOpacity, duration, ease);
        dockAnim.Completed += (_, _) =>
        {
            if (token != _chromeToken)
                return;

            ClearChromeAnimations();
            TopChromeBar.Opacity = targetOpacity;
            GlassDock.Opacity = targetOpacity;
        };

        TopChromeBar.BeginAnimation(OpacityProperty, topAnim, HandoffBehavior.SnapshotAndReplace);
        GlassDock.BeginAnimation(OpacityProperty, dockAnim, HandoffBehavior.SnapshotAndReplace);
    }

    private void ClearChromeAnimations()
    {
        TopChromeBar.BeginAnimation(OpacityProperty, null);
        GlassDock.BeginAnimation(OpacityProperty, null);
    }
}
