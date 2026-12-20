using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ATL;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class LyricsServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dplayer-lyrics-svc-" + Guid.NewGuid().ToString("N"));
    private readonly LyricsService _service = new();

    static LyricsServiceTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public LyricsServiceTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup races
        }
    }

    [Fact]
    public async Task LoadAsync_SidecarLrc_DecodesUtf8BomUtf16LeUtf16BeStrictUtf8AndGbk()
    {
        const string content = "[00:01.00]光の中へ\n[00:02.00]你好世界";
        var encodings = new (string Name, Encoding Encoding, bool EmitBom)[]
        {
            ("utf8-bom", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), true),
            ("utf16-le", new UnicodeEncoding(bigEndian: false, byteOrderMark: true), true),
            ("utf16-be", new UnicodeEncoding(bigEndian: true, byteOrderMark: true), true),
            ("utf8-nobom", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), false),
            ("gbk", Encoding.GetEncoding(936), false),
        };

        foreach (var (name, encoding, emitBom) in encodings)
        {
            var audioPath = CreateMinimalMp3($"{name}.mp3");
            var lrcPath = Path.ChangeExtension(audioPath, ".lrc");
            var preamble = emitBom ? encoding.GetPreamble() : Array.Empty<byte>();
            var body = encoding.GetBytes(content);
            var bytes = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
            await File.WriteAllBytesAsync(lrcPath, bytes, TestContext.Current.CancellationToken);

            var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

            Assert.Equal(LyricsKind.Synced, doc.Kind);
            Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
            Assert.Equal(2, doc.Lines.Count);
            Assert.Equal("光の中へ", doc.Lines[0].PrimaryText);
            Assert.Equal("你好世界", doc.Lines[1].PrimaryText);
        }
    }

    [Fact]
    public async Task LoadAsync_SidecarLrc_TakesPriorityOverEmbeddedTag()
    {
        var audioPath = CreateMinimalMp3("priority.mp3", "[00:01.00]Embedded line");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(audioPath, ".lrc"),
            "[00:01.00]Sidecar line",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Sidecar line", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_EmptyOrMetadataOnlySidecar_FallsBackToEmbeddedTag()
    {
        var audioPath = CreateMinimalMp3("fallback.mp3", "[00:02.00]Embedded fallback");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(audioPath, ".lrc"),
            "[ti:Title]\n[ar:Artist]\n[offset:200]\n",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsKind.Synced, doc.Kind);
        Assert.Equal(LyricsSource.EmbeddedTag, doc.Source);
        Assert.Equal("Embedded fallback", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_RealAtlEmbeddedLrcWithOffset_AppliesOffsetOnce()
    {
        var audioPath = CreateMinimalMp3("offset.mp3", "[offset:2000]\n[00:10.00]Hello\n[00:15.50]World");

        var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsKind.Synced, doc.Kind);
        Assert.Equal(LyricsSource.EmbeddedTag, doc.Source);
        Assert.Collection(doc.Lines,
            l =>
            {
                Assert.Equal(TimeSpan.FromSeconds(8), l.Timestamp);
                Assert.Equal("Hello", l.PrimaryText);
            },
            l =>
            {
                Assert.Equal(TimeSpan.FromMilliseconds(13500), l.Timestamp);
                Assert.Equal("World", l.PrimaryText);
            });
    }

    [Fact]
    public async Task LoadAsync_SidecarOverTwoMegabytes_SkipsSidecarAndFallsBack()
    {
        var audioPath = CreateMinimalMp3("large.mp3", "[00:03.00]Safe embedded");
        var lrcPath = Path.ChangeExtension(audioPath, ".lrc");
        var oversized = new string('a', (2 * 1024 * 1024) + 128);
        await File.WriteAllTextAsync(lrcPath, oversized, Encoding.ASCII, TestContext.Current.CancellationToken);

        var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.EmbeddedTag, doc.Source);
        Assert.Equal("Safe embedded", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_MissingOrCorruptFileOrNullPath_ReturnsEmptyWithoutThrowing()
    {
        var corruptPath = Path.Combine(_dir, "corrupt.mp3");
        await File.WriteAllBytesAsync(corruptPath, [0x01, 0x02, 0x03, 0x04], TestContext.Current.CancellationToken);

        Assert.Equal(LyricsDocument.Empty, await _service.LoadAsync(null!, TestContext.Current.CancellationToken));
        Assert.Equal(LyricsDocument.Empty, await _service.LoadAsync("   ", TestContext.Current.CancellationToken));
        Assert.Equal(LyricsDocument.Empty, await _service.LoadAsync(Path.Combine(_dir, "missing.mp3"), TestContext.Current.CancellationToken));
        Assert.Equal(LyricsDocument.Empty, await _service.LoadAsync(corruptPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LoadAsync_PreCanceledToken_ThrowsOperationCanceledException()
    {
        var audioPath = CreateMinimalMp3("cancel.mp3");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.LoadAsync(audioPath, cts.Token));
    }

    [Fact]
    public async Task LoadAsync_MatchesArtistDashTitleSidecar_WhenAudioFilenameHasTrackNumberPrefix()
    {
        var audioPath = CreateMinimalMp3(
            "01_03_花も騒めく.mp3",
            embeddedLyrics: "[00:01.00]Embedded",
            title: "花も騒めく",
            artist: "ヨルシカ");
        await File.WriteAllTextAsync(
            Path.Combine(_dir, "ヨルシカ - 花も騒めく.lrc"),
            "[00:02.00]Sidecar matched",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Sidecar matched", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_ExactAudioStem_TakesPriorityOverArtistDashTitleSidecar()
    {
        var audioPath = CreateMinimalMp3(
            "01_03_song.mp3",
            title: "Song",
            artist: "Artist");
        await File.WriteAllTextAsync(
            Path.Combine(_dir, "01_03_song.lrc"),
            "[00:01.00]Exact stem",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(_dir, "Artist - Song.lrc"),
            "[00:01.00]Artist title",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await _service.LoadAsync(audioPath, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Exact stem", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_MatchesSanitizedIllegalCharsInArtistDashTitleSidecar()
    {
        var subDirA = Directory.CreateDirectory(Path.Combine(_dir, "san-a")).FullName;
        var mp3A = CreateMinimalMp3InDir(subDirA, "re.mp3", title: "Re:Re:", artist: "結束バンド");
        await File.WriteAllTextAsync(
            Path.Combine(subDirA, "結束バンド - Re_Re_.lrc"),
            "[00:01.00]Underscore variant",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var subDirB = Directory.CreateDirectory(Path.Combine(_dir, "san-b")).FullName;
        var mp3B = CreateMinimalMp3InDir(subDirB, "masq.mp3", title: "Mas?uerade Rhapsody Re?uest", artist: "Ave Mujica");
        await File.WriteAllTextAsync(
            Path.Combine(subDirB, "Ave Mujica - Masuerade Rhapsody Reuest.lrc"),
            "[00:01.00]Removed variant",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var subDirC = Directory.CreateDirectory(Path.Combine(_dir, "san-c")).FullName;
        var mp3C = CreateMinimalMp3InDir(subDirC, "fw.mp3", title: "A:B/C", artist: "Band");
        await File.WriteAllTextAsync(
            Path.Combine(subDirC, "Band - A：B／C.lrc"),
            "[00:01.00]Fullwidth variant",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var docA = await _service.LoadAsync(mp3A, TestContext.Current.CancellationToken);
        var docB = await _service.LoadAsync(mp3B, TestContext.Current.CancellationToken);
        var docC = await _service.LoadAsync(mp3C, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, docA.Source);
        Assert.Equal("Underscore variant", Assert.Single(docA.Lines).PrimaryText);
        Assert.Equal(LyricsSource.SidecarLrc, docB.Source);
        Assert.Equal("Removed variant", Assert.Single(docB.Lines).PrimaryText);
        Assert.Equal(LyricsSource.SidecarLrc, docC.Source);
        Assert.Equal("Fullwidth variant", Assert.Single(docC.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_MatchesTitleDashArtistAndTitleOnlyFallbacks_InPriorityOrder()
    {
        var subDirA = Directory.CreateDirectory(Path.Combine(_dir, "fb-a")).FullName;
        var mp3A = CreateMinimalMp3InDir(subDirA, "track1.mp3", title: "Echo", artist: "Singer");
        await File.WriteAllTextAsync(
            Path.Combine(subDirA, "Echo - Singer.lrc"),
            "[00:01.00]Title dash artist",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(subDirA, "Echo.lrc"),
            "[00:01.00]Title only",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var subDirB = Directory.CreateDirectory(Path.Combine(_dir, "fb-b")).FullName;
        var mp3B = CreateMinimalMp3InDir(subDirB, "track2.mp3", title: "Echo", artist: "Singer");
        await File.WriteAllTextAsync(
            Path.Combine(subDirB, "Echo.lrc"),
            "[00:01.00]Title only fallback",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var docA = await _service.LoadAsync(mp3A, TestContext.Current.CancellationToken);
        var docB = await _service.LoadAsync(mp3B, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, docA.Source);
        Assert.Equal("Title dash artist", Assert.Single(docA.Lines).PrimaryText);
        Assert.Equal(LyricsSource.SidecarLrc, docB.Source);
        Assert.Equal("Title only fallback", Assert.Single(docB.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_PathTraversalCharsInTags_CannotEscapeAudioDirectory()
    {
        await File.WriteAllTextAsync(
            Path.Combine(_dir, "secret.lrc"),
            "[00:01.00]Should never load",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var nestedDir = Directory.CreateDirectory(Path.Combine(_dir, "nested", "sub")).FullName;
        var mp3Path = CreateMinimalMp3InDir(nestedDir, "track.mp3", title: "secret", artist: @"..\..");

        var doc = await _service.LoadAsync(mp3Path, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsDocument.Empty, doc);
    }

    [Fact]
    public async Task LoadAsync_FindsArtistDashTitleAndExactStemInConfiguredLyricsFolders_OverEmbeddedTag()
    {
        var lyricsDir = Directory.CreateDirectory(Path.Combine(_dir, "lyrics-pool")).FullName;
        var persistence = Substitute.For<ISettingsPersistence>();
        persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { LyricsFolders = [lyricsDir] }));
        var service = new LyricsService(persistence);

        var mp3A = CreateMinimalMp3("01_track.mp3", embeddedLyrics: "[00:01.00]Embedded A", title: "雲を抜け", artist: "ヨルシカ");
        await File.WriteAllTextAsync(
            Path.Combine(lyricsDir, "ヨルシカ - 雲を抜け.lrc"),
            "[00:02.00]Pool artist title",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var mp3B = CreateMinimalMp3("stem_match.mp3", embeddedLyrics: "[00:01.00]Embedded B");
        await File.WriteAllTextAsync(
            Path.Combine(lyricsDir, "stem_match.lrc"),
            "[00:03.00]Pool exact stem",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var docA = await service.LoadAsync(mp3A, TestContext.Current.CancellationToken);
        var docB = await service.LoadAsync(mp3B, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, docA.Source);
        Assert.Equal("Pool artist title", Assert.Single(docA.Lines).PrimaryText);
        Assert.Equal(LyricsSource.SidecarLrc, docB.Source);
        Assert.Equal("Pool exact stem", Assert.Single(docB.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_SameDirectorySidecar_TakesPriorityOverConfiguredLyricsFolders()
    {
        var lyricsDir = Directory.CreateDirectory(Path.Combine(_dir, "lyrics-override")).FullName;
        var persistence = Substitute.For<ISettingsPersistence>();
        persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { LyricsFolders = [lyricsDir] }));
        var service = new LyricsService(persistence);

        var mp3 = CreateMinimalMp3("local_wins.mp3", title: "Song", artist: "Artist");
        await File.WriteAllTextAsync(
            Path.Combine(_dir, "Artist - Song.lrc"),
            "[00:01.00]Same dir metadata",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(lyricsDir, "local_wins.lrc"),
            "[00:01.00]Pool stem",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await service.LoadAsync(mp3, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Same dir metadata", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_ConfiguredLyricsFolders_SearchedInOrder_AndSkipsMissingFolders()
    {
        var missingDir = Path.Combine(_dir, "does-not-exist");
        var folder1 = Directory.CreateDirectory(Path.Combine(_dir, "pool-1")).FullName;
        var folder2 = Directory.CreateDirectory(Path.Combine(_dir, "pool-2")).FullName;
        var persistence = Substitute.For<ISettingsPersistence>();
        persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { LyricsFolders = [missingDir, folder1, folder2] }));
        var service = new LyricsService(persistence);

        var mp3 = CreateMinimalMp3("ordered.mp3", title: "Track", artist: "Band");
        await File.WriteAllTextAsync(
            Path.Combine(folder1, "Band - Track.lrc"),
            "[00:01.00]From folder 1",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(folder2, "Band - Track.lrc"),
            "[00:01.00]From folder 2",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await service.LoadAsync(mp3, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("From folder 1", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_ConfiguredLyricsFolders_MatchesSanitizedIllegalChars()
    {
        var lyricsDir = Directory.CreateDirectory(Path.Combine(_dir, "pool-san")).FullName;
        var persistence = Substitute.For<ISettingsPersistence>();
        persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { LyricsFolders = [lyricsDir] }));
        var service = new LyricsService(persistence);

        var mp3 = CreateMinimalMp3("re_pool.mp3", title: "Re:Re:", artist: "結束バンド");
        await File.WriteAllTextAsync(
            Path.Combine(lyricsDir, "結束バンド - Re_Re_.lrc"),
            "[00:01.00]Pool sanitized",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var doc = await service.LoadAsync(mp3, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Pool sanitized", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_WhenSettingsPersistenceThrows_FallsBackToEmbeddedTagWithoutThrowing()
    {
        var persistence = Substitute.For<ISettingsPersistence>();
        persistence.LoadAsync().Returns<AppSettings>(_ => throw new IOException("settings locked"));
        var service = new LyricsService(persistence);

        var mp3 = CreateMinimalMp3("settings_err.mp3", embeddedLyrics: "[00:02.00]Embedded safe");

        var doc = await service.LoadAsync(mp3, TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.EmbeddedTag, doc.Source);
        Assert.Equal("Embedded safe", Assert.Single(doc.Lines).PrimaryText);
    }

    private string CreateMinimalMp3(
        string fileName,
        string? embeddedLyrics = null,
        string? title = null,
        string? artist = null)
        => CreateMinimalMp3InDir(_dir, fileName, embeddedLyrics, title, artist);

    private static string CreateMinimalMp3InDir(
        string directory,
        string fileName,
        string? embeddedLyrics = null,
        string? title = null,
        string? artist = null)
    {
        var path = Path.Combine(directory, fileName);
        const int frameSize = 417;
        const int frameCount = 10;
        var buffer = new byte[frameSize * frameCount];
        for (int i = 0; i < frameCount; i++)
        {
            int offset = i * frameSize;
            buffer[offset] = 0xFF;
            buffer[offset + 1] = 0xFB;
            buffer[offset + 2] = 0x90;
            buffer[offset + 3] = 0x00;
        }

        File.WriteAllBytes(path, buffer);

        if (embeddedLyrics is not null || title is not null || artist is not null)
        {
            var track = new ATL.Track(path);
            if (title is not null)
                track.Title = title;
            if (artist is not null)
                track.Artist = artist;
            if (embeddedLyrics is not null)
            {
                track.Lyrics.Add(new LyricsInfo
                {
                    ContentType = LyricsInfo.LyricsType.LYRICS,
                    LanguageCode = "eng",
                    UnsynchronizedLyrics = embeddedLyrics,
                });
            }
            Assert.True(track.Save());
        }

        return path;
    }
}
