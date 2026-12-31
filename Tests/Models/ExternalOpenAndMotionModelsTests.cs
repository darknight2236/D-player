using System.IO;
using System.Text;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class ExternalOpenAndMotionModelsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"dplayer-phase49-task1-{Guid.NewGuid():N}");

    public ExternalOpenAndMotionModelsTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure on locked handles
        }
    }

    // ---- ExternalOpenArgumentNormalizer ----

    [Fact]
    public void ExternalOpenArgumentNormalizer_StripsQuotesUnwrapsFileUriSkipsFlagsAndDeduplicatesInOrder()
    {
        var result = ExternalOpenArgumentNormalizer.NormalizeArguments(
            [
                null,
                "   ",
                "\"\"",
                "  \"D:\\Music\\first.flac\"  ",
                "file:///D:/Music/a%20b.flac",
                "--minimized",
                "/flag",
                "-v",
                @"d:\music\FIRST.FLAC",
                @"D:\Music\Track#1.flac",
                @"D:\Music\Album\",
                @"d:\music\album",
            ],
            pathExistsOnDisk: _ => false);

        Assert.Equal(
            [
                @"D:\Music\first.flac",
                @"D:\Music\a b.flac",
                @"D:\Music\Track#1.flac",
                @"D:\Music\Album",
            ],
            result);
    }

    [Fact]
    public void ExternalOpenArgumentNormalizer_KeepsLeadingDashOrSlashArgumentWhenPathExistsOnDisk()
    {
        var existingFlagPath = Path.Combine(_tempRoot, "-special-track.mp3");
        File.WriteAllBytes(existingFlagPath, [0x01]);

        var result = ExternalOpenArgumentNormalizer.NormalizeArguments(
            ["--missing", "/minimized", "-special-track.mp3"],
            pathExistsOnDisk: p => p.EndsWith("-special-track.mp3", StringComparison.OrdinalIgnoreCase));

        Assert.Single(result);
        Assert.EndsWith("-special-track.mp3", result[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExternalOpenArgumentNormalizer_RejectsBareSlashEvenWhenPathExistsWhilePreservingExplicitDriveRoot()
    {
        Assert.Empty(ExternalOpenArgumentNormalizer.NormalizeArguments(["/"], pathExistsOnDisk: _ => true));
        Assert.Empty(ExternalOpenArgumentNormalizer.NormalizeArguments(["\"/\""], pathExistsOnDisk: _ => true));

        var mixed = ExternalOpenArgumentNormalizer.NormalizeArguments(
            ["/", @"D:\"],
            pathExistsOnDisk: _ => true);
        Assert.Equal([@"D:\"], mixed);
    }

    // ---- ExternalOpenPathResolver ----

    [Fact]
    public void ExternalOpenPathResolver_SeparatesAudioAndPlaylistFiles()
    {
        var song = CreateDummyFile("song.flac");
        var playlist = CreateDummyFile("favorites.m3u8");
        var ignored = CreateDummyFile("notes.txt");

        var resolver = new ExternalOpenPathResolver(new CueSheetCache());
        var batch = resolver.Resolve([song, playlist, ignored, Path.Combine(_tempRoot, "missing.mp3")]);

        Assert.True(batch.HasAnyTargets);
        Assert.Equal([song], batch.PlayableTrackKeys);
        Assert.Equal([playlist], batch.PlaylistFilePaths);
        Assert.True(resolver.ContainsAnyResolvableTarget([playlist]));
        Assert.False(resolver.ContainsAnyResolvableTarget(["--minimized", ignored, Path.Combine(_tempRoot, "missing.mp3")]));
    }

    [Fact]
    public void ExternalOpenPathResolver_DeduplicatesWholeTrackAudioCoveredBySelectedCueAndIgnoresImages()
    {
        var albumFlac = CreateDummyFile("album.flac");
        var coverJpg = CreateDummyFile("cover.jpg");
        var albumCue = CreateTwoTrackCue("album.cue", "album.flac");

        var resolver = new ExternalOpenPathResolver(new CueSheetCache());
        var batch = resolver.Resolve([albumFlac, albumCue, coverJpg]);

        Assert.True(batch.HasAnyTargets);
        Assert.Empty(batch.PlaylistFilePaths);
        Assert.Equal(
            [
                TrackLocator.FormatCueTrack(albumCue, 1),
                TrackLocator.FormatCueTrack(albumCue, 2),
            ],
            batch.PlayableTrackKeys);
        Assert.DoesNotContain(albumFlac, batch.PlayableTrackKeys, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(coverJpg, batch.PlayableTrackKeys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExternalOpenPathResolver_PreservesUserInputOrderAcrossAudioAndCue()
    {
        var first = CreateDummyFile("01-intro.mp3");
        var albumFlac = CreateDummyFile("album.flac");
        var albumCue = CreateTwoTrackCue("album.cue", "album.flac");
        var last = CreateDummyFile("99-outro.mp3");

        var resolver = new ExternalOpenPathResolver(new CueSheetCache());
        var batch = resolver.Resolve([first, albumFlac, albumCue, last]);

        Assert.Equal(
            [
                first,
                TrackLocator.FormatCueTrack(albumCue, 1),
                TrackLocator.FormatCueTrack(albumCue, 2),
                last,
            ],
            batch.PlayableTrackKeys);
    }

    [Fact]
    public void ExternalOpenPathResolver_DirectoryArgumentRecursivelyEnumeratesSortedAudioAndCueWithDeduplication()
    {
        var rootFolder = Path.Combine(_tempRoot, "AlbumRoot");
        var disc1 = Path.Combine(rootFolder, "Disc 1");
        var disc2 = Path.Combine(rootFolder, "Disc 2");
        Directory.CreateDirectory(disc1);
        Directory.CreateDirectory(disc2);

        var track10 = CreateDummyFile(Path.Combine("AlbumRoot", "Disc 1", "Track 10.flac"));
        var track2 = CreateDummyFile(Path.Combine("AlbumRoot", "Disc 1", "Track 2.flac"));
        var disc2Image = CreateDummyFile(Path.Combine("AlbumRoot", "Disc 2", "disc2.flac"));
        var disc2Cue = CreateTwoTrackCue(Path.Combine("AlbumRoot", "Disc 2", "disc2.cue"), "disc2.flac");
        CreateDummyFile(Path.Combine("AlbumRoot", "Disc 2", "cover.jpg"));
        CreateDummyFile(Path.Combine("AlbumRoot", "Disc 2", "extra.m3u8"));

        var resolver = new ExternalOpenPathResolver(new CueSheetCache());
        var batch = resolver.Resolve([rootFolder]);

        Assert.True(batch.HasAnyTargets);
        Assert.Empty(batch.PlaylistFilePaths);
        Assert.Equal(
            [
                track2,
                track10,
                TrackLocator.FormatCueTrack(disc2Cue, 1),
                TrackLocator.FormatCueTrack(disc2Cue, 2),
            ],
            batch.PlayableTrackKeys);
        Assert.DoesNotContain(disc2Image, batch.PlayableTrackKeys, StringComparer.OrdinalIgnoreCase);
        Assert.True(resolver.ContainsAnyResolvableTarget([rootFolder]));
    }

    [Fact]
    public void ExternalLaunchModels_ExposeExpectedEmptyBatchAndWakeActions()
    {
        var empty = new ExternalOpenResolvedBatch([], []);
        Assert.False(empty.HasAnyTargets);
        Assert.Equal(0, (int)ExternalLaunchWakeAction.None);
        Assert.NotEqual(ExternalLaunchWakeAction.RestoreMainWindow, ExternalLaunchWakeAction.KeepMiniPlayer);
    }

    // ---- MotionTransitionPlanner ----

    [Fact]
    public void MotionTransitionPlanner_ClassifiesLibraryTransitionsAndComputesEntranceOffsets()
    {
        var artistsToAlbums = MotionTransitionPlanner.ClassifyLibraryTransition(
            nameof(LibraryPage.Artists), nameof(LibraryPage.Albums));
        var albumsToArtists = MotionTransitionPlanner.ClassifyLibraryTransition(
            nameof(LibraryPage.Albums), nameof(LibraryPage.Artists));
        Assert.Equal(LibraryTransitionKind.Sibling, artistsToAlbums);
        Assert.Equal(LibraryTransitionKind.Sibling, albumsToArtists);
        Assert.Equal(new MotionOffset(0.0, 8.0), MotionTransitionPlanner.GetLibraryEntranceOffset(LibraryTransitionKind.Sibling));

        Assert.Equal(LibraryTransitionKind.DrillIn,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.Artists), nameof(LibraryPage.ArtistDetail)));
        Assert.Equal(LibraryTransitionKind.DrillIn,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.ArtistDetail), nameof(LibraryPage.AlbumDetail)));
        Assert.Equal(LibraryTransitionKind.DrillIn,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.AlbumDetail), nameof(LibraryPage.Search)));
        Assert.Equal(new MotionOffset(14.0, 0.0), MotionTransitionPlanner.GetLibraryEntranceOffset(LibraryTransitionKind.DrillIn));

        Assert.Equal(LibraryTransitionKind.DrillOut,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.Search), nameof(LibraryPage.AlbumDetail)));
        Assert.Equal(LibraryTransitionKind.DrillOut,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.AlbumDetail), nameof(LibraryPage.ArtistDetail)));
        Assert.Equal(LibraryTransitionKind.DrillOut,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.ArtistDetail), nameof(LibraryPage.Artists)));
        Assert.Equal(new MotionOffset(-14.0, 0.0), MotionTransitionPlanner.GetLibraryEntranceOffset(LibraryTransitionKind.DrillOut));

        Assert.Equal(LibraryTransitionKind.None,
            MotionTransitionPlanner.ClassifyLibraryTransition(nameof(LibraryPage.Artists), nameof(LibraryPage.Artists)));
        Assert.Equal(LibraryTransitionKind.None,
            MotionTransitionPlanner.ClassifyLibraryTransition(null, nameof(LibraryPage.Artists)));
        Assert.Equal(new MotionOffset(0.0, 0.0), MotionTransitionPlanner.GetLibraryEntranceOffset(LibraryTransitionKind.None));
    }

    [Fact]
    public void MotionTransitionPlanner_ComputeTabOffsetX_ReturnsSignedOffsetOrZero()
    {
        Assert.Equal(10.0, MotionTransitionPlanner.ComputeTabOffsetX(prevIndex: 0, newIndex: 2));
        Assert.Equal(-10.0, MotionTransitionPlanner.ComputeTabOffsetX(prevIndex: 3, newIndex: 1));
        Assert.Equal(0.0, MotionTransitionPlanner.ComputeTabOffsetX(prevIndex: 1, newIndex: 1));
    }

    [Fact]
    public void MotionTransitionPlanner_EvaluateQuarticOut_ClampsAndEvaluatesExactCurve()
    {
        Assert.Equal(0.0, MotionTransitionPlanner.EvaluateQuarticOut(-0.5));
        Assert.Equal(0.0, MotionTransitionPlanner.EvaluateQuarticOut(0.0));
        Assert.Equal(0.9375, MotionTransitionPlanner.EvaluateQuarticOut(0.5), precision: 10);
        Assert.Equal(1.0, MotionTransitionPlanner.EvaluateQuarticOut(1.0));
        Assert.Equal(1.0, MotionTransitionPlanner.EvaluateQuarticOut(1.5));
    }

    [Fact]
    public void MotionTransitionPlanner_ComputeLyricScrollOffset_SnapsEveryFrameAndTerminalFrameToDevicePixels()
    {
        double inFlight = MotionTransitionPlanner.ComputeLyricScrollOffset(
            start: 10.0,
            target: 50.0,
            t: 0.85,
            dpiScaleY: 1.0,
            scrollableHeight: 200.0);

        double rawContinuous100Dpi = 10.0 + (40.0 * (1.0 - Math.Pow(1.0 - 0.85, 4.0)));
        double expected100Dpi = Math.Round(rawContinuous100Dpi, MidpointRounding.AwayFromZero);
        Assert.Equal(expected100Dpi, inFlight, precision: 10);
        Assert.Equal(0.0, inFlight % 1.0, precision: 10);

        double inFlight125Dpi = MotionTransitionPlanner.ComputeLyricScrollOffset(
            start: 10.0,
            target: 50.0,
            t: 0.85,
            dpiScaleY: 1.25,
            scrollableHeight: 200.0);
        double expected125Dpi = Math.Round(rawContinuous100Dpi * 1.25, MidpointRounding.AwayFromZero) / 1.25;
        Assert.Equal(expected125Dpi, inFlight125Dpi, precision: 10);

        double terminal = MotionTransitionPlanner.ComputeLyricScrollOffset(
            start: 10.0,
            target: 50.0,
            t: 1.0,
            dpiScaleY: 1.25,
            scrollableHeight: 200.0);
        double expectedTerminal = Math.Round(50.0 * 1.25, MidpointRounding.AwayFromZero) / 1.25;
        Assert.Equal(expectedTerminal, terminal, precision: 10);

        double clampedTerminal = MotionTransitionPlanner.ComputeLyricScrollOffset(
            start: 10.0,
            target: 250.0,
            t: 1.2,
            dpiScaleY: 1.25,
            scrollableHeight: 200.0);
        Assert.Equal(200.0, clampedTerminal, precision: 10);
    }

    private string CreateDummyFile(string relativePath)
    {
        var fullPath = Path.Combine(_tempRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, [0x46, 0x4C, 0x41, 0x43]);
        return Path.GetFullPath(fullPath);
    }

    private string CreateTwoTrackCue(string relativeCuePath, string audioFileName)
    {
        var fullPath = Path.Combine(_tempRoot, relativeCuePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var cueContent =
            $"TITLE \"Test Album\"\r\n" +
            $"PERFORMER \"Test Artist\"\r\n" +
            $"FILE \"{audioFileName}\" WAVE\r\n" +
            $"  TRACK 01 AUDIO\r\n" +
            $"    TITLE \"Opening\"\r\n" +
            $"    INDEX 01 00:00:00\r\n" +
            $"  TRACK 02 AUDIO\r\n" +
            $"    TITLE \"Finale\"\r\n" +
            $"    INDEX 01 03:15:00\r\n";
        File.WriteAllText(fullPath, cueContent, Encoding.UTF8);
        return Path.GetFullPath(fullPath);
    }
}
