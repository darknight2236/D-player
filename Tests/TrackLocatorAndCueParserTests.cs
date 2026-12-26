using System.Text;
using DPlayer.Models;
using DPlayer.Services.Cue;
using Xunit;

namespace DPlayer.Tests;

public sealed class TrackLocatorAndCueParserTests : IDisposable
{
    private readonly string _tempRoot;

    static TrackLocatorAndCueParserTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public TrackLocatorAndCueParserTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-phase42-task1-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        CueSheetCache.Default.Clear();
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
    }

    private string CreateTempDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string WriteFile(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string TouchAudio(string dir, string name, byte[]? bytes = null)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes ?? [1]);
        return path;
    }

    [Theory]
    [InlineData(@"D:\Music\Album.cue|01", @"D:\Music\Album.cue", 1)]
    [InlineData(@"D:\Music\Album.CUE|99", @"D:\Music\Album.CUE", 99)]
    [InlineData(@"D:\Music\Song #1\Album.cue|5", @"D:\Music\Song #1\Album.cue", 5)]
    public void TryParseCueTrack_AcceptsValidVirtualPaths(string input, string expectedCue, int expectedTrack)
    {
        Assert.True(TrackLocator.IsCueTrack(input));
        Assert.True(TrackLocator.TryParseCueTrack(input, out var cuePath, out var trackNumber));
        Assert.Equal(expectedCue, cuePath);
        Assert.Equal(expectedTrack, trackNumber);
    }

    [Theory]
    [InlineData(@"D:\Music\Album.cue|00")]
    [InlineData(@"D:\Music\Album.cue|100")]
    [InlineData(@"D:\Music\Album.cue|001")]
    [InlineData(@"D:\Music\Album.cue|+1")]
    [InlineData(@"D:\Music\Album.cue| 1")]
    [InlineData(@"D:\Music\Album.cue|ab")]
    [InlineData(@"D:\Music\Album.cue|")]
    [InlineData(@"D:\Music\Album.flac|01")]
    [InlineData(@"D:\a|b.cue|01")]
    [InlineData(@"D:\Music\Album.cue")]
    [InlineData(".cue|01")]
    [InlineData("   .cue|01")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseCueTrack_RejectsInvalidVirtualPaths(string? input)
    {
        Assert.False(TrackLocator.IsCueTrack(input));
        Assert.False(TrackLocator.TryParseCueTrack(input, out var cuePath, out var trackNumber));
        Assert.Equal(string.Empty, cuePath);
        Assert.Equal(0, trackNumber);
    }

    [Fact]
    public void FormatCueTrack_AndPathHelpers_WorkAsSpecified()
    {
        var cuePath = Path.Combine(_tempRoot, "Disc 1", "MyAlbum.cue");
        var relative = Path.Combine(_tempRoot, "Disc 1", "..", "Disc 1", "MyAlbum.cue");
        var formatted = TrackLocator.FormatCueTrack(relative, 3);

        Assert.Equal($"{Path.GetFullPath(cuePath)}|03", formatted);
        Assert.Equal(Path.GetFullPath(cuePath), TrackLocator.GetPhysicalPath(formatted));
        Assert.Equal(formatted, TrackLocator.NormalizeKey($"{relative}|3"));
        Assert.Equal(formatted.ToUpperInvariant(), TrackLocator.NormalizeUpperKey(formatted));
        Assert.True(TrackLocator.TryNormalizeKey($"{relative}|3", out var normalized));
        Assert.Equal(formatted, normalized);
        Assert.False(TrackLocator.TryNormalizeKey("   ", out var emptyNormalized));
        Assert.Equal(string.Empty, emptyNormalized);
        Assert.Equal(Path.Combine(_tempRoot, "Disc 1"), TrackLocator.GetDirectory(formatted));
        Assert.Equal("MyAlbum - Track 03", TrackLocator.GetDisplayFileName(formatted));
        Assert.Equal("MyAlbum", TrackLocator.GetDisplayFileName(cuePath));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrackLocator.FormatCueTrack(cuePath, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrackLocator.FormatCueTrack(cuePath, 100));
    }

    [Fact]
    public void CueSheetCache_TrackExistsAndExists_CheckPhysicalAndResolvedCueTracks()
    {
        var dir = CreateTempDir("exists-album");
        var flacPath = TouchAudio(dir, "Album.flac", [1, 2, 3]);
        TouchAudio(dir, "Other.ape", [1, 2, 3]);
        var cuePath = WriteFile(dir, "Album.cue", """
            FILE "Album.flac" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 01 01:00:00
            FILE "Other.ape" WAVE
              TRACK 03 AUDIO
                TITLE "Unsupported"
                INDEX 01 00:00:00
            """);

        var coldCache = new CueSheetCache();
        Assert.True(coldCache.TrackExists(flacPath));
        Assert.False(coldCache.TrackExists(Path.Combine(dir, "missing.flac")));
        Assert.False(coldCache.TrackExists($"{flacPath}|01"));
        Assert.True(coldCache.TrackExists(TrackLocator.FormatCueTrack(cuePath, 1)));
        Assert.True(coldCache.TrackExists(TrackLocator.FormatCueTrack(cuePath, 2)));
        Assert.False(coldCache.TrackExists(TrackLocator.FormatCueTrack(cuePath, 3)));
        Assert.False(coldCache.TrackExists(TrackLocator.FormatCueTrack(cuePath, 9)));
        Assert.False(coldCache.TrackExists(null));

        Assert.True(CueSheetCache.Exists(flacPath));
        Assert.True(CueSheetCache.Exists(TrackLocator.FormatCueTrack(cuePath, 1)));
        Assert.False(CueSheetCache.Exists(TrackLocator.FormatCueTrack(cuePath, 3)));
        Assert.False(CueSheetCache.Exists(null));
    }

    [Fact]
    public void CueEncodingDetector_DecodesBomUtf8ShiftJisGbkAndInvalidBytes()
    {
        const string sample = "TITLE \"夜曲 — Café\"";
        Assert.Equal(sample, CueEncodingDetector.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sample)).ToArray()));
        Assert.Equal(sample, CueEncodingDetector.Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(sample)).ToArray()));
        Assert.Equal(sample, CueEncodingDetector.Decode(Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(sample)).ToArray()));
        Assert.Equal(sample, CueEncodingDetector.Decode(Encoding.UTF8.GetBytes(sample)));
        Assert.Equal(string.Empty, CueEncodingDetector.Decode([]));

        const string japanese = "PERFORMER \"久石譲\"\r\nTITLE \"風のとおり道・メロディー\"\r\n";
        const string chinese = "PERFORMER \"周杰伦\"\r\nTITLE \"青花瓷 - 七里香的晴天夜曲\"\r\n";
        Assert.Equal(japanese, CueEncodingDetector.Decode(Encoding.GetEncoding(932).GetBytes(japanese)));
        Assert.Equal(chinese, CueEncodingDetector.Decode(Encoding.GetEncoding(936).GetBytes(chinese)));

        byte[] garbage = [0x81, 0xFF, 0xFE, 0x80, 0xC1, 0x20, 0x41];
        Assert.NotEmpty(CueEncodingDetector.Decode(garbage));
    }

    [Fact]
    public void CueSheetParser_ParsesMetadataPreGapModeFilterAndLongTimestamps()
    {
        var dir = CreateTempDir("parse-full");
        var wavPath = TouchAudio(dir, "Live.wav");
        var cuePath = Path.Combine(dir, "Live.cue");
        const string content = """
            REM GENRE "Classical Live"
            REM DATE "2024-05-01"
            REM DISCNUMBER 2
            PERFORMER "Main Artist"
            TITLE "Grand Concert"
            FILE "Live.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Opening"
                INDEX 00 00:00:00
                INDEX 01 00:02:00
              TRACK 02 MODE1/2352
                TITLE "Data Track"
                INDEX 01 01:00:00
              TRACK 03 AUDIO
                TITLE "Finale"
                PERFORMER "Guest Soloist"
                REM GENRE "Encore"
                REM DATE 2025
                INDEX 00 04:58:00
                INDEX 01 05:00:00
              TRACK 04 AUDIO
                TITLE "Long Encore"
                INDEX 00 123:45:67
            """;

        var sheet = CueSheetParser.Parse(cuePath, content, 1234L, content.Length);
        Assert.Equal(("Grand Concert", "Main Artist", "Classical Live", (int?)2024, (int?)2),
            (sheet.AlbumTitle, sheet.AlbumPerformer, sheet.Genre, sheet.Year, sheet.DiscNumber));
        Assert.False(sheet.IsMultiFileMirrorCue);
        Assert.Contains(Path.GetFullPath(wavPath), sheet.CoveredAudioPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(3, sheet.Tracks.Count);

        var t1 = sheet.Tracks[0];
        Assert.Equal((1, TrackLocator.FormatCueTrack(cuePath, 1), "Opening", "Main Artist", "Classical Live", (int?)2024, (int?)2),
            (t1.TrackNumber, t1.VirtualPath, t1.Title, t1.Artist, t1.Genre, t1.Year, t1.DiscNumber));
        Assert.Equal((150L, (long?)22500L, TimeSpan.FromSeconds(2), (TimeSpan?)TimeSpan.FromSeconds(300)),
            (t1.StartCueFrames, t1.EndCueFrames, t1.StartTime, t1.EndTime));

        long expectedLongFrames = (123L * 60L + 45L) * 75L + 67L;
        var t3 = sheet.Tracks[1];
        Assert.Equal((3, "Guest Soloist", "Encore", (int?)2025, 22500L, (long?)expectedLongFrames),
            (t3.TrackNumber, t3.Artist, t3.Genre, t3.Year, t3.StartCueFrames, t3.EndCueFrames));
        Assert.Equal((4, expectedLongFrames, (long?)null, (TimeSpan?)null),
            (sheet.Tracks[2].TrackNumber, sheet.Tracks[2].StartCueFrames, sheet.Tracks[2].EndCueFrames, sheet.Tracks[2].EndTime));
    }

    [Fact]
    public void CueSheetParser_BlocksPathTraversalAndAbsoluteFileEscape()
    {
        var outsideDir = CreateTempDir("outside");
        var cueDir = CreateTempDir("inside");
        var outsideAudio = TouchAudio(outsideDir, "secret.flac", [1, 2, 3]);
        var content = $"""
            FILE "..\outside\secret.flac" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            FILE "{outsideAudio}" WAVE
              TRACK 02 AUDIO
                INDEX 01 00:00:00
            """;

        var sheet = CueSheetParser.Parse(Path.Combine(cueDir, "evil.cue"), content, 1L, content.Length);
        Assert.All(sheet.FileSections, s => Assert.Null(s.ResolvedAudioFilePath));
        Assert.Empty(sheet.Tracks);
        Assert.Empty(sheet.CoveredAudioPaths);
    }

    [Fact]
    public void CueSheetParser_SameStemFallback_MatchesUniqueAudioAndRejectsAmbiguous()
    {
        var uniqueDir = CreateTempDir("stem-unique");
        var actualFlac = TouchAudio(uniqueDir, "Album.flac");
        const string content = """
            FILE Album.wav WAVE
              TRACK 01 AUDIO
                TITLE "A"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "B"
                INDEX 01 02:00:00
            """;

        var uniqueSheet = CueSheetParser.Parse(Path.Combine(uniqueDir, "Album.cue"), content, 1L, content.Length);
        Assert.Equal(2, uniqueSheet.Tracks.Count);
        Assert.Equal(Path.GetFullPath(actualFlac), uniqueSheet.FileSections[0].ResolvedAudioFilePath);
        Assert.Contains(Path.GetFullPath(actualFlac), uniqueSheet.CoveredAudioPaths, StringComparer.OrdinalIgnoreCase);

        var ambigDir = CreateTempDir("stem-ambig");
        TouchAudio(ambigDir, "Album.flac");
        TouchAudio(ambigDir, "Album.mp3");
        var ambigSheet = CueSheetParser.Parse(Path.Combine(ambigDir, "Album.cue"), content, 1L, content.Length);
        Assert.Null(ambigSheet.FileSections[0].ResolvedAudioFilePath);
        Assert.Empty(ambigSheet.Tracks);
        Assert.Empty(ambigSheet.CoveredAudioPaths);
    }

    [Fact]
    public void CueSheetParser_DetectsMultiFileMirrorCue_AndSingleOffsetTrackIsCovered()
    {
        var dir = CreateTempDir("mirror");
        var f1 = TouchAudio(dir, "01.flac", [1]);
        TouchAudio(dir, "02.flac", [2]);

        const string mirrorContent = "FILE \"01.flac\" WAVE\nTRACK 01 AUDIO\nINDEX 01 00:00:00\nFILE \"02.flac\" WAVE\nTRACK 02 AUDIO\nINDEX 01 00:00:00\n";
        var mirrorSheet = CueSheetParser.Parse(Path.Combine(dir, "Album.cue"), mirrorContent, 1L, mirrorContent.Length);
        Assert.True(mirrorSheet.IsMultiFileMirrorCue);
        Assert.Empty(mirrorSheet.CoveredAudioPaths);
        Assert.Equal(2, mirrorSheet.Tracks.Count);

        const string offsetContent = "FILE \"01.flac\" WAVE\nTRACK 01 AUDIO\nINDEX 01 00:05:00\n";
        var offsetSheet = CueSheetParser.Parse(Path.Combine(dir, "Offset.cue"), offsetContent, 1L, offsetContent.Length);
        Assert.False(offsetSheet.IsMultiFileMirrorCue);
        Assert.Contains(Path.GetFullPath(f1), offsetSheet.CoveredAudioPaths, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void CueSheetCache_RejectsOversizedCue_CachesInvalidatesAndExpandsManualInput()
    {
        var dir = CreateTempDir("cache");
        var image = TouchAudio(dir, "Album.flac");
        var f1 = TouchAudio(dir, "01.flac", [1]);
        var f2 = TouchAudio(dir, "02.flac", [2]);
        var hugeCue = Path.Combine(dir, "huge.cue");
        File.WriteAllBytes(hugeCue, new byte[(2 * 1024 * 1024) + 1]);

        var cache = new CueSheetCache();
        Assert.False(cache.TryGetSheet(hugeCue, out var hugeSheet));
        Assert.Null(hugeSheet);
        Assert.Empty(cache.ExpandCueFileForManualInput(hugeCue));

        var cuePath = WriteFile(dir, "Album.cue", "FILE \"Album.flac\" WAVE\nTRACK 01 AUDIO\nTITLE \"V1\"\nINDEX 01 00:00:00\nTRACK 02 AUDIO\nTITLE \"V1-2\"\nINDEX 01 01:00:00\n");
        Assert.True(cache.TryGetSheet(cuePath, out var v1));
        Assert.True(cache.TryGetSheet(cuePath, out var v1Cached));
        Assert.Same(v1, v1Cached);
        Assert.Equal("V1", v1!.Tracks[0].Title);

        WriteFile(dir, "Album.cue", "FILE \"Album.flac\" WAVE\nTRACK 01 AUDIO\nTITLE \"V2-Updated\"\nINDEX 01 00:00:00\nTRACK 02 AUDIO\nTITLE \"V2-2\"\nINDEX 01 01:00:00\n");
        File.SetLastWriteTimeUtc(cuePath, File.GetLastWriteTimeUtc(cuePath).AddSeconds(2));
        Assert.True(cache.TryGetSheet(cuePath, out var v2));
        Assert.NotSame(v1, v2);
        Assert.Equal("V2-Updated", v2!.Tracks[0].Title);

        int loaderCalls = 0;
        var h1 = cache.TryGetAudioHeader(image, _ => { loaderCalls++; return new AudioFileHeaderInfo(TimeSpan.FromMinutes(10), 44100); });
        var h2 = cache.TryGetAudioHeader(image, _ => { loaderCalls++; return new AudioFileHeaderInfo(TimeSpan.FromMinutes(12), 48000); });
        Assert.Equal(1, loaderCalls);
        Assert.Equal(h1, h2);
        cache.Clear();
        _ = cache.TryGetAudioHeader(image, _ => { loaderCalls++; return new AudioFileHeaderInfo(TimeSpan.FromMinutes(10), 44100); });
        Assert.Equal(2, loaderCalls);

        var mirrorCue = WriteFile(dir, "Mirror.cue", "FILE \"01.flac\" WAVE\nTRACK 01 AUDIO\nINDEX 01 00:00:00\nFILE \"02.flac\" WAVE\nTRACK 02 AUDIO\nINDEX 01 00:00:00\n");
        Assert.Equal([Path.GetFullPath(f1), Path.GetFullPath(f2)], cache.ExpandCueFileForManualInput(mirrorCue));
        Assert.Equal([TrackLocator.FormatCueTrack(cuePath, 1), TrackLocator.FormatCueTrack(cuePath, 2)], cache.ExpandCueFileForManualInput(cuePath));
    }

    [Fact]
    public void CueDirectoryExpander_HidesCoveredAudio_DeterministicTieBreak_AndSkipsMirrorAndInvalid()
    {
        var dir = CreateTempDir("expander");
        var image = TouchAudio(dir, "Image.flac", [1]);
        var loose = TouchAudio(dir, "Loose.mp3", [2]);
        var mirror1 = TouchAudio(dir, "M1.flac", [3]);
        var mirror2 = TouchAudio(dir, "M2.flac", [4]);
        var apeAudio = TouchAudio(dir, "Keep.flac", [5]);
        const string single = "FILE \"Image.flac\" WAVE\nTRACK 01 AUDIO\nTITLE \"T1\"\nINDEX 01 00:00:00\nTRACK 02 AUDIO\nTITLE \"T2\"\nINDEX 01 02:00:00\n";
        var cueA = WriteFile(dir, "a.cue", single);
        var cueB = WriteFile(dir, "b.cue", single);
        var mirrorCue = WriteFile(dir, "mirror.cue", "FILE \"M1.flac\" WAVE\nTRACK 01 AUDIO\nINDEX 01 00:00:00\nFILE \"M2.flac\" WAVE\nTRACK 02 AUDIO\nINDEX 01 00:00:00\n");
        var badCue = WriteFile(dir, "bad.cue", "FILE \"NonExistent.ape\" WAVE\nTRACK 01 AUDIO\nINDEX 01 00:00:00\n");

        var expanded = CueDirectoryExpander.Expand([cueB, image, loose, mirror1, mirror2, apeAudio, cueA, mirrorCue, badCue], new CueSheetCache());
        Assert.DoesNotContain(image, expanded, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(loose, expanded, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(mirror1, expanded, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(mirror2, expanded, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(apeAudio, expanded, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(TrackLocator.FormatCueTrack(cueA, 1), expanded);
        Assert.Contains(TrackLocator.FormatCueTrack(cueA, 2), expanded);
        Assert.DoesNotContain(TrackLocator.FormatCueTrack(cueB, 1), expanded);
        Assert.DoesNotContain(TrackLocator.FormatCueTrack(cueB, 2), expanded);
        Assert.Equal(6, expanded.Count);
    }

    [Fact]
    public void CueSheetParser_ResolveAudioFile_PreservesDriveRootSeparator()
    {
        var exact = CueSheetParser.ResolveAudioFile(@"D:\", "Album.wav", [@"D:\Album.wav", @"D:\Album.flac"]);
        var fallback = CueSheetParser.ResolveAudioFile(@"D:\", "Album.wav", [@"D:\Album.flac"]);

        Assert.Equal(@"D:\Album.wav", exact);
        Assert.Equal(@"D:\Album.flac", fallback);
    }
}
