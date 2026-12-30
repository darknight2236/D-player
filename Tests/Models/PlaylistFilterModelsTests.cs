using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class PlaylistFilterModelsTests
{
    private static Track MakeTrack(
        string filePath,
        string title,
        string? artist = "Artist",
        string? album = "Album")
        => new(
            FilePath: filePath,
            Title: title,
            Artist: artist,
            Album: album,
            Genre: null,
            Year: 2024,
            SampleRate: 44100,
            AlbumArt: null,
            Duration: TimeSpan.FromMinutes(3),
            TrackNumber: 1);

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   \t\r\n  ", "")]
    [InlineData("  Nocturne  ", "Nocturne")]
    [InlineData("夜曲", "夜曲")]
    public void NormalizeQuery_TrimsWhitespaceAndNormalizesBlankToEmpty(string? raw, string expected)
    {
        Assert.Equal(expected, PlaylistFilterMatcher.NormalizeQuery(raw));
    }

    [Fact]
    public void IsMatch_ChecksTitleArtistAndAlbumCaseInsensitivelyUsingLiteralContains()
    {
        var track = MakeTrack(@"C:\Music\01.flac", "Starlight [Live]", "Muse (UK)", "Black Holes.*");

        Assert.True(PlaylistFilterMatcher.IsMatch(track, string.Empty));
        Assert.True(PlaylistFilterMatcher.IsMatch(track, "starlight"));
        Assert.True(PlaylistFilterMatcher.IsMatch(track, "[live]"));
        Assert.True(PlaylistFilterMatcher.IsMatch(track, "muse (uk)"));
        Assert.True(PlaylistFilterMatcher.IsMatch(track, "holes.*"));
        Assert.False(PlaylistFilterMatcher.IsMatch(track, "holesXX"));
        Assert.False(PlaylistFilterMatcher.IsMatch(track, "nonexistent"));

        var nullMetadata = MakeTrack(@"C:\Music\02.flac", "Solo Piano", artist: null, album: null);
        Assert.True(PlaylistFilterMatcher.IsMatch(nullMetadata, "piano"));
        Assert.False(PlaylistFilterMatcher.IsMatch(nullMetadata, "artist"));
    }

    [Fact]
    public void Build_WhenQueryIsBlank_ReturnsInactiveSnapshotWithIdentityIndexMapping()
    {
        var queue = new[]
        {
            MakeTrack(@"C:\Music\a.flac", "Alpha"),
            MakeTrack(@"C:\Music\b.flac", "Beta"),
        };

        var snapshot = PlaylistFilterMatcher.Build(queue, "   ");

        Assert.False(snapshot.IsFilterActive);
        Assert.Equal(string.Empty, snapshot.NormalizedQuery);
        Assert.Empty(snapshot.DisplayToQueueIndices);
        Assert.Equal(queue, snapshot.DisplayTracks);

        Assert.Equal(0, snapshot.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(1, snapshot.MapDisplayIndexToQueueIndex(1));
        Assert.Equal(-1, snapshot.MapDisplayIndexToQueueIndex(-1));
        Assert.Equal(-1, snapshot.MapDisplayIndexToQueueIndex(2));

        Assert.Equal(0, snapshot.MapQueueIndexToDisplayIndex(0, queue.Length));
        Assert.Equal(1, snapshot.MapQueueIndexToDisplayIndex(1, queue.Length));
        Assert.Equal(-1, snapshot.MapQueueIndexToDisplayIndex(-1, queue.Length));
        Assert.Equal(-1, snapshot.MapQueueIndexToDisplayIndex(2, queue.Length));
    }

    [Fact]
    public void Build_WhenQueryMatchesDuplicateTrackInstances_MapsExactAscendingQueueIndices()
    {
        var sharedHit = MakeTrack(@"C:\Music\dup.flac", "Echoes", "Pink Floyd", "Meddle");
        var miss = MakeTrack(@"C:\Music\miss.flac", "Sunrise", "Someone", "Morning");
        var queue = new[] { sharedHit, miss, sharedHit, miss, sharedHit };

        var snapshot = PlaylistFilterMatcher.Build(queue, "  echoes ");

        Assert.True(snapshot.IsFilterActive);
        Assert.Equal("echoes", snapshot.NormalizedQuery);
        Assert.Equal([0, 2, 4], snapshot.DisplayToQueueIndices);
        Assert.Equal(3, snapshot.DisplayTracks.Count);
        Assert.All(snapshot.DisplayTracks, t => Assert.Same(sharedHit, t));

        Assert.Equal(0, snapshot.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(2, snapshot.MapDisplayIndexToQueueIndex(1));
        Assert.Equal(4, snapshot.MapDisplayIndexToQueueIndex(2));
        Assert.Equal(-1, snapshot.MapDisplayIndexToQueueIndex(-1));
        Assert.Equal(-1, snapshot.MapDisplayIndexToQueueIndex(3));

        Assert.Equal(0, snapshot.MapQueueIndexToDisplayIndex(0, queue.Length));
        Assert.Equal(-1, snapshot.MapQueueIndexToDisplayIndex(1, queue.Length));
        Assert.Equal(1, snapshot.MapQueueIndexToDisplayIndex(2, queue.Length));
        Assert.Equal(-1, snapshot.MapQueueIndexToDisplayIndex(3, queue.Length));
        Assert.Equal(2, snapshot.MapQueueIndexToDisplayIndex(4, queue.Length));
        Assert.Equal(-1, snapshot.MapQueueIndexToDisplayIndex(-1, queue.Length));
        Assert.Equal(-1, snapshot.MapQueueIndexToDisplayIndex(5, queue.Length));
    }

    [Theory]
    [InlineData(678.0, 456.0, 0.0, true)]
    [InlineData(677.99, 456.0, 0.0, false)]
    [InlineData(758.0, 456.0, 80.0, true)]
    [InlineData(757.9, 456.0, 80.0, false)]
    [InlineData(0.0, 100.0, 0.0, false)]
    [InlineData(-500.0, 100.0, 0.0, false)]
    [InlineData(double.NaN, 100.0, 0.0, false)]
    [InlineData(800.0, double.NaN, 0.0, false)]
    [InlineData(800.0, 100.0, double.NaN, false)]
    [InlineData(double.PositiveInfinity, 100.0, 0.0, false)]
    [InlineData(800.0, -1.0, 0.0, false)]
    [InlineData(800.0, 100.0, -1.0, false)]
    public void ShouldUseInlineFilter_EnforcesExactThresholdAndGuardsInvalidWidths(
        double toolbarActualWidth,
        double leftExpandedRequiredWidth,
        double rightAuxiliaryWidth,
        bool expected)
    {
        Assert.Equal(210.0, PlaylistFilterMatcher.InlineFilterBoxWidth);
        Assert.Equal(12.0, PlaylistFilterMatcher.InlineFilterToolbarSafetyGap);
        Assert.Equal(
            expected,
            PlaylistFilterMatcher.ShouldUseInlineFilter(
                toolbarActualWidth,
                leftExpandedRequiredWidth,
                rightAuxiliaryWidth));
    }
}
