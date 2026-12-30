using DPlayer.Configuration;
using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class LibrarySortCatalogTests
{
    [Fact]
    public void CatalogOptions_ExposeExpectedMetadataAndDefaultDirections()
    {
        Assert.Equal(
            [
                new LibrarySortOption<LibraryArtistSortBy>(LibraryArtistSortBy.Name, "Name", "艺术家名称", true),
                new LibrarySortOption<LibraryArtistSortBy>(LibraryArtistSortBy.AlbumCount, "AlbumCount", "专辑数量", false),
                new LibrarySortOption<LibraryArtistSortBy>(LibraryArtistSortBy.TrackCount, "TrackCount", "曲目数量", false),
            ],
            LibrarySortCatalog.ArtistOptions);

        Assert.Equal(
            [
                new LibrarySortOption<LibraryAlbumSortBy>(LibraryAlbumSortBy.Title, "Title", "专辑名称", true),
                new LibrarySortOption<LibraryAlbumSortBy>(LibraryAlbumSortBy.Artist, "Artist", "艺术家", true),
                new LibrarySortOption<LibraryAlbumSortBy>(LibraryAlbumSortBy.Year, "Year", "发行年份", false),
                new LibrarySortOption<LibraryAlbumSortBy>(LibraryAlbumSortBy.RecentlyAdded, "RecentlyAdded", "最近添加", false),
            ],
            LibrarySortCatalog.AlbumOptions);

        Assert.Equal(
            [
                new LibrarySortOption<LibraryArtistDetailSortBy>(LibraryArtistDetailSortBy.Title, "Title", "专辑名称", true),
                new LibrarySortOption<LibraryArtistDetailSortBy>(LibraryArtistDetailSortBy.Year, "Year", "发行年份", false),
                new LibrarySortOption<LibraryArtistDetailSortBy>(LibraryArtistDetailSortBy.RecentlyAdded, "RecentlyAdded", "最近添加", false),
            ],
            LibrarySortCatalog.ArtistDetailOptions);
    }

    [Theory]
    [InlineData("Name", LibraryArtistSortBy.Name)]
    [InlineData("albumcount", LibraryArtistSortBy.AlbumCount)]
    [InlineData("  TRACKCOUNT ", LibraryArtistSortBy.TrackCount)]
    [InlineData(null, LibraryArtistSortBy.Name)]
    [InlineData("", LibraryArtistSortBy.Name)]
    [InlineData("Unknown", LibraryArtistSortBy.Name)]
    public void ParseArtistSortBy_ParsesCaseInsensitivelyWithSafeDefault(string? raw, LibraryArtistSortBy expected)
    {
        Assert.Equal(expected, LibrarySortCatalog.ParseArtistSortBy(raw));
    }

    [Theory]
    [InlineData("Title", LibraryAlbumSortBy.Title)]
    [InlineData("artist", LibraryAlbumSortBy.Artist)]
    [InlineData("YEAR", LibraryAlbumSortBy.Year)]
    [InlineData(" recentlyadded ", LibraryAlbumSortBy.RecentlyAdded)]
    [InlineData(null, LibraryAlbumSortBy.Title)]
    [InlineData("bad", LibraryAlbumSortBy.Title)]
    public void ParseAlbumSortBy_ParsesCaseInsensitivelyWithSafeDefault(string? raw, LibraryAlbumSortBy expected)
    {
        Assert.Equal(expected, LibrarySortCatalog.ParseAlbumSortBy(raw));
    }

    [Theory]
    [InlineData("Title", LibraryArtistDetailSortBy.Title)]
    [InlineData("year", LibraryArtistDetailSortBy.Year)]
    [InlineData("RecentlyAdded", LibraryArtistDetailSortBy.RecentlyAdded)]
    [InlineData(null, LibraryArtistDetailSortBy.Title)]
    [InlineData("Artist", LibraryArtistDetailSortBy.Title)]
    public void ParseArtistDetailSortBy_ParsesCaseInsensitivelyWithSafeDefault(string? raw, LibraryArtistDetailSortBy expected)
    {
        Assert.Equal(expected, LibrarySortCatalog.ParseArtistDetailSortBy(raw));
    }

    [Fact]
    public void CatalogHelpers_RoundTripKeysDisplayNamesDefaultsAndHandleUndefinedValues()
    {
        Assert.Equal("AlbumCount", LibrarySortCatalog.ToKey(LibraryArtistSortBy.AlbumCount));
        Assert.Equal("专辑数量", LibrarySortCatalog.GetDisplayName(LibraryArtistSortBy.AlbumCount));
        Assert.False(LibrarySortCatalog.GetDefaultAscending(LibraryArtistSortBy.AlbumCount));
        Assert.Equal("Name", LibrarySortCatalog.ToKey((LibraryArtistSortBy)999));

        Assert.Equal("RecentlyAdded", LibrarySortCatalog.ToKey(LibraryAlbumSortBy.RecentlyAdded));
        Assert.Equal("最近添加", LibrarySortCatalog.GetDisplayName(LibraryAlbumSortBy.RecentlyAdded));
        Assert.False(LibrarySortCatalog.GetDefaultAscending(LibraryAlbumSortBy.RecentlyAdded));
        Assert.Equal("Title", LibrarySortCatalog.ToKey((LibraryAlbumSortBy)999));

        Assert.Equal("Year", LibrarySortCatalog.ToKey(LibraryArtistDetailSortBy.Year));
        Assert.Equal("发行年份", LibrarySortCatalog.GetDisplayName(LibraryArtistDetailSortBy.Year));
        Assert.False(LibrarySortCatalog.GetDefaultAscending(LibraryArtistDetailSortBy.Year));
        Assert.Equal("Title", LibrarySortCatalog.ToKey((LibraryArtistDetailSortBy)999));
    }

    [Fact]
    public void FormatDirectionToolTip_ReturnsDomainAccurateChineseDescriptions()
    {
        Assert.Equal("当前升序（A → Z），点击切换降序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistSortBy.Name, true));
        Assert.Equal("当前降序（Z → A），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistSortBy.Name, false));
        Assert.Equal("当前升序（少 → 多），点击切换降序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistSortBy.AlbumCount, true));
        Assert.Equal("当前降序（多 → 少），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistSortBy.TrackCount, false));

        Assert.Equal("当前升序（A → Z），点击切换降序", LibrarySortCatalog.FormatDirectionToolTip(LibraryAlbumSortBy.Title, true));
        Assert.Equal("当前降序（Z → A），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryAlbumSortBy.Artist, false));
        Assert.Equal("当前升序（旧 → 新），点击切换降序", LibrarySortCatalog.FormatDirectionToolTip(LibraryAlbumSortBy.Year, true));
        Assert.Equal("当前降序（新 → 旧），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryAlbumSortBy.Year, false));
        Assert.Equal("当前升序（最早 → 最近），点击切换降序", LibrarySortCatalog.FormatDirectionToolTip(LibraryAlbumSortBy.RecentlyAdded, true));
        Assert.Equal("当前降序（最近 → 最早），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryAlbumSortBy.RecentlyAdded, false));

        Assert.Equal("当前升序（A → Z），点击切换降序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistDetailSortBy.Title, true));
        Assert.Equal("当前降序（新 → 旧），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistDetailSortBy.Year, false));
        Assert.Equal("当前降序（最近 → 最早），点击切换升序", LibrarySortCatalog.FormatDirectionToolTip(LibraryArtistDetailSortBy.RecentlyAdded, false));
    }

    [Fact]
    public void AppSettings_DefaultsKeepLibrarySortBackwardCompatible()
    {
        var settings = new AppSettings();

        Assert.Equal("Name", settings.LibraryArtistSortBy);
        Assert.True(settings.LibraryArtistSortAscending);
        Assert.Equal("Title", settings.LibraryAlbumSortBy);
        Assert.True(settings.LibraryAlbumSortAscending);
        Assert.Equal("Title", settings.LibraryArtistDetailSortBy);
        Assert.True(settings.LibraryArtistDetailSortAscending);
    }
}
