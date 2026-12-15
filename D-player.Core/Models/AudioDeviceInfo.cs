namespace DPlayer.Models;

/// <summary>
/// 音频输出设备的元信息 —— 由 <see cref="DPlayer.Services.WasapiAudioDeviceManager"/> 按需枚举并提供给设备切换 UI。
/// </summary>
/// <param name="Id">设备 ID（一般为 MMDevice.ID）。</param>
/// <param name="Name">用户可读的设备名称。</param>
/// <param name="IsDefault">是否为系统默认输出设备。</param>
public sealed record AudioDeviceInfo(
    string Id,
    string Name,
    bool IsDefault);
