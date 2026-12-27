using System;
using System.Collections.Generic;
using DPlayer.Models;

namespace DPlayer.ViewModels;

public readonly record struct LibraryAlbumKey(string Album, string Directory);

public static partial class LibraryIdentity
{
    public static IEqualityComparer<LibraryAlbumKey> AlbumComparer { get; } =
        new AlbumKeyComparer();

    /// <summary>
    /// 归一化专辑名：仅当末尾匹配显式分碟后缀且剥离后前缀非空时返回基础标题，
    /// 否则原样返回 Trim 结果（防止误剥普通标题或纯 "Disc 1" 标题）。
    /// </summary>
    public static string NormalizeAlbumTitle(string? album) =>
        TrackDiscIdentity.NormalizeAlbumTitle(album);

    public static LibraryAlbumKey AlbumOf(Track track) =>
        new(TrackDiscIdentity.NormalizeAlbumTitle(track.Album),
            TrackDiscIdentity.AlbumDirectoryOf(track));

    /// <summary>
    /// 碟序号（用于排序与分组头显示）：内嵌 DiscNumber 标签 &gt; 碟子文件夹名 &gt; 专辑名末尾分碟后缀 &gt; 0。
    /// </summary>
    public static int DiscOrderOf(Track track) =>
        TrackDiscIdentity.DiscOrderOf(track);

    public static LibraryAlbumKey AlbumOf(LibraryAlbum album) => album.Tracks.Count > 0
        ? AlbumOf(album.Tracks[0])
        : new LibraryAlbumKey(
            album.IsUnknown ? string.Empty : NormalizeAlbumTitle(album.Title), string.Empty);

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
