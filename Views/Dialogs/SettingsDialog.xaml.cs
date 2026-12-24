using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 设置对话框。模态显示，支持默认音量、音频输出设备与三态输出模式、ASIO 控制面板、音乐库根目录与频谱可视化配置。
/// 与 PromptDialog 模式一致：静态 Show() 工厂 + modal ShowDialog()。
/// </summary>
public partial class SettingsDialog : Window
{
    private sealed record OutputDeviceOption(string? Id, string? Name, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private sealed record OutputModeOption(AudioOutputMode Mode, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private const string SharedModeHint =
        "WASAPI 共享模式 · 与其他应用混音输出，指定设备未连接时不会自动外放到其他设备";

    private const string ExclusiveModeHint =
        "WASAPI 独占模式 · 绕过系统混音器按原生采样率直通，播放/暂停期间其他程序无法使用该设备";

    private const string AsioModeHint =
        "ASIO 模式 · 绕过 Windows 音频栈按原生采样率直通驱动，需对应硬件已连接并开启电源";

    private static readonly OutputModeOption[] OutputModeOptions =
    {
        new(AudioOutputMode.WasapiShared, "WASAPI 共享模式"),
        new(AudioOutputMode.WasapiExclusive, "WASAPI 独占模式"),
        new(AudioOutputMode.Asio, "ASIO 模式"),
    };

    private readonly ISettingsPersistence _persistence;
    private readonly IPlaybackService _playbackService;
    private readonly PlayerViewModel? _playerViewModel;
    private readonly IFileDialogService _fileDialog;
    private readonly ObservableCollection<string> _libraryFoldersDraft = new();
    private string[] _initialLibraryFolders = Array.Empty<string>();

    private bool _libraryFoldersLoaded;
    private bool _outputDeviceLoaded;
    private bool _outputModeLoaded;
    private bool _isUpdatingDeviceCombo;
    private bool _isOpeningControlPanel;

    private List<OutputDeviceOption> _wasapiOptions = new();
    private OutputDeviceOption _wasapiDraftSelection = new(null, null, "系统默认输出");
    private IReadOnlyList<string> _installedAsioDrivers = Array.Empty<string>();
    private string? _asioDraftDriver;
    private AudioOutputMode _activeDraftMode = AudioOutputMode.WasapiShared;

    private OutputDeviceOption? _savedOutputSelection;
    private string? _savedAsioDriver;
    private bool _hasSavedAsioDriver;
    private AudioOutputMode? _savedOutputMode;

    public SettingsDialog(
        ISettingsPersistence persistence,
        IPlaybackService playbackService,
        PlayerViewModel? playerViewModel,
        IFileDialogService fileDialog,
        IReplayGainService? replayGainService = null,
        LibraryViewModel? libraryViewModel = null)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        _persistence = persistence;
        ArgumentNullException.ThrowIfNull(playbackService);
        _playbackService = playbackService;
        _playerViewModel = playerViewModel;
        ArgumentNullException.ThrowIfNull(fileDialog);
        _fileDialog = fileDialog;
        InitializeComponent();
        LibraryFoldersList.ItemsSource = _libraryFoldersDraft;
        InitializeLyricsFolders();
        InitializeReplayGain(replayGainService, libraryViewModel);
        OutputModeComboBox.ItemsSource = OutputModeOptions;
        OutputModeComboBox.SelectedItem = OutputModeOptions[0];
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
        IFileDialogService fileDialog,
        IReplayGainService? replayGainService = null,
        LibraryViewModel? libraryViewModel = null)
    {
        var dlg = new SettingsDialog(
            persistence, playbackService, playerViewModel, fileDialog,
            replayGainService, libraryViewModel)
        {
            Owner = owner,
        };
        var saved = dlg.ShowDialog() == true;
        if (saved && playerViewModel is not null &&
            (dlg._savedOutputSelection is not null || dlg._savedOutputMode is not null || dlg._hasSavedAsioDriver))
        {
            var selection = dlg._savedOutputSelection
                ?? new OutputDeviceOption(playerViewModel.SelectedDeviceId, playerViewModel.SelectedDeviceName, "");
            var savedMode = dlg._savedOutputMode ?? playerViewModel.OutputMode;
            _ = ApplySavedOutputDeviceAsync(
                owner,
                playerViewModel,
                selection,
                savedMode,
                dlg._savedAsioDriver,
                dlg._hasSavedAsioDriver);
        }

        return saved;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isOpeningControlPanel)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CleanupReplayGain();
        base.OnClosed(e);
    }

