namespace DPlayer.Models;

/// <summary>
/// 统一歌单列头排序器（普通歌单、文件夹歌单与智能歌单实时点击/刷新共用）：
/// 按主列及多级次级键（专辑 → 碟号 → 音轨号 → 标题 → 路径）同向升降序排列，
/// 升序时为首碟首轨至末碟末轨，降序时为完整镜像倒排（空文本/无效曲号/未标碟号始终置底）。
/// </summary>
internal static class TrackColumnSorter
{
    internal static List<Track> Sort(IEnumerable<Track> tracks, string column, bool descending)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        var list = tracks as List<Track> is { } existing
            ? new List<Track>(existing)
            : tracks.ToList();

        if (list.Count <= 1)
            return list;

        var comparer = CreateComparer(column, descending);
        if (comparer is not null)
            list.Sort(comparer);

        return list;
    }

    private static IComparer<Track>? CreateComparer(string column, bool descending) => column switch
    {
        "TrackNumber" => new TrackColumnComparer(SortColumnKind.TrackNumber, descending),
        "Title"       => new TrackColumnComparer(SortColumnKind.Title, descending),
        "Artist"      => new TrackColumnComparer(SortColumnKind.Artist, descending),
        "Album"       => new TrackColumnComparer(SortColumnKind.Album, descending),
        "Duration"    => new TrackColumnComparer(SortColumnKind.Duration, descending),
        _             => null,
    };

    private enum SortColumnKind
    {
        TrackNumber,
        Title,
        Artist,
        Album,
        Duration,
    }

    private sealed class TrackColumnComparer(SortColumnKind kind, bool descending) : IComparer<Track>
    {
        public int Compare(Track? x, Track? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return 1;
            if (y is null) return -1;

            return kind switch
            {
                SortColumnKind.Album       => CompareByAlbum(x, y, descending),
                SortColumnKind.Artist      => CompareByArtist(x, y, descending),
                SortColumnKind.TrackNumber => CompareByTrackNumber(x, y, descending),
                SortColumnKind.Title       => CompareByTitle(x, y, descending),
                SortColumnKind.Duration    => CompareByDuration(x, y, descending),
                _                          => 0,
            };
        }

        private static int CompareByAlbum(Track x, Track y, bool descending)
        {
            int cmp = CompareAlbumIdentity(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareDiscAndTrack(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Title, y.Title, descending);
            return cmp != 0 ? cmp : CompareFilePath(x, y, descending);
        }

        private static int CompareByArtist(Track x, Track y, bool descending)
        {
            int cmp = CompareOptionalText(x.Artist, y.Artist, descending);
            if (cmp != 0) return cmp;

            cmp = CompareAlbumIdentity(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareDiscAndTrack(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Title, y.Title, descending);
            return cmp != 0 ? cmp : CompareFilePath(x, y, descending);
        }

        private static int CompareByTrackNumber(Track x, Track y, bool descending)
        {
            int cmp = ComparePositiveInt(x.TrackNumber, y.TrackNumber, descending);
            if (cmp != 0) return cmp;

            cmp = CompareDiscOrder(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareAlbumIdentity(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Title, y.Title, descending);
            return cmp != 0 ? cmp : CompareFilePath(x, y, descending);
        }

        private static int CompareByTitle(Track x, Track y, bool descending)
        {
            int cmp = CompareOptionalText(x.Title, y.Title, descending);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Artist, y.Artist, descending);
            if (cmp != 0) return cmp;

            cmp = CompareAlbumIdentity(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareDiscAndTrack(x, y, descending);
            return cmp != 0 ? cmp : CompareFilePath(x, y, descending);
        }

        private static int CompareByDuration(Track x, Track y, bool descending)
        {
            int cmp = descending ? y.Duration.CompareTo(x.Duration) : x.Duration.CompareTo(y.Duration);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Title, y.Title, descending);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Artist, y.Artist, descending);
            if (cmp != 0) return cmp;

            cmp = CompareAlbumIdentity(x, y, descending);
            if (cmp != 0) return cmp;

            cmp = CompareDiscAndTrack(x, y, descending);
            return cmp != 0 ? cmp : CompareFilePath(x, y, descending);
        }

        private static int CompareAlbumIdentity(Track x, Track y, bool descending)
        {
            var albumX = TrackDiscIdentity.NormalizeAlbumTitle(x.Album);
            var albumY = TrackDiscIdentity.NormalizeAlbumTitle(y.Album);
            int cmp = CompareOptionalText(albumX, albumY, descending);
            if (cmp != 0) return cmp;

            if (albumX.Length == 0)
                return 0;

            cmp = StringComparer.OrdinalIgnoreCase.Compare(
                TrackDiscIdentity.AlbumDirectoryOf(x),
                TrackDiscIdentity.AlbumDirectoryOf(y));
            return descending ? -cmp : cmp;
        }

        private static int CompareDiscAndTrack(Track x, Track y, bool descending)
        {
            int cmp = CompareDiscOrder(x, y, descending);
            if (cmp != 0) return cmp;

            return ComparePositiveInt(x.TrackNumber, y.TrackNumber, descending);
        }

        private static int CompareDiscOrder(Track x, Track y, bool descending)
        {
            int discX = TrackDiscIdentity.DiscOrderOf(x);
            int discY = TrackDiscIdentity.DiscOrderOf(y);
            return ComparePositiveInt(discX > 0 ? discX : null, discY > 0 ? discY : null, descending);
        }

        private static int ComparePositiveInt(int? left, int? right, bool descending)
        {
            bool aHas = left is > 0;
            bool bHas = right is > 0;
            if (aHas != bHas)
                return aHas ? -1 : 1;
            if (!aHas)
                return 0;

            int cmp = left!.Value.CompareTo(right!.Value);
            return descending ? -cmp : cmp;
        }

        private static int CompareOptionalText(string? left, string? right, bool descending = false)
        {
            var a = left?.Trim();
            var b = right?.Trim();
            bool aHas = !string.IsNullOrEmpty(a);
            bool bHas = !string.IsNullOrEmpty(b);
            if (aHas != bHas)
                return aHas ? -1 : 1;
            if (!aHas)
                return 0;

            int cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a, b);
            if (cmp == 0)
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a, b);
            return descending ? -cmp : cmp;
        }

        private static int CompareFilePath(Track x, Track y, bool descending)
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(
                TrackLocator.NormalizeUpperKey(x.FilePath),
                TrackLocator.NormalizeUpperKey(y.FilePath));
            if (cmp == 0)
                cmp = StringComparer.OrdinalIgnoreCase.Compare(x.FilePath, y.FilePath);
            return descending ? -cmp : cmp;
        }
    }
}
