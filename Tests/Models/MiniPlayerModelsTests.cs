using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class MiniPlayerModelsTests
{
    private static Track MakeTrack(
        string? title = "夜曲",
        string? artist = "周杰伦",
        string? album = "十一月的萧邦",
        string filePath = @"C:\Music\nocturne.flac")
        => new(
            filePath,
            title ?? string.Empty,
            artist,
            album,
            null,
            2005,
            44100,
            null,
            TimeSpan.FromMinutes(3),
            1);

    [Fact]
    public void LayoutPolicy_ConstantsAndDefaultTopRightPlacement_MatchA1Spec()
    {
        Assert.Equal(348.0, MiniPlayerLayoutPolicy.CardWidth);
        Assert.Equal(88.0, MiniPlayerLayoutPolicy.CardHeight);
        Assert.Equal(10.0, MiniPlayerLayoutPolicy.ShadowMarginDip);
        Assert.Equal(368.0, MiniPlayerLayoutPolicy.WindowWidth);
        Assert.Equal(108.0, MiniPlayerLayoutPolicy.WindowHeight);
        Assert.Equal(16.0, MiniPlayerLayoutPolicy.TopRightWorkAreaMarginDip);
        Assert.Equal(0.05f, MiniPlayerLayoutPolicy.WheelVolumeStep);
        Assert.Equal(950, MiniPlayerLayoutPolicy.VolumeHudVisibleMs);

        var workArea = new DesktopRect(0, 0, 1920, 1040);
        var virtualScreen = new DesktopRect(0, 0, 1920, 1080);

        var defaultBounds = MiniPlayerLayoutPolicy.ResolveBounds(
            savedLeft: null,
            savedTop: null,
            primaryWorkArea: workArea,
            virtualScreen: virtualScreen);

        Assert.Equal(new DesktopRect(1536, 16, 368, 108), defaultBounds);

        var nanLeftBounds = MiniPlayerLayoutPolicy.ResolveBounds(
            savedLeft: double.NaN,
            savedTop: 120,
            primaryWorkArea: workArea,
            virtualScreen: virtualScreen);
        Assert.Equal(new DesktopRect(1536, 16, 368, 108), nanLeftBounds);

        var infTopBounds = MiniPlayerLayoutPolicy.ResolveBounds(
            savedLeft: 200,
            savedTop: double.PositiveInfinity,
            primaryWorkArea: workArea,
            virtualScreen: virtualScreen);
        Assert.Equal(new DesktopRect(1536, 16, 368, 108), infTopBounds);
    }

    [Fact]
    public void LayoutPolicy_ClampsOffScreenCoordinatesAndPreservesValidSecondaryMonitorBounds()
    {
        var workArea = new DesktopRect(0, 0, 1920, 1040);
        var singleVirtual = new DesktopRect(0, 0, 1920, 1080);

        // Unplugged right/top secondary monitor coordinates clamp cleanly inside 1920x1080 VirtualScreen.
        var clampedTopRight = MiniPlayerLayoutPolicy.ResolveBounds(
            savedLeft: 2600,
            savedTop: -400,
            primaryWorkArea: workArea,
            virtualScreen: singleVirtual);

        Assert.Equal(new DesktopRect(1552, 0, 368, 108), clampedTopRight);

        // Off-screen bottom-left coordinates clamp to (0, 1080 - 108 = 972).
        var clampedBottomLeft = MiniPlayerLayoutPolicy.ResolveBounds(
            savedLeft: -500,
            savedTop: 1400,
            primaryWorkArea: workArea,
            virtualScreen: singleVirtual);

        Assert.Equal(new DesktopRect(0, 972, 368, 108), clampedBottomLeft);

        // Valid negative coordinates on a left/top secondary monitor are preserved verbatim.
        var dualVirtual = new DesktopRect(-1920, -200, 3840, 1280);
        var secondaryMonitor = MiniPlayerLayoutPolicy.ResolveBounds(
            savedLeft: -1500,
            savedTop: -120,
            primaryWorkArea: workArea,
            virtualScreen: dualVirtual);

        Assert.Equal(new DesktopRect(-1500, -120, 368, 108), secondaryMonitor);
    }

    [Fact]
    public void FormatTrackTitleAndSubtitle_HandleNullMissingMetadataAndWhitespaceFallbacks()
    {
        Assert.Equal("D-player", MiniPlayerLayoutPolicy.FormatTrackTitle(null));
        Assert.Equal("夜曲", MiniPlayerLayoutPolicy.FormatTrackTitle(MakeTrack(title: "  夜曲  ")));
        Assert.Equal("01 - Nocturne", MiniPlayerLayoutPolicy.FormatTrackTitle(
            MakeTrack(title: "   ", filePath: @"C:\Music\01 - Nocturne.flac")));
        Assert.Equal("未知曲目", MiniPlayerLayoutPolicy.FormatTrackTitle(
            MakeTrack(title: "", filePath: "")));
        Assert.Equal("未知曲目", MiniPlayerLayoutPolicy.FormatTrackTitle(
            MakeTrack(title: " ", filePath: @"C:\Music\.flac")));

        Assert.Equal("未加载曲目", MiniPlayerLayoutPolicy.FormatTrackSubtitle(null));
        Assert.Equal("周杰伦 · 十一月的萧邦", MiniPlayerLayoutPolicy.FormatTrackSubtitle(
            MakeTrack(artist: " 周杰伦 ", album: " 十一月的萧邦 ")));
        Assert.Equal("周杰伦", MiniPlayerLayoutPolicy.FormatTrackSubtitle(
            MakeTrack(artist: "周杰伦", album: "  ")));
        Assert.Equal("十一月的萧邦", MiniPlayerLayoutPolicy.FormatTrackSubtitle(
            MakeTrack(artist: null, album: "十一月的萧邦")));
        Assert.Equal("未知艺术家", MiniPlayerLayoutPolicy.FormatTrackSubtitle(
            MakeTrack(artist: " ", album: null)));
    }

    [Fact]
    public void FormatTime_FormatsNonNegativeMinutesAndHourPlusDurations()
    {
        Assert.Equal("0:00", MiniPlayerLayoutPolicy.FormatTime(TimeSpan.FromSeconds(-12)));
        Assert.Equal("0:00", MiniPlayerLayoutPolicy.FormatTime(TimeSpan.Zero));
        Assert.Equal("0:07", MiniPlayerLayoutPolicy.FormatTime(TimeSpan.FromSeconds(7)));
        Assert.Equal("3:45", MiniPlayerLayoutPolicy.FormatTime(new TimeSpan(0, 3, 45)));
        Assert.Equal("59:59", MiniPlayerLayoutPolicy.FormatTime(new TimeSpan(0, 59, 59)));
        Assert.Equal("1:00:00", MiniPlayerLayoutPolicy.FormatTime(TimeSpan.FromHours(1)));
        Assert.Equal("1:02:03", MiniPlayerLayoutPolicy.FormatTime(new TimeSpan(1, 2, 3)));
        Assert.Equal("25:04:09", MiniPlayerLayoutPolicy.FormatTime(new TimeSpan(25, 4, 9)));
    }
}
