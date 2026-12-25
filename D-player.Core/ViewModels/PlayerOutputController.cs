using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// 音频输出设备与 WASAPI/ASIO 三态输出模式控制器。
/// 负责设备归一化、代际并发仲裁、ASIO 单/多驱动选择以及跨线程设备变更封送。
/// </summary>
internal sealed class PlayerOutputController : IDisposable
{
    private readonly IPlaybackService _player;
    private readonly ISettingsPersistence _persistence;
    private readonly IAudioDeviceManager? _deviceManager;
    private readonly SynchronizationContext? _syncContext;
    private readonly Action<string> _notifyPropertyChanged;
    private readonly Action _onDisplayCascadeChanged;

    private string? _selectedDeviceId;
    private string? _selectedDeviceName;
    private string? _selectedAsioDriver;
    private AudioOutputMode _outputMode = AudioOutputMode.WasapiShared;
    private long _deviceSelectVersion;
    private volatile bool _disposed;

    public PlayerOutputController(
        IPlaybackService player,
        ISettingsPersistence persistence,
        IAudioDeviceManager? deviceManager,
        SynchronizationContext? syncContext,
        Action<string> notifyPropertyChanged,
        Action onDisplayCascadeChanged)
    {
        _player = player;
        _persistence = persistence;
        _deviceManager = deviceManager;
        _syncContext = syncContext;
        _notifyPropertyChanged = notifyPropertyChanged;
        _onDisplayCascadeChanged = onDisplayCascadeChanged;

        _player.OutputDeviceError += HandleOutputDeviceError;
        if (_deviceManager is not null)
            _deviceManager.SelectedDeviceChanged += HandleSelectedDeviceChanged;
    }

    public event Action<string>? OutputDeviceError;

    public string? SelectedDeviceId
    {
        get => _selectedDeviceId;
        set
        {
            if (string.Equals(_selectedDeviceId, value, StringComparison.Ordinal))
                return;

            _selectedDeviceId = value;
            _notifyPropertyChanged(nameof(SelectedDeviceId));
            _notifyPropertyChanged(nameof(HasCustomOutputDevice));
            _notifyPropertyChanged(nameof(HasCustomOutputSettings));
            _notifyPropertyChanged(nameof(OutputDeviceToolTip));
            _onDisplayCascadeChanged();
        }
    }

    public string? SelectedDeviceName
    {
        get => _selectedDeviceName;
        set
        {
            if (string.Equals(_selectedDeviceName, value, StringComparison.Ordinal))
                return;

            _selectedDeviceName = value;
            _notifyPropertyChanged(nameof(SelectedDeviceName));
            _notifyPropertyChanged(nameof(OutputDeviceToolTip));
            _onDisplayCascadeChanged();
        }
    }

    public string? SelectedAsioDriver
    {
        get => _selectedAsioDriver;
        set
        {
            if (string.Equals(_selectedAsioDriver, value, StringComparison.Ordinal))
                return;

            _selectedAsioDriver = value;
            _notifyPropertyChanged(nameof(SelectedAsioDriver));
            _notifyPropertyChanged(nameof(OutputDeviceToolTip));
            _onDisplayCascadeChanged();
        }
    }

    public AudioOutputMode OutputMode
    {
        get => _outputMode;
        set
        {
            if (_outputMode == value)
                return;

            _outputMode = value;
            _notifyPropertyChanged(nameof(OutputMode));
            _notifyPropertyChanged(nameof(IsExclusiveMode));
            _notifyPropertyChanged(nameof(IsAsioMode));
            _notifyPropertyChanged(nameof(HasCustomOutputSettings));
            _notifyPropertyChanged(nameof(OutputDeviceToolTip));
            _onDisplayCascadeChanged();
        }
    }

    public bool IsExclusiveMode => OutputMode == AudioOutputMode.WasapiExclusive;

    public bool IsAsioMode => OutputMode == AudioOutputMode.Asio;

    public bool HasCustomOutputDevice => SelectedDeviceId is not null;

    public bool HasCustomOutputSettings => HasCustomOutputDevice || IsExclusiveMode || IsAsioMode;

    public string OutputDeviceToolTip
    {
        get
        {
            if (IsAsioMode)
                return $"音频输出：{SelectedAsioDriver ?? "未选择 ASIO 驱动"}（ASIO）";

            var target = HasCustomOutputDevice
                ? SelectedDeviceName ?? "指定设备"
                : "系统默认输出";
            return IsExclusiveMode
                ? $"音频输出：{target}（WASAPI 独占）"
                : $"音频输出：{target}";
        }
    }

