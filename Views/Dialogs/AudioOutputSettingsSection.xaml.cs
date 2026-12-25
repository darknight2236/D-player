using System.Windows;
using System.Windows.Controls;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.ViewModels;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 音频输出设置区块：封装 AudioOutputDraftController、双轨设备/模式选择、动态说明文案与 ASIO 控制面板互斥锁。
/// </summary>
public partial class AudioOutputSettingsSection : UserControl
{
    public readonly record struct AudioOutputDraftSnapshot(
        bool IsDeviceLoaded,
        bool IsModeLoaded,
        AudioOutputDeviceOption WasapiSelection,
        string? AsioDriver,
        AudioOutputMode OutputMode);

    private readonly AudioOutputDraftController _controller = new();
    private PlayerViewModel? _playerViewModel;
    private bool _outputDeviceLoaded;
    private bool _outputModeLoaded;
    private bool _isUpdatingDeviceCombo;
    private bool _isOpeningControlPanel;

    public AudioOutputSettingsSection()
    {
        InitializeComponent();
        OutputModeComboBox.ItemsSource = AudioOutputDraftController.ModeOptions;
        OutputModeComboBox.SelectedItem = AudioOutputDraftController.ModeOptions[0];
        OutputModeHintText.Text = AudioOutputDraftController.SharedModeHint;
    }

    public event EventHandler<bool>? ControlPanelBusyChanged;

    public bool IsOpeningControlPanel => _isOpeningControlPanel;

    public bool IsDeviceLoaded => _outputDeviceLoaded;

    public bool IsModeLoaded => _outputModeLoaded;

    public void Initialize(PlayerViewModel? playerViewModel)
    {
        _playerViewModel = playerViewModel;
    }

    public void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var wasapiDevices = _playerViewModel?.GetAvailableOutputDevices() ?? Array.Empty<AudioDeviceInfo>();
        var installedAsioDrivers = _playerViewModel?.GetAvailableAsioDrivers() ?? Array.Empty<string>();
        var parsedMode = AudioOutputModes.ParseOrDefault(settings.OutputMode);

        _controller.Load(
            wasapiDevices,
            settings.PreferredDeviceId,
            settings.PreferredDeviceName,
            installedAsioDrivers,
            settings.PreferredAsioDriver,
            parsedMode);

        _isUpdatingDeviceCombo = true;
        try
        {
            OutputModeComboBox.SelectedItem = AudioOutputDraftController.GetModeOption(_controller.ActiveMode);
            ApplyDeviceList(_controller.GetDeviceListForActiveMode(_isOpeningControlPanel));
        }
        finally
        {
            _isUpdatingDeviceCombo = false;
        }

        OutputModeHintText.Text = _controller.ModeHint;
        _outputDeviceLoaded = true;
        _outputModeLoaded = true;
        UpdateAsioControlPanelButtonState();
    }

    public AudioOutputDraftSnapshot CaptureDraft()
    {
        CaptureCurrentModeDraft();
        var selectedMode = (OutputModeComboBox.SelectedItem as AudioOutputModeOption)?.Mode
            ?? _controller.ActiveMode;

        return new AudioOutputDraftSnapshot(
            _outputDeviceLoaded,
            _outputModeLoaded,
            _controller.WasapiSelection,
            _controller.AsioDriver,
            selectedMode);
    }

    private void OutputModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OutputModeComboBox.SelectedItem is not AudioOutputModeOption option)
            return;

        if (!_outputModeLoaded || _isUpdatingDeviceCombo)
        {
            OutputModeHintText.Text = AudioOutputDraftController.FormatModeHint(option.Mode);
            return;
        }

        CaptureCurrentModeDraft();

        _isUpdatingDeviceCombo = true;
        try
        {
            ApplyDeviceList(_controller.SwitchMode(option.Mode, _isOpeningControlPanel));
        }
        finally
        {
            _isUpdatingDeviceCombo = false;
        }

        OutputModeHintText.Text = _controller.ModeHint;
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
        _controller.SelectDevice(OutputDeviceComboBox.SelectedItem as AudioOutputDeviceOption);
    }

    private void ApplyDeviceList(AudioOutputDeviceList deviceList)
    {
        OutputDeviceComboBox.ItemsSource = deviceList.Options;
        OutputDeviceComboBox.SelectedItem = deviceList.SelectedOption;
        OutputDeviceComboBox.IsEnabled = deviceList.IsEnabled;
    }

    private void UpdateAsioControlPanelButtonState()
    {
        if (OpenAsioControlPanelButton is null)
            return;

        OpenAsioControlPanelButton.Visibility = _controller.IsAsioMode
            ? Visibility.Visible
            : Visibility.Collapsed;
        OpenAsioControlPanelButton.IsEnabled = _controller.CanOpenAsioControlPanel(_isOpeningControlPanel);
    }

    private void SetControlPanelBusy(bool busy)
    {
        _isOpeningControlPanel = busy;
        OutputModeComboBox.IsEnabled = !busy;
        OutputDeviceComboBox.IsEnabled = _controller.IsDeviceComboEnabled(busy);
        UpdateAsioControlPanelButtonState();
        ControlPanelBusyChanged?.Invoke(this, busy);
    }

    private async void OpenAsioControlPanel_Click(object sender, RoutedEventArgs e)
    {
        if (_isOpeningControlPanel || _playerViewModel is null || !_controller.IsAsioMode)
            return;

        CaptureCurrentModeDraft();
        if (!_controller.CanOpenAsioControlPanel(isBusy: false) || _controller.AsioDriver is not { } driver)
            return;

        SetControlPanelBusy(true);
        try
        {
            await _playerViewModel.OpenAsioControlPanelAsync(driver).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(Window.GetWindow(this), "音频输出", ex.Message);
        }
        finally
        {
            SetControlPanelBusy(false);
        }
    }
}
