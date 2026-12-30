using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// 音乐库三页内存排序器：负责艺术家、专辑与艺术家详情专辑的双向排序、
/// 缺失值与未知项双向置底、稳定次级排序键以及从 PlayHistoryDocument 聚合专辑入库时间。
/// </summary>
internal static class LibrarySorter
{
    public static IReadOnlyList<LibraryArtist> SortArtists(
        IEnumerable<LibraryArtist> artists,
        LibraryArtistSortBy sortBy,
        bool ascending)
    {
        ArgumentNullException.ThrowIfNull(artists);

        var list = artists.ToList();
        if (list.Count <= 1)
            return list;

        var direction = ascending ? 1 : -1;
        list.Sort((left, right) =>
        {
            var unknownCompare = left.IsUnknown.CompareTo(right.IsUnknown);
            if (unknownCompare != 0)
                return unknownCompare;

            return sortBy switch
            {
                LibraryArtistSortBy.AlbumCount => CompareArtistByAlbumCount(left, right, direction),
                LibraryArtistSortBy.TrackCount => CompareArtistByTrackCount(left, right, direction),
                _ => CompareText(left.Name, right.Name) * direction,
            };
        });

        return list;
    }

    public static IReadOnlyList<LibraryAlbum> SortAlbums(
        IEnumerable<LibraryAlbum> albums,
        LibraryAlbumSortBy sortBy,
        bool ascending,
        IReadOnlyDictionary<LibraryAlbum, DateTime?>? addedAtByAlbum = null)
    {
        ArgumentNullException.ThrowIfNull(albums);

        var list = albums.ToList();
        if (list.Count <= 1)
            return list;

        var direction = ascending ? 1 : -1;
        list.Sort((left, right) => sortBy switch
        {
            LibraryAlbumSortBy.Artist => CompareAlbumByArtist(left, right, direction),
            LibraryAlbumSortBy.Year => CompareAlbumByYear(left, right, direction),
            LibraryAlbumSortBy.RecentlyAdded => CompareAlbumByRecentlyAdded(left, right, direction, addedAtByAlbum),
            _ => CompareAlbumByTitle(left, right, direction),
        });

        return list;
    }

    public static IReadOnlyList<LibraryAlbum> SortArtistAlbums(
        IEnumerable<LibraryAlbum> albums,
        LibraryArtistDetailSortBy sortBy,
        bool ascending,
        IReadOnlyDictionary<LibraryAlbum, DateTime?>? addedAtByAlbum = null)
    {
        var albumSortBy = sortBy switch
        {
            LibraryArtistDetailSortBy.Year => LibraryAlbumSortBy.Year,
            LibraryArtistDetailSortBy.RecentlyAdded => LibraryAlbumSortBy.RecentlyAdded,
            _ => LibraryAlbumSortBy.Title,
        };

        return SortAlbums(albums, albumSortBy, ascending, addedAtByAlbum);
    }

    public static Dictionary<LibraryAlbum, DateTime?> BuildAlbumAddedTimestamps(
        IEnumerable<LibraryAlbum> albums,
        PlayHistoryDocument? history)
    {
        ArgumentNullException.ThrowIfNull(albums);

        var result = new Dictionary<LibraryAlbum, DateTime?>();
        var entries = history?.Entries;

        foreach (var album in albums)
        {
            DateTime? maxAddedUtc = null;
            if (entries is { Count: > 0 })
            {
                foreach (var track in album.Tracks)
                {
                    if (string.IsNullOrWhiteSpace(track.FilePath))
                        continue;

                    var key = TrackLocator.NormalizeUpperKey(track.FilePath);
                    if (entries.TryGetValue(key, out var entry) &&
                        entry.FirstSeenUtc is { } firstSeenUtc &&
                        (maxAddedUtc is null || firstSeenUtc > maxAddedUtc.Value))
                    {
                        maxAddedUtc = firstSeenUtc;
                    }
                }
            }

            result[album] = maxAddedUtc;
        }

        return result;
    }

