using System.IO;

namespace DPlayer.Models;

/// <summary>
/// 外部启动或单实例二次投递落地后的窗口唤醒动作决策（Phase 49）。
/// </summary>
public enum ExternalLaunchWakeAction
{
    None,
    RestoreMainWindow,
    KeepMiniPlayer,
}

/// <summary>
/// 外部传入路径经规范化、目录递归枚举与 CUE 展开去重后的分类结果。
/// </summary>
public sealed record ExternalOpenResolvedBatch(
    IReadOnlyList<string> PlayableTrackKeys,
    IReadOnlyList<string> PlaylistFilePaths)
{
    public static ExternalOpenResolvedBatch Empty { get; } = new([], []);

    public bool HasAnyTargets => PlayableTrackKeys.Count > 0 || PlaylistFilePaths.Count > 0;
}

/// <summary>
/// 外部命令行参数纯函数清洗器：剥离包裹引号/空白、还原 file:// 本地 URI、
/// 过滤非磁盘路径的命令行开关、规范化完整路径并按首次出现顺序大小写不敏感去重。
/// </summary>
public static class ExternalOpenArgumentNormalizer
{
    public static IReadOnlyList<string> NormalizeArguments(
        IEnumerable<string?>? rawArgs,
        Func<string, bool>? pathExistsOnDisk = null)
    {
        if (rawArgs is null)
            return [];

        var exists = pathExistsOnDisk ?? DefaultPathExistsOnDisk;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var raw in rawArgs)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var candidate = StripWrappingQuotes(raw);
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            if (candidate.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                && uri.IsFile)
            {
                candidate = uri.LocalPath;
                if (string.IsNullOrWhiteSpace(candidate))
                    continue;
            }

            if (candidate[0] is '-' or '/')
            {
                if (candidate == "/")
                    continue;

                var existsDirectly = exists(candidate);
                if (!existsDirectly
                    && (!TryNormalizeFullPath(candidate, out var candidateFullPath) || !exists(candidateFullPath)))
                {
                    continue;
                }
            }

            if (!TryNormalizeFullPath(candidate, out var normalized))
                continue;

            if (seen.Add(normalized))
                result.Add(normalized);
        }

        return result;
    }

    private static string StripWrappingQuotes(string value)
    {
        var trimmed = value.Trim();
        while (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            trimmed = trimmed[1..^1].Trim();

        return trimmed;
    }

    private static bool TryNormalizeFullPath(string candidate, out string normalized)
    {
        normalized = string.Empty;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            return !string.IsNullOrWhiteSpace(normalized);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool DefaultPathExistsOnDisk(string path)
        => File.Exists(path) || Directory.Exists(path);
}
