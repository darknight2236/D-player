using System;
using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class LyricsDocumentTests
{
    [Fact]
    public void Empty_HasNoLyrics_AndReturnsMinusOne()
    {
        Assert.Equal(LyricsKind.None, LyricsDocument.Empty.Kind);
        Assert.Equal(LyricsSource.None, LyricsDocument.Empty.Source);
        Assert.False(LyricsDocument.Empty.HasLyrics);
        Assert.Equal(-1, LyricsDocument.Empty.FindActiveLineIndex(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void FindActiveLineIndex_SyncedLines_HandlesBoundariesWithBinarySearch()
    {
        var doc = new LyricsDocument(
            LyricsKind.Synced,
            LyricsSource.SidecarLrc,
            [
                new LyricLine(TimeSpan.FromSeconds(5), "Line 0"),
                new LyricLine(TimeSpan.FromSeconds(10), "Line 1"),
                new LyricLine(TimeSpan.FromSeconds(10), "Line 2"),
                new LyricLine(TimeSpan.FromSeconds(20), "Line 3"),
            ]);

        Assert.True(doc.HasLyrics);
        Assert.Equal(-1, doc.FindActiveLineIndex(TimeSpan.FromMilliseconds(4999)));
        Assert.Equal(0, doc.FindActiveLineIndex(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, doc.FindActiveLineIndex(TimeSpan.FromMilliseconds(9999)));
        Assert.Equal(2, doc.FindActiveLineIndex(TimeSpan.FromSeconds(10)));
        Assert.Equal(2, doc.FindActiveLineIndex(TimeSpan.FromSeconds(15)));
        Assert.Equal(3, doc.FindActiveLineIndex(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void FindActiveLineIndex_UnsyncedOrEmpty_ReturnsMinusOne()
    {
        var unsynced = new LyricsDocument(
            LyricsKind.Unsynced,
            LyricsSource.SidecarLrc,
            [new LyricLine(null, "Plain line")]);

        var emptySynced = new LyricsDocument(
            LyricsKind.Synced,
            LyricsSource.EmbeddedTag,
            Array.Empty<LyricLine>());

        Assert.True(unsynced.HasLyrics);
        Assert.Equal(-1, unsynced.FindActiveLineIndex(TimeSpan.FromSeconds(5)));
        Assert.False(emptySynced.HasLyrics);
        Assert.Equal(-1, emptySynced.FindActiveLineIndex(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void LyricLine_HasSecondaryText_ReflectsNullOrEmpty()
    {
        Assert.False(new LyricLine(TimeSpan.Zero, "Primary").HasSecondaryText);
        Assert.False(new LyricLine(TimeSpan.Zero, "Primary", "").HasSecondaryText);
        Assert.True(new LyricLine(TimeSpan.Zero, "Primary", "译文").HasSecondaryText);
    }
}
