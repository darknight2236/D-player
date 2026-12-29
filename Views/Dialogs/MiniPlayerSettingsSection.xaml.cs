using System.Windows;
using System.Windows.Controls;
using DPlayer.Configuration;

namespace DPlayer.Views.Dialogs;

internal readonly record struct MiniPlayerSettingsDraft(
    bool IsLoaded,
    bool AutoOpenOnMinimize,
    bool ResetPosition);

/// <summary>
/// 迷你悬浮窗设置区块：提供主窗口最小化自动切换开关与默认位置重置，
/// 支持实时预览回调与加载前事件抑制，确保回显阶段不会误触发预览状态修改。
/// </summary>
public partial class MiniPlayerSettingsSection : UserControl
{
    private bool _isLoaded;
    private bool _isLoading;
    private bool _resetPosition;

    public MiniPlayerSettingsSection()
    {
        InitializeComponent();
    }

    internal event Action<MiniPlayerSettingsDraft>? PreviewRequested;

    internal void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _isLoading = true;
        try
        {
            MiniPlayerAutoOpenCheckBox.IsChecked = settings.MiniPlayerAutoOpenOnMinimize;
            _resetPosition = false;
        }
        finally
        {
            _isLoading = false;
        }

        _isLoaded = true;
    }

    internal MiniPlayerSettingsDraft CaptureDraft()
        => new(
            IsLoaded: _isLoaded,
            AutoOpenOnMinimize: MiniPlayerAutoOpenCheckBox.IsChecked == true,
            ResetPosition: _resetPosition);

    private void OnPreviewControlChanged(object sender, RoutedEventArgs e)
        => RaisePreviewIfReady();

    private void ResetMiniPlayerPositionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !_isLoaded)
            return;

        _resetPosition = true;
        RaisePreviewIfReady();
    }

    private void RaisePreviewIfReady()
    {
        if (_isLoading || !_isLoaded)
            return;

        PreviewRequested?.Invoke(CaptureDraft());
    }
}
