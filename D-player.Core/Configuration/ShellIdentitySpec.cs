using DPlayer.Models;

namespace DPlayer.Configuration;

/// <summary>
/// WPF 桌面壳 Windows Shell 身份常量与纯判定逻辑（供启动期 AUMID 绑定、开始菜单快捷方式及 HKCU OpenWith 幂等维护使用）。
/// </summary>
public static class ShellIdentitySpec
{
    public const string AppUserModelId = "DPlayer.Desktop";
    public const string DisplayName = "D-player";
    public const string ShortcutFileName = "D-player.lnk";
    public const string SkipRegistrationEnvVar = "DPLAYER_SKIP_SHELL_REGISTRATION";

    public const string AudioProgId = "DPlayer.Audio";
    public const string PlaylistProgId = "DPlayer.Playlist";
    public const string AudioFriendlyTypeName = "D-player 音频文件";
    public const string PlaylistFriendlyTypeName = "D-player 播放列表";

    private const string ExecutableFileName = "D-player.exe";

    public static string FormatOpenCommand(string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var normalized = NormalizePath(exePath) ?? exePath.Trim();
        return $"\"{normalized}\" \"%1\"";
    }

    public static string FormatDefaultIcon(string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var normalized = NormalizePath(exePath) ?? exePath.Trim();
        return $"{normalized},0";
    }

    public static string? GetOpenWithProgId(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return null;

        var trimmed = extension.Trim();
        if (!trimmed.StartsWith('.') || trimmed.Length < 2)
            return null;
        if (trimmed.LastIndexOf('.') != 0 || trimmed.IndexOfAny(['\\', '/', '|']) >= 0)
            return null;

        if (AudioConstants.IsPlaylistFile(trimmed))
            return PlaylistProgId;

        if (AudioConstants.IsSupportedInputFile(trimmed))
            return AudioProgId;

        return null;
    }

    public static bool IsRegisterableExecutable(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
            return false;

        try
        {
            return Path.IsPathRooted(processPath)
                && string.Equals(Path.GetFileName(processPath), ExecutableFileName, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool IsRegistrationSkipped(string? envValue)
    {
        if (string.IsNullOrWhiteSpace(envValue))
            return false;

        var trimmed = envValue.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    public static bool NeedsShortcutUpdate(
        bool shortcutExists,
        string? existingTargetPath,
        string? existingIconPath,
        int existingIconIndex,
        string? existingAumid,
        string expectedExePath,
        string expectedAumid)
    {
        if (!shortcutExists)
            return true;

        if (existingIconIndex != 0)
            return true;

        if (!string.Equals(existingAumid, expectedAumid, StringComparison.Ordinal))
            return true;

        var normalizedExpectedExe = NormalizePath(expectedExePath);
        if (normalizedExpectedExe is null)
            return true;

        var normalizedTarget = NormalizePath(existingTargetPath);
        var normalizedIcon = NormalizePath(existingIconPath);
        return !string.Equals(normalizedTarget, normalizedExpectedExe, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(normalizedIcon, normalizedExpectedExe, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            return Path.GetFullPath(path.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
