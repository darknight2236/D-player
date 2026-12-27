using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DPlayer.Models;

/// <summary>
/// 纯模型层的专辑名归一化与三级分碟识别（内嵌 DiscNumber 标签 > 碟子文件夹名 > 专辑名末尾分碟后缀 > 0），
/// 供音乐库分组、智能歌单求值与歌单表头多级排序共同复用。
/// </summary>
internal static partial class TrackDiscIdentity
{
    [GeneratedRegex(
        @"^(?:disc|cd|disk|碟|ディスク)[\s\-]*([0-9]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscFolderPattern();

    [GeneratedRegex(
        @"\s*[\(\[（【]\s*(?:disc|cd|disk|碟|ディスク)[\s\-]*0*([1-9][0-9]*)\s*[\)\]）】]\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BracketedDiscSuffixPattern();

    [GeneratedRegex(
        @"\s+[\-–—/:,]\s*(?:disc|cd|disk|碟|ディスク)[\s\-]*0*([1-9][0-9]*)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeparatedDiscSuffixPattern();

    internal static bool IsDiscFolderName(string? folderName) =>
        !string.IsNullOrEmpty(folderName) && DiscFolderPattern().IsMatch(folderName);

    /// <summary>
    /// 归一化专辑名：仅当末尾匹配显式分碟后缀且剥离后前缀非空时返回基础标题，
    /// 否则原样返回 Trim 结果（防止误剥普通标题或纯 "Disc 1" 标题）。
    /// </summary>
    internal static string NormalizeAlbumTitle(string? album)
    {
        TryStripDiscSuffix(album, out var cleanTitle, out _);
        return cleanTitle;
    }

    /// <summary>专辑所在目录边界：若曲目位于 Disc N / Disk N / CD N 等子目录下则上提一层父目录。</summary>
    internal static string AlbumDirectoryOf(Track track)
    {
        var directory = TryGetTrackDirectory(track);
        if (directory.Length > 0 && IsDiscFolderName(Path.GetFileName(directory)))
            directory = Path.GetDirectoryName(directory) ?? directory;
        return directory;
    }

    /// <summary>
    /// 碟序号（用于排序与分组头显示）：内嵌 DiscNumber 标签 &gt; 碟子文件夹名 &gt; 专辑名末尾分碟后缀 &gt; 0。
    /// </summary>
    internal static int DiscOrderOf(Track track)
    {
        if (track.DiscNumber is > 0)
            return track.DiscNumber.Value;

        var directory = TryGetTrackDirectory(track);
        if (directory.Length > 0)
        {
            var folderMatch = DiscFolderPattern().Match(Path.GetFileName(directory));
            if (folderMatch.Success
                && int.TryParse(folderMatch.Groups[1].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var folderDisc)
                && folderDisc > 0)
            {
                return folderDisc;
            }
        }

        if (TryStripDiscSuffix(track.Album, out _, out var suffixDisc))
            return suffixDisc;

        return 0;
    }

    internal static bool TryStripDiscSuffix(string? album, out string cleanTitle, out int discNumber)
    {
        var trimmed = string.IsNullOrWhiteSpace(album) ? string.Empty : album.Trim();
        if (trimmed.Length == 0)
        {
            cleanTitle = string.Empty;
            discNumber = 0;
            return false;
        }

        var match = BracketedDiscSuffixPattern().Match(trimmed);
        if (!match.Success)
            match = SeparatedDiscSuffixPattern().Match(trimmed);

        if (match.Success)
        {
            var prefix = trimmed[..match.Index].Trim();
            if (prefix.Length > 0
                && int.TryParse(match.Groups[1].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var parsed)
                && parsed > 0)
            {
                cleanTitle = prefix;
                discNumber = parsed;
                return true;
            }
        }

        cleanTitle = trimmed;
        discNumber = 0;
        return false;
    }

    private static string TryGetTrackDirectory(Track track)
    {
        if (string.IsNullOrWhiteSpace(track.FilePath))
            return string.Empty;
        try
        {
            return TrackLocator.GetDirectory(track.FilePath);
        }
        catch
        {
            return string.Empty;
        }
    }
}
