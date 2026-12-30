using System.Buffers.Binary;
using System.IO;
using System.Text;
using ATL;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using NSubstitute;
using Xunit;
using ModelTrack = DPlayer.Models.Track;

namespace DPlayer.Tests.Services;

public sealed class TrackInspectorServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "dplayer-track-inspector-" + Guid.NewGuid().ToString("N"));

    private readonly CueSheetCache _cueCache = new();

    static TrackInspectorServiceTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public TrackInspectorServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient temp cleanup locks on Windows
        }
    }

    [Fact]
    public async Task InspectAsync_NullOrEmptyTracks_ThrowsExpectedArgumentException()
    {
        var rg = CreateReplayGainStub();
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => service.InspectAsync(null!, TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.InspectAsync([], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InspectAsync_PreCanceledToken_ThrowsOperationCanceledException()
    {
        var wavPath = Path.Combine(_tempDir, "cancel.wav");
        TestAudio.WriteWav(wavPath, seconds: 1, amplitude: 0, sampleRate: 44100, channels: 2);

        var rg = CreateReplayGainStub();
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.InspectAsync([CreateModelTrack(wavPath, "Cancel")], cts.Token));
    }

    [Fact]
    public void FolderCoverArtResolver_TryResolveMatch_PrefersCueStemOverGenericCoverAndMatchesTryLoad()
    {
        var wavPath = Path.Combine(_tempDir, "disc_image.wav");
        TestAudio.WriteWav(wavPath, seconds: 1, amplitude: 0);

        var coverPngPath = Path.Combine(_tempDir, "cover.png");
        var cueCoverJpgPath = Path.Combine(_tempDir, "my_album.jpg");
        var pngBytes = BuildMinimalPngBytes(600, 600);
        var jpgBytes = BuildMinimalJpegBytes(1000, 1000);
        File.WriteAllBytes(coverPngPath, pngBytes);
        File.WriteAllBytes(cueCoverJpgPath, jpgBytes);

        var normalMatch = FolderCoverArtResolver.TryResolveMatch(wavPath);
        Assert.NotNull(normalMatch);
        Assert.Equal(Path.GetFullPath(coverPngPath), normalMatch.Value.FilePath);
        Assert.Equal(pngBytes, normalMatch.Value.Bytes);
        Assert.Equal(pngBytes, FolderCoverArtResolver.TryLoad(wavPath));

        var cuePath = Path.Combine(_tempDir, "my_album.cue");
        var cueMatch = FolderCoverArtResolver.TryResolveMatch(wavPath, cuePath);
        Assert.NotNull(cueMatch);
        Assert.Equal(Path.GetFullPath(cueCoverJpgPath), cueMatch.Value.FilePath);
        Assert.Equal(jpgBytes, cueMatch.Value.Bytes);
        Assert.Equal(jpgBytes, FolderCoverArtResolver.TryLoad(wavPath, cuePath));
    }

    [Fact]
    public async Task LyricsService_InspectAsync_ReportsSameDirConfiguredFolderEmbeddedAndNone()
    {
        var lyricsFolder = Path.Combine(_tempDir, "LyricsPool");
        Directory.CreateDirectory(lyricsFolder);

        var settings = Substitute.For<ISettingsPersistence>();
        settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LyricsFolders = [lyricsFolder],
        }));

        var lyricsService = new LyricsService(settings, _cueCache);

        // 1. Same-directory bilingual synced .lrc
        var sameDirMp3 = CreateMinimalMp3(_tempDir, "same_dir.mp3", title: "晴る", artist: "ヨルシカ");
        var sameDirLrc = Path.ChangeExtension(sameDirMp3, ".lrc");
        await File.WriteAllTextAsync(
            sameDirLrc,
            "[00:01.00]晴れ渡る空\n[00:01.00]万里晴空\n[00:03.50]風が吹く\n[00:03.50]微风吹拂",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var sameDirInspect = await lyricsService.InspectAsync(sameDirMp3, TestContext.Current.CancellationToken);
        Assert.Equal(LyricsSource.SidecarLrc, sameDirInspect.Source);
        Assert.Equal(LyricsKind.Synced, sameDirInspect.Kind);
        Assert.Equal(2, sameDirInspect.LineCount);
        Assert.True(sameDirInspect.HasTranslation);
        Assert.Equal(Path.GetFullPath(sameDirLrc), sameDirInspect.SidecarFilePath);
        Assert.False(sameDirInspect.IsFromConfiguredLyricsFolder);

        // 2. Configured LyricsFolders .lrc
        var poolMp3 = CreateMinimalMp3(_tempDir, "pool_song.mp3", title: "春泥棒", artist: "ヨルシカ");
        var poolLrc = Path.Combine(lyricsFolder, "ヨルシカ - 春泥棒.lrc");
        await File.WriteAllTextAsync(
            poolLrc,
            "[00:02.00]花びらが舞う",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var poolInspect = await lyricsService.InspectAsync(poolMp3, TestContext.Current.CancellationToken);
        Assert.Equal(LyricsSource.SidecarLrc, poolInspect.Source);
        Assert.Equal(LyricsKind.Synced, poolInspect.Kind);
        Assert.Equal(1, poolInspect.LineCount);
        Assert.False(poolInspect.HasTranslation);
        Assert.Equal(Path.GetFullPath(poolLrc), poolInspect.SidecarFilePath);
        Assert.True(poolInspect.IsFromConfiguredLyricsFolder);

        // 3. Embedded tag lyrics
        var embeddedMp3 = CreateMinimalMp3(_tempDir, "embedded_only.mp3", embeddedLyrics: "[00:01.00]Embedded Lyric");
        var embeddedInspect = await lyricsService.InspectAsync(embeddedMp3, TestContext.Current.CancellationToken);
        Assert.Equal(LyricsSource.EmbeddedTag, embeddedInspect.Source);
        Assert.Equal(LyricsKind.Synced, embeddedInspect.Kind);
        Assert.Equal(1, embeddedInspect.LineCount);
        Assert.Null(embeddedInspect.SidecarFilePath);
        Assert.False(embeddedInspect.IsFromConfiguredLyricsFolder);

        // 4. None
        var silentMp3 = CreateMinimalMp3(_tempDir, "no_lyrics.mp3");
        var noneInspect = await lyricsService.InspectAsync(silentMp3, TestContext.Current.CancellationToken);
        Assert.Equal(LyricsSource.None, noneInspect.Source);
        Assert.Equal(LyricsKind.None, noneInspect.Kind);
        Assert.Equal(0, noneInspect.LineCount);
        Assert.Null(noneInspect.SidecarFilePath);
    }

    [Fact]
    public async Task InspectAsync_SingleNormalWavWithExternalCoverBilingualLrcAndCachedReplayGain_PopulatesFullReportAndOmitsEmptyExtendedTags()
    {
        var wavPath = Path.Combine(_tempDir, "normal_track.wav");
        TestAudio.WriteWav(wavPath, seconds: 2, amplitude: 0, sampleRate: 44100, channels: 2);

        var coverPath = Path.Combine(_tempDir, "cover.png");
        var coverBytes = BuildMinimalPngBytes(1200, 1200);
        await File.WriteAllBytesAsync(coverPath, coverBytes, TestContext.Current.CancellationToken);

        var lrcPath = Path.ChangeExtension(wavPath, ".lrc");
        await File.WriteAllTextAsync(
            lrcPath,
            "[00:00.20]第一句原文\n[00:00.20]第一句译文\n[00:01.00]第二句原文\n[00:01.00]第二句译文\n[00:01.60]第三句原文\n[00:01.60]第三句译文",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var rg = CreateReplayGainStub(new Dictionary<string, ReplayGainTrackData>(StringComparer.OrdinalIgnoreCase)
        {
            [wavPath] = new(
                TrackGainDb: -6.45,
                TrackPeak: 0.912345,
                AlbumGainDb: -7.10,
                AlbumPeak: 0.965432,
                TrackSource: ReplayGainDataSource.LocalCache,
                AlbumSource: ReplayGainDataSource.LocalCache),
        });

        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);
        var modelTrack = new ModelTrack(
            FilePath: wavPath,
            Title: "碧海潮生",
            Artist: "测试乐团",
            Album: "海风集",
            Genre: "Instrumental",
            Year: 2025,
            SampleRate: 44100,
            AlbumArt: null,
            Duration: TimeSpan.FromSeconds(2),
            TrackNumber: 1,
            DiscNumber: 1);

        var result = await service.InspectAsync([modelTrack], TestContext.Current.CancellationToken);

        Assert.False(result.IsBatch);
        var report = Assert.IsType<TrackPropertiesReport>(result.Single);
        Assert.Equal("曲目属性", report.DialogTitle);
        Assert.Equal(wavPath, report.TrackPath);
        Assert.False(report.IsCueTrack);
        Assert.Null(report.CueTrackNumber);
        Assert.Equal("碧海潮生", report.HeroTitle);
        Assert.Equal("测试乐团 · 海风集", report.HeroSubtitle);
        Assert.Equal(coverBytes, report.CoverArtBytes);

        // Hero pills: codec + lossless, sample rate + bit depth, stereo
        Assert.Contains(report.HeroPills, p => p.IsAccent && p.Text.Contains("WAV", StringComparison.Ordinal) && p.Text.Contains("无损", StringComparison.Ordinal));
        Assert.Contains(report.HeroPills, p => p.Text.Contains("44.1 kHz", StringComparison.Ordinal) && p.Text.Contains("16-bit", StringComparison.Ordinal));
        Assert.Contains(report.HeroPills, p => p.Text.Contains("立体声", StringComparison.Ordinal));

        // Section 1: 音频规格
        var audioSec = GetSection(report.AudioAndFileSections, "音频规格");
        Assert.Contains("无损", GetRow(audioSec, "编码格式").Value, StringComparison.Ordinal);
        var srRow = GetRow(audioSec, "采样率 / 位深");
        Assert.Contains("44,100 Hz", srRow.Value, StringComparison.Ordinal);
        Assert.Contains("16-bit", srRow.Value, StringComparison.Ordinal);
        Assert.Contains("kbps", GetRow(audioSec, "平均码率").Value, StringComparison.Ordinal);
        Assert.Contains("立体声", GetRow(audioSec, "声道布局").Value, StringComparison.Ordinal);
        Assert.Contains("采样帧", GetRow(audioSec, "时长 / 总采样").Value, StringComparison.Ordinal);

        // Section 2: 文件信息
        var fileSec = GetSection(report.AudioAndFileSections, "文件信息");
        var pathRow = GetRow(fileSec, "文件路径");
        Assert.Equal(Path.GetFullPath(wavPath), pathRow.CopyText);
        Assert.Equal(Path.GetFullPath(wavPath), pathRow.RevealTargetPath);
        Assert.True(pathRow.UseMonospace);
        Assert.Contains("字节", GetRow(fileSec, "文件大小").Value, StringComparison.Ordinal);

        // Section 3: 响度与附属资源
        var resSec = GetSection(report.AudioAndFileSections, "响度与附属资源");
        var trackRgRow = GetRow(resSec, "单曲响度");
        Assert.Contains("-6.45 dB", trackRgRow.Value, StringComparison.Ordinal);
        Assert.Contains("本地缓存", trackRgRow.Value, StringComparison.Ordinal);
        var albumRgRow = GetRow(resSec, "专辑响度");
        Assert.Contains("-7.10 dB", albumRgRow.Value, StringComparison.Ordinal);
        Assert.Contains("本地缓存", albumRgRow.Value, StringComparison.Ordinal);

        var coverRow = GetRow(resSec, "封面来源");
        Assert.Contains("cover.png", coverRow.Value, StringComparison.Ordinal);
        Assert.Contains("PNG", coverRow.Value, StringComparison.Ordinal);
        Assert.Contains("1200 × 1200", coverRow.Value, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(coverPath), coverRow.RevealTargetPath);

        var lyricsRow = GetRow(resSec, "歌词来源");
        Assert.Contains("同目录外部 .lrc", lyricsRow.Value, StringComparison.Ordinal);
        Assert.Contains("双语", lyricsRow.Value, StringComparison.Ordinal);
        Assert.Contains("3 行", lyricsRow.Value, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(lrcPath), lyricsRow.RevealTargetPath);

        // MetadataTagSections: 基础标签 (8 fixed rows) ONLY; extended tags omitted when all empty
        var basicTags = Assert.Single(report.MetadataTagSections);
        Assert.Equal("基础标签", basicTags.Title);
        Assert.Equal(8, basicTags.Rows.Count);
        Assert.Equal("碧海潮生", GetRow(basicTags, "标题").Value);
        Assert.Equal("碧海潮生", GetRow(basicTags, "标题").CopyText);
        Assert.Equal("—", GetRow(basicTags, "专辑艺术家").Value);
        Assert.Null(GetRow(basicTags, "专辑艺术家").CopyText);
    }

    [Fact]
    public async Task InspectAsync_SingleTaggedMp3WithEmbeddedCoverConfiguredLyricsFolderExtendedTagsAndFileTagReplayGain_PopulatesAllTagAndSourceFields()
    {
        var lyricsDir = Path.Combine(_tempDir, "ConfiguredLrc");
        Directory.CreateDirectory(lyricsDir);

        var settings = Substitute.For<ISettingsPersistence>();
        settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LyricsFolders = [lyricsDir],
        }));

        var mp3Path = CreateMinimalMp3(_tempDir, "tagged.mp3");
        var embeddedJpeg = BuildMinimalJpegBytes(800, 800);
        var atl = new ATL.Track(mp3Path)
        {
            Title = "夜行列車",
            Artist = "星野",
            AlbumArtist = "星野 Ensemble",
            Album = "銀河鉄道",
            TrackNumber = 3,
            TrackTotal = 12,
            DiscNumber = 1,
            DiscTotal = 2,
            Year = 2024,
            Genre = "Synthpop",
            Composer = "星野 作曲",
            Lyricist = "星野 作词",
            Publisher = " Moonlight Records ",
            ISRC = "JPAB02400003",
            Encoder = "LAME 3.100",
            Comment = "Remastered Edition",
        };
        atl.EmbeddedPictures.Add(PictureInfo.fromBinaryData(embeddedJpeg, PictureInfo.PIC_TYPE.Front));
        Assert.True(atl.Save());

        var externalLrcPath = Path.Combine(lyricsDir, "tagged.lrc");
        await File.WriteAllTextAsync(
            externalLrcPath,
            "[00:00.10]夜汽車は走る\n[00:00.20]星を越えて",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var rg = CreateReplayGainStub(new Dictionary<string, ReplayGainTrackData>(StringComparer.OrdinalIgnoreCase)
        {
            [mp3Path] = new(
                TrackGainDb: 1.25,
                TrackPeak: 0.850000,
                AlbumGainDb: -2.50,
                AlbumPeak: 0.920000,
                TrackSource: ReplayGainDataSource.FileTag,
                AlbumSource: ReplayGainDataSource.Merged),
        });

        var service = new TrackInspectorService(rg, settings, _cueCache);
        var result = await service.InspectAsync(
            [CreateModelTrack(mp3Path, "夜行列車", "星野", "銀河鉄道")],
            TestContext.Current.CancellationToken);

        var report = Assert.IsType<TrackPropertiesReport>(result.Single);
        Assert.Equal(embeddedJpeg, report.CoverArtBytes);

        var audioSec = GetSection(report.AudioAndFileSections, "音频规格");
        Assert.Contains("有损", GetRow(audioSec, "编码格式").Value, StringComparison.Ordinal);
        Assert.EndsWith("/ —", GetRow(audioSec, "采样率 / 位深").Value, StringComparison.Ordinal);
        Assert.Contains("CBR", GetRow(audioSec, "平均码率").Value, StringComparison.Ordinal);
        Assert.Contains("ID3v2", GetRow(audioSec, "标签容器").Value, StringComparison.Ordinal);

        var resSec = GetSection(report.AudioAndFileSections, "响度与附属资源");
        Assert.Contains("+1.25 dB", GetRow(resSec, "单曲响度").Value, StringComparison.Ordinal);
        Assert.Contains("内嵌标签", GetRow(resSec, "单曲响度").Value, StringComparison.Ordinal);
        Assert.Contains("-2.50 dB", GetRow(resSec, "专辑响度").Value, StringComparison.Ordinal);
        Assert.Contains("混合来源", GetRow(resSec, "专辑响度").Value, StringComparison.Ordinal);

        var coverRow = GetRow(resSec, "封面来源");
        Assert.Contains("内嵌封面", coverRow.Value, StringComparison.Ordinal);
        Assert.Contains("JPEG", coverRow.Value, StringComparison.Ordinal);
        Assert.Contains("800 × 800", coverRow.Value, StringComparison.Ordinal);
        Assert.Null(coverRow.RevealTargetPath);

        var lyricsRow = GetRow(resSec, "歌词来源");
        Assert.Contains("歌词目录外部 .lrc", lyricsRow.Value, StringComparison.Ordinal);
        Assert.Contains("tagged.lrc", lyricsRow.Value, StringComparison.Ordinal);
        Assert.Contains("2 行", lyricsRow.Value, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(externalLrcPath), lyricsRow.RevealTargetPath);

        Assert.Equal(2, report.MetadataTagSections.Count);
        var basicSec = GetSection(report.MetadataTagSections, "基础标签");
        Assert.Equal("星野 Ensemble", GetRow(basicSec, "专辑艺术家").Value);
        Assert.Equal("3 / 12", GetRow(basicSec, "音轨号").Value);
        Assert.Equal("1 / 2", GetRow(basicSec, "碟号").Value);
        Assert.Equal("2024", GetRow(basicSec, "年份").Value);
        Assert.Equal("Synthpop", GetRow(basicSec, "流派").Value);

        var extSec = GetSection(report.MetadataTagSections, "制作与扩展标签");
        Assert.Equal("星野 作曲", GetRow(extSec, "作曲").Value);
        Assert.Equal("星野 作词", GetRow(extSec, "作词").Value);
        Assert.Equal("Moonlight Records", GetRow(extSec, "发行厂牌").Value);
        Assert.Equal("JPAB02400003", GetRow(extSec, "ISRC").Value);
        Assert.Equal("LAME 3.100", GetRow(extSec, "编码工具").Value);
        Assert.Equal("Remastered Edition", GetRow(extSec, "注释").Value);
        Assert.All(extSec.Rows, r => Assert.Equal(r.Value, r.CopyText));
    }

    [Fact]
    public async Task InspectAsync_EmbeddedLyricsNoReplayGainAndOpusFallback_ReportsExpectedFallbacks()
    {
        var mp3Path = CreateMinimalMp3(_tempDir, "emb_lrc.mp3", embeddedLyrics: "[00:00.10]Embedded One");
        var rg = CreateReplayGainStub();
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);

        var mp3Result = await service.InspectAsync([CreateModelTrack(mp3Path, "Emb")], TestContext.Current.CancellationToken);
        var mp3ResSec = GetSection(mp3Result.Single!.AudioAndFileSections, "响度与附属资源");
        Assert.Equal("未扫描 / 无标签", GetRow(mp3ResSec, "单曲响度").Value);
        Assert.Equal("未扫描 / 无标签", GetRow(mp3ResSec, "专辑响度").Value);
        Assert.Contains("音频内嵌歌词标签", GetRow(mp3ResSec, "歌词来源").Value, StringComparison.Ordinal);

        // Minimal .opus file without parseable Ogg stream header triggers .opus 48,000 Hz fallback
        // and reports existing corrupt/unparseable header as "无法解析" (never "文件缺失")
        var opusPath = Path.Combine(_tempDir, "fallback.opus");
        await File.WriteAllBytesAsync(opusPath, new byte[128], TestContext.Current.CancellationToken);
        var opusResult = await service.InspectAsync([CreateModelTrack(opusPath, "OpusFallback")], TestContext.Current.CancellationToken);
        var opusReport = Assert.IsType<TrackPropertiesReport>(opusResult.Single);
        Assert.Contains(opusReport.HeroPills, p => p.Text == "OPUS · 无法解析");
        Assert.DoesNotContain(opusReport.HeroPills, p => p.Text.Contains("文件缺失", StringComparison.Ordinal));
        var opusAudioSec = GetSection(opusReport.AudioAndFileSections, "音频规格");
        Assert.Equal("OPUS (无法解析音频头)", GetRow(opusAudioSec, "编码格式").Value);
        Assert.Contains("48,000 Hz", GetRow(opusAudioSec, "采样率 / 位深").Value, StringComparison.Ordinal);

        // Existing corrupt FLAC file also reports "无法解析" rather than "文件缺失"
        var corruptFlacPath = Path.Combine(_tempDir, "corrupt.flac");
        await File.WriteAllBytesAsync(corruptFlacPath, "NOT_A_FLAC_HEADER"u8.ToArray(), TestContext.Current.CancellationToken);
        var corruptResult = await service.InspectAsync([CreateModelTrack(corruptFlacPath, "CorruptFlac")], TestContext.Current.CancellationToken);
        var corruptReport = Assert.IsType<TrackPropertiesReport>(corruptResult.Single);
        Assert.Contains(corruptReport.HeroPills, p => p.Text == "FLAC · 无法解析");
        Assert.Equal("FLAC (无法解析音频头)", GetRow(GetSection(corruptReport.AudioAndFileSections, "音频规格"), "编码格式").Value);
    }

    [Fact]
    public async Task InspectAsync_ExternalCueSingleAndBatch_ProducesSliceFrameRangeDualPathsAndDeduplicatedPhysicalSize()
    {
        // Review Focus #1: 6-second single-file WAV + external .cue with 3 tracks (2s each)
        var wavPath = Path.Combine(_tempDir, "album_image.wav");
        TestAudio.WriteWav(wavPath, seconds: 6, amplitude: 0, sampleRate: 44100, channels: 2);

        var cuePath = Path.Combine(_tempDir, "album_image.cue");
        const string cueText = """
            REM GENRE "Classical"
            REM DATE 2023
            PERFORMER "Berlin Strings"
            TITLE "Autumn Suite"
            FILE "album_image.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Movement I"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Movement II"
                PERFORMER "Berlin Strings Quartet"
                INDEX 01 00:02:00
              TRACK 03 AUDIO
                TITLE "Movement III"
                INDEX 01 00:04:00
            """;
        await File.WriteAllTextAsync(cuePath, cueText, Encoding.UTF8, TestContext.Current.CancellationToken);

        var cueLrcPath = Path.Combine(_tempDir, "Berlin Strings Quartet - Movement II.lrc");
        await File.WriteAllTextAsync(
            cueLrcPath,
            "[00:00.50]Allegro moderato\n[00:00.50]适度的快板",
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        var reader = new AtlMetadataReader(_cueCache);
        var t1 = await reader.ReadAsync(TrackLocator.FormatCueTrack(cuePath, 1));
        var t2 = await reader.ReadAsync(TrackLocator.FormatCueTrack(cuePath, 2));
        var t3 = await reader.ReadAsync(TrackLocator.FormatCueTrack(cuePath, 3));

        var rg = CreateReplayGainStub(new Dictionary<string, ReplayGainTrackData>(StringComparer.OrdinalIgnoreCase)
        {
            [t2.FilePath] = new(-5.20, 0.90, -5.80, 0.95, ReplayGainDataSource.LocalCache, ReplayGainDataSource.LocalCache),
        });
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);

        // 1) Single .cue track (#02) inspection
        var singleResult = await service.InspectAsync([t2], TestContext.Current.CancellationToken);
        Assert.False(singleResult.IsBatch);
        var single = Assert.IsType<TrackPropertiesReport>(singleResult.Single);
        Assert.Equal("曲目属性 · CUE 虚拟分轨", single.DialogTitle);
        Assert.True(single.IsCueTrack);
        Assert.Equal(2, single.CueTrackNumber);
        Assert.Equal("Movement II", single.HeroTitle);
        Assert.Equal("Berlin Strings Quartet · Autumn Suite", single.HeroSubtitle);
        Assert.Equal(new TrackHeroPill("CUE 分轨 #02", IsAccent: true), single.HeroPills[0]);

        var cueResSec = GetSection(single.AudioAndFileSections, "响度与附属资源");
        var cueLyricsRow = GetRow(cueResSec, "歌词来源");
        Assert.Contains("同目录外部 .lrc", cueLyricsRow.Value, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(cueLrcPath), cueLyricsRow.RevealTargetPath);

        var formattedSingle = TrackPropertiesSummaryFormatter.Format(singleResult);
        Assert.Contains("Movement II", formattedSingle, StringComparison.Ordinal);
        Assert.Contains("[双路径文件定位]", formattedSingle, StringComparison.Ordinal);

        var cueAudioSec = GetSection(single.AudioAndFileSections, "分轨区间与音频规格");
        var sliceRow = GetRow(cueAudioSec, "分轨区间");
        Assert.Contains("00:02.00", sliceRow.Value, StringComparison.Ordinal);
        Assert.Contains("00:04.00", sliceRow.Value, StringComparison.Ordinal);

        var frameRow = GetRow(cueAudioSec, "CUE 帧范围");
        Assert.Contains("150", frameRow.Value, StringComparison.Ordinal);
        Assert.Contains("300", frameRow.Value, StringComparison.Ordinal);
        Assert.Contains("75 fps", frameRow.Value, StringComparison.Ordinal);
        Assert.Contains("底层整轨均值", GetRow(cueAudioSec, "平均码率").Value, StringComparison.Ordinal);

        var dualPathSec = GetSection(single.AudioAndFileSections, "双路径文件定位");
        var cueFileRow = GetRow(dualPathSec, "CUE 索引文件");
        var wavFileRow = GetRow(dualPathSec, "底层整轨音频");
        Assert.Equal(Path.GetFullPath(cuePath), cueFileRow.CopyText);
        Assert.Equal(Path.GetFullPath(cuePath), cueFileRow.RevealTargetPath);
        Assert.Equal(Path.GetFullPath(wavPath), wavFileRow.CopyText);
        Assert.Equal(Path.GetFullPath(wavPath), wavFileRow.RevealTargetPath);
        Assert.NotEqual(cueFileRow.RevealTargetPath, wavFileRow.RevealTargetPath);

        // 2) Batch inspection of all 3 .cue tracks: physical size MUST be wav + cue once (NOT 3 * wav!)
        var wavInfo = new FileInfo(wavPath);
        var cueInfo = new FileInfo(cuePath);
        var batchResult = await service.InspectAsync([t1, t2, t3], TestContext.Current.CancellationToken);
        Assert.True(batchResult.IsBatch);
        var batch = Assert.IsType<TrackBatchPropertiesReport>(batchResult.Batch);
        Assert.Equal(3, batch.TrackCount);
        Assert.InRange(batch.TotalDuration.TotalSeconds, 5.95, 6.10);
        Assert.Equal(2, batch.DistinctPhysicalFileCount);
        Assert.Equal(wavInfo.Length + cueInfo.Length, batch.TotalPhysicalSizeBytes);
        Assert.Equal(1, batch.ReplayGainCoveredCount);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_tempDir)), batch.CommonDirectoryPath);

        var commonSec = GetSection(batch.SummarySections, "公共元数据与目录");
        var dirRow = GetRow(commonSec, "所在目录");
        Assert.Equal(batch.CommonDirectoryPath, dirRow.CopyText);
        Assert.Equal(batch.CommonDirectoryPath, dirRow.RevealTargetPath);

        // 3) PlanRevealForTracks & PlanRevealForAlbum highlight BOTH .cue and .wav
        var singleReveal = service.PlanRevealForTracks([t2]);
        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, singleReveal.Kind);
        Assert.Equal([Path.GetFullPath(cuePath), Path.GetFullPath(wavPath)], singleReveal.SelectedItemPaths);

        var albumReveal = service.PlanRevealForAlbum([t1, t2, t3]);
        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, albumReveal.Kind);
        Assert.Equal([Path.GetFullPath(cuePath), Path.GetFullPath(wavPath)], albumReveal.SelectedItemPaths);
    }

    [Fact]
    public async Task InspectAsync_BatchAcrossMultipleFoldersArtistsAndFormats_SummarizesDistributionAndNullsCommonDirectory()
    {
        var dirA = Path.Combine(_tempDir, "DirA");
        var dirB = Path.Combine(_tempDir, "DirB");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var wav1 = Path.Combine(dirA, "a.wav");
        var wav2 = Path.Combine(dirA, "b.wav");
        var mp3 = CreateMinimalMp3(dirB, "c.mp3");
        TestAudio.WriteWav(wav1, seconds: 1, amplitude: 0);
        TestAudio.WriteWav(wav2, seconds: 2, amplitude: 0);

        var tracks = new[]
        {
            CreateModelTrack(wav1, "Song A", "Artist 1", "Album X", durationSeconds: 60),
            CreateModelTrack(wav2, "Song B", "Artist 1", "Album Y", durationSeconds: 90),
            CreateModelTrack(mp3, "Song C", "Artist 2", "Album Y", durationSeconds: 120),
        };

        var rg = CreateReplayGainStub(new Dictionary<string, ReplayGainTrackData>(StringComparer.OrdinalIgnoreCase)
        {
            [wav1] = new(-4.0, 0.8, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            [mp3] = new(-5.0, 0.9, null, null, ReplayGainDataSource.LocalCache, ReplayGainDataSource.None),
        });
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);

        var result = await service.InspectAsync(tracks, TestContext.Current.CancellationToken);
        Assert.True(result.IsBatch);
        var batch = Assert.IsType<TrackBatchPropertiesReport>(result.Batch);

        Assert.Equal(TimeSpan.FromSeconds(270), batch.TotalDuration);
        Assert.Equal(3, batch.DistinctPhysicalFileCount);
        Assert.Equal(new FileInfo(wav1).Length + new FileInfo(wav2).Length + new FileInfo(mp3).Length, batch.TotalPhysicalSizeBytes);
        Assert.Equal(2, batch.ReplayGainCoveredCount);
        Assert.Null(batch.CommonDirectoryPath);

        var statsSec = GetSection(batch.SummarySections, "多曲汇总统计");
        Assert.Equal("WAV (2 首)、MP3 (1 首)", GetRow(statsSec, "音频格式分布").Value);

        var metaSec = GetSection(batch.SummarySections, "公共元数据与目录");
        Assert.Equal("多位艺术家 (2 位)", GetRow(metaSec, "艺术家").Value);
        Assert.Equal("多张专辑 (2 张)", GetRow(metaSec, "专辑").Value);
        var dirRow = GetRow(metaSec, "所在目录");
        Assert.Null(dirRow.CopyText);
        Assert.Null(dirRow.RevealTargetPath);
    }

    [Fact]
    public async Task InspectAsync_MissingDiskFile_ReturnsNonThrowingReportPreservingInMemoryFields()
    {
        // Review Focus #3: missing disk file falls back cleanly to in-memory Track fields without throwing
        const string ghostPath = @"D:\NonExistent_Phase47_Dir\ghost.flac";
        var ghostTrack = new ModelTrack(
            FilePath: ghostPath,
            Title: "遗失的旋律",
            Artist: "幽灵乐队",
            Album: "不存在的唱片",
            Genre: "Post-Rock",
            Year: 2021,
            SampleRate: 96000,
            AlbumArt: null,
            Duration: TimeSpan.FromSeconds(245),
            TrackNumber: 7,
            DiscNumber: 2);

        var rg = CreateReplayGainStub();
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);

        var result = await service.InspectAsync([ghostTrack], TestContext.Current.CancellationToken);

        Assert.False(result.IsBatch);
        var report = Assert.IsType<TrackPropertiesReport>(result.Single);
        Assert.Equal("遗失的旋律", report.HeroTitle);
        Assert.Equal("幽灵乐队 · 不存在的唱片", report.HeroSubtitle);
        Assert.Contains(report.HeroPills, p => p.Text == "FLAC · 文件缺失");

        var audioSec = GetSection(report.AudioAndFileSections, "音频规格");
        Assert.Equal("FLAC (文件不存在或无法读取)", GetRow(audioSec, "编码格式").Value);
        Assert.Contains("96,000 Hz", GetRow(audioSec, "采样率 / 位深").Value, StringComparison.Ordinal);

        var fileSec = GetSection(report.AudioAndFileSections, "文件信息");
        Assert.Contains("文件不存在", GetRow(fileSec, "文件大小").Value, StringComparison.Ordinal);

        var resSec = GetSection(report.AudioAndFileSections, "响度与附属资源");
        Assert.Equal("未找到本地歌词", GetRow(resSec, "歌词来源").Value);

        var basicTags = GetSection(report.MetadataTagSections, "基础标签");
        Assert.Equal("遗失的旋律", GetRow(basicTags, "标题").Value);
        Assert.Equal("幽灵乐队", GetRow(basicTags, "艺术家").Value);
        Assert.Equal("不存在的唱片", GetRow(basicTags, "专辑").Value);
        Assert.Equal("7", GetRow(basicTags, "音轨号").Value);
        Assert.Equal("2", GetRow(basicTags, "碟号").Value);
        Assert.Equal("2021", GetRow(basicTags, "年份").Value);
        Assert.Equal("Post-Rock", GetRow(basicTags, "流派").Value);

        // Blank Title + blank FilePath must never yield null HeroTitle
        var blankTrack = CreateModelTrack(string.Empty, string.Empty);
        var blankResult = await service.InspectAsync([blankTrack], TestContext.Current.CancellationToken);
        var blankReport = Assert.IsType<TrackPropertiesReport>(blankResult.Single);
        Assert.Equal("—", blankReport.HeroTitle);
    }

    [Fact]
    public async Task InspectAsync_SingleHiResFlac_ReportsFlacLossless24Bit96KhzAndExactSampleFrames()
    {
        var flacPath = Path.Combine(_tempDir, "hires.flac");
        await File.WriteAllBytesAsync(
            flacPath,
            BuildMinimalFlacBytes(sampleRate: 96000, channels: 2, bitDepth: 24, totalSamples: 192000),
            TestContext.Current.CancellationToken);

        var rg = CreateReplayGainStub();
        var service = new TrackInspectorService(rg, settingsPersistence: null, _cueCache);

        var result = await service.InspectAsync(
            [CreateModelTrack(flacPath, "琥珀色の街", "くるり", "琥珀色の街、上海蟹の朝", durationSeconds: 2)],
            TestContext.Current.CancellationToken);

        var report = Assert.IsType<TrackPropertiesReport>(result.Single);
        Assert.Contains(report.HeroPills, p => p.IsAccent && p.Text == "FLAC · 无损");
        Assert.Contains(report.HeroPills, p => p.Text == "96.0 kHz · 24-bit");
        Assert.Contains(report.HeroPills, p => p.Text == "立体声");

        var audioSec = GetSection(report.AudioAndFileSections, "音频规格");
        Assert.Contains("FLAC", GetRow(audioSec, "编码格式").Value, StringComparison.Ordinal);
        Assert.Contains("无损", GetRow(audioSec, "编码格式").Value, StringComparison.Ordinal);
        Assert.Equal("96.0 kHz (96,000 Hz) / 24-bit", GetRow(audioSec, "采样率 / 位深").Value);
        Assert.Contains("192,000 采样帧", GetRow(audioSec, "时长 / 总采样").Value, StringComparison.Ordinal);
    }

    private static byte[] BuildMinimalFlacBytes(int sampleRate, int channels, int bitDepth, long totalSamples)
    {
        // "fLaC" + last metadata block STREAMINFO (0x80, length 34) + 64 padding bytes
        var buf = new byte[4 + 4 + 34 + 64];
        "fLaC"u8.CopyTo(buf.AsSpan(0, 4));
        buf[4] = 0x80; // last-metadata-block = 1, type = 0 (STREAMINFO)
        buf[5] = 0x00;
        buf[6] = 0x00;
        buf[7] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(8, 2), 4096);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(10, 2), 4096);

        ulong packed = ((ulong)(uint)sampleRate << 44)
            | ((ulong)(uint)(channels - 1) << 41)
            | ((ulong)(uint)(bitDepth - 1) << 36)
            | ((ulong)totalSamples & 0x0F_FFFF_FFFFUL);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(18, 8), packed);
        return buf;
    }

    private static IReplayGainService CreateReplayGainStub(
        IReadOnlyDictionary<string, ReplayGainTrackData>? entries = null)
    {
        var rg = Substitute.For<IReplayGainService>();
        rg.EnsureCacheLoadedAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        rg.ResolveTrackData(Arg.Any<string>()).Returns(call =>
        {
            var path = call.ArgAt<string>(0);
            if (entries is not null && !string.IsNullOrWhiteSpace(path))
            {
                if (entries.TryGetValue(path, out var direct))
                    return direct;

                var normalized = TrackLocator.NormalizeKey(path);
                if (entries.TryGetValue(normalized, out var byNormalized))
                    return byNormalized;
            }

            return ReplayGainTrackData.Empty;
        });
        return rg;
    }

    private static ModelTrack CreateModelTrack(
        string filePath,
        string title,
        string? artist = null,
        string? album = null,
        int durationSeconds = 1) => new(
            FilePath: filePath,
            Title: title,
            Artist: artist,
            Album: album,
            Genre: null,
            Year: null,
            SampleRate: null,
            AlbumArt: null,
            Duration: TimeSpan.FromSeconds(durationSeconds),
            TrackNumber: null,
            DiscNumber: null);

    private static TrackPropertySection GetSection(IReadOnlyList<TrackPropertySection> sections, string title)
        => Assert.Single(sections, s => string.Equals(s.Title, title, StringComparison.Ordinal));

    private static TrackPropertyRow GetRow(TrackPropertySection section, string label)
        => Assert.Single(section.Rows, r => string.Equals(r.Label, label, StringComparison.Ordinal));

    private static byte[] BuildMinimalPngBytes(int width, int height)
    {
        var buf = new byte[33];
        ReadOnlySpan<byte> sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(buf);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(buf.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(20, 4), height);
        buf[24] = 8;
        buf[25] = 6;
        return buf;
    }

    private static byte[] BuildMinimalJpegBytes(int width, int height)
    {
        var buf = new byte[2 + 2 + 17 + 2];
        buf[0] = 0xFF;
        buf[1] = 0xD8; // SOI
        buf[2] = 0xFF;
        buf[3] = 0xC0; // SOF0
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4, 2), 17);
        buf[6] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(7, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(9, 2), (ushort)width);
        buf[11] = 3;
        buf[21] = 0xFF;
        buf[22] = 0xD9; // EOI
        return buf;
    }

    private static string CreateMinimalMp3(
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
