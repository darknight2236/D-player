using System.Collections.ObjectModel;
using System.Windows;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 设置对话框。模态显示，支持默认音量、音频输出设备、音乐库根目录与频谱可视化配置。
/// 与 PromptDialog 模式一致：静态 Show() 工厂 + modal ShowDialog()。
/// </summary>
public partial class SettingsDialog : Window
{
    private sealed record OutputDeviceOption(string? Id, string? Name, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private readonly ISettingsPersistence _persistence;
    private readonly IPlaybackService _playbackService;
    private readonly PlayerViewModel? _playerViewModel;
    private readonly IFileDialogService _fileDialog;
    private readonly ObservableCollection<string> _libraryFoldersDraft = new();
    private bool _libraryFoldersLoaded;
    private bool _outputDeviceLoaded;
    private OutputDeviceOption? _savedOutputSelection;

    public SettingsDialog(
        ISettingsPersistence persistence,
        IPlaybackService playbackService,
        PlayerViewModel? playerViewModel,
        IFileDialogService fileDialog)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        _persistence = persistence;
        ArgumentNullException.ThrowIfNull(playbackService);
        _playbackService = playbackService;
        _playerViewModel = playerViewModel;
        ArgumentNullException.ThrowIfNull(fileDialog);
        _fileDialog = fileDialog;
        InitializeComponent();
        // 草稿集合在构造期就绑定：设置加载失败时列表仍可用（只是为空）。
        LibraryFoldersList.ItemsSource = _libraryFoldersDraft;
        Loaded += OnLoaded;
    }

    /// <summary>
    /// 模态显示设置对话框。owner 用于居中。
    /// 返回 true = 用户保存，false = 取消/关闭。
    /// </summary>
    public static bool Show(
        Window? owner,
        ISettingsPersistence persistence,
        IPlaybackService playbackService,
        PlayerViewModel? playerViewModel,
        IFileDialogService fileDialog)
    {
        var dlg = new SettingsDialog(persistence, playbackService, playerViewModel, fileDialog)
        {
            Owner = owner,
        };
        var saved = dlg.ShowDialog() == true;
        if (saved && dlg._savedOutputSelection is { } selection && playerViewModel is not null)
            _ = ApplySavedOutputDeviceAsync(owner, playerViewModel, selection);
        return saved;
    }

    private static async Task ApplySavedOutputDeviceAsync(
        Window? owner,
        PlayerViewModel playerViewModel,
        OutputDeviceOption selection)
    {
        try
        {
            await playerViewModel.ApplyDialogOutputDeviceAsync(selection.Id, selection.Name);
        }
        catch (Exception ex)
        {
            if (owner is { IsLoaded: true })
                ConfirmDialog.ShowError(owner, "错误", $"切换输出设备失败：{ex.Message}");
            else if (owner is null)
                ConfirmDialog.ShowError(null, "错误", $"切换输出设备失败：{ex.Message}");
            else
                System.Diagnostics.Trace.TraceError(ex.ToString());
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = await _persistence.LoadAsync().ConfigureAwait(true);
            VolumeSlider.Value = settings.DefaultVolume;
            VolumePercent.Text = $"{settings.DefaultVolume:P0}";

            // Phase 13: 加载频谱设置
            SpectrumEnabledCheckBox.IsChecked = settings.SpectrumEnabled;
            SensitivitySlider.Value = settings.SpectrumSensitivity;
            ColorThemeComboBox.SelectedIndex = settings.SpectrumColorTheme;
            SmoothingSlider.Value = settings.SpectrumSmoothing;
            SensitivityValue.Text = settings.SpectrumSensitivity.ToString("F1");
            SmoothingValue.Text = settings.SpectrumSmoothing.ToString("F2");

            // Phase 24: 音乐库根目录回显（草稿集合，取消即丢弃）
            _libraryFoldersDraft.Clear();
            foreach (var root in settings.LibraryFolders)
                _libraryFoldersDraft.Add(root);
            _libraryFoldersLoaded = true;

            // Phase 31: 音频输出设备下拉列表（保留断电/未连接设备的持久化偏好）
            var defaultOption = new OutputDeviceOption(null, null, "系统默认输出");
            var options = new List<OutputDeviceOption> { defaultOption };
            var devices = _playerViewModel?.GetAvailableOutputDevices() ?? Array.Empty<AudioDeviceInfo>();
            foreach (var device in devices)
            {
                var displayName = device.IsDefault ? $"{device.Name}（系统默认）" : device.Name;
                options.Add(new OutputDeviceOption(device.Id, device.Name, displayName));
            }

            var preferredId = string.IsNullOrWhiteSpace(settings.PreferredDeviceId)
                ? null
                : settings.PreferredDeviceId.Trim();
            var preferredName = string.IsNullOrWhiteSpace(settings.PreferredDeviceName)
                ? null
                : settings.PreferredDeviceName.Trim();

            var selectedOption = defaultOption;
            if (preferredId is not null)
            {
                var matched = options.FirstOrDefault(
                    o => o.Id is not null && string.Equals(o.Id, preferredId, StringComparison.OrdinalIgnoreCase));
                if (matched is not null)
                {
                    selectedOption = matched;
                }
                else
                {
                    selectedOption = new OutputDeviceOption(
                        preferredId,
                        preferredName,
                        $"{preferredName ?? "已选设备"}（未连接）");
                    options.Add(selectedOption);
                }
            }

            OutputDeviceComboBox.ItemsSource = options;
            OutputDeviceComboBox.SelectedItem = selectedOption;
            _outputDeviceLoaded = true;
        }
        catch
        {
            // settings.json missing/corrupt → slider stays at XAML default (0), acceptable
        }

        // 绑定滑块值变化事件（避免设计时触发）
        SensitivitySlider.ValueChanged += (_, args) =>
            SensitivityValue.Text = args.NewValue.ToString("F1");
        SmoothingSlider.ValueChanged += (_, args) =>
            SmoothingValue.Text = args.NewValue.ToString("F2");
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumePercent != null)
            VolumePercent.Text = $"{e.NewValue:P0}";