    /// <summary>构造期同步输出偏好到内存与管理器（零硬件枚举、零写盘）。</summary>
    public void Initialize(AppSettings settings)
    {
        var (deviceId, deviceName) = NormalizeSelection(settings.PreferredDeviceId, settings.PreferredDeviceName);
        ApplyDeviceSelection(deviceId, deviceName);

        var asioDriver = NormalizeAsioDriver(settings.PreferredAsioDriver);
        ApplyAsioDriverSelection(asioDriver);

        var mode = AudioOutputModes.ParseOrDefault(settings.OutputMode);
        ApplyOutputMode(mode);
    }

    public IReadOnlyList<AudioDeviceInfo> GetAvailableOutputDevices()
        => _deviceManager?.EnumerateDevices() ?? Array.Empty<AudioDeviceInfo>();

    public IReadOnlyList<string> GetAvailableAsioDrivers()
        => _deviceManager?.EnumerateAsioDrivers() ?? Array.Empty<string>();

    public Task OpenAsioControlPanelAsync(string driverName)
    {
        if (_deviceManager is null)
        {
            return Task.FromException(new AudioOutputUnavailableException(
                driverName,
                "当前环境未初始化音频设备管理器，无法打开 ASIO 控制面板。"));
        }

        return _deviceManager.OpenAsioControlPanelAsync(driverName);
    }

    public async Task SelectOutputDeviceAsync(string? deviceId, string? deviceName = null)
    {
        var previousId = SelectedDeviceId;
        var previousName = SelectedDeviceName;
        var (nextId, nextName) = NormalizeSelection(deviceId, deviceName);

        bool sameDevice = string.Equals(previousId, nextId, StringComparison.OrdinalIgnoreCase);
        bool sameName = string.Equals(previousName, nextName, StringComparison.Ordinal);

        if (sameDevice && (IsAsioMode || !_player.IsOutputUnavailable))
        {
            if (!string.Equals(previousId, nextId, StringComparison.Ordinal) || !sameName)
            {
                ApplyDeviceSelection(nextId, nextName);
                await _persistence.UpdateAsync(s => s with
                {
                    PreferredDeviceId = nextId,
                    PreferredDeviceName = nextName
                });
            }

            return;
        }

        var version = Interlocked.Increment(ref _deviceSelectVersion);
        ApplyDeviceSelection(nextId, nextName);

        await _persistence.UpdateAsync(s => s with
        {
            PreferredDeviceId = nextId,
            PreferredDeviceName = nextName
        });

        if (version != Volatile.Read(ref _deviceSelectVersion))
            return;

        if (!IsAsioMode)
            await _player.SwitchOutputAsync();
    }

    public async Task SelectAsioDriverAsync(string? driverName)
    {
        var previousDriver = SelectedAsioDriver;
        var nextDriver = NormalizeAsioDriver(driverName);
        bool sameDriver = string.Equals(previousDriver, nextDriver, StringComparison.OrdinalIgnoreCase);

        if (sameDriver && (!IsAsioMode || !_player.IsOutputUnavailable))
        {
            if (!string.Equals(previousDriver, nextDriver, StringComparison.Ordinal))
            {
                ApplyAsioDriverSelection(nextDriver);
                await _persistence.UpdateAsync(s => s with { PreferredAsioDriver = nextDriver });
            }

            return;
        }

        var version = Interlocked.Increment(ref _deviceSelectVersion);
        ApplyAsioDriverSelection(nextDriver);

        await _persistence.UpdateAsync(s => s with { PreferredAsioDriver = nextDriver });

        if (version != Volatile.Read(ref _deviceSelectVersion))
            return;

        if (IsAsioMode)
            await _player.SwitchOutputAsync();
    }

    public async Task SelectOutputModeAsync(AudioOutputMode mode)
    {
        var nextMode = AudioOutputModes.Normalize(mode);
        if (OutputMode == nextMode && !_player.IsOutputUnavailable)
            return;

        string? autoSelectedAsio = null;
        bool deferAsioAttach = false;

        if (nextMode == AudioOutputMode.Asio && SelectedAsioDriver is null)
        {
            var installed = GetAvailableAsioDrivers();
            if (installed.Count == 1)
                autoSelectedAsio = NormalizeAsioDriver(installed[0]);
            else if (installed.Count > 1)
                deferAsioAttach = true;
        }

        if (OutputMode == nextMode && deferAsioAttach)
            return;

        var version = Interlocked.Increment(ref _deviceSelectVersion);
        if (autoSelectedAsio is not null)
            ApplyAsioDriverSelection(autoSelectedAsio);

        ApplyOutputMode(nextMode);

        await _persistence.UpdateAsync(s => autoSelectedAsio is not null
            ? s with
            {
                OutputMode = nextMode.ToSettingValue(),
                PreferredAsioDriver = autoSelectedAsio
            }
            : s with
            {
                OutputMode = nextMode.ToSettingValue()
            });

        if (version != Volatile.Read(ref _deviceSelectVersion))
            return;

        await _player.SwitchOutputAsync(attachOutput: !deferAsioAttach);
    }

