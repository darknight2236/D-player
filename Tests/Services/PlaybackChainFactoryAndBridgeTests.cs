using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.ReplayGain;
using DPlayer.Tests.TestSupport;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class PlaybackChainFactoryAndBridgeTests
{
    private static Track TrackFor(string path) =>
        new(path, Path.GetFileName(path), "Artist", "Album", null, null, null, null, TimeSpan.Zero, null);

    private static void DrainQueued(QueuedSynchronizationContext sync)
    {
        while (sync.TryRunNext()) { }
    }

    private static ChainBuildConfig DefaultConfig(
        float volume = 0.65f,
        EqualizerConfig? eqConfig = null,
        SpectrumConfig? spectrumConfig = null,
        ReplayGainConfig? replayGainConfig = null,
        long replayGainVersion = 1) =>
        new(
            volume,
            eqConfig ?? new EqualizerConfig(),
            spectrumConfig ?? new SpectrumConfig { Enabled = true },
            new ReplayGainConfigSnapshot(
                replayGainVersion,
                replayGainConfig ?? ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true)));

    [Fact]
    public void PlaybackChainFactory_BuildUnattachedChain_WiresGaplessEqSpectrumAndVolume_WithoutCreatingOutput()
    {
        var track = TrackFor(@"C:\music\unattached.flac");
        var nextTrack = TrackFor(@"C:\music\next.flac");
        var trackSamples = new float[1024];
        Array.Fill(trackSamples, 0.5f);
        var nextSamples = new float[256];
        Array.Fill(nextSamples, 0.25f);
        var source = new FakeAudioSource(TimeSpan.FromSeconds(5), trackSamples);
        var nextSource = new FakeAudioSource(TimeSpan.FromSeconds(3), nextSamples);
        var outputCreated = 0;
        var spectrumSignal = new ManualResetEventSlim(false);
        Track? transitionedTrack = null;

        var factory = new PlaybackChainFactory(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() =>
            {
                Interlocked.Increment(ref outputCreated);
                return new FakeWavePlayer();
            }),
            (_, t, _, _) => transitionedTrack = t,
            (_, _) => spectrumSignal.Set(),
            (_, _) => { });

        var eqConfig = EqualizerConfig.Create(enabled: true, preampDb: 0.0, bandGainsDb: null, preset: EqualizerPresets.Flat);
        var spectrumConfig = new SpectrumConfig { Enabled = true, FftSize = 256 };
        var rgConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var rgData = new ReplayGainTrackData(-6.0, 0.8, null, null, ReplayGainDataSource.FileTag);

        using var chain = factory.BuildChain(
            track,
            initialPosition: null,
            attachOutput: false,
            allowHeadlessOnOutputUnavailable: true,
            DefaultConfig(volume: 0.42f, eqConfig: eqConfig, spectrumConfig: spectrumConfig, replayGainConfig: rgConfig, replayGainVersion: 3),
            out var outputUnavailable,
            initialTransitionSeq: 0,
            initialReplayGainData: rgData,
            initialPreferAlbumGain: false);

        Assert.Null(outputUnavailable);
        Assert.Equal(0, outputCreated);
        Assert.Null(chain.Output);
        Assert.Null(chain.StoppedHandler);
        Assert.NotNull(chain.Gapless);
        Assert.NotNull(chain.Equalizer);
        Assert.NotNull(chain.Aggregator);
        Assert.NotNull(chain.Volume);
        Assert.NotNull(chain.SpectrumHandler);
        Assert.Equal(0.42f, chain.Volume.Volume, 1e-6f);
        Assert.Equal(track.FilePath, chain.Gapless.ActiveTrack.FilePath);
        Assert.Equal(TimeSpan.FromSeconds(5), chain.Gapless.ActiveTrack.Duration);
        Assert.Equal(48000, chain.Gapless.ActiveTrack.SampleRate);
        Assert.Equal(ReplayGainDataSource.FileTag, chain.Gapless.SnapshotActiveReplayGainSlot().Resolution.ActiveDataSource);

        // 验证 Gapless -> EQ -> Spectrum -> Volume 链路已真实接通
        Assert.True(chain.Gapless.TryArmNext(nextTrack, nextSource, version: 1, rgConfig, rgData, false, 3));
        var buffer = new float[trackSamples.Length + 128];
        var read = chain.Volume.Read(buffer);
        var expectedRg = ReplayGainCalculator.Compute(rgConfig, rgData, false).LinearGain;
        Assert.Equal(buffer.Length, read);
        Assert.Equal(0.5f * expectedRg * 0.42f, buffer[0], 1e-5f);
        Assert.Equal(0.25f * expectedRg * 0.42f, buffer[trackSamples.Length], 1e-5f);
        Assert.Equal(nextTrack.FilePath, transitionedTrack?.FilePath);
        Assert.True(spectrumSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PlaybackChainFactory_OutputSetupFailure_DisposesPartialResourcesAndReturnsFaultedResult()
    {
        var track = TrackFor(@"C:\music\fail-init.flac");
        var source = new FakeAudioSource(TimeSpan.FromSeconds(5));
        var output = new FakeWavePlayer
        {
            InitException = new InvalidOperationException("WASAPI init failed")
        };

        var factory = new PlaybackChainFactory(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            (_, _, _, _) => { },
            (_, _) => { },
            (_, _) => { });

        var result = factory.TryBuildAttachedChain(
            track,
            TimeSpan.FromSeconds(1),
            DefaultConfig());

        Assert.Null(result.Chain);
        Assert.Null(result.SourceError);
        Assert.NotNull(result.OutputError);
        Assert.IsType<AudioOutputUnavailableException>(result.OutputError);
        Assert.Equal(1, source.DisposeCount);
        Assert.Contains("Dispose", output.Log);
    }

    [Fact]
    public async Task PlaybackReplayGainBridge_ConfigChange_RefreshesActiveSlotGain_AndExposesPendingRefreshTask()
    {
        var track = TrackFor(@"C:\music\rg.flac");
        var initialData = new ReplayGainTrackData(-3.0, 0.9, null, null, ReplayGainDataSource.FileTag);
        var updatedData = new ReplayGainTrackData(-9.0, 0.8, null, null, ReplayGainDataSource.LocalCache);
        var offConfig = ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);
        var trackConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var rgService = new StubReplayGainService(offConfig);
        rgService.TrackData[track.FilePath] = initialData;

        using var sync = new QueuedSynchronizationContext();
        using var source = new FakeAudioSource(TimeSpan.FromSeconds(5), new float[2048]);
        using var chain = BuildMinimalChain(track, source, offConfig, initialData);
        using var bridge = new PlaybackReplayGainBridge(
            rgService,
            sync,
            () => chain,
            () => false,
            (_, _) => chain);

        ReplayGainPlaybackSnapshot? lastReported = null;
        rgService.ActivePlaybackStateChanged += s => lastReported = s;

        rgService.UpdateConfig(trackConfig);
        DrainQueued(sync);

        var expectedTrackGain = ReplayGainCalculator.Compute(trackConfig, initialData, false).LinearGain;
        var afterConfig = chain.Gapless.SnapshotActiveReplayGainSlot();
        Assert.Equal(-3.0, afterConfig.Resolution.AppliedGainDb, 1e-6);
        Assert.Equal(expectedTrackGain, afterConfig.Resolution.LinearGain, 1e-6f);
        Assert.NotNull(lastReported);
        Assert.Equal(track.FilePath, lastReported!.FilePath);
        Assert.Equal(-3.0, lastReported.Resolution.AppliedGainDb, 1e-6);

        // 触发后台曲目响度数据更新并验证 PendingRefreshTask 暴露且刷新生效
        rgService.TrackData[track.FilePath] = updatedData;
        rgService.RaiseTrackDataUpdated(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { track.FilePath });
        var pendingTask = bridge.PendingRefreshTask;
        Assert.NotNull(pendingTask);
        await pendingTask;
        DrainQueued(sync);

        var afterRefresh = chain.Gapless.SnapshotActiveReplayGainSlot();
        Assert.Equal(ReplayGainDataSource.LocalCache, afterRefresh.Resolution.ActiveDataSource);
        Assert.Equal(-9.0, afterRefresh.Resolution.AppliedGainDb, 1e-6);
        Assert.Equal(ReplayGainDataSource.LocalCache, lastReported!.Resolution.ActiveDataSource);
        Assert.Equal(-9.0, lastReported.Resolution.AppliedGainDb, 1e-6);
    }

    [Fact]
    public async Task PlaybackReplayGainBridge_Dispose_UnsubscribesFromReplayGainServiceEvents()
    {
        var track = TrackFor(@"C:\music\dispose.flac");
        var initialData = new ReplayGainTrackData(-4.0, 0.9, null, null, ReplayGainDataSource.FileTag);
        var updatedData = new ReplayGainTrackData(-10.0, 0.7, null, null, ReplayGainDataSource.LocalCache);
        var offConfig = ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);
        var trackConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var rgService = new StubReplayGainService(offConfig);
        rgService.TrackData[track.FilePath] = initialData;

        using var sync = new QueuedSynchronizationContext();
        using var source = new FakeAudioSource(TimeSpan.FromSeconds(5), new float[1024]);
        using var chain = BuildMinimalChain(track, source, offConfig, initialData);
        var bridge = new PlaybackReplayGainBridge(
            rgService,
            sync,
            () => chain,
            () => false,
            (_, _) => chain);

        Assert.Equal(1, rgService.ConfigChangedSubscriberCount);
        Assert.Equal(1, rgService.ActiveContextChangedSubscriberCount);
        Assert.Equal(1, rgService.NextContextChangedSubscriberCount);
        Assert.Equal(1, rgService.TrackDataUpdatedSubscriberCount);

        bridge.Dispose();
        bridge.Dispose(); // 验证幂等

        Assert.Equal(0, rgService.ConfigChangedSubscriberCount);
        Assert.Equal(0, rgService.ActiveContextChangedSubscriberCount);
        Assert.Equal(0, rgService.NextContextChangedSubscriberCount);
        Assert.Equal(0, rgService.TrackDataUpdatedSubscriberCount);

        var reportedAfterDispose = 0;
        rgService.ActivePlaybackStateChanged += _ => reportedAfterDispose++;
        rgService.UpdateConfig(trackConfig);
        rgService.NotifyActiveContextChanged(true);
        rgService.UpdateNextPlaybackContext(track.FilePath, true);
        rgService.TrackData[track.FilePath] = updatedData;
        rgService.RaiseTrackDataUpdated(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { track.FilePath });
        await bridge.PendingRefreshTask;
        DrainQueued(sync);

        Assert.Equal(0, reportedAfterDispose);
        Assert.Equal(ReplayGainResolution.Disabled.ActiveDataSource,
            chain.Gapless.SnapshotActiveReplayGainSlot().Resolution.ActiveDataSource);
    }

    private static PlaybackChain BuildMinimalChain(
        Track track,
        IAudioSource source,
        ReplayGainConfig initialConfig,
        ReplayGainTrackData initialData)
    {
        var gapless = new GaplessSampleProvider(
            track,
            source,
            initialReplayGainConfig: initialConfig,
            initialTrackData: initialData,
            initialPreferAlbumGain: false,
            initialReplayGainConfigVersion: 1);
        var eq = new EqualizerSampleProvider(gapless, new EqualizerConfig());
        var aggregator = new SampleAggregator(eq, new SpectrumConfig());
        var volume = new NAudio.Wave.SampleProviders.VolumeSampleProvider(aggregator);
        return new PlaybackChain
        {
            Gapless = gapless,
            Equalizer = eq,
            Aggregator = aggregator,
            Volume = volume,
            Output = null
        };
    }

    private sealed class StubReplayGainService(ReplayGainConfig initialConfig) : IReplayGainService
    {
        private ReplayGainConfig _config = initialConfig;
        private ReplayGainPlaybackSnapshot _currentState = ReplayGainPlaybackSnapshot.Empty;
        private Action<ReplayGainConfig>? _configChanged;
        private Action<bool>? _activeContextChanged;
        private Action<string, bool>? _nextContextChanged;
        private Action<IReadOnlySet<string>>? _trackDataUpdated;

        public Dictionary<string, ReplayGainTrackData> TrackData { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int ConfigChangedSubscriberCount => _configChanged?.GetInvocationList().Length ?? 0;
        public int ActiveContextChangedSubscriberCount => _activeContextChanged?.GetInvocationList().Length ?? 0;
        public int NextContextChangedSubscriberCount => _nextContextChanged?.GetInvocationList().Length ?? 0;
        public int TrackDataUpdatedSubscriberCount => _trackDataUpdated?.GetInvocationList().Length ?? 0;

        public ReplayGainConfig Config => Volatile.Read(ref _config);
        public ReplayGainScanSnapshot ScanSnapshot => ReplayGainScanSnapshot.Idle();
        public ReplayGainPlaybackSnapshot CurrentPlaybackState => Volatile.Read(ref _currentState);
        public int CachedTrackCount => TrackData.Count;

        public event Action<ReplayGainConfig>? ConfigChanged
        {
            add => _configChanged += value;
            remove => _configChanged -= value;
        }

        public event Action<bool>? ActiveContextChanged
        {
            add => _activeContextChanged += value;
            remove => _activeContextChanged -= value;
        }

        public event Action<string, bool>? NextContextChanged
        {
            add => _nextContextChanged += value;
            remove => _nextContextChanged -= value;
        }

        public event Action<ReplayGainPlaybackSnapshot>? ActivePlaybackStateChanged;

        public event Action<IReadOnlySet<string>>? TrackDataUpdated
        {
            add => _trackDataUpdated += value;
            remove => _trackDataUpdated -= value;
        }

        public event Action<ReplayGainScanSnapshot>? ScanStateChanged
        {
            add { }
            remove { }
        }

        public void UpdateConfig(ReplayGainConfig config)
        {
            Volatile.Write(ref _config, config);
            _configChanged?.Invoke(config);
        }

        public Task EnsureCacheLoadedAsync(CancellationToken ct = default) => Task.CompletedTask;

        public ReplayGainTrackData ResolveTrackData(string filePath) =>
            TrackData.TryGetValue(filePath, out var data) ? data : ReplayGainTrackData.Empty;

        public void StageActivePlaybackContext(string filePath, bool preferAlbumGain) { }
        public bool ConsumeActivePlaybackContext(string filePath) => false;
        public void StageNextPlaybackContext(string filePath, bool preferAlbumGain) { }
        public bool ConsumeNextPlaybackContext(string filePath) => false;

        public void NotifyActiveContextChanged(bool preferAlbumGain) => _activeContextChanged?.Invoke(preferAlbumGain);

        public void UpdateNextPlaybackContext(string filePath, bool preferAlbumGain) =>
            _nextContextChanged?.Invoke(filePath, preferAlbumGain);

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

        public void RaiseTrackDataUpdated(IReadOnlySet<string> updatedPaths) =>
            _trackDataUpdated?.Invoke(updatedPaths);

        public void EnqueueScan(ReplayGainScanRequest request) { }
        public void CancelScan() { }
        public Task ClearCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CleanupAsync() => Task.CompletedTask;
        public void Dispose() { }
    }
}
