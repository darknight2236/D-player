using System;
using System.Collections.Generic;
using ATL;
using DPlayer.Models;
using DPlayer.Services;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class LyricsParserTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    [InlineData("[ti:Song]\n[ar:Artist]\n[by:Author]\n[offset:500]")]
    public void ParseLrcOrPlainText_EmptyOrWhitespaceOrMetadataOnly_ReturnsEmpty(string raw)
    {
        var doc = LyricsParser.ParseLrcOrPlainText(raw, LyricsSource.SidecarLrc);

        Assert.Equal(LyricsDocument.Empty, doc);
        Assert.False(doc.HasLyrics);
    }

    [Fact]
    public void ParseLrcOrPlainText_SupportsTimestampVariantsAndMinutesOverSixty()
    {
        var raw = string.Join('\n',
            "[01:02]NoFraction",
            "[01:02.3]OneDigit",
            "[01:02.34]TwoDigits",
            "[01:02.345]ThreeDigits",
            "[01:02:34]ColonTwoDigits",
            "[01:02:345]ColonThreeDigits",
            "[65:00.00]OverSixtyMinutes",
            "[01:60.00]InvalidSeconds");

        var doc = LyricsParser.ParseLrcOrPlainText(raw, LyricsSource.SidecarLrc);

        Assert.Equal(LyricsKind.Synced, doc.Kind);
        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Collection(doc.Lines,
            l =>
            {
                Assert.Equal(new TimeSpan(0, 0, 1, 2, 0), l.Timestamp);
                Assert.Equal("NoFraction", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(new TimeSpan(0, 0, 1, 2, 300), l.Timestamp);
                Assert.Equal("OneDigit", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(new TimeSpan(0, 0, 1, 2, 340), l.Timestamp);
                Assert.Equal("TwoDigits", l.PrimaryText);
                Assert.Equal("ColonTwoDigits", l.SecondaryText);
            },
            l =>
            {
                Assert.Equal(new TimeSpan(0, 0, 1, 2, 345), l.Timestamp);
                Assert.Equal("ThreeDigits", l.PrimaryText);
                Assert.Equal("ColonThreeDigits", l.SecondaryText);
            },
            l =>
            {
                Assert.Equal(TimeSpan.FromMinutes(65), l.Timestamp);
                Assert.Equal("OverSixtyMinutes", l.PrimaryText);
            });
    }

    [Fact]
    public void ParseLrcOrPlainText_ExpandsMultiTimestampLineAndSortsStably()
    {
        var raw = "[00:20.00][00:05.00]Chorus\n[00:10.00]Verse";

        var doc = LyricsParser.ParseLrcOrPlainText(raw, LyricsSource.SidecarLrc);

        Assert.Equal(LyricsKind.Synced, doc.Kind);
        Assert.Collection(doc.Lines,
            l =>
            {
                Assert.Equal(TimeSpan.FromSeconds(5), l.Timestamp);
                Assert.Equal("Chorus", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(TimeSpan.FromSeconds(10), l.Timestamp);
                Assert.Equal("Verse", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(TimeSpan.FromSeconds(20), l.Timestamp);
                Assert.Equal("Chorus", l.PrimaryText);
            });
    }

    [Fact]
    public void ParseLrcOrPlainText_AppliesLastValidOffset_PositiveShiftsEarlierAndClampsZero()
    {
        var positive = LyricsParser.ParseLrcOrPlainText(
            "[offset:1000]\n[offset:2500]\n[00:01.00]Early\n[00:10.00]Normal",
            LyricsSource.SidecarLrc);
        var negative = LyricsParser.ParseLrcOrPlainText(
            "[offset:-1500]\n[00:10.00]Late",
            LyricsSource.SidecarLrc);

        Assert.Collection(positive.Lines,
            l =>
            {
                Assert.Equal(TimeSpan.Zero, l.Timestamp);
                Assert.Equal("Early", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(TimeSpan.FromMilliseconds(7500), l.Timestamp);
                Assert.Equal("Normal", l.PrimaryText);
            });

        Assert.Single(negative.Lines);
        Assert.Equal(TimeSpan.FromMilliseconds(11500), negative.Lines[0].Timestamp);
    }

    [Fact]
    public void ParseLrcOrPlainText_StripsBomEnhancedWordTimestampsAndEmptyLines()
    {
        var raw = "\uFEFF[00:01.00]<00:01.00>Hello <00:01.50>World\n[00:02.00]   \n[00:03.00]End";

        var doc = LyricsParser.ParseLrcOrPlainText(raw, LyricsSource.SidecarLrc);

        Assert.Collection(doc.Lines,
            l => Assert.Equal("Hello World", l.PrimaryText),
            l => Assert.Equal("End", l.PrimaryText));
    }

    [Fact]
    public void ParseLrcOrPlainText_MergesSameTimestampBilingual_SkipsSlashPlaceholderAndDuplicates()
    {
        var raw = string.Join('\n',
            "[00:05.00]光の中へ",
            "[00:05.00]//",
            "[00:05.00]光の中へ",
            "[00:05.00]向着光芒之中",
            "[00:05.00]Into the light");

        var doc = LyricsParser.ParseLrcOrPlainText(raw, LyricsSource.SidecarLrc);

        var line = Assert.Single(doc.Lines);
        Assert.Equal(TimeSpan.FromSeconds(5), line.Timestamp);
        Assert.Equal("光の中へ", line.PrimaryText);
        Assert.Equal("向着光芒之中\nInto the light", line.SecondaryText);
    }

    [Fact]
    public void ParseLrcOrPlainText_PlainTextFallback_SkipsMetadataAndBlankLines()
    {
        var raw = "[ti:Title]\n[ar:Artist]\nFirst line\n\nSecond line\n[by:Creator]";

        var doc = LyricsParser.ParseLrcOrPlainText(raw, LyricsSource.SidecarLrc);

        Assert.Equal(LyricsKind.Unsynced, doc.Kind);
        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Collection(doc.Lines,
            l =>
            {
                Assert.Null(l.Timestamp);
                Assert.Equal("First line", l.PrimaryText);
            },
            l =>
            {
                Assert.Null(l.Timestamp);
                Assert.Equal("Second line", l.PrimaryText);
            });
    }

    [Fact]
    public void ParseEmbedded_SelectsLyricsOverOther_AndSyncedOverUnsynced_WithoutDuplication()
    {
        var entries = new List<LyricsInfo>
        {
            new()
            {
                ContentType = LyricsInfo.LyricsType.CHORD,
                SynchronizedLyrics = [new LyricsInfo.LyricsPhrase(1000, "Chord")],
            },
            new()
            {
                ContentType = LyricsInfo.LyricsType.WEBPAGE_URL,
                UnsynchronizedLyrics = "https://example.com",
            },
            new()
            {
                ContentType = LyricsInfo.LyricsType.OTHER,
                SynchronizedLyrics = [new LyricsInfo.LyricsPhrase(2000, "Other synced")],
            },
            new()
            {
                ContentType = LyricsInfo.LyricsType.LYRICS,
                UnsynchronizedLyrics = "Lyrics unsynced",
            },
            new()
            {
                ContentType = LyricsInfo.LyricsType.LYRICS,
                SynchronizedLyrics = [new LyricsInfo.LyricsPhrase(3000, "Lyrics synced")],
            },
        };

        var doc = LyricsParser.ParseEmbedded(entries);

        Assert.Equal(LyricsKind.Synced, doc.Kind);
        Assert.Equal(LyricsSource.EmbeddedTag, doc.Source);
        var line = Assert.Single(doc.Lines);
        Assert.Equal(TimeSpan.FromSeconds(3), line.Timestamp);
        Assert.Equal("Lyrics synced", line.PrimaryText);
    }

    [Fact]
    public void ParseEmbedded_AppliesMetadataOffsetCaseInsensitively_AndParsesEmbeddedLrcText()
    {
        var withOffset = new List<LyricsInfo>
        {
            new()
            {
                ContentType = LyricsInfo.LyricsType.LYRICS,
                Metadata = new Dictionary<string, string> { ["Offset"] = "2000" },
                SynchronizedLyrics =
                [
                    new LyricsInfo.LyricsPhrase(-500, "Ignored negative"),
                    new LyricsInfo.LyricsPhrase(10000, "Hello"),
                    new LyricsInfo.LyricsPhrase(1000, "Clamped"),
                ],
            },
        };

        var offsetDoc = LyricsParser.ParseEmbedded(withOffset);
        Assert.Equal(LyricsKind.Synced, offsetDoc.Kind);
        Assert.Equal(LyricsSource.EmbeddedTag, offsetDoc.Source);
        Assert.Collection(offsetDoc.Lines,
            l =>
            {
                Assert.Equal(TimeSpan.Zero, l.Timestamp);
                Assert.Equal("Clamped", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(TimeSpan.FromSeconds(8), l.Timestamp);
                Assert.Equal("Hello", l.PrimaryText);
            });

        var embeddedLrc = new List<LyricsInfo>
        {
            new()
            {
                ContentType = LyricsInfo.LyricsType.OTHER,
                UnsynchronizedLyrics = "[00:05.00]From USLT",
            },
        };

        var lrcDoc = LyricsParser.ParseEmbedded(embeddedLrc);
        Assert.Equal(LyricsKind.Synced, lrcDoc.Kind);
        Assert.Equal(LyricsSource.EmbeddedTag, lrcDoc.Source);
        var line = Assert.Single(lrcDoc.Lines);
        Assert.Equal(TimeSpan.FromSeconds(5), line.Timestamp);
        Assert.Equal("From USLT", line.PrimaryText);
    }
}
