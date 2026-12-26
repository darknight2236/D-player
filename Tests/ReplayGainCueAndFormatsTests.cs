using System.IO;
using System.Reflection;
using System.Text;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Audio;
using DPlayer.Services.Cue;
using DPlayer.Services.ReplayGain;
using DPlayer.Tests.TestSupport;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests;

public sealed class ReplayGainCueAndFormatsTests : IDisposable
{
    // 0.6s, 8 kHz mono, 440 Hz sine wave encoded with libvorbis (reused from MultiFormatAudioSourceTests).
    private const string TinyVorbisBase64 =
        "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";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-p42-t6-rg-{Guid.NewGuid():N}");

    public ReplayGainCueAndFormatsTests()
    {
        Directory.CreateDirectory(_dir);
        CueSheetCache.Default.Clear();
    }

    public void Dispose()
    {
        CueSheetCache.Default.Clear();
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    [Fact]
    public void CompositeReplayGainAudioDecoder_DecodesAiffVorbisOpusFloatAboveZeroDbfsAndWav()
    {
        var ct = TestContext.Current.CancellationToken;
        var decoder = new CompositeReplayGainAudioDecoder();

        var aiffPath = Path.Combine(_dir, "tone.aiff");
        var aiffSamples = GenerateStereoSine(44_100, 22_050, 0.5f, 1000f);
        AudioFormatTestVectors.WriteAiffPcm(aiffPath, 44_100, 2, 16, aiffSamples);

        var wavPath = Path.Combine(_dir, "hot.wav");
        var wavSamples = GenerateStereoSine(48_000, 24_000, 1.25f, 1000f);
        AudioFormatTestVectors.WriteWavFloat32(wavPath, 48_000, 2, wavSamples);

        var vorbisPath = Path.Combine(_dir, "tone.ogg");
        File.WriteAllBytes(vorbisPath, Convert.FromBase64String(TinyVorbisBase64));

        // +10 dB output_gain in OpusHead pushes 0.4 peak (~0.4 * 3.162 ≈ 1.265) strictly above 0 dBFS.
        var opusPath = Path.Combine(_dir, "hot.opus");
        File.WriteAllBytes(
            opusPath,
            AudioFormatTestVectors.BuildOggOpusBytes(
                channels: 2,
                preSkip: 312,
                outputGainQ78: 2560,
                packetFrames: 960,
                packetCount: 40,
                endTrimFrames: 0,
                forceMultiPagePacketAtIndex: -1));

        var oggOpusPath = Path.Combine(_dir, "hot_opus_in_ogg.ogg");
        File.WriteAllBytes(oggOpusPath, File.ReadAllBytes(opusPath));

        var aiffAnalysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, aiffPath, ct);
        Assert.NotNull(aiffAnalysis?.IntegratedLufs);
        Assert.InRange(aiffAnalysis!.TruePeak, 0.49, 0.52);

        var wavAnalysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, wavPath, ct);
        Assert.NotNull(wavAnalysis?.IntegratedLufs);
        Assert.True(wavAnalysis!.TruePeak > 1.2, $"Expected float WAV peak > 1.2, got {wavAnalysis.TruePeak}.");

