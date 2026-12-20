using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ATL;
using DPlayer.Models;
using DPlayer.Services;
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

    private string CreateMinimalMp3(string fileName, string? embeddedLyrics = null)
    {
        var path = Path.Combine(_dir, fileName);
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

        if (embeddedLyrics is not null)
        {
            var track = new ATL.Track(path);
            track.Lyrics.Add(new LyricsInfo
            {
                ContentType = LyricsInfo.LyricsType.LYRICS,
                LanguageCode = "eng",
                UnsynchronizedLyrics = embeddedLyrics,
            });
            Assert.True(track.Save());
        }

        return path;
    }
}
