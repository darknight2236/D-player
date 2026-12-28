using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class DesktopLyricsModelsAndResolverTests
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
    public void PaletteCatalog_ContainsFourExpectedPresetsAndNormalizesFallback()
    {
        Assert.Equal("TwilightCrystal", DesktopLyricsPaletteCatalog.DefaultKey);
        Assert.Equal(4, DesktopLyricsPaletteCatalog.All.Count);

        var twilight = DesktopLyricsPaletteCatalog.Resolve("TwilightCrystal");
        Assert.Equal("暮紫晶白", twilight.DisplayName);
        Assert.Equal(new RgbaColor(255, 255, 255, 255), twilight.PrimaryTop);
        Assert.Equal(new RgbaColor(235, 227, 255, 255), twilight.PrimaryMid);
        Assert.Equal(new RgbaColor(201, 181, 255, 255), twilight.PrimaryBottom);
        Assert.Equal(new RgbaColor(246, 247, 252, 255), twilight.SecondaryFill);
        Assert.Equal(new RgbaColor(24, 20, 44, 219), twilight.OuterStroke);
        Assert.Equal(new RgbaColor(10, 10, 24, 112), twilight.DropShadow);

        var violet = DesktopLyricsPaletteCatalog.Resolve("VividViolet");
        Assert.Equal("晴紫琉璃", violet.DisplayName);
        Assert.Equal(new RgbaColor(243, 237, 255, 255), violet.PrimaryTop);
        Assert.Equal(new RgbaColor(203, 184, 255, 255), violet.PrimaryMid);
        Assert.Equal(new RgbaColor(165, 138, 255, 255), violet.PrimaryBottom);
        Assert.Equal(new RgbaColor(244, 245, 251, 255), violet.SecondaryFill);
        Assert.Equal(new RgbaColor(24, 20, 44, 224), violet.OuterStroke);
        Assert.Equal(new RgbaColor(10, 10, 24, 112), violet.DropShadow);

        var cyan = DesktopLyricsPaletteCatalog.Resolve("FrostCyan");
        Assert.Equal("冰青晴璃", cyan.DisplayName);
        Assert.Equal(new RgbaColor(255, 255, 255, 255), cyan.PrimaryTop);
        Assert.Equal(new RgbaColor(204, 243, 255, 255), cyan.PrimaryMid);
        Assert.Equal(new RgbaColor(130, 218, 255, 255), cyan.PrimaryBottom);
        Assert.Equal(new RgbaColor(243, 249, 253, 255), cyan.SecondaryFill);
        Assert.Equal(new RgbaColor(18, 30, 51, 219), cyan.OuterStroke);
        Assert.Equal(new RgbaColor(10, 10, 24, 112), cyan.DropShadow);

        var amber = DesktopLyricsPaletteCatalog.Resolve("WarmAmber");
        Assert.Equal("暖金琥珀", amber.DisplayName);
        Assert.Equal(new RgbaColor(255, 255, 255, 255), amber.PrimaryTop);
        Assert.Equal(new RgbaColor(255, 234, 192, 255), amber.PrimaryMid);
        Assert.Equal(new RgbaColor(255, 201, 120, 255), amber.PrimaryBottom);
        Assert.Equal(new RgbaColor(250, 246, 239, 255), amber.SecondaryFill);
        Assert.Equal(new RgbaColor(38, 25, 20, 219), amber.OuterStroke);
        Assert.Equal(new RgbaColor(10, 10, 24, 112), amber.DropShadow);

        Assert.Equal("FrostCyan", DesktopLyricsPaletteCatalog.NormalizeKey("frostcyan"));
        Assert.Equal("TwilightCrystal", DesktopLyricsPaletteCatalog.NormalizeKey(null));
        Assert.Equal("TwilightCrystal", DesktopLyricsPaletteCatalog.NormalizeKey("   "));
        Assert.Equal("TwilightCrystal", DesktopLyricsPaletteCatalog.NormalizeKey("UnknownPreset"));
        Assert.Equal("TwilightCrystal", DesktopLyricsPaletteCatalog.Resolve("unknown").Key);
    }

    [Fact]
    public void LayoutPolicy_DefaultAndFontSizes_EnforceSpecConstraints()
    {
        Assert.Equal(20, DesktopLyricsLayoutPolicy.ClampFontSize(12));
        Assert.Equal(28, DesktopLyricsLayoutPolicy.ClampFontSize(28));
        Assert.Equal(40, DesktopLyricsLayoutPolicy.ClampFontSize(60));

        Assert.Equal(20, DesktopLyricsLayoutPolicy.GetSecondaryFontSize(28, DesktopLyricsSecondaryKind.Translation));
        Assert.Equal(22, DesktopLyricsLayoutPolicy.GetSecondaryFontSize(28, DesktopLyricsSecondaryKind.NextLinePreview));
        Assert.Equal(16, DesktopLyricsLayoutPolicy.GetSecondaryFontSize(18, DesktopLyricsSecondaryKind.Metadata));
        Assert.Equal(14, DesktopLyricsLayoutPolicy.GetSecondaryFontSize(20, DesktopLyricsSecondaryKind.Translation));

        var workArea = new DesktopRect(0, 0, 1920, 1040);
        var virtualScreen = new DesktopRect(0, 0, 1920, 1080);

        var defaultRect = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: null,
            savedTop: null,
            savedWidth: 760,
            windowHeight: 112,
            primaryWorkArea: workArea,
            virtualScreen: virtualScreen);

        Assert.Equal(580, defaultRect.Left);
        Assert.Equal(1040 - 112 - 48, defaultRect.Top);
        Assert.Equal(760, defaultRect.Width);
        Assert.Equal(112, defaultRect.Height);

        var nanRect = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: double.NaN,
            savedTop: 200,
            savedWidth: double.NaN,
            windowHeight: 100,
            primaryWorkArea: workArea,
            virtualScreen: virtualScreen);

        Assert.Equal((1920 - 760) / 2.0, nanRect.Left);
        Assert.Equal(1040 - 100 - 48, nanRect.Top);
        Assert.Equal(760, nanRect.Width);
    }

    [Fact]
    public void LayoutPolicy_OffScreenSavedBoundsAndOversizedWidth_ClampInsideActiveScreen()
    {
        var workArea1080 = new DesktopRect(0, 0, 1920, 1040);
        var virtual1080 = new DesktopRect(0, 0, 1920, 1080);

        var clamped1080 = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: 2400,
            savedTop: 900,
            savedWidth: 1300,
            windowHeight: 120,
            primaryWorkArea: workArea1080,
            virtualScreen: virtual1080);

        Assert.True(clamped1080.Width <= Math.Min(1400, workArea1080.Width - 32));
        Assert.Equal(1300, clamped1080.Width);
        Assert.True(clamped1080.Left >= virtual1080.Left);
        Assert.True(clamped1080.Right <= virtual1080.Right);
        Assert.True(clamped1080.Top >= virtual1080.Top);
        Assert.True(clamped1080.Bottom <= virtual1080.Bottom);

        // Narrower display (1280px wide) clamps width down to WorkArea.Width - 32 = 1248.
        var workArea720 = new DesktopRect(0, 0, 1280, 680);
        var virtual720 = new DesktopRect(0, 0, 1280, 720);

        var clamped720 = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: 2400,
            savedTop: 900,
            savedWidth: 1300,
            windowHeight: 120,
            primaryWorkArea: workArea720,
            virtualScreen: virtual720);

        Assert.Equal(1248, clamped720.Width);
        Assert.Equal(32, clamped720.Left);
        Assert.Equal(600, clamped720.Top);
        Assert.True(clamped720.Right <= virtual720.Right);
        Assert.True(clamped720.Bottom <= virtual720.Bottom);
    }

    [Fact]
    public void LayoutPolicy_AsymmetricDualMonitor_UsesVirtualWidthForPositionedAndPrimaryForDefault()
    {
        var primaryWorkArea = new DesktopRect(0, 0, 1280, 680);
        var virtualScreen = new DesktopRect(0, 0, 3200, 1080);

        // User-positioned window on wider external monitor preserves MaxWidth=1400.
        var positioned = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: 1400,
            savedTop: 800,
            savedWidth: 1400,
            windowHeight: 120,
            primaryWorkArea: primaryWorkArea,
            virtualScreen: virtualScreen);

        Assert.Equal(1400, positioned.Width);
        Assert.Equal(1400, positioned.Left);
        Assert.Equal(800, positioned.Top);
        Assert.True(positioned.Left >= virtualScreen.Left);
        Assert.True(positioned.Right <= virtualScreen.Right);
        Assert.True(positioned.Top >= virtualScreen.Top);
        Assert.True(positioned.Bottom <= virtualScreen.Bottom);

        // Default unpositioned window still clamps to primary monitor width - 32 = 1248 centered.
        var unpositioned = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: null,
            savedTop: null,
            savedWidth: 1400,
            windowHeight: 120,
            primaryWorkArea: primaryWorkArea,
            virtualScreen: virtualScreen);

        Assert.Equal(1248, unpositioned.Width);
        Assert.Equal((1280 - 1248) / 2.0, unpositioned.Left);
        Assert.Equal(680 - 120 - 48, unpositioned.Top);

        // Single narrow monitor still clamps positioned window down to 1248.
        var singleNarrowVirtual = new DesktopRect(0, 0, 1280, 720);
        var singleNarrow = DesktopLyricsLayoutPolicy.ResolveBounds(
            savedLeft: 0,
            savedTop: 500,
            savedWidth: 1400,
            windowHeight: 120,
            primaryWorkArea: primaryWorkArea,
            virtualScreen: singleNarrowVirtual);

        Assert.Equal(1248, singleNarrow.Width);
        Assert.Equal(0, singleNarrow.Left);
        Assert.Equal(500, singleNarrow.Top);
        Assert.True(singleNarrow.Right <= singleNarrowVirtual.Right);
    }

    [Fact]
    public void LineResolver_CoversBilingualMonolingualInterludeIntroUnsyncedAndNullTrack()
    {
        var track = MakeTrack();

        // 1. Null track
        var nullSnap = DesktopLyricsLineResolver.Resolve(
            null, 0, _ => ("", null), -1, hasLyrics: false, isSyncedLyrics: false);
        Assert.Equal("D-player", nullSnap.PrimaryText);
        Assert.Equal("", nullSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.None, nullSnap.SecondaryKind);
        Assert.Equal("D-player", nullSnap.ToolbarTitle);

        // 2. Bilingual active line -> Primary + Translation
        (string Primary, string? Secondary)[] bilingual =
        [
            ("First line", "第一行"),
            ("Second line", "第二行"),
        ];
        var bilingualSnap = DesktopLyricsLineResolver.Resolve(
            track, bilingual.Length, i => bilingual[i], 0, hasLyrics: true, isSyncedLyrics: true);
        Assert.Equal("First line", bilingualSnap.PrimaryText);
        Assert.Equal("第一行", bilingualSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.Translation, bilingualSnap.SecondaryKind);
        Assert.Equal("周杰伦 - 夜曲", bilingualSnap.ToolbarTitle);

        // 3. Monolingual active line skips blank interlude line for NextLinePreview
        (string Primary, string? Secondary)[] mono =
        [
            ("Line A", null),
            ("   ", null),
            ("Line B", null),
        ];
        var monoSnap = DesktopLyricsLineResolver.Resolve(
            track, mono.Length, i => mono[i], 0, hasLyrics: true, isSyncedLyrics: true);
        Assert.Equal("Line A", monoSnap.PrimaryText);
        Assert.Equal("Line B", monoSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.NextLinePreview, monoSnap.SecondaryKind);

        // 4. Blank active line emits "⋯" and still previews next non-empty line
        var interludeSnap = DesktopLyricsLineResolver.Resolve(
            track, mono.Length, i => mono[i], 1, hasLyrics: true, isSyncedLyrics: true);
        Assert.Equal("⋯", interludeSnap.PrimaryText);
        Assert.Equal("Line B", interludeSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.NextLinePreview, interludeSnap.SecondaryKind);

        // 5. Final monolingual line emits SecondaryKind.None
        var finalSnap = DesktopLyricsLineResolver.Resolve(
            track, mono.Length, i => mono[i], 2, hasLyrics: true, isSyncedLyrics: true);
        Assert.Equal("Line B", finalSnap.PrimaryText);
        Assert.Equal("", finalSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.None, finalSnap.SecondaryKind);

        // 6. Intro (activeLyricIndex = -1) with lyrics -> Title + first non-empty lyric preview
        var introSnap = DesktopLyricsLineResolver.Resolve(
            track, mono.Length, i => mono[i], -1, hasLyrics: true, isSyncedLyrics: true);
        Assert.Equal("夜曲", introSnap.PrimaryText);
        Assert.Equal("Line A", introSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.NextLinePreview, introSnap.SecondaryKind);

        // 7. Intro with only blank lyrics falls back to Artist metadata
        (string Primary, string? Secondary)[] blanks = [(" ", null), ("", null)];
        var introArtistSnap = DesktopLyricsLineResolver.Resolve(
            track, blanks.Length, i => blanks[i], -1, hasLyrics: true, isSyncedLyrics: true);
        Assert.Equal("夜曲", introArtistSnap.PrimaryText);
        Assert.Equal("周杰伦", introArtistSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.Metadata, introArtistSnap.SecondaryKind);

        // 8. Unsynced / no lyrics -> Title + Artist, or Album if Artist missing
        var unsyncedSnap = DesktopLyricsLineResolver.Resolve(
            track, mono.Length, i => mono[i], 0, hasLyrics: true, isSyncedLyrics: false);
        Assert.Equal("夜曲", unsyncedSnap.PrimaryText);
        Assert.Equal("周杰伦", unsyncedSnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.Metadata, unsyncedSnap.SecondaryKind);

        var albumOnlyTrack = MakeTrack(title: "", artist: null, album: "Demo Album", filePath: @"C:\Music\FallbackTrack.flac");
        var albumOnlySnap = DesktopLyricsLineResolver.Resolve(
            albumOnlyTrack, 0, _ => ("", null), -1, hasLyrics: false, isSyncedLyrics: false);
        Assert.Equal("FallbackTrack", albumOnlySnap.PrimaryText);
        Assert.Equal("Demo Album", albumOnlySnap.SecondaryText);
        Assert.Equal(DesktopLyricsSecondaryKind.Metadata, albumOnlySnap.SecondaryKind);
        Assert.Equal("FallbackTrack", albumOnlySnap.ToolbarTitle);
    }

    [Fact]
    public void LockedHoverProbeAndBridge_Enforces250msDelayBridges8PxGapAndResetsImmediately()
    {
        var lyricsRect = new PhysicalRect(500, 900, 1260, 1000);
        var unlockRect = new PhysicalRect(866, 864, 894, 892); // 8px gap above lyricsRect

        var union = lyricsRect.UnionWithBridge(unlockRect, bridgePadPx: 8);
        Assert.True(union.Contains(880, 896));
        Assert.True(PhysicalRect.IsPointInHoverZone(880, 896, lyricsRect, unlockRect, bridgePadPx: 8));
        Assert.False(PhysicalRect.IsPointInHoverZone(500, 896, lyricsRect, unlockRect, bridgePadPx: 8));
        Assert.False(PhysicalRect.IsPointInHoverZone(880, 896, lyricsRect, visibleUnlockRect: null, bridgePadPx: 8));

        var probe = new LockedHoverProbeState();
        const long freq = 1000; // 1 tick = 1 ms

        Assert.False(probe.EvaluateTick(isInsideHoverZone: true, nowTimestamp: 1000, timestampFrequency: freq));
        Assert.False(probe.EvaluateTick(isInsideHoverZone: true, nowTimestamp: 1249, timestampFrequency: freq));
        Assert.False(probe.IsUnlockVisible);

        Assert.True(probe.EvaluateTick(isInsideHoverZone: true, nowTimestamp: 1250, timestampFrequency: freq));
        Assert.True(probe.IsUnlockVisible);

        // Moving across the 8px seam between lyricsRect and unlockRect keeps IsUnlockVisible true.
        var stillInBridge = PhysicalRect.IsPointInHoverZone(880, 896, lyricsRect, unlockRect, bridgePadPx: 8);
        Assert.True(probe.EvaluateTick(stillInBridge, nowTimestamp: 1300, timestampFrequency: freq));

        // Leaving hover zone resets immediately.
        Assert.False(probe.EvaluateTick(isInsideHoverZone: false, nowTimestamp: 1310, timestampFrequency: freq));
        Assert.False(probe.IsUnlockVisible);

        // Re-entering starts a fresh 250ms dwell.
        Assert.False(probe.EvaluateTick(isInsideHoverZone: true, nowTimestamp: 2000, timestampFrequency: freq));
        Assert.False(probe.EvaluateTick(isInsideHoverZone: true, nowTimestamp: 2249, timestampFrequency: freq));
        Assert.True(probe.EvaluateTick(isInsideHoverZone: true, nowTimestamp: 2250, timestampFrequency: freq));

        probe.Reset();
        Assert.False(probe.IsUnlockVisible);
    }
}
