namespace DPlayer.Models;

/// <summary>音频输出模式。</summary>
public enum AudioOutputMode
{
    /// <summary>WASAPI 共享模式（经过系统混音器，多应用共存）。</summary>
    WasapiShared = 0,

    /// <summary>WASAPI 独占模式（绕过系统混音器，原生采样率直通）。</summary>
    WasapiExclusive = 1,

    /// <summary>ASIO 模式（绕过 Windows 音频栈，原生采样率直通 ASIO 驱动）。</summary>
    Asio = 2
}

/// <summary><see cref="AudioOutputMode"/> 与 settings.json 字符串值的双向映射辅助。</summary>
public static class AudioOutputModes
{
    public const string WasapiSharedValue = "WasapiShared";
    public const string WasapiExclusiveValue = "WasapiExclusive";
    public const string AsioValue = "Asio";

    public static AudioOutputMode ParseOrDefault(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return AudioOutputMode.WasapiShared;
        }

        var trimmed = value.Trim();
        if (string.Equals(trimmed, WasapiExclusiveValue, StringComparison.OrdinalIgnoreCase))
        {
            return AudioOutputMode.WasapiExclusive;
        }

        if (string.Equals(trimmed, AsioValue, StringComparison.OrdinalIgnoreCase))
        {
            return AudioOutputMode.Asio;
        }

        return AudioOutputMode.WasapiShared;
    }

    public static AudioOutputMode Normalize(AudioOutputMode mode) => mode switch
    {
        AudioOutputMode.WasapiExclusive => AudioOutputMode.WasapiExclusive,
        AudioOutputMode.Asio => AudioOutputMode.Asio,
        _ => AudioOutputMode.WasapiShared
    };

    public static string ToSettingValue(this AudioOutputMode mode) => mode switch
    {
        AudioOutputMode.WasapiExclusive => WasapiExclusiveValue,
        AudioOutputMode.Asio => AsioValue,
        _ => WasapiSharedValue
    };
}
