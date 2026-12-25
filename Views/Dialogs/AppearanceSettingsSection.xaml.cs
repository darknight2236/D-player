using System.Windows;
using System.Windows.Controls;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 外观设置区块：提供三态主题模式（深色/浅色/跟随系统）与窗口亚克力开关，
/// 支持实时预览回调与加载前事件抑制，避免初始赋值误触发全局换肤。
/// </summary>
public partial class AppearanceSettingsSection : UserControl
{
    private bool _isLoaded;
    private bool _suppressPreview;

    public AppearanceSettingsSection()
    {
        InitializeComponent();
        UpdateBackdropHint();
    }

    public event Action<AppThemeMode, bool>? PreviewRequested;

    public void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var mode = AppThemeModes.Parse(settings.ThemeMode);
        _suppressPreview = true;
        try
        {
            SelectThemeMode(mode);
            AcrylicBackdropCheckBox.IsChecked = settings.EnableAcrylicBackdrop;
            UpdateBackdropHint();
        }
        finally
        {
            _suppressPreview = false;
        }

        _isLoaded = true;
    }

    public (bool IsLoaded, AppThemeMode ThemeMode, bool EnableAcrylicBackdrop) CaptureDraft()
        => (_isLoaded, GetSelectedThemeMode(), AcrylicBackdropCheckBox.IsChecked ?? true);

    private void ThemeModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => RaisePreviewIfReady();

    private void AcrylicBackdropCheckBox_Changed(object sender, RoutedEventArgs e)
        => RaisePreviewIfReady();

    private void RaisePreviewIfReady()
    {
        if (_suppressPreview || !_isLoaded)
            return;

        PreviewRequested?.Invoke(GetSelectedThemeMode(), AcrylicBackdropCheckBox.IsChecked ?? true);
    }

    private void SelectThemeMode(AppThemeMode mode)
    {
        for (var i = 0; i < ThemeModeComboBox.Items.Count; i++)
        {
            if (ThemeModeComboBox.Items[i] is ComboBoxItem item && item.Tag is AppThemeMode tag && tag == mode)
            {
                ThemeModeComboBox.SelectedIndex = i;
                return;
            }
        }

        ThemeModeComboBox.SelectedIndex = 0;
    }

    private AppThemeMode GetSelectedThemeMode()
        => ThemeModeComboBox.SelectedItem is ComboBoxItem { Tag: AppThemeMode mode }
            ? mode
            : AppThemeMode.Dark;

    private void UpdateBackdropHint()
    {
        BackdropHintText.Text = WindowBackdropHelper.IsWin11AcrylicSupported
            ? "关闭后将使用不透明分层渐变玻璃，适合低配设备或偏好纯色背景"
            : "当前系统不支持 Win11 亚克力透窗，已自动使用分层渐变玻璃";
    }
}
