using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class GaplessNextTrackPreparerTests
{
    private static Track TrackFor(string path, double seconds = 5) =>
        new(path, Path.GetFileName(path), "Artist", "Album", null, null, null, null, TimeSpan.FromSeconds(seconds), null);

    private static PlaybackChain BuildChain(
        Track track,
        ReplayGainConfigSnapshot? initialRgSnapshot = null,
        int sampleRate = 48000,
        int channels = 2)
    {
        var factory = new PlaybackChainFactory(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(track.Duration, sampleRate, channels)),
            new FakeAudioOutputFactory(() => new FakeWavePlayer()),
            (_, _, _, _) => { },
            (_, _) => { },
            (_, _) => { });
        var config = new ChainBuildConfig(
            0.5f,
            new EqualizerConfig(),
            new SpectrumConfig { Enabled = false },
            initialRgSnapshot ?? new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true)));
        return factory.BuildChain(
            track,
            initialPosition: null,
            attachOutput: false,
            allowHeadlessOnOutputUnavailable: true,
            config,
            out _);
    }

    [Fact]
    public async Task PrepareAsync_IncompatibleFormat_DisposesCandidateAndClearsCurrentVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        using var chain = BuildChain(TrackFor(@"C:\music\a.flac"), sampleRate: 48000, channels: 2);
        var nextTrack = TrackFor(@"C:\music\b.flac");
        var candidate = new FakeAudioSource(TimeSpan.FromSeconds(5), sampleRate: 44100, channels: 2);

        var cleared = new List<(PlaybackChain Chain, long Version)>();
        int resolveCalls = 0;
        int tryArmCalls = 0;

        var preparer = new GaplessNextTrackPreparer(
            new FakeAudioSourceFactory(_ => candidate),
            _ =>
            {
                Interlocked.Increment(ref resolveCalls);
                return ReplayGainTrackData.Empty;
            },
            () => new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true)),
            (targetChain, version) => cleared.Add((targetChain, version)),
            (PlaybackChain _, Track _, IAudioSource _, bool _, long _, ReplayGainTrackData _, out ReplayGainConfigSnapshot? snapshot) =>
            {
                Interlocked.Increment(ref tryArmCalls);
                snapshot = null;
                return false;
            });

        var task = preparer.PrepareAsync(chain, nextTrack, preferAlbumGain: true, version: 7);
        Assert.Same(task, preparer.PendingTask);
        await task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(1, candidate.DisposeCount);
        Assert.Equal([(chain, 7L)], cleared);
        Assert.Equal(0, resolveCalls);
        Assert.Equal(0, tryArmCalls);
    }

    [Fact]
    public async Task PrepareAsync_SourceFactoryThrows_ClearsCurrentVersionWithoutPropagating()
    {
        var ct = TestContext.Current.CancellationToken;
        using var chain = BuildChain(TrackFor(@"C:\music\a.flac"));
        var nextTrack = TrackFor(@"C:\music\b.flac");

        var cleared = new List<(PlaybackChain Chain, long Version)>();
        int tryArmCalls = 0;

        var preparer = new GaplessNextTrackPreparer(
            new FakeAudioSourceFactory(_ => throw new InvalidOperationException("decode failed")),
            _ => ReplayGainTrackData.Empty,
            () => new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true)),
            (targetChain, version) => cleared.Add((targetChain, version)),
            (PlaybackChain _, Track _, IAudioSource _, bool _, long _, ReplayGainTrackData _, out ReplayGainConfigSnapshot? snapshot) =>
            {
                Interlocked.Increment(ref tryArmCalls);
                snapshot = null;
                return false;
            });

        var task = preparer.PrepareAsync(chain, nextTrack, preferAlbumGain: false, version: 9);
        Assert.Same(task, preparer.PendingTask);
        await task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal([(chain, 9L)], cleared);
        Assert.Equal(0, tryArmCalls);
    }

    [Fact]
    public async Task PrepareAsync_WhenHostDeclinesArming_DisposesCandidateWithoutClearing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var chain = BuildChain(TrackFor(@"C:\music\a.flac"));
        var nextTrack = TrackFor(@"C:\music\b.flac");
        var candidate = new FakeAudioSource(TimeSpan.FromSeconds(5), sampleRate: 48000, channels: 2);
        var expectedRgData = new ReplayGainTrackData(-4.5, 0.9, null, null, ReplayGainDataSource.FileTag);

        var cleared = new List<(PlaybackChain Chain, long Version)>();
        int tryArmCalls = 0;
        int ensureLatestCalls = 0;
        ReplayGainTrackData? receivedRgData = null;

        var preparer = new GaplessNextTrackPreparer(
            new FakeAudioSourceFactory(_ => candidate),
            _ => expectedRgData,
            () =>
            {
                Interlocked.Increment(ref ensureLatestCalls);
                return new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true));
            },
            (targetChain, version) => cleared.Add((targetChain, version)),
            (PlaybackChain _, Track _, IAudioSource _, bool _, long _, ReplayGainTrackData rgData, out ReplayGainConfigSnapshot? snapshot) =>
            {
                Interlocked.Increment(ref tryArmCalls);
                receivedRgData = rgData;
                snapshot = null;
                return false;
            });

        var task = preparer.PrepareAsync(chain, nextTrack, preferAlbumGain: true, version: 11);
        Assert.Same(task, preparer.PendingTask);
        await task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(1, tryArmCalls);
        Assert.Equal(expectedRgData, receivedRgData);
        Assert.Equal(1, candidate.DisposeCount);
        Assert.Empty(cleared);
        Assert.Equal(0, ensureLatestCalls);
        Assert.Null(chain.Gapless.SnapshotSlotFilePaths().NextFilePath);
    }

    [Fact]
    public async Task PrepareAsync_WhenReplayGainConfigAdvancesDuringArm_PushesLatestConfigAndTracksPendingTask()
    {
        var ct = TestContext.Current.CancellationToken;
        var snapshotV1 = new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, false));
        var snapshotV2 = new ReplayGainConfigSnapshot(2, ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, false));
        using var chain = BuildChain(TrackFor(@"C:\music\a.flac"), snapshotV1);
        var nextTrack = TrackFor(@"C:\music\b.flac");
        var candidate = new FakeAudioSource(TimeSpan.FromSeconds(5), sampleRate: 48000, channels: 2);
        var nextRgData = new ReplayGainTrackData(-6.0, null, null, null, ReplayGainDataSource.FileTag);

        var cleared = new List<(PlaybackChain Chain, long Version)>();
        var preparer = new GaplessNextTrackPreparer(
            new FakeAudioSourceFactory(_ => candidate),
            _ => nextRgData,
            () => snapshotV2,
            (targetChain, version) => cleared.Add((targetChain, version)),
            (PlaybackChain targetChain, Track track, IAudioSource source, bool preferAlbumGain, long version, ReplayGainTrackData rgData, out ReplayGainConfigSnapshot? armedSnapshot) =>
            {
                armedSnapshot = snapshotV1;
                return targetChain.Gapless.TryArmNext(
                    track,
                    source,
                    version,
                    snapshotV1.Config,
                    rgData,
                    preferAlbumGain,
                    snapshotV1.Version);
            });

        var task = preparer.PrepareAsync(chain, nextTrack, preferAlbumGain: false, version: 12);
        Assert.Same(task, preparer.PendingTask);
        await task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(0, candidate.DisposeCount);
        Assert.Empty(cleared);
        Assert.Equal(nextTrack.FilePath, chain.Gapless.SnapshotSlotFilePaths().NextFilePath);

        var activeRg = chain.Gapless.SnapshotActiveReplayGainState();
        Assert.True(activeRg.Resolution.IsEnabled);
        Assert.Equal(ReplayGainMode.Track, activeRg.Resolution.EffectiveMode);
    }
}
