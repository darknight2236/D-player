using System.Windows;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayerBar 三档窄窗自适应布局（Phase 38）。
/// 6 枚居中传输键（圆形播放键固定 48px + 5 枚辅助键三档缩放 42/40/38px）
/// 与右侧功能组在 MinWidth=600px 下保证严格零碰撞（余量 >= 26px）。
/// </summary>
public partial class PlayerBar
{
    private const double WideLayoutThreshold = 850;
    private const double CollapseVolumeThreshold = 715;
    private const double WideVolumeWidth = 100;
    private const double MidVolumeWidth = 56;

    private const double WideAuxButtonSize = 42;
    private const double MidAuxButtonSize = 40;
    private const double CompactAuxButtonSize = 38;

    private void ApplyResponsiveLayout(double width)
    {
        _isCompactVolumeMode = width < CollapseVolumeThreshold;
        if (!_isCompactVolumeMode)
            CloseVolumePopupImmediate();

        if (width >= WideLayoutThreshold)
        {
            ApplyTransportButtonSizing(WideAuxButtonSize, 6);
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = WideVolumeWidth;
            var wideGap = new Thickness(8, 0, 0, 0);
            OutputDeviceButton.Margin = wideGap;
            EqualizerButton.Margin = wideGap;
            SettingsButton.Margin = wideGap;
            return;
        }

        var compactGap = new Thickness(2, 0, 0, 0);
        OutputDeviceButton.Margin = compactGap;
        EqualizerButton.Margin = compactGap;
        SettingsButton.Margin = compactGap;

        if (width >= CollapseVolumeThreshold)
        {
            ApplyTransportButtonSizing(MidAuxButtonSize, 4);
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = MidVolumeWidth;
        }
        else
        {
            ApplyTransportButtonSizing(CompactAuxButtonSize, 2);
            VolumeSlider.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyTransportButtonSizing(double auxSize, double gap)
    {
        var itemMargin = new Thickness(gap, 0, 0, 0);

        PrevTrackButton.Width = auxSize;
        PrevTrackButton.Height = auxSize;

        PlayPauseButton.Margin = itemMargin;

        NextTrackButton.Width = auxSize;
        NextTrackButton.Height = auxSize;
        NextTrackButton.Margin = itemMargin;

        ShuffleButton.Width = auxSize;
        ShuffleButton.Height = auxSize;
        ShuffleButton.Margin = itemMargin;

        RepeatButton.Width = auxSize;
        RepeatButton.Height = auxSize;
        RepeatButton.Margin = itemMargin;

        PlayQueueButton.Width = auxSize;
        PlayQueueButton.Height = auxSize;
        PlayQueueButton.Margin = itemMargin;
    }
}