    private static async Task ApplySavedOutputDeviceAsync(
        Window? owner,
        PlayerViewModel playerViewModel,
        OutputDeviceOption selection,
        AudioOutputMode savedMode,
        string? savedAsioDriver,
        bool updateAsioDriver)
    {
        try
        {
            await playerViewModel.ApplyDialogOutputDeviceAsync(
                selection.Id,
                selection.Name,
                savedMode,
                savedAsioDriver,
                updateAsioDriver);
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
            CloseToTrayCheckBox.IsChecked = settings.CloseToTray;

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
            _initialLibraryFolders = LibraryPathNormalizer.NormalizeMany(settings.LibraryFolders).ToArray();
            _libraryFoldersLoaded = true;
            LoadLyricsFolders(settings);
            LoadReplayGain(settings);

            // Phase 31: 构建 WASAPI 输出设备选项快照与初始草稿
            var defaultOption = new OutputDeviceOption(null, null, "系统默认输出");
            var wasapiOptions = new List<OutputDeviceOption> { defaultOption };
            var devices = _playerViewModel?.GetAvailableOutputDevices() ?? Array.Empty<AudioDeviceInfo>();
            foreach (var device in devices)
            {
                var displayName = device.IsDefault ? $"{device.Name}（系统默认）" : device.Name;
                wasapiOptions.Add(new OutputDeviceOption(device.Id, device.Name, displayName));
            }

            var preferredId = string.IsNullOrWhiteSpace(settings.PreferredDeviceId)
                ? null
                : settings.PreferredDeviceId.Trim();
            var preferredName = string.IsNullOrWhiteSpace(settings.PreferredDeviceName)
                ? null
                : settings.PreferredDeviceName.Trim();

            var selectedWasapi = defaultOption;
            if (preferredId is not null)
            {
                var matched = wasapiOptions.FirstOrDefault(
                    o => o.Id is not null && string.Equals(o.Id, preferredId, StringComparison.OrdinalIgnoreCase));
                if (matched is not null)
                {
                    selectedWasapi = matched;
                }
                else
                {
                    selectedWasapi = new OutputDeviceOption(
                        preferredId,
                        preferredName,
                        $"{preferredName ?? "已选设备"}（未连接）");
                    wasapiOptions.Add(selectedWasapi);
                }
            }

            _wasapiOptions = wasapiOptions;
            _wasapiDraftSelection = selectedWasapi;

            // Phase 35: 构建已安装 ASIO 驱动快照与独立草稿
            _installedAsioDrivers = _playerViewModel?.GetAvailableAsioDrivers() ?? Array.Empty<string>();
            _asioDraftDriver = string.IsNullOrWhiteSpace(settings.PreferredAsioDriver)
                ? null
                : settings.PreferredAsioDriver.Trim();

            var parsedMode = AudioOutputModes.ParseOrDefault(settings.OutputMode);
            _activeDraftMode = parsedMode;

            _isUpdatingDeviceCombo = true;
            try
            {
                var selectedModeOption = OutputModeOptions.FirstOrDefault(o => o.Mode == parsedMode)
                    ?? OutputModeOptions[0];
                OutputModeComboBox.SelectedItem = selectedModeOption;
                PopulateOutputDeviceComboForMode(parsedMode);
            }
            finally
            {
                _isUpdatingDeviceCombo = false;
            }

            UpdateOutputModeHint(parsedMode);
            _outputDeviceLoaded = true;
            _outputModeLoaded = true;
            UpdateAsioControlPanelButtonState();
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

    private void OutputModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OutputModeComboBox.SelectedItem is not OutputModeOption option)
            return;

        if (!_outputModeLoaded || _isUpdatingDeviceCombo)
        {
            UpdateOutputModeHint(option.Mode);
            return;
        }

        CaptureCurrentModeDraft();
        _activeDraftMode = option.Mode;

        _isUpdatingDeviceCombo = true;
        try
        {
            PopulateOutputDeviceComboForMode(option.Mode);
        }
        finally
        {
            _isUpdatingDeviceCombo = false;
        }

        UpdateOutputModeHint(option.Mode);
        UpdateAsioControlPanelButtonState();
    }

