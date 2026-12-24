using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.ReplayGain;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class GaplessReplayGainTests
{
    private static Track TrackFor(string path) =>
        new(path, Path.GetFileName(path), "Artist", "Album", null, null, null, null, TimeSpan.Zero, null);

    private static void DrainQueued(QueuedSynchronizationContext sync)
    {
        while (sync.TryRunNext()) { }
    }

    private static float[] PullFloats(FakeWavePlayer player, int floatCount)
    {
        Assert.NotNull(player.WaveProvider);
        var bytes = new byte[floatCount * sizeof(float)];
        var readBytes = player.WaveProvider!.Read(bytes);
        var floats = new float[readBytes / sizeof(float)];
        MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, readBytes)).CopyTo(floats);
        return floats;
    }

    private static float[] RepeatConstant(float value, int count)
    {
        var samples = new float[count];
        Array.Fill(samples, value);
        return samples;
    }

    [Fact]
    public void GaplessSampleProvider_CrossTrackSingleRead_AppliesExactPerSampleGainWithZeroMisalignment()
    {
        var config = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB = TrackFor(@"C:\music\b.flac");
        var samplesA = new float[] { 0.8f, -0.8f, 0.6f, -0.6f, 0.4f, -0.4f, 0.2f, -0.2f };
        var samplesB = new float[] { 0.5f, -0.5f, 0.25f, -0.25f, 0.75f, -0.75f, 0.125f, -0.125f };
        var dataA = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.FileTag);
        var dataB = new ReplayGainTrackData(3.0, 0.5, null, null, ReplayGainDataSource.FileTag);
        var expectedGainA = ReplayGainCalculator.Compute(config, dataA, false).LinearGain;
        var expectedGainB = ReplayGainCalculator.Compute(config, dataB, false).LinearGain;

        using var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(2), samplesA);
        using var sourceB = new FakeAudioSource(TimeSpan.FromSeconds(2), samplesB);
        using var gapless = new GaplessSampleProvider(
            trackA,
            sourceA,
            initialReplayGainConfig: config,
            initialTrackData: dataA,
            initialPreferAlbumGain: false);

        Assert.True(gapless.TryArmNext(
            trackB,
            sourceB,
            version: 1,
            replayGainConfig: config,
            candidateTrackData: dataB,
            candidatePreferAlbumGain: false));

        var buffer = new float[samplesA.Length + samplesB.Length];
        var read = gapless.Read(buffer);

        Assert.Equal(buffer.Length, read);
        for (var i = 0; i < samplesA.Length; i++)
            Assert.Equal(samplesA[i] * expectedGainA, buffer[i], 1e-5f);

        for (var i = 0; i < samplesB.Length; i++)
            Assert.Equal(samplesB[i] * expectedGainB, buffer[samplesA.Length + i], 1e-5f);

        var (activeData, activePreferAlbum, activeResolution) = gapless.SnapshotActiveReplayGainState();
        Assert.Equal(dataB, activeData);
        Assert.False(activePreferAlbum);
        Assert.Equal(expectedGainB, activeResolution.LinearGain, 1e-6f);
    }

    [Fact]
    public void GaplessSampleProvider_MidTrackConfigChange_RampsSmoothlyOver10ms_WithoutDiscontinuity()
    {
        const int sampleRate = 48000;
        const int channels = 2;
        const int rampFrames = sampleRate / 100; // 10 ms = 480 frames
        const float inputValue = 0.5f;

        var trackA = TrackFor(@"C:\music\ramp.flac");
        var dataA = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.FileTag);
        var offConfig = ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);
        var onConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var expectedTargetGain = ReplayGainCalculator.Compute(onConfig, dataA, false).LinearGain;
        var expectedSettledSample = inputValue * expectedTargetGain;

        using var source = new FakeAudioSource(
            TimeSpan.FromSeconds(5),
            RepeatConstant(inputValue, 1000 * channels),
            sampleRate: sampleRate,
            channels: channels);
        using var gapless = new GaplessSampleProvider(
            trackA,
            source,
            initialReplayGainConfig: offConfig,
            initialTrackData: dataA);

        var preChange = new float[100 * channels];
        Assert.Equal(preChange.Length, gapless.Read(preChange));
        Assert.All(preChange, s => Assert.Equal(inputValue, s));

        var resolution = gapless.UpdateReplayGainConfig(onConfig);
        Assert.NotNull(resolution);
        Assert.Equal(expectedTargetGain, resolution!.LinearGain, 1e-6f);

        var postChange = new float[600 * channels];
        Assert.Equal(postChange.Length, gapless.Read(postChange));

        var maxExpectedStep = Math.Abs(inputValue - expectedSettledSample) / rampFrames + 1e-5f;
        var prevSample = inputValue;
        for (var frame = 0; frame < rampFrames; frame++)
        {
            var left = postChange[frame * channels];
            var right = postChange[frame * channels + 1];
            Assert.Equal(left, right);
            Assert.True(left <= prevSample + 1e-6f, $"Frame {frame} should ramp down monotonically.");
            Assert.True(prevSample - left <= maxExpectedStep, $"Frame {frame} jumped discontinuously.");
            prevSample = left;
        }

        // 第 0 帧不能直接跳变到目标增益
        Assert.True(postChange[0] > expectedSettledSample + 0.1f);
        // 10 ms 结束帧与之后所有帧必须稳定落在目标增益
        for (var frame = rampFrames - 1; frame < 600; frame++)
        {
            Assert.Equal(expectedSettledSample, postChange[frame * channels], 1e-5f);
            Assert.Equal(expectedSettledSample, postChange[frame * channels + 1], 1e-5f);
        }
    }

    [Fact]
    public void GaplessSampleProvider_MidTrackConfigChange_SmallChunkReads_ConvergesLinearlyIn480Frames()
    {
        const int sampleRate = 48000, channels = 2, rampFrames = sampleRate / 100, chunkFrames = 120;
        const float inputValue = 0.5f;
        var dataA = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.FileTag);
        var offConfig = ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);
        var onConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var targetGain = ReplayGainCalculator.Compute(onConfig, dataA, false).LinearGain;
        var settled = inputValue * targetGain;
        using var source = new FakeAudioSource(TimeSpan.FromSeconds(5), RepeatConstant(inputValue, 720 * channels), sampleRate, channels);
        using var gapless = new GaplessSampleProvider(TrackFor(@"C:\music\chunk.flac"), source, initialReplayGainConfig: offConfig, initialTrackData: dataA, initialReplayGainConfigVersion: 1);

        Assert.NotNull(gapless.UpdateReplayGainConfig(onConfig, configVersion: 2));
        // 过期版本号不得回滚已生效的 v2 配置
        var staleRes = gapless.UpdateReplayGainConfig(offConfig, configVersion: 1);
        Assert.Equal(targetGain, staleRes!.LinearGain, 1e-6f);

        var collected = new float[720 * channels];
        for (var c = 0; c < 6; c++)
            Assert.Equal(chunkFrames * channels, gapless.Read(collected.AsSpan(c * chunkFrames * channels, chunkFrames * channels)));

        for (var f = 0; f < rampFrames; f++)
        {
            var expected = inputValue * (float)(1.0 + (targetGain - 1.0) * ((f + 1) / (double)rampFrames));
            Assert.Equal(expected, collected[f * channels], 1e-5f);
        }
        for (var f = rampFrames - 1; f < 720; f++)
            Assert.Equal(settled, collected[f * channels], 1e-6f);
    }

    [Fact]
    public void GaplessSampleProvider_DisabledOrZeroDb_BitExactBypass()
    {
        var rawSamples = new float[]
        {
            0.12345679f, -0.9876543f,
            float.Epsilon, -0.0f,
            0.33333334f, -0.33333334f,
            1.0f / 7.0f, -1.0f / 13.0f
        };

        var cases = new[]
        {
            (
                Config: ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true),
                Data: new ReplayGainTrackData(-9.5, 0.9, null, null, ReplayGainDataSource.FileTag)
            ),
            (
                Config: ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true),
                Data: new ReplayGainTrackData(0.002, 0.9, null, null, ReplayGainDataSource.FileTag)
            ),
            (
                Config: ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true),
                Data: new ReplayGainTrackData(0.0, 0.9, null, null, ReplayGainDataSource.FileTag)
            ),
        };

        foreach (var testCase in cases)
        {
            using var source = new FakeAudioSource(TimeSpan.FromSeconds(1), [.. rawSamples]);
            using var gapless = new GaplessSampleProvider(
                TrackFor(@"C:\music\bypass.flac"),
                source,
                initialReplayGainConfig: testCase.Config,
                initialTrackData: testCase.Data);

            var actual = new float[rawSamples.Length];
            Assert.Equal(rawSamples.Length, gapless.Read(actual));

            for (var i = 0; i < rawSamples.Length; i++)
            {
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(rawSamples[i]),
                    BitConverter.SingleToInt32Bits(actual[i]));
            }
        }
    }

    [Fact]
    public async Task NAudioPlaybackService_GaplessTransition_ReportsNewActivePlaybackStateToService_AndUnloadClearsIt()
    {
        var trackA = TrackFor(@"C:\music\album\a.flac");
        var trackB = TrackFor(@"C:\music\album\b.flac");
        var dataA = new ReplayGainTrackData(-3.0, 0.8, -6.0, 0.8, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag);
        var dataB = new ReplayGainTrackData(-9.0, 0.8, -1.0, 0.8, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag);
        var config = ReplayGainConfig.Create(ReplayGainMode.Auto, 0.0, 0.0, true);
        var gainA = ReplayGainCalculator.Compute(config, dataA, preferAlbumGain: true).LinearGain;
        var gainB = ReplayGainCalculator.Compute(config, dataB, preferAlbumGain: false).LinearGain;

        var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(3), [0.5f, 0.5f, 0.5f, 0.5f]);
        var sourceB = new FakeAudioSource(TimeSpan.FromSeconds(5), [0.8f, 0.8f, 0.8f, 0.8f]);
        var output = new FakeWavePlayer();

        var rgService = new StubReplayGainService(config);
        rgService.TrackData[trackA.FilePath] = dataA;
        rgService.TrackData[trackB.FilePath] = dataB;

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path => path == trackA.FilePath ? sourceA : sourceB),
            new FakeAudioOutputFactory(() => output),
            sync,
            rgService);

        service.Volume = 1.0f;
        rgService.StageActivePlaybackContext(trackA.FilePath, preferAlbumGain: true);
        await service.LoadAsync(trackA);
        DrainQueued(sync);

        Assert.Equal(trackA.FilePath, rgService.CurrentPlaybackState.FilePath);
        Assert.True(rgService.CurrentPlaybackState.PreferAlbumGain);
        Assert.Equal(-6.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);

        var events = new List<string>();
        rgService.ActivePlaybackStateChanged += snap => events.Add($"RG:{snap.FilePath}:{snap.PreferAlbumGain}:{snap.Resolution.AppliedGainDb:0.##}");
        service.PositionChanged += pos => events.Add($"Pos:{pos.TotalSeconds:0}");
        service.DurationChanged += dur => events.Add($"Dur:{dur.TotalSeconds:0}");
        service.TrackChanged += t => events.Add($"Track:{t?.FilePath}");
        service.GaplessTransitioned += t => events.Add($"Gapless:{t.FilePath}");

        service.Play();
        rgService.StageNextPlaybackContext(trackB.FilePath, preferAlbumGain: false);
        await service.SetNextTrackAsync(trackB);
        DrainQueued(sync);
        events.Clear();

        var pulled = PullFloats(output, 8);
        Assert.Equal(8, pulled.Length);
        for (var i = 0; i < 4; i++)
            Assert.Equal(0.5f * gainA, pulled[i], 1e-5f);
        for (var i = 4; i < 8; i++)
            Assert.Equal(0.8f * gainB, pulled[i], 1e-5f);

        DrainQueued(sync);

        Assert.Equal(
            [
                $"RG:{trackB.FilePath}:False:-9",
                "Pos:0",
                "Dur:5",
                $"Track:{trackB.FilePath}",
                $"Gapless:{trackB.FilePath}",
            ],
            events);
        Assert.Equal(trackB.FilePath, rgService.CurrentPlaybackState.FilePath);
        Assert.False(rgService.CurrentPlaybackState.PreferAlbumGain);
        Assert.Equal(-9.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);

        service.Unload();
        DrainQueued(sync);

        Assert.Null(rgService.CurrentPlaybackState.FilePath);
        Assert.Equal(ReplayGainTrackData.Empty, rgService.CurrentPlaybackState.TrackData);
        Assert.False(rgService.CurrentPlaybackState.PreferAlbumGain);
        Assert.Equal(ReplayGainResolution.Disabled, rgService.CurrentPlaybackState.Resolution);
    }

    [Fact]
    public async Task NAudioPlaybackService_SwitchOutputAsync_PreservesActiveSlotReplayGainDataAndContext()
    {
        var trackA = TrackFor(@"C:\music\switch.flac");
        var dataA = new ReplayGainTrackData(-3.0, 0.9, -9.0, 0.9, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag);
        var config = ReplayGainConfig.Create(ReplayGainMode.Auto, 0.0, 0.0, true);
        var expectedAlbumGain = ReplayGainCalculator.Compute(config, dataA, preferAlbumGain: true).LinearGain;

        var outputs = new Queue<FakeWavePlayer>([new FakeWavePlayer(), new FakeWavePlayer()]);
        FakeWavePlayer? currentOutput = null;

        var rgService = new StubReplayGainService(config);
        rgService.TrackData[trackA.FilePath] = dataA;

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(
                TimeSpan.FromSeconds(4),
                RepeatConstant(0.8f, 16))),
            new FakeAudioOutputFactory(() => currentOutput = outputs.Dequeue()),
            sync,
            rgService);

        service.Volume = 1.0f;
        rgService.StageActivePlaybackContext(trackA.FilePath, preferAlbumGain: true);
        await service.LoadAsync(trackA);
        var output1 = currentOutput!;
        service.Play();
        DrainQueued(sync);

        var firstChunk = PullFloats(output1, 4);
        Assert.All(firstChunk, s => Assert.Equal(0.8f * expectedAlbumGain, s, 1e-5f));

        // 热切前清空 stub 解析表，验证新链直接继承旧活跃槽的 ReplayGain 数据与专辑上下文。
        rgService.TrackData.Clear();
        await service.SwitchOutputAsync();
        var output2 = currentOutput!;
        DrainQueued(sync);

        Assert.NotSame(output1, output2);
        var secondChunk = PullFloats(output2, 4);
        Assert.All(secondChunk, s => Assert.Equal(0.8f * expectedAlbumGain, s, 1e-5f));

        Assert.Equal(trackA.FilePath, rgService.CurrentPlaybackState.FilePath);
        Assert.True(rgService.CurrentPlaybackState.PreferAlbumGain);
        Assert.Equal(dataA, rgService.CurrentPlaybackState.TrackData);
        Assert.Equal(-9.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);
    }

    [Fact]
    public async Task NAudioPlaybackService_SwitchOutputAsync_SourceError_ClearsActiveReplayGainState()
    {
        var trackA = TrackFor(@"C:\music\switch_fail.flac");
        var dataA = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.FileTag);
        var config = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var rgService = new StubReplayGainService(config);
        rgService.TrackData[trackA.FilePath] = dataA;
        var openCount = 0;
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => Interlocked.Increment(ref openCount) == 1
                ? new FakeAudioSource(TimeSpan.FromSeconds(4), RepeatConstant(0.8f, 8))
                : throw new IOException("disk removed")),
            new FakeAudioOutputFactory(() => new FakeWavePlayer()),
            sync,
            rgService);

        rgService.StageActivePlaybackContext(trackA.FilePath, preferAlbumGain: true);
        await service.LoadAsync(trackA);
        DrainQueued(sync);
        Assert.Equal(trackA.FilePath, rgService.CurrentPlaybackState.FilePath);

        await service.SwitchOutputAsync();
        DrainQueued(sync);

        Assert.Null(service.CurrentTrack);
        Assert.Null(rgService.CurrentPlaybackState.FilePath);
        Assert.Equal(ReplayGainTrackData.Empty, rgService.CurrentPlaybackState.TrackData);
        Assert.False(rgService.CurrentPlaybackState.PreferAlbumGain);
        Assert.Equal(ReplayGainResolution.Disabled, rgService.CurrentPlaybackState.Resolution);
    }

    [Fact]
    public async Task NAudioPlaybackService_RapidConfigUpdates_StaleDelayedCallback_CannotRollBack()
    {
        var trackA = TrackFor(@"C:\music\cfg_race.flac");
        var dataA = new ReplayGainTrackData(-6.0, 0.9, -10.0, 0.9, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag);
        var offCfg = ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);
        var trackCfg = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var albumCfg = ReplayGainConfig.Create(ReplayGainMode.Album, 0.0, 0.0, true);
        var albumGain = ReplayGainCalculator.Compute(albumCfg, dataA, preferAlbumGain: true).LinearGain;
        var output = new FakeWavePlayer();
        var rgService = new StubReplayGainService(offCfg);
        rgService.TrackData[trackA.FilePath] = dataA;
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(TimeSpan.FromSeconds(4), RepeatConstant(0.8f, 1200))),
            new FakeAudioOutputFactory(() => output), sync, rgService);
        service.Volume = 1.0f;
        await service.LoadAsync(trackA);
        service.Play();
        rgService.UpdateConfig(trackCfg);
        rgService.UpdateConfig(albumCfg);
        rgService.RaiseConfigChanged(trackCfg); // 模拟并发下晚到的旧配置回调
        DrainQueued(sync);
        Assert.Equal(ReplayGainMode.Album, rgService.CurrentPlaybackState.Resolution.EffectiveMode);
        Assert.Equal(-10.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);
        var samples = PullFloats(output, 1200);
        Assert.Equal(0.8f * albumGain, samples[1100], 1e-5f);
    }

    [Fact]
    public async Task NAudioPlaybackService_TrackDataUpdated_AndNextContextChanged_RefreshLiveChainWithoutRebuild()
    {
        var trackA = TrackFor(@"C:\music\live_a.flac");
        var trackB = TrackFor(@"C:\music\live_b.flac");
        var updatedDataA = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.LocalCache);
        var dataB = new ReplayGainTrackData(-2.0, 0.9, -8.0, 0.9, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag);
        var config = ReplayGainConfig.Create(ReplayGainMode.Auto, 0.0, 0.0, true);
        var expectedGainA = ReplayGainCalculator.Compute(config, updatedDataA, preferAlbumGain: false).LinearGain;
        var expectedGainBAlbum = ReplayGainCalculator.Compute(config, dataB, preferAlbumGain: true).LinearGain;

        const int trackAFloats = 1200; // 600 stereo frames > 10 ms (480 frames)
        var output = new FakeWavePlayer();
        var createdSources = 0;

        var rgService = new StubReplayGainService(config);
        rgService.TrackData[trackA.FilePath] = ReplayGainTrackData.Empty;
        rgService.TrackData[trackB.FilePath] = dataB;

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path =>
            {
                Interlocked.Increment(ref createdSources);
                return path == trackA.FilePath
                    ? new FakeAudioSource(TimeSpan.FromSeconds(4), RepeatConstant(0.6f, trackAFloats))
                    : new FakeAudioSource(TimeSpan.FromSeconds(4), RepeatConstant(0.7f, 8));
            }),
            new FakeAudioOutputFactory(() => output),
            sync,
            rgService);

        service.Volume = 1.0f;
        rgService.StageActivePlaybackContext(trackA.FilePath, preferAlbumGain: false);
        await service.LoadAsync(trackA);
        service.Play();
        rgService.StageNextPlaybackContext(trackB.FilePath, preferAlbumGain: false);
        await service.SetNextTrackAsync(trackB);
        DrainQueued(sync);

        Assert.Equal(2, Volatile.Read(ref createdSources));
        Assert.Equal(1, output.Log.Count(e => e == "Init"));

        // 实时切换预备槽位 B 的专辑上下文（大小写不敏感匹配）
        rgService.UpdateNextPlaybackContext(trackB.FilePath.ToUpperInvariant(), preferAlbumGain: true);

        // 后台缓存更新 A 的响度数据（以标准化大写路径通知）
        rgService.TrackData[trackA.FilePath] = updatedDataA;
        rgService.RaiseTrackDataUpdated(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { trackA.FilePath.ToUpperInvariant() });

        await service.PendingReplayGainRefreshTask;
        DrainQueued(sync);

        // 不重建解码源与输出设备
        Assert.Equal(2, Volatile.Read(ref createdSources));
        Assert.Equal(1, output.Log.Count(e => e == "Init"));
        Assert.DoesNotContain("Stop", output.Log);

        Assert.Equal(trackA.FilePath, rgService.CurrentPlaybackState.FilePath);
        Assert.Equal(ReplayGainDataSource.LocalCache, rgService.CurrentPlaybackState.Resolution.ActiveDataSource);
        Assert.Equal(-6.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);

        var samples = PullFloats(output, trackAFloats + 8);
        Assert.Equal(trackAFloats + 8, samples.Length);

        // A 在 10 ms 斜坡结束后稳定在 -6 dB
        for (var i = 1000; i < trackAFloats; i++)
            Assert.Equal(0.6f * expectedGainA, samples[i], 1e-5f);

        // B 从第 0 个采样起直接使用更新后的专辑增益 -8 dB
        for (var i = trackAFloats; i < trackAFloats + 8; i++)
            Assert.Equal(0.7f * expectedGainBAlbum, samples[i], 1e-5f);
    }

    private sealed class StubReplayGainService(ReplayGainConfig initialConfig) : IReplayGainService
    {
        private readonly Lock _contextLock = new();
        private (string FilePath, bool PreferAlbumGain)? _stagedActive;
        private (string FilePath, bool PreferAlbumGain)? _stagedNext;
        private ReplayGainConfig _config = initialConfig;
        private ReplayGainPlaybackSnapshot _currentState = ReplayGainPlaybackSnapshot.Empty;

        public Dictionary<string, ReplayGainTrackData> TrackData { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ReplayGainConfig Config => Volatile.Read(ref _config);
        public ReplayGainScanSnapshot ScanSnapshot => ReplayGainScanSnapshot.Idle();
        public ReplayGainPlaybackSnapshot CurrentPlaybackState => Volatile.Read(ref _currentState);
        public int CachedTrackCount => TrackData.Count;

        public event Action<ReplayGainConfig>? ConfigChanged;
        public event Action<bool>? ActiveContextChanged;
        public event Action<string, bool>? NextContextChanged;
        public event Action<ReplayGainPlaybackSnapshot>? ActivePlaybackStateChanged;
        public event Action<IReadOnlySet<string>>? TrackDataUpdated;
        public event Action<ReplayGainScanSnapshot>? ScanStateChanged
        {
            add { }
            remove { }
        }

        public void UpdateConfig(ReplayGainConfig config)
        {
            Volatile.Write(ref _config, config);
            ConfigChanged?.Invoke(config);
        }

        public Task EnsureCacheLoadedAsync(CancellationToken ct = default) => Task.CompletedTask;

        public ReplayGainTrackData ResolveTrackData(string filePath) =>
            TrackData.TryGetValue(filePath, out var data) ? data : ReplayGainTrackData.Empty;

        public void StageActivePlaybackContext(string filePath, bool preferAlbumGain)
        {
            lock (_contextLock)
                _stagedActive = (filePath, preferAlbumGain);
        }

        public bool ConsumeActivePlaybackContext(string filePath)
        {
            lock (_contextLock)
            {
                var staged = _stagedActive;
                _stagedActive = null;
                return staged is not null
                    && string.Equals(staged.Value.FilePath, filePath, StringComparison.OrdinalIgnoreCase)
                    && staged.Value.PreferAlbumGain;
            }
        }

        public void StageNextPlaybackContext(string filePath, bool preferAlbumGain)
        {
            lock (_contextLock)
                _stagedNext = (filePath, preferAlbumGain);
        }

        public bool ConsumeNextPlaybackContext(string filePath)
        {
            lock (_contextLock)
            {
                var staged = _stagedNext;
                _stagedNext = null;
                return staged is not null
                    && string.Equals(staged.Value.FilePath, filePath, StringComparison.OrdinalIgnoreCase)
                    && staged.Value.PreferAlbumGain;
            }
        }

        public void NotifyActiveContextChanged(bool preferAlbumGain) => ActiveContextChanged?.Invoke(preferAlbumGain);

        public void UpdateNextPlaybackContext(string filePath, bool preferAlbumGain) =>
            NextContextChanged?.Invoke(filePath, preferAlbumGain);

        public void ReportActivePlaybackState(
            string? filePath,
            ReplayGainTrackData trackData,
            bool preferAlbumGain,
            ReplayGainResolution resolution)
        {
            var snapshot = new ReplayGainPlaybackSnapshot(filePath, trackData, preferAlbumGain, resolution);
            Volatile.Write(ref _currentState, snapshot);
            ActivePlaybackStateChanged?.Invoke(snapshot);
        }

        public void RaiseConfigChanged(ReplayGainConfig config) => ConfigChanged?.Invoke(config);

        public void RaiseTrackDataUpdated(IReadOnlySet<string> updatedPaths) =>
            TrackDataUpdated?.Invoke(updatedPaths);

        public void EnqueueScan(ReplayGainScanRequest request) { }
        public void CancelScan() { }
        public Task ClearCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CleanupAsync() => Task.CompletedTask;
        public void Dispose() { }
    }
}
