using CommunityToolkit.Mvvm.ComponentModel;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

public partial class PlayerViewModel
{
    private readonly IAudioDeviceManager? _deviceManager;
    private readonly SynchronizationContext? _syncContext = SynchronizationContext.Current;
    private long _deviceSelectVersion;

    // ====== Phase 31 / 32 / 35: 音频输出设备、WASAPI 与 ASIO 三态输出模式 ======

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasCustomOutputDevice),
        nameof(HasCustomOutputSettings),
        nameof(OutputDeviceToolTip))]
    private string? _selectedDeviceId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputDeviceToolTip))]
    private string? _selectedDeviceName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputDeviceToolTip))]
    private string? _selectedAsioDriver;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsExclusiveMode),
        nameof(IsAsioMode),
        nameof(HasCustomOutputSettings),
        nameof(OutputDeviceToolTip),
        nameof(SampleRateText),
        nameof(CollapsedSubtitleText))]
    private AudioOutputMode _outputMode = AudioOutputMode.WasapiShared;

    public bool IsExclusiveMode => OutputMode == AudioOutputMode.WasapiExclusive;

    public bool IsAsioMode => OutputMode == AudioOutputMode.Asio;

    public bool HasCustomOutputDevice => SelectedDeviceId is not null;

    public bool HasCustomOutputSettings => HasCustomOutputDevice || IsExclusiveMode || IsAsioMode;

    public string OutputDeviceToolTip
    {
        get
        {
            if (IsAsioMode)
            {
                return $"音频输出：{SelectedAsioDriver ?? "未选择 ASIO 驱动"}（ASIO）";
            }

            var target = HasCustomOutputDevice
                ? SelectedDeviceName ?? "指定设备"
                : "系统默认输出";
            return IsExclusiveMode
                ? $"音频输出：{target}（WASAPI 独占）"
                : $"音频输出：{target}";
        }
    }

    /// <summary>输出设备不可用或断开错误事件，转发自播放服务。</summary>
    public event Action<string>? OutputDeviceError;

    private void InitializeOutputPreferences(AppSettings settings)
    {
        var (deviceId, deviceName) = NormalizeSelection(settings.PreferredDeviceId, settings.PreferredDeviceName);
        ApplyDeviceSelection(deviceId, deviceName);

        var asioDriver = NormalizeAsioDriver(settings.PreferredAsioDriver);
        ApplyAsioDriverSelection(asioDriver);

        var mode = AudioOutputModes.ParseOrDefault(settings.OutputMode);
        ApplyOutputMode(mode);
    }

    private void HandleOutputDeviceError(string message)
        => OutputDeviceError?.Invoke(message);

    private void HandleSelectedDeviceChanged()
    {
        if (_disposed) return;
        if (_syncContext is { } ctx && SynchronizationContext.Current != ctx)
        {
            ctx.Post(_ => SyncSelectedDeviceFromManager(), null);
            return;
        }

        SyncSelectedDeviceFromManager();
    }

    private void SyncSelectedDeviceFromManager()
    {
        if (_disposed || _deviceManager is null) return;
        var nextId = NormalizeDeviceId(_deviceManager.SelectedDeviceId);
        SelectedDeviceId = nextId;
        SelectedDeviceName = nextId is null ? null : NormalizeDeviceName(_deviceManager.SelectedDeviceName);
        SelectedAsioDriver = NormalizeAsioDriver(_deviceManager.SelectedAsioDriver);
        OutputMode = AudioOutputModes.Normalize(_deviceManager.OutputMode);
    }

    // —— 输出设备与输出模式枚举、热切 ——

    /// <summary>按需枚举当前在线的音频输出设备。</summary>
    public IReadOnlyList<AudioDeviceInfo> GetAvailableOutputDevices()
        => _deviceManager?.EnumerateDevices() ?? Array.Empty<AudioDeviceInfo>();

    /// <summary>按需枚举本机已安装的 64 位 ASIO 驱动。</summary>
    public IReadOnlyList<string> GetAvailableAsioDrivers()
        => _deviceManager?.EnumerateAsioDrivers() ?? Array.Empty<string>();

    /// <summary>在专属 STA 线程打开指定 ASIO 驱动的原生控制面板。</summary>
    public Task OpenAsioControlPanelAsync(string driverName)
    {
        if (_deviceManager is null)
            return Task.FromException(new AudioOutputUnavailableException(driverName, "当前环境未初始化音频设备管理器，无法打开 ASIO 控制面板。"));

        return _deviceManager.OpenAsioControlPanelAsync(driverName);
    }

    /// <summary>
    /// 底部快捷菜单点击 WASAPI 输出设备入口：更新选中设备、持久化偏好，
    /// 并仅在切换设备或当前输出不可用时触发重建输出链。
    /// </summary>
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

    /// <summary>
    /// 底部快捷菜单选择 ASIO 驱动入口：与 WASAPI 选设备/切模式共用代际守卫，
    /// 正交持久化 <c>PreferredAsioDriver</c>，并在处于 ASIO 模式时触发热切或故障重试。
    /// </summary>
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

    /// <summary>
    /// 底部快捷菜单切换三态输出模式入口：与设备选择共用代际计数器，
    /// 首次切入 ASIO 且尚无偏好时仅在整机恰好安装 1 个 ASIO 驱动时自动选中，多驱动绝不盲选首项，
    /// 且以 <c>attachOutput: false</c> 静默释放旧输出退回待命态，等用户选定驱动或按播放后再挂载/提示。
    /// </summary>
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
            {
                autoSelectedAsio = NormalizeAsioDriver(installed[0]);
            }
            else if (installed.Count > 1)
            {
                deferAsioAttach = true;
            }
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

    /// <summary>
    /// 设置弹窗统一落盘后的输出设备与模式同步入口：不重复写盘，
    /// 仅当当前实际生效的输出目标真正变化时触发切流（刻意不检查 <c>IsOutputUnavailable</c>，保护启动无输出待命态）。
    /// </summary>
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
