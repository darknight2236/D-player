using System.Windows;
using System.Windows.Controls;
using DPlayer.Configuration;
using DPlayer.Models;

namespace DPlayer.Views.Dialogs;

internal readonly record struct DesktopLyricsSettingsDraft(
    bool IsLoaded,
    bool IsEnabled,
    bool IsLocked,
    int FontSize,
    string PaletteKey,
    bool ResetPosition);

/// <summary>
/// 桌面歌词设置区块：提供开关、锁定穿透、字号、配色预设与位置重置，
/// 支持实时预览回调与加载前事件抑制，确保回显阶段不会误触发预览状态修改。
/// </summary>
public partial class DesktopLyricsSettingsSection : UserControl
{
    private bool _isLoaded;
    private bool _isLoading;
    private bool _resetPosition;

    public DesktopLyricsSettingsSection()
    {
        InitializeComponent();
        DesktopLyricsPaletteComboBox.ItemsSource = DesktopLyricsPaletteCatalog.All;
        DesktopLyricsPaletteComboBox.SelectedValue = DesktopLyricsPaletteCatalog.DefaultKey;
        DesktopLyricsFontSizeValue.Text = $"{DesktopLyricsLayoutPolicy.DefaultFontSize} px";
    }

    internal event Action<DesktopLyricsSettingsDraft>? PreviewRequested;

    internal void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _isLoading = true;
        try
        {
            var fontSize = DesktopLyricsLayoutPolicy.ClampFontSize(settings.DesktopLyricsFontSize);
            DesktopLyricsEnabledCheckBox.IsChecked = settings.DesktopLyricsEnabled;
            DesktopLyricsLockedCheckBox.IsChecked = settings.DesktopLyricsLocked;
            DesktopLyricsFontSizeSlider.Value = fontSize;
            DesktopLyricsFontSizeValue.Text = $"{fontSize} px";
            DesktopLyricsPaletteComboBox.SelectedValue = DesktopLyricsPaletteCatalog.NormalizeKey(settings.DesktopLyricsPalette);
            _resetPosition = false;
        }
        finally
        {
            _isLoading = false;
        }

        _isLoaded = true;
    }

    internal DesktopLyricsSettingsDraft CaptureDraft()
    {
        var fontSize = DesktopLyricsLayoutPolicy.ClampFontSize((int)Math.Round(DesktopLyricsFontSizeSlider.Value));
        var paletteKey = DesktopLyricsPaletteCatalog.NormalizeKey(DesktopLyricsPaletteComboBox.SelectedValue as string);
        return new DesktopLyricsSettingsDraft(
            IsLoaded: _isLoaded,
            IsEnabled: DesktopLyricsEnabledCheckBox.IsChecked == true,
            IsLocked: DesktopLyricsLockedCheckBox.IsChecked == true,
            FontSize: fontSize,
            PaletteKey: paletteKey,
            ResetPosition: _resetPosition);
    }

    private void OnPreviewControlChanged(object sender, RoutedEventArgs e)
        => RaisePreviewIfReady();

    private void DesktopLyricsFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        => RaisePreviewIfReady();

    private void DesktopLyricsPaletteComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => RaisePreviewIfReady();

    private void ResetDesktopLyricsPositionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !_isLoaded)
            return;

        _resetPosition = true;
        RaisePreviewIfReady();
    }

    private void RaisePreviewIfReady()
    {
        var fontSize = DesktopLyricsLayoutPolicy.ClampFontSize((int)Math.Round(DesktopLyricsFontSizeSlider.Value));
        if (DesktopLyricsFontSizeValue is not null)
            DesktopLyricsFontSizeValue.Text = $"{fontSize} px";

        if (_isLoading || !_isLoaded)
            return;

        PreviewRequested?.Invoke(CaptureDraft());
    }
}
