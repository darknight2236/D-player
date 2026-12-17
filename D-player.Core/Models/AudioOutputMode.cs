namespace DPlayer.Models;

/// <summary>WASAPI 音频输出模式。</summary>
public enum AudioOutputMode
{
    /// <summary>WASAPI 共享模式（经过系统混音器，多应用共存）。</summary>
    WasapiShared = 0,

    /// <summary>WASAPI 独占模式（绕过系统混音器，原生采样率直通）。</summary>
    WasapiExclusive = 1
}

/// <summary><see cref="AudioOutputMode"/> 与 settings.json 字符串值的双向映射辅助。</summary>
public static class AudioOutputModes
{
    public const string WasapiSharedValue = "WasapiShared";
    public const string WasapiExclusiveValue = "WasapiExclusive";

    public static AudioOutputMode ParseOrDefault(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return AudioOutputMode.WasapiShared;
        }

        return string.Equals(value.Trim(), WasapiExclusiveValue, StringComparison.OrdinalIgnoreCase)
            ? AudioOutputMode.WasapiExclusive
            : AudioOutputMode.WasapiShared;
    }

    public static AudioOutputMode Normalize(AudioOutputMode mode) =>
        mode == AudioOutputMode.WasapiExclusive
            ? AudioOutputMode.WasapiExclusive
            : AudioOutputMode.WasapiShared;

    public static string ToSettingValue(this AudioOutputMode mode) =>
        mode == AudioOutputMode.WasapiExclusive
            ? WasapiExclusiveValue
            : WasapiSharedValue;
}
