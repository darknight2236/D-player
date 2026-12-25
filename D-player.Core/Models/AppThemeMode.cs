namespace DPlayer.Models;

/// <summary>应用外观主题模式。</summary>
public enum AppThemeMode
{
    /// <summary>深色主题（Aero × Fluent 暗调玻璃）。</summary>
    Dark = 0,

    /// <summary>浅色主题（Aero × Fluent 日间磨砂玻璃）。</summary>
    Light = 1,

    /// <summary>跟随 Windows 系统主题（暗/浅自动切换）。</summary>
    System = 2
}

/// <summary><see cref="AppThemeMode"/> 与 settings.json 字符串值的双向映射辅助。</summary>
public static class AppThemeModes
{
    public const string DarkValue = "Dark";
    public const string LightValue = "Light";
    public const string SystemValue = "System";

    /// <summary>将设置字符串解析为 <see cref="AppThemeMode"/>；大小写不敏感，未知或空值回落到 <see cref="AppThemeMode.Dark"/>。</summary>
    public static AppThemeMode Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return AppThemeMode.Dark;
        }

        var trimmed = value.Trim();
        if (string.Equals(trimmed, LightValue, StringComparison.OrdinalIgnoreCase))
        {
            return AppThemeMode.Light;
        }

        if (string.Equals(trimmed, SystemValue, StringComparison.OrdinalIgnoreCase))
        {
            return AppThemeMode.System;
        }

        return AppThemeMode.Dark;
    }

    /// <summary>将 <see cref="AppThemeMode"/> 转换为持久化的设置字符串。</summary>
    public static string ToSettingValue(this AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => LightValue,
        AppThemeMode.System => SystemValue,
        _ => DarkValue
    };
}