    private static int CompareArtistByAlbumCount(LibraryArtist left, LibraryArtist right, int direction)
    {
        var cmp = left.AlbumCount.CompareTo(right.AlbumCount) * direction;
        if (cmp != 0) return cmp;

        cmp = right.TrackCount.CompareTo(left.TrackCount);
        if (cmp != 0) return cmp;

        return CompareText(left.Name, right.Name);
    }

    private static int CompareArtistByTrackCount(LibraryArtist left, LibraryArtist right, int direction)
    {
        var cmp = left.TrackCount.CompareTo(right.TrackCount) * direction;
        if (cmp != 0) return cmp;

        cmp = right.AlbumCount.CompareTo(left.AlbumCount);
        if (cmp != 0) return cmp;

        return CompareText(left.Name, right.Name);
    }

    private static int CompareAlbumByTitle(LibraryAlbum left, LibraryAlbum right, int direction)
    {
        var unknownCompare = left.IsUnknown.CompareTo(right.IsUnknown);
        if (unknownCompare != 0) return unknownCompare;

        var cmp = CompareText(left.Title, right.Title) * direction;
        if (cmp != 0) return cmp;

        return CompareText(left.Artist, right.Artist);
    }

    private static int CompareAlbumByArtist(LibraryAlbum left, LibraryAlbum right, int direction)
    {
        var leftUnknown = IsUnknownArtist(left.Artist);
        var rightUnknown = IsUnknownArtist(right.Artist);
        var unknownCompare = leftUnknown.CompareTo(rightUnknown);
        if (unknownCompare != 0) return unknownCompare;

        var cmp = CompareText(left.Artist, right.Artist) * direction;
        if (cmp != 0) return cmp;

        cmp = CompareValidYearAscending(left.Year, right.Year);
        if (cmp != 0) return cmp;

        return CompareText(left.Title, right.Title);
    }

    private static int CompareAlbumByYear(LibraryAlbum left, LibraryAlbum right, int direction)
    {
        var leftValid = left.Year is > 0;
        var rightValid = right.Year is > 0;
        var missingCompare = (!leftValid).CompareTo(!rightValid);
        if (missingCompare != 0) return missingCompare;

        if (leftValid)
        {
            var yearCompare = left.Year!.Value.CompareTo(right.Year!.Value) * direction;
            if (yearCompare != 0) return yearCompare;
        }

        var titleCompare = CompareText(left.Title, right.Title);
        if (titleCompare != 0) return titleCompare;

        return CompareText(left.Artist, right.Artist);
    }

    private static int CompareAlbumByRecentlyAdded(
        LibraryAlbum left,
        LibraryAlbum right,
        int direction,
        IReadOnlyDictionary<LibraryAlbum, DateTime?>? addedAtByAlbum)
    {
        DateTime? leftAdded = null;
        DateTime? rightAdded = null;
        if (addedAtByAlbum is not null)
        {
            addedAtByAlbum.TryGetValue(left, out leftAdded);
            addedAtByAlbum.TryGetValue(right, out rightAdded);
        }

        var missingCompare = (leftAdded is null).CompareTo(rightAdded is null);
        if (missingCompare != 0) return missingCompare;

        if (leftAdded is { } leftUtc && rightAdded is { } rightUtc)
        {
            var addedCompare = DateTime.Compare(leftUtc, rightUtc) * direction;
            if (addedCompare != 0) return addedCompare;
        }

        var titleCompare = CompareText(left.Title, right.Title);
        if (titleCompare != 0) return titleCompare;

        return CompareText(left.Artist, right.Artist);
    }

    private static int CompareValidYearAscending(int? leftYear, int? rightYear)
    {
        var leftValid = leftYear is > 0;
        var rightValid = rightYear is > 0;
        var missingCompare = (!leftValid).CompareTo(!rightValid);
        if (missingCompare != 0) return missingCompare;

        return leftValid ? leftYear!.Value.CompareTo(rightYear!.Value) : 0;
    }

    private static bool IsUnknownArtist(string artist)
        => string.Equals(artist, LibraryGrouping.UnknownArtist, StringComparison.Ordinal);

    private static int CompareText(string left, string right)
        => StringComparer.CurrentCultureIgnoreCase.Compare(left, right);
}
