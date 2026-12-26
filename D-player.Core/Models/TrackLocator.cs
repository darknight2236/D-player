using System.Globalization;
using System.IO;

namespace DPlayer.Models;

/// <summary>
/// 统一处理实体音频路径与外部 .cue 虚拟分轨路径（格式：&lt;NormalizedCueFullPath&gt;|&lt;TrackNumber:D2&gt;）。
/// 选用 '|' 作为分隔符是因为 Windows 禁止文件名与目录名包含 '|'，与真实路径零碰撞。
/// </summary>
public static class TrackLocator
{
    public const char Separator = '|';

    /// <summary>
    /// 由 Services.Cue 层（<c>CueSheetCache</c>）在程序集初始化时注册，
    /// 避免 <c>DPlayer.Models</c> 反向引用 <c>DPlayer.Services.Cue</c> 产生循环依赖与分层越界。
    /// </summary>
    internal static Func<string, bool>? CueTrackExistsResolver { get; set; }

    public static bool IsCueTrack(string? path) => TryParseCueTrack(path, out _, out _);

    public static bool TryParseCueTrack(string? path, out string cueFilePath, out int trackNumber)
    {
        cueFilePath = string.Empty;
        trackNumber = 0;

        if (string.IsNullOrWhiteSpace(path)) return false;

        var sepIndex = path.LastIndexOf(Separator);
        if (sepIndex <= 0 || sepIndex >= path.Length - 1) return false;

        var left = path.AsSpan(0, sepIndex);
        var right = path.AsSpan(sepIndex + 1);

        if (left.Contains(Separator)) return false;
        if (left.IsWhiteSpace()) return false;
        if (!left.EndsWith(AudioConstants.CueExtension.AsSpan(), StringComparison.OrdinalIgnoreCase)) return false;
        if (left.TrimStart().Length <= AudioConstants.CueExtension.Length) return false;

        if (right.Length is < 1 or > 2) return false;
        if (!int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            || parsed is < 1 or > 99)
            return false;

        cueFilePath = left.ToString();
        trackNumber = parsed;
        return true;
    }

    public static string FormatCueTrack(string cueFilePath, int trackNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cueFilePath);
        if (trackNumber is < 1 or > 99)
            throw new ArgumentOutOfRangeException(nameof(trackNumber), trackNumber, "CUE track number must be between 1 and 99.");

        return $"{Path.GetFullPath(cueFilePath)}{Separator}{trackNumber.ToString("D2", CultureInfo.InvariantCulture)}";
    }

    public static string GetPhysicalPath(string path)
        => TryParseCueTrack(path, out var cueFilePath, out _) ? cueFilePath : path;

    public static string NormalizeKey(string path)
        => TryNormalizeKey(path, out var normalized) ? normalized : path;

    public static string NormalizeUpperKey(string path)
        => NormalizeKey(path).ToUpperInvariant();

    public static bool TryNormalizeKey(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            if (TryParseCueTrack(path, out var cueFilePath, out var trackNumber))
            {
                normalized = FormatCueTrack(cueFilePath, trackNumber);
                return true;
            }

            normalized = Path.GetFullPath(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string GetDirectory(string path)
        => Path.GetDirectoryName(Path.GetFullPath(GetPhysicalPath(path))) ?? string.Empty;

    public static string GetDisplayFileName(string path)
    {
        if (TryParseCueTrack(path, out var cueFilePath, out var trackNumber))
            return $"{Path.GetFileNameWithoutExtension(cueFilePath)} - Track {trackNumber.ToString("D2", CultureInfo.InvariantCulture)}";

        return Path.GetFileNameWithoutExtension(path);
    }

    public static bool Exists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (IsCueTrack(path))
        {
            var resolver = CueTrackExistsResolver;
            return resolver is not null && resolver(path);
        }

        if (path.Contains(Separator)) return false;
        return File.Exists(path);
    }
}