    public async Task ApplyDialogOutputDeviceAsync(
        string? deviceId,
        string? deviceName = null,
        AudioOutputMode outputMode = AudioOutputMode.WasapiShared,
        string? asioDriver = null,
        bool updateAsioDriver = false)
    {
        var previousId = SelectedDeviceId;
        var previousMode = OutputMode;
        var previousAsio = SelectedAsioDriver;

        var (nextId, nextName) = NormalizeSelection(deviceId, deviceName);
        var nextMode = AudioOutputModes.Normalize(outputMode);
        var nextAsio = updateAsioDriver ? NormalizeAsioDriver(asioDriver) : previousAsio;

        bool wasapiDeviceChanged = !string.Equals(previousId, nextId, StringComparison.OrdinalIgnoreCase);
        bool asioDriverChanged = updateAsioDriver && !string.Equals(previousAsio, nextAsio, StringComparison.OrdinalIgnoreCase);
        bool modeChanged = previousMode != nextMode;
        bool activeTargetChanged = modeChanged || (nextMode == AudioOutputMode.Asio ? asioDriverChanged : wasapiDeviceChanged);

        var version = Interlocked.Increment(ref _deviceSelectVersion);
        ApplyDeviceSelection(nextId, nextName);
        if (updateAsioDriver)
            ApplyAsioDriverSelection(nextAsio);
        ApplyOutputMode(nextMode);

        if (activeTargetChanged && version == Volatile.Read(ref _deviceSelectVersion))
        {
            bool deferAsioAttach = nextMode == AudioOutputMode.Asio &&
                                   SelectedAsioDriver is null &&
                                   GetAvailableAsioDrivers().Count > 1;
            await _player.SwitchOutputAsync(attachOutput: !deferAsioAttach);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _player.OutputDeviceError -= HandleOutputDeviceError;
        if (_deviceManager is not null)
            _deviceManager.SelectedDeviceChanged -= HandleSelectedDeviceChanged;
    }

    private void HandleOutputDeviceError(string message)
        => OutputDeviceError?.Invoke(message);

    private void HandleSelectedDeviceChanged()
    {
        if (_disposed)
            return;

        if (_syncContext is { } ctx && SynchronizationContext.Current != ctx)
        {
            ctx.Post(_ => SyncSelectedDeviceFromManager(), null);
            return;
        }

        SyncSelectedDeviceFromManager();
    }

    private void SyncSelectedDeviceFromManager()
    {
        if (_disposed || _deviceManager is null)
            return;

        var nextId = NormalizeDeviceId(_deviceManager.SelectedDeviceId);
        SelectedDeviceId = nextId;
        SelectedDeviceName = nextId is null ? null : NormalizeDeviceName(_deviceManager.SelectedDeviceName);
        SelectedAsioDriver = NormalizeAsioDriver(_deviceManager.SelectedAsioDriver);
        OutputMode = AudioOutputModes.Normalize(_deviceManager.OutputMode);
    }

    private void ApplyDeviceSelection(string? deviceId, string? deviceName)
    {
        SelectedDeviceId = deviceId;
        SelectedDeviceName = deviceName;
        _deviceManager?.SelectDevice(deviceId, deviceName);
    }

    private void ApplyAsioDriverSelection(string? driverName)
    {
        SelectedAsioDriver = driverName;
        _deviceManager?.SelectAsioDriver(driverName);
    }

    private void ApplyOutputMode(AudioOutputMode mode)
    {
        var normalized = AudioOutputModes.Normalize(mode);
        OutputMode = normalized;
        _deviceManager?.SelectOutputMode(normalized);
    }

    private (string? Id, string? Name) NormalizeSelection(string? deviceId, string? deviceName)
    {
        var nextId = NormalizeDeviceId(deviceId);
        if (nextId is null)
            return (null, null);

        var nextName = NormalizeDeviceName(deviceName);
        if (nextName is not null)
            return (nextId, nextName);

        if (SelectedDeviceId is not null &&
            string.Equals(SelectedDeviceId, nextId, StringComparison.OrdinalIgnoreCase))
        {
            return (nextId, SelectedDeviceName);
        }

        return (nextId, null);
    }

    private static string? NormalizeDeviceId(string? deviceId)
        => string.IsNullOrWhiteSpace(deviceId) ? null : deviceId.Trim();

    private static string? NormalizeDeviceName(string? deviceName)
        => string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();

    private static string? NormalizeAsioDriver(string? driverName)
        => string.IsNullOrWhiteSpace(driverName) ? null : driverName.Trim();
}
