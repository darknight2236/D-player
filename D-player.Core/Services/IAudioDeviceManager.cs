using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 音频输出设备管理抽象 —— 基于 WASAPI 枚举在线渲染设备并维护当前选中的输出设备偏好。
/// </summary>
public interface IAudioDeviceManager
{
    /// <summary>按需枚举当前在线的音频渲染设备（DataFlow.Render + DeviceState.Active）。</summary>
    IReadOnlyList<AudioDeviceInfo> EnumerateDevices();

    /// <summary>当前选中的设备 ID；null 表示「系统默认输出」。</summary>
    string? SelectedDeviceId { get; }

    /// <summary>当前选中设备的名称快照；<see cref="SelectedDeviceId"/> 为 null 时恒为 null。</summary>
    string? SelectedDeviceName { get; }

    /// <summary>当前选中的 WASAPI 输出模式；默认 <see cref="AudioOutputMode.WasapiShared"/>。</summary>
    AudioOutputMode OutputMode { get; }

    /// <summary>更新内存中的当前选中设备（不直接触发切流或写盘）。</summary>
    void SelectDevice(string? deviceId, string? deviceName = null);

    /// <summary>更新内存中的当前输出模式（不直接触发切流或写盘）。</summary>
    void SelectOutputMode(AudioOutputMode mode);

    /// <summary><see cref="SelectedDeviceId"/>、<see cref="SelectedDeviceName"/> 或 <see cref="OutputMode"/> 发生变化时触发。</summary>
    event Action? SelectedDeviceChanged;
}
