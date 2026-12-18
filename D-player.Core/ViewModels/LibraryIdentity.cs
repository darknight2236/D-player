using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using DPlayer.Models;

namespace DPlayer.ViewModels;

public readonly record struct LibraryAlbumKey(string Album, string Directory);

public static partial class LibraryIdentity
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

    public static IEqualityComparer<LibraryAlbumKey> AlbumComparer { get; } =
        new AlbumKeyComparer();

    /// <summary>
    /// 归一化专辑名：仅当末尾匹配显式分碟后缀且剥离后前缀非空时返回基础标题，
    /// 否则原样返回 Trim 结果（防止误剥普通标题或纯 "Disc 1" 标题）。
    /// </summary>
    public static string NormalizeAlbumTitle(string? album)
    {
        TryStripDiscSuffix(album, out var cleanTitle, out _);
        return cleanTitle;
    }

    public static LibraryAlbumKey AlbumOf(Track track)
    {
        var directory = TrackDirectory(track);
        // 多碟专辑：Disc N / CD N 等子文件夹上提一层，用父目录作专辑边界。
        if (DiscFolderPattern().IsMatch(Path.GetFileName(directory)))
            directory = Path.GetDirectoryName(directory) ?? directory;
        return new(NormalizeAlbumTitle(track.Album), directory);
    }

    /// <summary>
    /// 碟序号（用于排序与分组头显示）：内嵌 DiscNumber 标签 &gt; 碟子文件夹名 &gt; 专辑名末尾分碟后缀 &gt; 0。
    /// </summary>
    public static int DiscOrderOf(Track track)
    {
        if (track.DiscNumber is > 0)
            return track.DiscNumber.Value;

        var folderMatch = DiscFolderPattern().Match(Path.GetFileName(TrackDirectory(track)));
        if (folderMatch.Success
            && int.TryParse(folderMatch.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var folderDisc)
            && folderDisc > 0)
        {
            return folderDisc;
        }

        if (TryStripDiscSuffix(track.Album, out _, out var suffixDisc))
            return suffixDisc;

        return 0;
    }

    public static LibraryAlbumKey AlbumOf(LibraryAlbum album) => album.Tracks.Count > 0
        ? AlbumOf(album.Tracks[0])
        : new LibraryAlbumKey(
            album.IsUnknown ? string.Empty : NormalizeAlbumTitle(album.Title), string.Empty);

    private static bool TryStripDiscSuffix(string? album, out string cleanTitle, out int discNumber)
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

    private static string TrackDirectory(Track track) =>
        Path.GetDirectoryName(Path.GetFullPath(track.FilePath)) ?? string.Empty;

    private sealed class AlbumKeyComparer : IEqualityComparer<LibraryAlbumKey>
    {
        public bool Equals(LibraryAlbumKey x, LibraryAlbumKey y) =>
            string.Equals(x.Album, y.Album, StringComparison.CurrentCultureIgnoreCase) &&
            string.Equals(x.Directory, y.Directory, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(LibraryAlbumKey obj) => HashCode.Combine(
            StringComparer.CurrentCultureIgnoreCase.GetHashCode(obj.Album),
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Directory));
    }
}
