using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ATL;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests;

public sealed class LyricsServiceCueTests : IDisposable
{
    private readonly string _tempRoot;

    public LyricsServiceCueTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p42-t4-lrc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        CueSheetCache.Default.Clear();
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }

    private string CreateSubDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task LoadAsync_CueTrack_ResolvesSameDirectoryByMetadata()
    {
        var dir = CreateSubDir("same-dir");
        _ = CreateMinimalMp3(dir, "Album.mp3", "[00:01.00]Monolithic embedded");
        var cuePath = Path.Combine(dir, "Album.cue");
        File.WriteAllText(cuePath, """
            PERFORMER "Yorushika"
            TITLE "Album"
            FILE "Album.mp3" WAVE
              TRACK 01 AUDIO
                TITLE "Spring Thief"
                INDEX 01 00:00:00
            """);
        File.WriteAllText(
            Path.Combine(dir, "Yorushika - Spring Thief.lrc"),
            "[00:02.00]Cue same-dir lyrics",
            Encoding.UTF8);

        var service = new LyricsService();
        var doc = await service.LoadAsync(TrackLocator.FormatCueTrack(cuePath, 1), TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Cue same-dir lyrics", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_CueTrack_ResolvesConfiguredLyricsFoldersByMetadata()
    {
        var albumDir = CreateSubDir("album");
        var poolDir = CreateSubDir("pool");
        _ = CreateMinimalMp3(albumDir, "Album.mp3", "[00:01.00]Monolithic embedded");
        var cuePath = Path.Combine(albumDir, "Album.cue");
        File.WriteAllText(cuePath, """
            PERFORMER "Band"
            TITLE "Album"
            FILE "Album.mp3" WAVE
              TRACK 01 AUDIO
                TITLE "Re:Zero"
                INDEX 01 00:00:00
            """);
        File.WriteAllText(
            Path.Combine(poolDir, "Band - Re_Zero.lrc"),
            "[00:03.00]Cue pool lyrics",
            Encoding.UTF8);

        var persistence = Substitute.For<ISettingsPersistence>();
        persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { LyricsFolders = [poolDir] }));
        var service = new LyricsService(persistence);

        var doc = await service.LoadAsync(TrackLocator.FormatCueTrack(cuePath, 1), TestContext.Current.CancellationToken);

        Assert.Equal(LyricsSource.SidecarLrc, doc.Source);
        Assert.Equal("Cue pool lyrics", Assert.Single(doc.Lines).PrimaryText);
    }

    [Fact]
    public async Task LoadAsync_CueTrack_SkipsMonolithicEmbeddedLyrics_AndIgnoresCueStemLrc()
    {
        var dir = CreateSubDir("skip-embedded");
        _ = CreateMinimalMp3(dir, "Album.mp3", "[00:01.00]Whole album embedded");
        var cuePath = Path.Combine(dir, "Album.cue");
        File.WriteAllText(cuePath, """
            PERFORMER "Artist"
            TITLE "Album"
            FILE "Album.mp3" WAVE
              TRACK 01 AUDIO
                TITLE "Missing Song"
                INDEX 01 00:00:00
            """);
        // Cue stem .lrc must NOT be matched as a single track's lyrics
        File.WriteAllText(Path.Combine(dir, "Album.lrc"), "[00:01.00]Wrong cue-stem file", Encoding.UTF8);

        var service = new LyricsService();
        var doc = await service.LoadAsync(TrackLocator.FormatCueTrack(cuePath, 1), TestContext.Current.CancellationToken);

        Assert.Equal(LyricsDocument.Empty, doc);
    }

    [Fact]
    public async Task LoadAsync_CueTrack_MissingUnderlyingAudio_ReturnsEmpty()
    {
        var dir = CreateSubDir("missing-audio");
        var cuePath = Path.Combine(dir, "Album.cue");
        File.WriteAllText(cuePath, """
            PERFORMER "Artist"
            TITLE "Album"
            FILE "Gone.mp3" WAVE
              TRACK 01 AUDIO
                TITLE "Ghost"
                INDEX 01 00:00:00
            """);
        File.WriteAllText(Path.Combine(dir, "Artist - Ghost.lrc"), "[00:01.00]Should not load", Encoding.UTF8);

        var service = new LyricsService();
        var doc = await service.LoadAsync(TrackLocator.FormatCueTrack(cuePath, 1), TestContext.Current.CancellationToken);

        Assert.Equal(LyricsDocument.Empty, doc);
    }

    private static string CreateMinimalMp3(string directory, string fileName, string embeddedLyrics)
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

        var track = new ATL.Track(path);
        track.Lyrics.Add(new LyricsInfo
        {
            ContentType = LyricsInfo.LyricsType.LYRICS,
            LanguageCode = "eng",
            UnsynchronizedLyrics = embeddedLyrics,
        });
        Assert.True(track.Save());
        return path;
    }
}
