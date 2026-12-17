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

    // ====== Phase 31 / 32: 音频输出设备与 WASAPI 输出模式 ======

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
    [NotifyPropertyChangedFor(
        nameof(IsExclusiveMode),
        nameof(HasCustomOutputSettings),
        nameof(OutputDeviceToolTip),
        nameof(SampleRateText))]
    private AudioOutputMode _outputMode = AudioOutputMode.WasapiShared;

    public bool IsExclusiveMode => OutputMode == AudioOutputMode.WasapiExclusive;

    public bool HasCustomOutputDevice => SelectedDeviceId is not null;

    public bool HasCustomOutputSettings => HasCustomOutputDevice || IsExclusiveMode;

    public string OutputDeviceToolTip
    {
        get
        {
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
        OutputMode = AudioOutputModes.Normalize(_deviceManager.OutputMode);
    }

    // —— 输出设备与输出模式枚举、热切 ——

    /// <summary>按需枚举当前在线的音频输出设备。</summary>
    public IReadOnlyList<AudioDeviceInfo> GetAvailableOutputDevices()
        => _deviceManager?.EnumerateDevices() ?? Array.Empty<AudioDeviceInfo>();

    /// <summary>
    /// 底部快捷菜单点击输出设备入口：更新选中设备、持久化偏好，
    /// 并仅在切换设备或当前输出不可用时触发重建输出链。
    /// </summary>
    public async Task SelectOutputDeviceAsync(string? deviceId, string? deviceName = null)
    {
        var previousId = SelectedDeviceId;
        var previousName = SelectedDeviceName;
        var (nextId, nextName) = NormalizeSelection(deviceId, deviceName);

        bool sameDevice = string.Equals(previousId, nextId, StringComparison.OrdinalIgnoreCase);
        bool sameName = string.Equals(previousName, nextName, StringComparison.Ordinal);

        if (sameDevice && !_player.IsOutputUnavailable)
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

        await _player.SwitchOutputAsync();
    }

    /// <summary>
    /// 底部快捷菜单切换 WASAPI 输出模式入口：与 <see cref="SelectOutputDeviceAsync"/> 共用代际计数器，
    /// 更新内存与管理器、持久化 <c>OutputMode</c>，并在模式变化或输出不可用时触发重建输出链。
    /// </summary>
    public async Task SelectOutputModeAsync(AudioOutputMode mode)
    {
        var nextMode = AudioOutputModes.Normalize(mode);
        if (OutputMode == nextMode && !_player.IsOutputUnavailable)
            return;

        var version = Interlocked.Increment(ref _deviceSelectVersion);
        ApplyOutputMode(nextMode);

        await _persistence.UpdateAsync(s => s with
        {
            OutputMode = nextMode.ToSettingValue()
        });

        if (version != Volatile.Read(ref _deviceSelectVersion))
            return;

        await _player.SwitchOutputAsync();
    }

    /// <summary>
    /// 设置弹窗统一落盘后的输出设备与模式同步入口：不重复写盘，仅在设备 ID 或输出模式变化时触发切流。
    /// </summary>
    public async Task ApplyDialogOutputDeviceAsync(
        string? deviceId,
        string? deviceName = null,
        AudioOutputMode outputMode = AudioOutputMode.WasapiShared)
    {
        var previousId = SelectedDeviceId;
        var previousMode = OutputMode;
        var (nextId, nextName) = NormalizeSelection(deviceId, deviceName);
        var nextMode = AudioOutputModes.Normalize(outputMode);

        bool deviceChanged = !string.Equals(previousId, nextId, StringComparison.OrdinalIgnoreCase);
        bool modeChanged = previousMode != nextMode;

        var version = Interlocked.Increment(ref _deviceSelectVersion);
        ApplyDeviceSelection(nextId, nextName);
        ApplyOutputMode(nextMode);

        if ((deviceChanged || modeChanged) && version == Volatile.Read(ref _deviceSelectVersion))
            await _player.SwitchOutputAsync();
    }

    private void ApplyDeviceSelection(string? deviceId, string? deviceName)
    {
        SelectedDeviceId = deviceId;
        SelectedDeviceName = deviceName;
        _deviceManager?.SelectDevice(deviceId, deviceName);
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
}
