namespace DPlayer.Services;

/// <summary>
/// 目标音频输出设备不存在、未开启电源或无法打开时抛出的异常（严格防误外放：绝不回退默认设备）。
/// </summary>
public sealed class AudioOutputUnavailableException : InvalidOperationException
{
    /// <summary>不可用的设备 ID；为 <see langword="null"/> 时表示系统默认输出无可用终端。</summary>
    public string? DeviceId { get; }

    public AudioOutputUnavailableException(string? deviceId, string message, Exception? innerException = null)
        : base(message, innerException) => DeviceId = deviceId;
}
