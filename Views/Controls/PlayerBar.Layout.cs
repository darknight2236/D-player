using System.Windows;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayerBar 三档窄窗自适应布局（Phase 38 / Phase 41 玻璃胶囊播控坞）。
/// 6 枚居中传输键（46px 宝石球 + 5 枚辅助键三档缩放 42/40/36px）与胶囊内边距（8,3 / 6,2 / 4,2），
/// 在 MinWidth=600px 下与右侧工具栏最左按钮 MuteButton 保持严格安全间距（600px 宽余量 27px，586px 宽余量 20px）。
/// </summary>
public partial class PlayerBar
{
    private const double WideLayoutThreshold = 850;
    private const double CollapseVolumeThreshold = 715;
    private const double WideVolumeWidth = 100;
    private const double MidVolumeWidth = 56;

    private const double WideAuxButtonSize = 42;
    private const double MidAuxButtonSize = 40;
    private const double CompactAuxButtonSize = 36;

    private static readonly Thickness WideDockPadding = new(8, 3, 8, 3);
    private static readonly Thickness MidDockPadding = new(6, 2, 6, 2);
    private static readonly Thickness CompactDockPadding = new(4, 2, 4, 2);

    private void ApplyResponsiveLayout(double width)
    {
        _isCompactVolumeMode = width < CollapseVolumeThreshold;
        if (!_isCompactVolumeMode)
            CloseVolumePopupImmediate();

        if (width >= WideLayoutThreshold)
        {
            TransportDockBorder.Padding = WideDockPadding;
            ApplyTransportButtonSizing(WideAuxButtonSize, 6);
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = WideVolumeWidth;
            DesktopLyricsButton.Margin = new Thickness(38, 0, 0, 0);
            LocateCurrentTrackButton.Margin = new Thickness(76, 0, 0, 0);
            var wideGap = new Thickness(8, 0, 0, 0);
            OutputDeviceButton.Margin = wideGap;
            EqualizerButton.Margin = wideGap;
            SettingsButton.Margin = wideGap;
            return;
        }

        DesktopLyricsButton.Margin = new Thickness(34, 0, 0, 0);
        LocateCurrentTrackButton.Margin = new Thickness(68, 0, 0, 0);
        var compactGap = new Thickness(2, 0, 0, 0);
        OutputDeviceButton.Margin = compactGap;
        EqualizerButton.Margin = compactGap;
        SettingsButton.Margin = compactGap;

        if (width >= CollapseVolumeThreshold)
        {
            TransportDockBorder.Padding = MidDockPadding;
            ApplyTransportButtonSizing(MidAuxButtonSize, 4);
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = MidVolumeWidth;
        }
        else
        {
            TransportDockBorder.Padding = CompactDockPadding;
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