        // 实时调整播放音量
        _playbackService.Volume = (float)e.NewValue;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var volume = (float)VolumeSlider.Value;
            var spectrumEnabled = SpectrumEnabledCheckBox.IsChecked ?? true;
            var spectrumSensitivity = SensitivitySlider.Value;
            var spectrumColorTheme = ColorThemeComboBox.SelectedIndex;
            var spectrumSmoothing = SmoothingSlider.Value;
            var selectedOutput = OutputDeviceComboBox.SelectedItem as OutputDeviceOption
                ?? new OutputDeviceOption(null, null, "系统默认输出");

            await _persistence.UpdateAsync(s => s with
            {
                DefaultVolume = volume,

                // Phase 13: 保存频谱设置
                SpectrumEnabled = spectrumEnabled,
                SpectrumSensitivity = spectrumSensitivity,
                SpectrumColorTheme = spectrumColorTheme,
                SpectrumSmoothing = spectrumSmoothing,

                // Phase 24: 保存音乐库根目录
                // 加载失败时草稿是空的，不能用它覆盖已配置的根目录。
                LibraryFolders = _libraryFoldersLoaded
                    ? _libraryFoldersDraft.ToArray()
                    : s.LibraryFolders,

                // Phase 31: 保存音频输出设备偏好（加载失败时不覆盖磁盘既有选择）
                PreferredDeviceId = _outputDeviceLoaded ? selectedOutput.Id : s.PreferredDeviceId,
                PreferredDeviceName = _outputDeviceLoaded
                    ? (selectedOutput.Id is null ? null : selectedOutput.Name)
                    : s.PreferredDeviceName,
            });

            // 同步更新 PlayerViewModel 属性，使 UI 立即反映新设置；
            // 持久化已由上面的 UpdateAsync 完成，批量同步不再逐字段写盘。
            _playerViewModel?.ApplyDialogSettings(
                volume, spectrumEnabled, spectrumSensitivity, spectrumColorTheme, spectrumSmoothing);

            if (_outputDeviceLoaded)
                _savedOutputSelection = selectedOutput;

            DialogResult = true;
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "错误", $"保存设置失败：{ex.Message}");
        }
    }

    /// <summary>选择音乐库根目录并加入草稿列表（规范化 + 大小写不敏感去重）。</summary>
    private async void AddLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await _fileDialog.OpenFolderAsync();
        var normalized = LibraryPathNormalizer.Normalize(folder);
        if (normalized is null) return;
        if (_libraryFoldersDraft.Contains(normalized, StringComparer.OrdinalIgnoreCase)) return;
        _libraryFoldersDraft.Add(normalized);
    }

    /// <summary>从草稿列表移除选中根目录（仅改内存，保存才落盘）。</summary>
    private void RemoveLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryFoldersList.SelectedItem is string selected)
            _libraryFoldersDraft.Remove(selected);
    }
}
