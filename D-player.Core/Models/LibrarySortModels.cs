namespace DPlayer.Models;

/// <summary>音乐库艺术家列表页排序维度。</summary>
public enum LibraryArtistSortBy
{
    Name = 0,
    AlbumCount = 1,
    TrackCount = 2,
}

/// <summary>音乐库专辑网格页排序维度。</summary>
public enum LibraryAlbumSortBy
{
    Title = 0,
    Artist = 1,
    Year = 2,
    RecentlyAdded = 3,
}

/// <summary>音乐库艺术家详情页专辑网格排序维度。</summary>
public enum LibraryArtistDetailSortBy
{
    Title = 0,
    Year = 1,
    RecentlyAdded = 2,
}

/// <summary>音乐库排序下拉菜单项元数据。</summary>
public sealed record LibrarySortOption<TSortBy>(
    TSortBy Value,
    string Key,
    string DisplayName,
    bool DefaultAscending) where TSortBy : struct, Enum;

/// <summary>音乐库三页排序枚举、持久化键、中文文案与方向提示同源目录。</summary>
public static class LibrarySortCatalog
{
    public static IReadOnlyList<LibrarySortOption<LibraryArtistSortBy>> ArtistOptions { get; } =
    [
        new(LibraryArtistSortBy.Name, "Name", "艺术家名称", true),
        new(LibraryArtistSortBy.AlbumCount, "AlbumCount", "专辑数量", false),
        new(LibraryArtistSortBy.TrackCount, "TrackCount", "曲目数量", false),
    ];

    public static IReadOnlyList<LibrarySortOption<LibraryAlbumSortBy>> AlbumOptions { get; } =
    [
        new(LibraryAlbumSortBy.Title, "Title", "专辑名称", true),
        new(LibraryAlbumSortBy.Artist, "Artist", "艺术家", true),
        new(LibraryAlbumSortBy.Year, "Year", "发行年份", false),
        new(LibraryAlbumSortBy.RecentlyAdded, "RecentlyAdded", "最近添加", false),
    ];

    public static IReadOnlyList<LibrarySortOption<LibraryArtistDetailSortBy>> ArtistDetailOptions { get; } =
    [
        new(LibraryArtistDetailSortBy.Title, "Title", "专辑名称", true),
        new(LibraryArtistDetailSortBy.Year, "Year", "发行年份", false),
        new(LibraryArtistDetailSortBy.RecentlyAdded, "RecentlyAdded", "最近添加", false),
    ];

    public static LibraryArtistSortBy ParseArtistSortBy(string? key)
        => FindByKey(ArtistOptions, key)?.Value ?? LibraryArtistSortBy.Name;

    public static LibraryAlbumSortBy ParseAlbumSortBy(string? key)
        => FindByKey(AlbumOptions, key)?.Value ?? LibraryAlbumSortBy.Title;

    public static LibraryArtistDetailSortBy ParseArtistDetailSortBy(string? key)
        => FindByKey(ArtistDetailOptions, key)?.Value ?? LibraryArtistDetailSortBy.Title;

    public static string ToKey(LibraryArtistSortBy sortBy)
        => FindByValue(ArtistOptions, sortBy).Key;

    public static string ToKey(LibraryAlbumSortBy sortBy)
        => FindByValue(AlbumOptions, sortBy).Key;

    public static string ToKey(LibraryArtistDetailSortBy sortBy)
        => FindByValue(ArtistDetailOptions, sortBy).Key;

    public static string GetDisplayName(LibraryArtistSortBy sortBy)
        => FindByValue(ArtistOptions, sortBy).DisplayName;

    public static string GetDisplayName(LibraryAlbumSortBy sortBy)
        => FindByValue(AlbumOptions, sortBy).DisplayName;

    public static string GetDisplayName(LibraryArtistDetailSortBy sortBy)
        => FindByValue(ArtistDetailOptions, sortBy).DisplayName;

    public static bool GetDefaultAscending(LibraryArtistSortBy sortBy)
        => FindByValue(ArtistOptions, sortBy).DefaultAscending;

    public static bool GetDefaultAscending(LibraryAlbumSortBy sortBy)
        => FindByValue(AlbumOptions, sortBy).DefaultAscending;

    public static bool GetDefaultAscending(LibraryArtistDetailSortBy sortBy)
        => FindByValue(ArtistDetailOptions, sortBy).DefaultAscending;

    public static string FormatDirectionToolTip(LibraryArtistSortBy sortBy, bool ascending)
        => sortBy switch
        {
            LibraryArtistSortBy.AlbumCount or LibraryArtistSortBy.TrackCount
                => FormatCountDirection(ascending),
            _ => FormatTextDirection(ascending),
        };

    public static string FormatDirectionToolTip(LibraryAlbumSortBy sortBy, bool ascending)
        => sortBy switch
        {
            LibraryAlbumSortBy.Year => FormatYearDirection(ascending),
            LibraryAlbumSortBy.RecentlyAdded => FormatRecentlyAddedDirection(ascending),
            _ => FormatTextDirection(ascending),
        };

    public static string FormatDirectionToolTip(LibraryArtistDetailSortBy sortBy, bool ascending)
        => sortBy switch
        {
            LibraryArtistDetailSortBy.Year => FormatYearDirection(ascending),
            LibraryArtistDetailSortBy.RecentlyAdded => FormatRecentlyAddedDirection(ascending),
            _ => FormatTextDirection(ascending),
        };

    private static LibrarySortOption<TSortBy>? FindByKey<TSortBy>(
        IReadOnlyList<LibrarySortOption<TSortBy>> options,
        string? key) where TSortBy : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;

        var trimmed = key.Trim();
        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].Key, trimmed, StringComparison.OrdinalIgnoreCase))
                return options[i];
        }

        return null;
    }

    private static LibrarySortOption<TSortBy> FindByValue<TSortBy>(
        IReadOnlyList<LibrarySortOption<TSortBy>> options,
        TSortBy value) where TSortBy : struct, Enum
    {
        var comparer = EqualityComparer<TSortBy>.Default;
        for (var i = 0; i < options.Count; i++)
        {
            if (comparer.Equals(options[i].Value, value))
                return options[i];
        }

        return options[0];
    }

    private static string FormatTextDirection(bool ascending)
        => ascending
            ? "当前升序（A → Z），点击切换降序"
            : "当前降序（Z → A），点击切换升序";

    private static string FormatCountDirection(bool ascending)
        => ascending
            ? "当前升序（少 → 多），点击切换降序"
            : "当前降序（多 → 少），点击切换升序";

    private static string FormatYearDirection(bool ascending)
        => ascending
            ? "当前升序（旧 → 新），点击切换降序"
            : "当前降序（新 → 旧），点击切换升序";

    private static string FormatRecentlyAddedDirection(bool ascending)
        => ascending
            ? "当前升序（最早 → 最近），点击切换降序"
            : "当前降序（最近 → 最早），点击切换升序";
}