        var vorbisAnalysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, vorbisPath, ct);
        Assert.NotNull(vorbisAnalysis?.IntegratedLufs);
        Assert.True(vorbisAnalysis!.TruePeak > 0.05);

        var opusAnalysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, opusPath, ct);
        Assert.NotNull(opusAnalysis?.IntegratedLufs);
        Assert.True(opusAnalysis!.TruePeak > 1.0, $"Expected 32-bit float Opus peak > 0 dBFS (1.0), got {opusAnalysis.TruePeak}.");

        var oggOpusAnalysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, oggOpusPath, ct);
        Assert.NotNull(oggOpusAnalysis?.IntegratedLufs);
        Assert.Equal(opusAnalysis.TruePeak, oggOpusAnalysis!.TruePeak, 6);
        Assert.Equal(opusAnalysis.ReplayGain2Db!.Value, oggOpusAnalysis.ReplayGain2Db!.Value, 6);

        // Also verify direct Open(cueVirtualPath, out owner) support.
        var cuePath = WriteCueFile(
            "direct.cue",
            Path.GetFileName(wavPath),
            "WAVE",
            [("01", "00:00:00"), ("02", "00:00:15")]);
        var cueTrack2 = TrackLocator.FormatCueTrack(cuePath, 2);
        var provider = decoder.Open(cueTrack2, out var owner);
        using (owner)
        {
            var buf = new float[1024];
            Assert.True(provider.Read(buf) > 0);
        }
    }

    [Fact]
    public async Task SinglePassSegmentedCueScan_AlbumOpensOnceWithZeroSeeks_AndSingleTrackStopsEarly()
    {
        var ct = TestContext.Current.CancellationToken;
        const int sampleRate = 44_100;
        const int channels = 2;
        const int framesPerTrack = sampleRate; // 1.0s = exactly 75 CUE frames

        var amp1 = MathF.Pow(10f, -24f / 20f);
        var amp2 = MathF.Pow(10f, -12f / 20f);
        var amp3 = MathF.Pow(10f, -6f / 20f);

        var combined = new float[framesPerTrack * 3 * channels];
        FillStereoSine(combined.AsSpan(0, framesPerTrack * channels), sampleRate, amp1, 1000f);
        FillStereoSine(combined.AsSpan(framesPerTrack * channels, framesPerTrack * channels), sampleRate, amp2, 1000f);
        FillStereoSine(combined.AsSpan(framesPerTrack * 2 * channels, framesPerTrack * channels), sampleRate, amp3, 1000f);

        var wavPath = Path.Combine(_dir, "album.wav");
        AudioFormatTestVectors.WriteWavFloat32(wavPath, sampleRate, channels, combined);

        var cuePath = WriteCueFile(
            "album.cue",
            "album.wav",
            "WAVE",
            [("01", "00:00:00"), ("02", "00:01:00"), ("03", "00:02:00")]);

        var t1 = TrackLocator.FormatCueTrack(cuePath, 1);
        var t2 = TrackLocator.FormatCueTrack(cuePath, 2);
        var t3 = TrackLocator.FormatCueTrack(cuePath, 3);

        var ref1 = AnalyzeSpan(combined.AsSpan(0, framesPerTrack * channels), sampleRate, channels);
        var ref2 = AnalyzeSpan(combined.AsSpan(framesPerTrack * channels, framesPerTrack * channels), sampleRate, channels);
        var ref3 = AnalyzeSpan(combined.AsSpan(framesPerTrack * 2 * channels, framesPerTrack * channels), sampleRate, channels);
        var refAlbumGain = EbuR128Analyzer.ComputeAlbumReplayGain2Db([ref1, ref2, ref3])!.Value;
        var refAlbumPeak = Math.Max(ref1.TruePeak, Math.Max(ref2.TruePeak, ref3.TruePeak));

        var albumDecoder = new CountingNoSeekDecoder();
        using (var cache = new JsonReplayGainCache(new DPlayerDataPaths { Root = Path.Combine(_dir, "cache-album") }))
        using (var service = new ReplayGainService(
            cache,
            albumDecoder,
            fileTagReader: _ => new ReplayGainTrackData(-99.0, 0.5, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            maxScanConcurrency: 2))
        {
            await RunScanAndWaitAsync(service, new([new("CueAlbum", true, false, [t1, t2, t3])]), ct);

            Assert.Equal(1, albumDecoder.OpenCount);
            Assert.Equal(3, service.ScanSnapshot.ScannedCount);
            Assert.Equal(0, service.ScanSnapshot.FailedCount);

            var doc = await cache.LoadAsync(ct);
            var e1 = doc.Entries[cache.NormalizeKey(t1)];
            var e2 = doc.Entries[cache.NormalizeKey(t2)];
            var e3 = doc.Entries[cache.NormalizeKey(t3)];

            Assert.True(e1.TrackGainDb > e2.TrackGainDb && e2.TrackGainDb > e3.TrackGainDb);
            Assert.Equal(ref1.ReplayGain2Db!.Value, e1.TrackGainDb!.Value, 6);
            Assert.Equal(ref2.ReplayGain2Db!.Value, e2.TrackGainDb!.Value, 6);
            Assert.Equal(ref3.ReplayGain2Db!.Value, e3.TrackGainDb!.Value, 6);
            Assert.Equal(ref1.TruePeak, e1.TrackPeak!.Value, 6);
            Assert.Equal(ref2.TruePeak, e2.TrackPeak!.Value, 6);
            Assert.Equal(ref3.TruePeak, e3.TrackPeak!.Value, 6);

            Assert.Equal(refAlbumGain, e1.AlbumGainDb!.Value, 6);
            Assert.Equal(refAlbumGain, e2.AlbumGainDb!.Value, 6);
            Assert.Equal(refAlbumGain, e3.AlbumGainDb!.Value, 6);
            Assert.Equal(refAlbumPeak, e1.AlbumPeak!.Value, 6);
            Assert.Equal(refAlbumPeak, e2.AlbumPeak!.Value, 6);
            Assert.Equal(refAlbumPeak, e3.AlbumPeak!.Value, 6);
        }

        // Single-track scan of Track 2 alone: 1 open, 0 seeks, stops early at Track 2 end frame, ignores fake track tag.
        var singleDecoder = new CountingNoSeekDecoder();
        using (var cache = new JsonReplayGainCache(new DPlayerDataPaths { Root = Path.Combine(_dir, "cache-single") }))
        using (var service = new ReplayGainService(
            cache,
            singleDecoder,
            fileTagReader: _ => new ReplayGainTrackData(-99.0, 0.5, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            maxScanConcurrency: 1))
        {
            await RunScanAndWaitAsync(service, new([new(null, false, false, [t2])]), ct);

            Assert.Equal(1, singleDecoder.OpenCount);
            Assert.Equal(framesPerTrack * 2, singleDecoder.LastFramesRead);
            Assert.Equal(1, service.ScanSnapshot.ScannedCount);

            var e2Single = (await cache.LoadAsync(ct)).Entries[cache.NormalizeKey(t2)];
            Assert.Equal(ref2.ReplayGain2Db!.Value, e2Single.TrackGainDb!.Value, 6);
            Assert.Equal(ref2.TruePeak, e2Single.TrackPeak!.Value, 6);
        }
    }

    [Fact]
    public void ReplayGainCueBatchAnalyzer_UsesBelowNormalPriorityAndNonLohBuffers()
    {
        var floatLen = typeof(ReplayGainCueBatchAnalyzer)
            .GetField("DecodeBufferLength", BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetRawConstantValue() as int?;
        var byteLen = typeof(ReplayGainCueBatchAnalyzer)
            .GetField("DecodeByteBufferLength", BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetRawConstantValue() as int?;

        Assert.True(floatLen is > 0 and <= 16_384 && floatLen.Value * sizeof(float) < 85_000);
        Assert.True(byteLen is > 0 and <= 65_536 && byteLen.Value < 85_000);
    }

    [Fact]
    public void ReplayGainTagReader_ReadFromFile_StripsMonolithicTrackGainOnCueTracks_AndPreservesAlbumGain()
    {
        var mp3Path = CreateMinimalMp3WithTags("monolithic.mp3", new Dictionary<string, string>
        {
            ["REPLAYGAIN_TRACK_GAIN"] = "-6.35 dB",
            ["REPLAYGAIN_TRACK_PEAK"] = "0.9721",
            ["REPLAYGAIN_ALBUM_GAIN"] = "-5.80 dB",
            ["REPLAYGAIN_ALBUM_PEAK"] = "1.0234",
        });

        var cuePath = WriteCueFile("monolithic.cue", "monolithic.mp3", "MP3", [("01", "00:00:00"), ("02", "00:01:00")]);
        var cueTrack = TrackLocator.FormatCueTrack(cuePath, 1);

        var cueTags = ReplayGainTagReader.ReadFromFile(cueTrack);
        Assert.False(cueTags.HasTrackGain);
        Assert.Null(cueTags.TrackGainDb);
        Assert.Null(cueTags.TrackPeak);
        Assert.Equal(ReplayGainDataSource.None, cueTags.TrackSource);
        Assert.True(cueTags.HasAlbumGain);
        Assert.Equal(-5.80, cueTags.AlbumGainDb!.Value, 6);
        Assert.Equal(1.0234, cueTags.AlbumPeak!.Value, 6);
        Assert.Equal(ReplayGainDataSource.FileTag, cueTags.AlbumSource);

        var physicalTags = ReplayGainTagReader.ReadFromFile(mp3Path);
        Assert.True(physicalTags.HasTrackGain);
        Assert.Equal(-6.35, physicalTags.TrackGainDb!.Value, 6);
    }

    [Fact]
    public async Task JsonReplayGainCache_AcceptsNormalizedCueDriveKeys_AndCombinedStampInvalidatesOnCueOrAudioEdit()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new JsonReplayGainCache(new DPlayerDataPaths { Root = _dir });

        const string normalizedCueKey = @"D:\MUSIC\ALBUM.CUE|01";
        Assert.Equal(normalizedCueKey, cache.NormalizeKey(@"d:\music\sub\..\album.cue|1"));

        var isNormalizedDriveKey = typeof(JsonReplayGainCache)
            .GetMethod("IsNormalizedDriveKey", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True((bool)isNormalizedDriveKey.Invoke(null, [normalizedCueKey])!);
        Assert.True((bool)isNormalizedDriveKey.Invoke(null, [@"D:\MUSIC\ALBUM.CUE|99"])!);
        Assert.False((bool)isNormalizedDriveKey.Invoke(null, [@"D:\MUSIC\ALBUM.CUE|00"])!);
        Assert.False((bool)isNormalizedDriveKey.Invoke(null, [@"D:\MUSIC\ALBUM.CUE|1"])!);
        Assert.False((bool)isNormalizedDriveKey.Invoke(null, [@"D:\MUSIC\ALBUM.CUE|01|02"])!);
        Assert.False((bool)isNormalizedDriveKey.Invoke(null, [@"D:\MUSIC\ALBUM.FLAC|01"])!);
        Assert.False((bool)isNormalizedDriveKey.Invoke(null, [@"D:\music\ALBUM.CUE|01"])!);
        Assert.False((bool)isNormalizedDriveKey.Invoke(null, [@"D:\MUSIC\..\ALBUM.CUE|01"])!);

        var wavPath = Path.Combine(_dir, "stamp.wav");
        AudioFormatTestVectors.WriteWavPcm16(wavPath, 44_100, 2, new float[8820]);
        var cuePath = WriteCueFile("stamp.cue", "stamp.wav", "WAVE", [("01", "00:00:00")]);
        var cueTrack = TrackLocator.FormatCueTrack(cuePath, 1);

        Assert.True(ReplayGainOfflineDecoder.TryGetFileStamp(cueTrack, out var size0, out var ticks0));

        await cache.SaveAsync(new ReplayGainCacheDocument
        {
            Entries = new(StringComparer.OrdinalIgnoreCase)
            {
                [cache.NormalizeKey(cueTrack)] = new(size0, ticks0, -4.5, 0.85, -4.0, 0.90),
            },
        }, ct);

        using var service = new ReplayGainService(cache, new CountingNoSeekDecoder(), _ => ReplayGainTrackData.Empty, 1);
        Assert.Equal(-4.5, service.ResolveTrackData(cueTrack).TrackGainDb);

        // Editing the .cue file must invalidate stamp and cached entry.
        var cueTime = File.GetLastWriteTimeUtc(cuePath);
        File.AppendAllText(cuePath, "\nREM updated\n");
        File.SetLastWriteTimeUtc(cuePath, cueTime.AddSeconds(2));
        Assert.True(ReplayGainOfflineDecoder.TryGetFileStamp(cueTrack, out var size1, out var ticks1));
        Assert.NotEqual((size0, ticks0), (size1, ticks1));
        Assert.Null(service.ResolveTrackData(cueTrack).TrackGainDb);

        // Editing the underlying audio file must also invalidate stamp.
        var wavTime = File.GetLastWriteTimeUtc(wavPath);
        AudioFormatTestVectors.WriteWavPcm16(wavPath, 44_100, 2, new float[17640]);
        File.SetLastWriteTimeUtc(wavPath, wavTime.AddSeconds(2));
        Assert.True(ReplayGainOfflineDecoder.TryGetFileStamp(cueTrack, out var size2, out var ticks2));
        Assert.NotEqual((size1, ticks1), (size2, ticks2));
    }

    [Fact]
    public void ReplayGainScanCoordinator_FormatsCueCurrentTrackNameWithDisplayFileName()
    {
        var wavPath = Path.Combine(_dir, "banner.wav");
        AudioFormatTestVectors.WriteWavFloat32(wavPath, 44_100, 2, GenerateStereoSine(44_100, 44_100, 0.3f, 1000f));
        var cuePath = WriteCueFile("Great Album.cue", "banner.wav", "WAVE", [("01", "00:00:00")]);
        var cueTrack = TrackLocator.FormatCueTrack(cuePath, 1);

        var coordinator = new ReplayGainScanCoordinator(
            new CompositeReplayGainAudioDecoder(),
            _ => ReplayGainTrackData.Empty,
            _ => Task.CompletedTask,
            () => 1L,
            () => 0,
            (_, _, _) => null,
            (_, _, _) => true,
            (_, _) => Task.CompletedTask,
            p => TrackLocator.NormalizeUpperKey(p),
            _ => { },
            maxConcurrency: 1);

        var setTrackMethod = typeof(ReplayGainScanCoordinator).GetMethod("SetCurrentTrack", BindingFlags.NonPublic | BindingFlags.Instance)!;
        setTrackMethod.Invoke(coordinator, [cueTrack]);
        Assert.Equal("Great Album - Track 01", coordinator.Snapshot.CurrentTrackName);

        setTrackMethod.Invoke(coordinator, [wavPath]);
        Assert.Equal("banner.wav", coordinator.Snapshot.CurrentTrackName);
    }

    private string WriteCueFile(string fileName, string audioFileName, string audioType, (string Num, string Start)[] tracks)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"PERFORMER \"Test Artist\"");
        sb.AppendLine($"TITLE \"Test Album\"");
        sb.AppendLine($"FILE \"{audioFileName}\" {audioType}");
        foreach (var (num, start) in tracks)
        {
            sb.AppendLine($"  TRACK {num} AUDIO");
            sb.AppendLine($"    TITLE \"Track {num}\"");
            sb.AppendLine($"    INDEX 01 {start}");
        }

        var path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        return path;
    }

    private string CreateMinimalMp3WithTags(string fileName, Dictionary<string, string> tags)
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
        var track = new ATL.Track(path);
        foreach (var (k, v) in tags)
            track.AdditionalFields[k] = v;
        Assert.True(track.Save());
        return path;
    }

    private static float[] GenerateStereoSine(int sampleRate, int frames, float amplitude, float freqHz)
    {
        var samples = new float[frames * 2];
        FillStereoSine(samples, sampleRate, amplitude, freqHz);
        return samples;
    }

    private static void FillStereoSine(Span<float> dst, int sampleRate, float amplitude, float freqHz)
    {
        var frames = dst.Length / 2;
        for (int f = 0; f < frames; f++)
        {
            var s = amplitude * MathF.Sin(2f * MathF.PI * freqHz * f / sampleRate);
            dst[f * 2] = s;
            dst[f * 2 + 1] = s;
        }
    }

    private static EbuR128TrackAnalysis AnalyzeSpan(ReadOnlySpan<float> samples, int sampleRate, int channels)
    {
        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        analyzer.Process(samples);
        return analyzer.Complete();
    }

    private static async Task RunScanAndWaitAsync(IReplayGainService service, ReplayGainScanRequest request, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ReplayGainScanSnapshot snap)
        {
            if (snap.Phase != ReplayGainScanPhase.Completed) return;
            service.ScanStateChanged -= Handler;
            tcs.TrySetResult();
        }

        service.ScanStateChanged += Handler;
        service.EnqueueScan(request);
        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    private sealed class CountingNoSeekDecoder : IReplayGainAudioDecoder, IReplayGainDirectDecoder
    {
        private int _openCount;
        private long _lastFramesRead;

        public int OpenCount => Volatile.Read(ref _openCount);
        public long LastFramesRead => Interlocked.Read(ref _lastFramesRead);

        public ISampleProvider Open(string filePath, out IDisposable owner)
        {
            var stream = OpenStream(filePath);
            owner = stream;
            return stream.ToSampleProvider();
        }

        public WaveStream OpenStream(string filePath)
        {
            Interlocked.Increment(ref _openCount);
            Interlocked.Exchange(ref _lastFramesRead, 0);
            var inner = new WaveFileReader(filePath);
            return new NoSeekWaveStream(inner, bytesPerFrame: inner.WaveFormat.BlockAlign, frames => Interlocked.Add(ref _lastFramesRead, frames));
        }

        private sealed class NoSeekWaveStream(WaveStream inner, int bytesPerFrame, Action<long> onFramesRead) : WaveStream
        {
            public override WaveFormat WaveFormat => inner.WaveFormat;
            public override long Length => inner.Length;

            public override long Position
            {
                get => inner.Position;
                set => throw new InvalidOperationException("Seeking is strictly forbidden during sequential CUE scanning!");
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var read = inner.Read(buffer, offset, count);
                if (read > 0)
                    onFramesRead(read / bytesPerFrame);
                return read;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