    private void OutputDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingDeviceCombo || !_outputDeviceLoaded)
            return;

        CaptureCurrentModeDraft();
        UpdateAsioControlPanelButtonState();
    }

    private void CaptureCurrentModeDraft()
    {
        if (OutputDeviceComboBox.SelectedItem is not OutputDeviceOption selected)
            return;

        if (_activeDraftMode == AudioOutputMode.Asio)
            _asioDraftDriver = string.IsNullOrWhiteSpace(selected.Id) ? null : selected.Id.Trim();
        else
            _wasapiDraftSelection = selected;
    }

    private void PopulateOutputDeviceComboForMode(AudioOutputMode mode)
    {
        if (mode != AudioOutputMode.Asio)
        {
            OutputDeviceComboBox.ItemsSource = _wasapiOptions;
            OutputDeviceComboBox.SelectedItem = _wasapiDraftSelection;
            OutputDeviceComboBox.IsEnabled = !_isOpeningControlPanel;
            return;
        }

        var options = new List<OutputDeviceOption>();
        OutputDeviceOption selected;

        if (_installedAsioDrivers.Count == 0 && _asioDraftDriver is null)
        {
            selected = new OutputDeviceOption(null, null, "未检测到已安装的 ASIO 驱动");
            options.Add(selected);
            OutputDeviceComboBox.ItemsSource = options;
            OutputDeviceComboBox.SelectedItem = selected;
            OutputDeviceComboBox.IsEnabled = false;
            return;
        }

        if (_asioDraftDriver is null && _installedAsioDrivers.Count == 1)
            _asioDraftDriver = _installedAsioDrivers[0];

        OutputDeviceOption? placeholder = null;
        if (_asioDraftDriver is null && _installedAsioDrivers.Count >= 2)
        {
            placeholder = new OutputDeviceOption(null, null, "请选择 ASIO 驱动…");
            options.Add(placeholder);
        }

        OutputDeviceOption? matched = null;
        foreach (var driver in _installedAsioDrivers)
        {
            var opt = new OutputDeviceOption(driver, driver, driver);
            options.Add(opt);
            if (_asioDraftDriver is not null &&
                string.Equals(driver, _asioDraftDriver, StringComparison.OrdinalIgnoreCase))
            {
                matched = opt;
                _asioDraftDriver = driver;
            }
        }

        if (matched is not null)
        {
            selected = matched;
        }
        else if (_asioDraftDriver is not null)
        {
            selected = new OutputDeviceOption(_asioDraftDriver, _asioDraftDriver, $"{_asioDraftDriver}（未安装）");
            options.Add(selected);
        }
        else
        {
            selected = placeholder ?? options[0];
        }

        OutputDeviceComboBox.ItemsSource = options;
        OutputDeviceComboBox.SelectedItem = selected;
        OutputDeviceComboBox.IsEnabled = !_isOpeningControlPanel;
    }

    private void UpdateOutputModeHint(AudioOutputMode mode)
    {
        if (OutputModeHintText is null)
            return;

        OutputModeHintText.Text = mode switch
        {
            AudioOutputMode.WasapiExclusive => ExclusiveModeHint,
            AudioOutputMode.Asio => AsioModeHint,
            _ => SharedModeHint
        };
    }

    private void UpdateAsioControlPanelButtonState()
    {
        if (OpenAsioControlPanelButton is null)
            return;

        bool isAsio = _activeDraftMode == AudioOutputMode.Asio;
        OpenAsioControlPanelButton.Visibility = isAsio ? Visibility.Visible : Visibility.Collapsed;
        bool hasInstalledSelection = isAsio &&
            _asioDraftDriver is not null &&
            _installedAsioDrivers.Contains(_asioDraftDriver, StringComparer.OrdinalIgnoreCase);
        OpenAsioControlPanelButton.IsEnabled = !_isOpeningControlPanel && hasInstalledSelection;
    }

    private void SetControlPanelBusy(bool busy)
    {
        _isOpeningControlPanel = busy;
        DialogTitleBar.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
        OutputModeComboBox.IsEnabled = !busy;
        if (busy)
        {
            OutputDeviceComboBox.IsEnabled = false;
        }
        else
        {
            bool emptyAsio = _activeDraftMode == AudioOutputMode.Asio &&
                _installedAsioDrivers.Count == 0 &&
                _asioDraftDriver is null;
            OutputDeviceComboBox.IsEnabled = !emptyAsio;
        }

        UpdateAsioControlPanelButtonState();
    }

    private async void OpenAsioControlPanel_Click(object sender, RoutedEventArgs e)
    {
        if (_isOpeningControlPanel || _playerViewModel is null || _activeDraftMode != AudioOutputMode.Asio)
            return;

        CaptureCurrentModeDraft();
        var driver = _asioDraftDriver;
        if (driver is null || !_installedAsioDrivers.Contains(driver, StringComparer.OrdinalIgnoreCase))
            return;

        SetControlPanelBusy(true);
        try
        {
            await _playerViewModel.OpenAsioControlPanelAsync(driver).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "音频输出", ex.Message);
        }
        finally
        {
            SetControlPanelBusy(false);
        }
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
        if (_isOpeningControlPanel)
            return;

        try
        {
            CaptureCurrentModeDraft();

            var volume = (float)VolumeSlider.Value;
            var closeToTray = CloseToTrayCheckBox.IsChecked ?? false;
            var spectrumEnabled = SpectrumEnabledCheckBox.IsChecked ?? true;
            var spectrumSensitivity = SensitivitySlider.Value;
            var spectrumColorTheme = ColorThemeComboBox.SelectedIndex;
            var spectrumSmoothing = SmoothingSlider.Value;
            var selectedWasapi = _wasapiDraftSelection;
            var selectedAsio = _asioDraftDriver;
            var selectedMode = (OutputModeComboBox.SelectedItem as OutputModeOption)?.Mode
                ?? AudioOutputMode.WasapiShared;
            _savedReplayGainConfig = CaptureReplayGainDraft();

            await _persistence.UpdateAsync(s => ApplyReplayGainToSettings(s with
            {
                DefaultVolume = volume,
                CloseToTray = closeToTray,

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

                // Phase 37: 保存自定义歌词搜索目录
                LyricsFolders = GetSavedLyricsFolders(s.LyricsFolders),

                // Phase 31/32/35: 原子保存 WASAPI 与 ASIO 双轨输出偏好及三态输出模式
                PreferredDeviceId = _outputDeviceLoaded ? selectedWasapi.Id : s.PreferredDeviceId,
                PreferredDeviceName = _outputDeviceLoaded
                    ? (selectedWasapi.Id is null ? null : selectedWasapi.Name)
                    : s.PreferredDeviceName,
                PreferredAsioDriver = _outputDeviceLoaded ? selectedAsio : s.PreferredAsioDriver,
                OutputMode = _outputModeLoaded ? selectedMode.ToSettingValue() : s.OutputMode,
            }));

            // 同步更新 PlayerViewModel 属性，使 UI 立即反映新设置；
            // 持久化已由上面的 UpdateAsync 完成，批量同步不再逐字段写盘。
            _playerViewModel?.ApplyDialogSettings(
                volume, spectrumEnabled, spectrumSensitivity, spectrumColorTheme, spectrumSmoothing, closeToTray);
            SyncSavedReplayGain();

            if (HasLyricsFoldersChanged())
                _playerViewModel?.ReloadCurrentLyrics();

            if (_outputDeviceLoaded)
            {
                _savedOutputSelection = selectedWasapi;
                _savedAsioDriver = selectedAsio;
                _hasSavedAsioDriver = true;
            }

            if (_outputModeLoaded)
                _savedOutputMode = selectedMode;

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
