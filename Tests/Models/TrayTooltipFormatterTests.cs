using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class TrayTooltipFormatterTests
{
    private static Track MakeTrack(string title, string? artist)
        => new(@"C:\Music\test.flac", title, artist, "Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1);

    [Fact]
    public void Format_HandlesNullTrackArtistAndArtistlessTrack()
    {
        Assert.Equal("D-player", TrayTooltipFormatter.Format(null));
        Assert.Equal("D-player — 夜鹿 - 幻燈", TrayTooltipFormatter.Format(MakeTrack("幻燈", "夜鹿")));
        Assert.Equal("D-player — 幻燈", TrayTooltipFormatter.Format(MakeTrack("幻燈", null)));
        Assert.Equal("D-player — 幻燈", TrayTooltipFormatter.Format(MakeTrack("幻燈", "   ")));
    }

    [Fact]
    public void Format_TruncatesLongStringsSafelyWithoutSplittingSurrogatePair_AndFitsNotifyIconBuffer()
    {
        // "D-player — " is 11 chars. Fill up to index 118 (107 'a's), then place "🎵" (2 UTF-16 code units)
        // so high surrogate sits at index 118 (cut - 1 for MaxLength = 120, cut = 119) and low surrogate at 119.
        const string prefix = "D-player — ";
        var titleWithBoundaryEmoji = new string('a', 118 - prefix.Length) + "🎵" + "trailing-text";
        var formatted = TrayTooltipFormatter.Format(MakeTrack(titleWithBoundaryEmoji, null));

        Assert.EndsWith("…", formatted);
        Assert.True(formatted.Length <= 120, $"expected length <= 120, got {formatted.Length}");
        Assert.True(formatted.Length < 128, $"expected length < 128 for NOTIFYICONDATAW.szTip, got {formatted.Length}");
        AssertValidUtf16(formatted);

        // Also verify plain long ASCII/CJK string truncation.
        var longPlain = TrayTooltipFormatter.Format(MakeTrack(new string('曲', 150), "超长艺术家名称"));
        Assert.EndsWith("…", longPlain);
        Assert.Equal(120, longPlain.Length);
        AssertValidUtf16(longPlain);
    }

    private static void AssertValidUtf16(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]),
                    $"Found unpaired high surrogate at index {i}");
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(text[i]),
                    $"Found unpaired low surrogate at index {i}");
            }
        }
    }
}
