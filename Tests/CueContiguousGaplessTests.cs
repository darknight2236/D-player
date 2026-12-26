using System.Runtime.InteropServices;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Audio;
using DPlayer.Services.Cue;
using DPlayer.Services.ReplayGain;
using DPlayer.Tests.TestSupport;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Xunit;

namespace DPlayer.Tests;

public sealed class CueContiguousGaplessTests : IDisposable
{
    private const int SampleRate = 44100;
    private const int Channels = 2;
    private readonly string _tempRoot;

    public CueContiguousGaplessTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p42-t3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        CueSheetCache.Default.Clear();
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void GaplessSampleProvider_ContiguousThreeTracks_SingleOpenZeroSeeksBitExactPcmAndSample0ReplayGain()
    {
        const int trackFrames = SampleRate; // 1.0 s = 75 CUE frames
        var expected = BuildRampSamples(trackFrames * 3, Channels);

        // Subcase 1: ReplayGain Off -> bit-for-bit identical PCM in a single Read spanning all 3 tracks
        {
            var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
            var t1Source = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
            var handle = t1Source.SharedHandle;
            var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
            var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));
            var t3 = MakeTrack(@"C:\cue\album.cue|03", TimeSpan.FromSeconds(1));

            var transitioned = new List<Track>();
            GaplessSampleProvider? provider = null;
            provider = new GaplessSampleProvider(t1, t1Source, next =>
            {
                transitioned.Add(next);
                if (next.FilePath == t2.FilePath)
                    Assert.True(provider!.TryArmContiguousNext(t3, handle, trackFrames * 2L, null));
            });

            spy.ForbidSeeks = true;
            Assert.True(provider.TryArmContiguousNext(t2, handle, trackFrames, trackFrames * 2L));

            var buffer = new float[expected.Length];
            int read = provider.Read(buffer);

            Assert.Equal(expected.Length, read);
            Assert.Equal(0, spy.SeekCount);
            Assert.Equal([t2.FilePath, t3.FilePath], transitioned.Select(t => t.FilePath).ToArray());
            for (int i = 0; i < expected.Length; i++)
                Assert.Equal(BitConverter.SingleToInt32Bits(expected[i]), BitConverter.SingleToInt32Bits(buffer[i]));

            Assert.Equal(0, provider.Read(new float[16]));
            Assert.Equal(0, spy.DisposeCount);

            provider.Dispose();
            Assert.True(spy.DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(1, spy.DisposeCount);
        }

        // Subcase 2: ReplayGain On -> distinct per-track linear gains switch at exact sample 0 of T2 and T3
        {
            var rgConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
            var data1 = new ReplayGainTrackData(-6.0, 0.5, null, null, ReplayGainDataSource.FileTag);
            var data2 = new ReplayGainTrackData(-3.0, 0.5, null, null, ReplayGainDataSource.FileTag);
            var data3 = new ReplayGainTrackData(-9.0, 0.5, null, null, ReplayGainDataSource.FileTag);
            var gain1 = ReplayGainCalculator.Compute(rgConfig, data1, false).LinearGain;
            var gain2 = ReplayGainCalculator.Compute(rgConfig, data2, false).LinearGain;
            var gain3 = ReplayGainCalculator.Compute(rgConfig, data3, false).LinearGain;

            var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
            var t1Source = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
            var handle = t1Source.SharedHandle;
            var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
            var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));
            var t3 = MakeTrack(@"C:\cue\album.cue|03", TimeSpan.FromSeconds(1));

            GaplessSampleProvider? provider = null;
            provider = new GaplessSampleProvider(
                t1,
                t1Source,
                next =>
                {
                    if (next.FilePath == t2.FilePath)
                    {
                        Assert.True(provider!.TryArmContiguousNext(
                            t3, handle, trackFrames * 2L, null, version: 2,
                            rgConfig, data3, candidatePreferAlbumGain: false, replayGainConfigVersion: 1));
                    }
                },
                initialReplayGainConfig: rgConfig,
                initialTrackData: data1,
                initialReplayGainConfigVersion: 1);

            spy.ForbidSeeks = true;
            Assert.True(provider.TryArmContiguousNext(
                t2, handle, trackFrames, trackFrames * 2L, version: 1,
                rgConfig, data2, candidatePreferAlbumGain: false, replayGainConfigVersion: 1));

            var actual = new float[expected.Length];
            int total = 0;
            var chunk = new float[1024];
            int read;
            while ((read = provider.Read(chunk)) > 0)
            {
                chunk.AsSpan(0, read).CopyTo(actual.AsSpan(total));
                total += read;
            }

            Assert.Equal(expected.Length, total);
            Assert.Equal(0, spy.SeekCount);

            int trackSamples = trackFrames * Channels;
            for (int i = 0; i < trackSamples; i++)
                Assert.Equal(expected[i] * gain1, actual[i], 1e-5f);
            for (int i = trackSamples; i < trackSamples * 2; i++)
                Assert.Equal(expected[i] * gain2, actual[i], 1e-5f);
            for (int i = trackSamples * 2; i < trackSamples * 3; i++)
                Assert.Equal(expected[i] * gain3, actual[i], 1e-5f);

            provider.Dispose();
            Assert.True(spy.DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(1, spy.DisposeCount);
        }
    }

    [Fact]
    public async Task NAudioPlaybackService_ContiguousThreeCueTracks_SingleFactoryOpenZeroSeeksAndOrderedEvents()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 3, Channels);
        var (cuePath, wavPath) = CreateThreeTrackCueFixture();

        var t1 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 1), TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 2), TimeSpan.FromSeconds(1));
        var t3 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 3), TimeSpan.FromSeconds(1));

        var rgConfig = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var data1 = new ReplayGainTrackData(-6.0, 0.5, null, null, ReplayGainDataSource.FileTag);
        var data2 = new ReplayGainTrackData(-2.0, 0.5, null, null, ReplayGainDataSource.FileTag);
        var data3 = new ReplayGainTrackData(-8.0, 0.5, null, null, ReplayGainDataSource.FileTag);
        var rgService = new StubReplayGainService(rgConfig);
        rgService.TrackData[t1.FilePath] = data1;
        rgService.TrackData[t2.FilePath] = data2;
        rgService.TrackData[t3.FilePath] = data3;

        var gain1 = ReplayGainCalculator.Compute(rgConfig, data1, false).LinearGain;
        var gain2 = ReplayGainCalculator.Compute(rgConfig, data2, false).LinearGain;
        var gain3 = ReplayGainCalculator.Compute(rgConfig, data3, false).LinearGain;

        var factory = new CountingCueSourceFactory(expected, wavPath, SampleRate, Channels, forbidSeeksAfterOpen: true);
        var output = new FakeWavePlayer();

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(factory, new FakeAudioOutputFactory(() => output), sync, rgService);
        service.Volume = 1.0f;

        var events = new List<string>();
        int trackEndedCount = 0;
        service.TrackChanged += t => events.Add($"Track:{t?.FilePath}");
        service.DurationChanged += d => events.Add($"Duration:{d.TotalSeconds:0.##}");
        service.GaplessTransitioned += t => events.Add($"Gapless:{t.FilePath}");
        service.TrackEnded += () => trackEndedCount++;

        await service.LoadAsync(t1);
        service.Play();
        await service.SetNextTrackAsync(t2);
        DrainQueued(sync);
        events.Clear();

        Assert.Equal(1, factory.CreateCount);
        var trackSamples = trackFrames * Channels;

        // Read Track 01 + first 200 samples of Track 02
        var part1 = PullFloats(output, trackSamples + 200);
        DrainQueued(sync);

        Assert.Equal(
            [
                "Duration:1",
                $"Track:{t2.FilePath}",
                $"Gapless:{t2.FilePath}"
            ],
            events);
        Assert.Equal(t2.FilePath, rgService.CurrentPlaybackState.FilePath);
        Assert.Equal(-2.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);

        events.Clear();
        await service.SetNextTrackAsync(t3);
        Assert.Equal(1, factory.CreateCount);

        // Read remaining Track 02 + all of Track 03
        var part2 = PullFloats(output, (trackSamples - 200) + trackSamples);
        DrainQueued(sync);

        Assert.Equal(
            [
                "Duration:1",
                $"Track:{t3.FilePath}",
                $"Gapless:{t3.FilePath}"
            ],
            events);
        Assert.Equal(t3.FilePath, rgService.CurrentPlaybackState.FilePath);
        Assert.Equal(-8.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);
        Assert.Equal(0, trackEndedCount);
        Assert.Equal(1, factory.CreateCount);
        Assert.Equal(0, factory.CreatedSources[0].SeekCount);

        var combined = part1.Concat(part2).ToArray();
        Assert.Equal(expected.Length, combined.Length);
        for (int i = 0; i < trackSamples; i++)
            Assert.Equal(expected[i] * gain1, combined[i], 1e-5f);
        for (int i = trackSamples; i < trackSamples * 2; i++)
            Assert.Equal(expected[i] * gain2, combined[i], 1e-5f);
        for (int i = trackSamples * 2; i < trackSamples * 3; i++)
            Assert.Equal(expected[i] * gain3, combined[i], 1e-5f);

        Assert.Empty(PullFloats(output, 16));
        Assert.Equal(0, factory.CreatedSources[0].DisposeCount);
        service.Unload();
        Assert.True(factory.CreatedSources[0].DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, factory.CreatedSources[0].DisposeCount);
    }

    [Fact]
    public void GaplessSampleProvider_TrySeek_DropsContiguousHandoffWithoutDisposingActiveHandle()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
        var t1Source = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
        var handle = t1Source.SharedHandle;
        var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));

        var transitioned = new List<Track>();
        using var provider = new GaplessSampleProvider(t1, t1Source, next => transitioned.Add(next));

        Assert.True(provider.TryArmContiguousNext(t2, handle, trackFrames, null));

        var seeked = provider.TrySeek(TimeSpan.FromSeconds(0.5));
        Assert.Equal(0.5, seeked.TotalSeconds, precision: 3);
        Assert.Equal(0, spy.DisposeCount);

        var remaining = ReadAllSamples(provider, 2048);
        Assert.Equal((trackFrames / 2) * Channels, remaining.Length);
        Assert.Empty(transitioned);
        Assert.Equal(0, spy.DisposeCount);
        Assert.Equal(t1.FilePath, provider.ActiveTrack.FilePath);
    }

    [Fact]
    public async Task NAudioPlaybackService_NonContiguousSkip_AndRepeatOne_ReplaceHandoffWithoutDisposingTrack01Handle()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 3, Channels);
        var (cuePath, wavPath) = CreateThreeTrackCueFixture();

        var t1 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 1), TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 2), TimeSpan.FromSeconds(1));
        var t3 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 3), TimeSpan.FromSeconds(1));
        var trackSamples = trackFrames * Channels;

        // Subcase A: Track 01 -> arm contiguous Track 02 -> switch next to non-contiguous Track 03
        {
            var factory = new CountingCueSourceFactory(expected, wavPath, SampleRate, Channels, forbidSeeksAfterOpen: false);
            var output = new FakeWavePlayer();
            using var sync = new QueuedSynchronizationContext();
            using var service = new NAudioPlaybackService(factory, new FakeAudioOutputFactory(() => output), sync);
            service.Volume = 1.0f;

            await service.LoadAsync(t1);
            service.Play();
            await service.SetNextTrackAsync(t2);
            Assert.Equal(1, factory.CreateCount);

            await service.SetNextTrackAsync(t3);
            Assert.Equal(2, factory.CreateCount); // Independent SlicedAudioSource opened for T3
            Assert.Equal(0, factory.CreatedSources[0].DisposeCount);

            var pcm = PullFloats(output, trackSamples * 2);
            DrainQueued(sync);

            Assert.Equal(trackSamples * 2, pcm.Length);
            Assert.Equal(t3.FilePath, service.CurrentTrack?.FilePath);
            for (int i = 0; i < trackSamples; i++)
                Assert.Equal(expected[i], pcm[i]);
            for (int i = 0; i < trackSamples; i++)
                Assert.Equal(expected[trackSamples * 2 + i], pcm[trackSamples + i]);

            Assert.True(factory.CreatedSources[0].DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(1, factory.CreatedSources[0].DisposeCount);
            Assert.Equal(0, factory.CreatedSources[1].DisposeCount);
        }

        // Subcase B: Track 01 -> arm contiguous Track 02 -> Repeat-One (SetNextTrackAsync(t1))
        {
            var factory = new CountingCueSourceFactory(expected, wavPath, SampleRate, Channels, forbidSeeksAfterOpen: false);
            var output = new FakeWavePlayer();
            using var sync = new QueuedSynchronizationContext();
            using var service = new NAudioPlaybackService(factory, new FakeAudioOutputFactory(() => output), sync);
            service.Volume = 1.0f;

            await service.LoadAsync(t1);
            service.Play();
            await service.SetNextTrackAsync(t2);
            Assert.Equal(1, factory.CreateCount);

            await service.SetNextTrackAsync(t1);
            Assert.Equal(2, factory.CreateCount); // Independent SlicedAudioSource opened for Repeat-One T1
            Assert.Equal(0, factory.CreatedSources[0].DisposeCount);

            var pcm = PullFloats(output, trackSamples * 2);
            DrainQueued(sync);

            Assert.Equal(trackSamples * 2, pcm.Length);
            Assert.Equal(t1.FilePath, service.CurrentTrack?.FilePath);
            for (int i = 0; i < trackSamples; i++)
            {
                Assert.Equal(expected[i], pcm[i]);
                Assert.Equal(expected[i], pcm[trackSamples + i]);
            }

            Assert.True(factory.CreatedSources[0].DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(1, factory.CreatedSources[0].DisposeCount);
            Assert.Equal(0, factory.CreatedSources[1].DisposeCount);
        }
    }

    [Fact]
    public void GaplessSampleProvider_StaleExpectedHandle_RejectedOnAudioThreadWithoutThrowOrLeak()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        var spyActive = new SeekRejectingAudioSource(expected, SampleRate, Channels);
        var spyStale = new SeekRejectingAudioSource(expected, SampleRate, Channels);
        var activeSlice = new SlicedAudioSource(spyActive, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
        using var staleHandle = new SharedAudioSourceHandle(spyStale);

        var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));
        var transitioned = new List<Track>();

        var provider = new GaplessSampleProvider(t1, activeSlice, next => transitioned.Add(next));
        Assert.True(provider.TryArmContiguousNext(t2, staleHandle, trackFrames, null));

        var actual = ReadAllSamples(provider, 4096);
        Assert.Equal(trackFrames * Channels, actual.Length);
        Assert.Empty(transitioned);
        Assert.Equal(t1.FilePath, provider.ActiveTrack.FilePath);
        Assert.Equal(0, spyActive.DisposeCount);
        Assert.Equal(0, spyStale.DisposeCount);

        provider.Dispose();
        Assert.Equal(1, spyActive.DisposeCount);
        Assert.Equal(0, spyStale.DisposeCount);
    }

    [Fact]
    public void GaplessSampleProvider_DisposeMidPlayback_DisposesPhysicalSourceExactlyOnce()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);

        // Dispose during Track 01 with Track 02 contiguous handoff armed
        {
            var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
            var t1Slice = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
            var provider = new GaplessSampleProvider(MakeTrack(@"C:\cue\album.cue|01"), t1Slice);
            Assert.True(provider.TryArmContiguousNext(MakeTrack(@"C:\cue\album.cue|02"), t1Slice.SharedHandle, trackFrames, null));

            var buf = new float[2048];
            Assert.Equal(buf.Length, provider.Read(buf));

            provider.Dispose();
            provider.Dispose();
            Assert.Equal(1, spy.DisposeCount);
        }

        // Dispose during Track 02 after contiguous Track 01 -> Track 02 handoff
        {
            var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
            var t1Slice = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
            var provider = new GaplessSampleProvider(MakeTrack(@"C:\cue\album.cue|01"), t1Slice);
            Assert.True(provider.TryArmContiguousNext(MakeTrack(@"C:\cue\album.cue|02"), t1Slice.SharedHandle, trackFrames, null));

            var buf = new float[trackFrames * Channels + 1024];
            Assert.Equal(buf.Length, provider.Read(buf));
            Assert.Equal(0, spy.DisposeCount);

            provider.Dispose();
            provider.Dispose();
            Assert.True(spy.DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(1, spy.DisposeCount);
        }
    }

    [Fact]
    public async Task NAudioPlaybackService_ActivatorConstructor_LoadsRealCueTrackViaCompositeAudioSourceFactory()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        var (cuePath, wavPath) = CreateThreeTrackCueFixture();
        WriteWavFloat32(wavPath, SampleRate, Channels, expected);

        var t1 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 1), TimeSpan.FromSeconds(1));
        var output = new FakeWavePlayer();

        using var service = new NAudioPlaybackService(new FakeAudioOutputFactory(() => output));
        await service.LoadAsync(t1);

        Assert.Equal(t1.FilePath, service.CurrentTrack?.FilePath);
        Assert.Equal(TimeSpan.FromSeconds(1), service.Duration);
    }

    [Fact]
    public async Task PlaybackReplayGainBridge_TrackDataUpdated_NormalizesCueVirtualPaths()
    {
        var (cuePath, wavPath) = CreateThreeTrackCueFixture();
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        var t1 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 1), TimeSpan.FromSeconds(1));

        var config = ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, true);
        var updatedData = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.LocalCache);
        var rgService = new StubReplayGainService(config);
        rgService.TrackData[t1.FilePath] = ReplayGainTrackData.Empty;

        var factory = new CountingCueSourceFactory(expected, wavPath, SampleRate, Channels, forbidSeeksAfterOpen: false);
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(factory, new FakeAudioOutputFactory(() => output), sync, rgService);

        await service.LoadAsync(t1);
        DrainQueued(sync);

        rgService.TrackData[t1.FilePath] = updatedData;
        var upperUnpadded = $"{cuePath.ToUpperInvariant()}|1";
        rgService.RaiseTrackDataUpdated(new HashSet<string>(StringComparer.Ordinal) { upperUnpadded });

        await service.PendingReplayGainRefreshTask;
        DrainQueued(sync);

        Assert.Equal(ReplayGainDataSource.LocalCache, rgService.CurrentPlaybackState.Resolution.ActiveDataSource);
        Assert.Equal(-6.0, rgService.CurrentPlaybackState.Resolution.AppliedGainDb, 1e-6);
        Assert.Equal(1, factory.CreateCount);
    }

    [Fact]
    public void GaplessSlot_SealedAfterContiguousPromotion_RejectsLateSeekWithoutDisturbingTrack02()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
        var t1Slice = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
        var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));
        var gainState = GaplessSlot.CreateGainState(null, null, false, 0);

        using var t1Slot = new GaplessSlot(t1, t1Slice, t1Slice.ToSampleProvider(), version: 0, transitionSeq: 0, gainState);
        var t1Samples = new float[trackFrames * Channels];
        Assert.Equal(t1Samples.Length, t1Slice.ToSampleProvider().Read(t1Samples));
        Assert.True(t1Slice.IsAtSliceEnd);

        spy.ForbidSeeks = true;
        Assert.True(t1Slot.TrySealForContiguousHandoff());
        var handoff = GaplessSlot.CreateContiguousHandoff(t2, t1Slice.SharedHandle, trackFrames, null, version: 1, gainState);
        using var t2Slot = handoff.PromoteContiguousFromSealedActive(t1Slot, isActiveCurrent: true);
        Assert.NotNull(t2Slot);

        // Window A: promoted Track 01 slot is permanently sealed so a late TrySeek cannot disturb the shared handle
        Assert.True(t1Slot.IsSealedForContiguousHandoff);
        Assert.False(t1Slot.TryBeginSeek());
        Assert.Equal(0, spy.SeekCount);

        var t2Samples = new float[trackFrames * Channels];
        Assert.Equal(t2Samples.Length, t2Slot!.SampleProvider!.Read(t2Samples));
        for (int i = 0; i < t2Samples.Length; i++)
            Assert.Equal(expected[trackFrames * Channels + i], t2Samples[i]);
        Assert.Equal(0, spy.SeekCount);
    }

    [Fact]
    public async Task GaplessSampleProvider_SeekInProgress_BlocksPrematurePromotionAndReportsAbortedHandoff()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        using var seekEntered = new ManualResetEventSlim(false);
        using var allowSeekFinish = new ManualResetEventSlim(false);

        var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels)
        {
            OnSeek = () =>
            {
                seekEntered.Set();
                Assert.True(allowSeekFinish.Wait(TimeSpan.FromSeconds(5)));
            }
        };
        var t1Slice = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
        var handle = t1Slice.SharedHandle;
        var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));
        var transitioned = new List<Track>();

        using var provider = new GaplessSampleProvider(t1, t1Slice, next => transitioned.Add(next));
        var t1All = new float[trackFrames * Channels];
        Assert.Equal(t1All.Length, provider.Read(t1All));
        Assert.True(t1Slice.IsAtSliceEnd);

        // Window B: TrySeek enters CurrentTime setter while _relativeFramesRead is still at slice end
        var seekTask = Task.Run(() =>
        {
            var pos = provider.TrySeek(TimeSpan.FromSeconds(0.5), out bool cleared);
            return (pos, cleared);
        }, TestContext.Current.CancellationToken);

        Assert.True(seekEntered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        // Arm Track 02 and pull on audio thread while seek is still in progress: must NOT promote prematurely
        Assert.True(provider.TryArmContiguousNext(t2, handle, trackFrames, null));
        var probe = new float[128];
        Assert.Equal(0, provider.Read(probe));
        Assert.Empty(transitioned);
        Assert.Equal(t1.FilePath, provider.ActiveTrack.FilePath);
        Assert.Equal(0, spy.DisposeCount);

        allowSeekFinish.Set();
        var (seekPos, clearedContiguousNext) = await seekTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0.5, seekPos.TotalSeconds, precision: 3);
        Assert.True(clearedContiguousNext);
        // Peek-then-seal leaves Track 02 intact instead of silently dropping it during seek
        Assert.Equal(t2.FilePath, provider.SnapshotSlotFilePaths().NextFilePath);

        // After seek finishes, reading returns the second half of Track 01 first, then transitions cleanly to Track 02
        var remaining = ReadAllSamples(provider, 2048);
        Assert.Equal((trackFrames / 2) * Channels + trackFrames * Channels, remaining.Length);
        Assert.Equal([t2.FilePath], transitioned.Select(t => t.FilePath).ToArray());
        for (int i = 0; i < remaining.Length; i++)
            Assert.Equal(expected[(trackFrames / 2) * Channels + i], remaining[i]);
    }

    [Fact]
    public async Task GaplessSampleProvider_SeekAtSliceEndWithContiguousSlotArmed_NeverSilentlyDropsHandoff()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 2, Channels);
        var t1 = MakeTrack(@"C:\cue\album.cue|01", TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(@"C:\cue\album.cue|02", TimeSpan.FromSeconds(1));

        // Deterministic case: Track 01 already at EOF with Track 02 armed; TrySeek must report clearedContiguousNext = true
        {
            var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
            var t1Slice = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
            using var provider = new GaplessSampleProvider(t1, t1Slice);
            Assert.Equal(trackFrames * Channels, provider.Read(new float[trackFrames * Channels]));
            Assert.True(t1Slice.IsAtSliceEnd);
            Assert.True(provider.TryArmContiguousNext(t2, t1Slice.SharedHandle, trackFrames, null));

            var pos = provider.TrySeek(TimeSpan.FromSeconds(0.5), out bool cleared);
            Assert.Equal(0.5, pos.TotalSeconds, precision: 3);
            Assert.True(cleared);
            Assert.Null(provider.SnapshotSlotFilePaths().NextFilePath);
        }

        // Concurrent race across 200 iterations: either TrySeek reports cleared == true, or Track 02 remains armed, or it promoted cleanly
        for (int iter = 0; iter < 200; iter++)
        {
            var spy = new SeekRejectingAudioSource(expected, SampleRate, Channels);
            var t1Slice = new SlicedAudioSource(spy, @"C:\cue\album.wav", startCueFrames: 0, endCueFrames: 75);
            using var provider = new GaplessSampleProvider(t1, t1Slice);
            Assert.Equal(trackFrames * Channels, provider.Read(new float[trackFrames * Channels]));
            Assert.True(t1Slice.IsAtSliceEnd);
            Assert.True(provider.TryArmContiguousNext(t2, t1Slice.SharedHandle, trackFrames, null));

            using var startGate = new ManualResetEventSlim(false);
            var readTask = Task.Run(() =>
            {
                startGate.Wait();
                _ = provider.Read(new float[64]);
            }, TestContext.Current.CancellationToken);

            var seekTask = Task.Run(() =>
            {
                startGate.Wait();
                _ = provider.TrySeek(TimeSpan.FromSeconds(0.5), out bool cleared);
                return cleared;
            }, TestContext.Current.CancellationToken);

            startGate.Set();
            bool cleared = await seekTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await readTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            bool stillArmed = provider.SnapshotSlotFilePaths().NextFilePath == t2.FilePath;
            bool promoted = provider.ActiveTrack.FilePath == t2.FilePath;
            Assert.True(cleared || stillArmed || promoted,
                $"Iteration {iter}: contiguous handoff was silently dropped (cleared=false, next=null, active=T1).");
        }
    }

    [Fact]
    public async Task NAudioPlaybackService_SeekInsideCueTrack01_ReArmsContiguousTrack02WithSingleOpenAndZeroExtraSeeks()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 3, Channels);
        var (cuePath, wavPath) = CreateThreeTrackCueFixture();

        var t1 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 1), TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 2), TimeSpan.FromSeconds(1));
        var trackSamples = trackFrames * Channels;

        var factory = new CountingCueSourceFactory(expected, wavPath, SampleRate, Channels, forbidSeeksAfterOpen: false);
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(factory, new FakeAudioOutputFactory(() => output), sync);
        service.Volume = 1.0f;

        var gaplessEvents = new List<Track>();
        int trackEndedCount = 0;
        service.GaplessTransitioned += t => gaplessEvents.Add(t);
        service.TrackEnded += () => trackEndedCount++;

        await service.LoadAsync(t1);
        service.Play();
        await service.SetNextTrackAsync(t2);
        DrainQueued(sync);

        Assert.Equal(1, factory.CreateCount);
        Assert.Equal(trackSamples / 2, PullFloats(output, trackSamples / 2).Length);

        // Seek inside Track 01: must re-arm Track 02 contiguously without opening a second physical source
        service.Seek(TimeSpan.FromSeconds(0.25));
        await service.PendingNextTrackTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        DrainQueued(sync);

        Assert.Equal(1, factory.CreateCount);
        Assert.Equal(1, factory.CreatedSources[0].SeekCount);
        Assert.Equal(0, factory.CreatedSources[0].DisposeCount);

        var postSeekOffset = (trackFrames / 4) * Channels;
        var expectedTailAndNext = (trackSamples - postSeekOffset) + 200;
        var pcm = PullFloats(output, expectedTailAndNext);
        DrainQueued(sync);

        Assert.Equal(expectedTailAndNext, pcm.Length);
        var transitioned = Assert.Single(gaplessEvents);
        Assert.Equal(t2.FilePath, transitioned.FilePath);
        Assert.Equal(t2.FilePath, service.CurrentTrack?.FilePath);
        Assert.Equal(0, trackEndedCount);
        Assert.Equal(1, factory.CreateCount);
        Assert.Equal(1, factory.CreatedSources[0].SeekCount);

        for (int i = 0; i < pcm.Length; i++)
            Assert.Equal(expected[postSeekOffset + i], pcm[i]);
    }

    [Fact]
    public async Task GaplessSampleProvider_TryArmContiguousNext_DisposedExpectedHandle_ReturnsFalseAndPreparerFallsBack()
    {
        const int trackFrames = SampleRate;
        var expected = BuildRampSamples(trackFrames * 3, Channels);
        var (cuePath, wavPath) = CreateThreeTrackCueFixture();

        var t1 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 1), TimeSpan.FromSeconds(1));
        var t2 = MakeTrack(TrackLocator.FormatCueTrack(cuePath, 2), TimeSpan.FromSeconds(1));

        // Direct call with an already-disposed SharedAudioSourceHandle whose WaveFormat throws when disposed
        var disposedInner = new SeekRejectingAudioSource(expected, SampleRate, Channels)
        {
            ThrowOnDisposedWaveFormat = true
        };
        var disposedHandle = new SharedAudioSourceHandle(disposedInner);
        disposedHandle.Dispose();
        Assert.Equal(1, disposedInner.DisposeCount);

        var activeInner = new SeekRejectingAudioSource(expected, SampleRate, Channels);
        var activeSlice = new SlicedAudioSource(activeInner, wavPath, startCueFrames: 0, endCueFrames: 75);
        using var directProvider = new GaplessSampleProvider(t1, activeSlice);
        Assert.False(directProvider.TryArmContiguousNext(t2, disposedHandle, trackFrames, trackFrames * 2L));

        // GaplessNextTrackPreparer race: handle expires after TrySnapshotActiveSlice, before TryArmContiguousNext
        var raceInner = new SeekRejectingAudioSource(expected, SampleRate, Channels)
        {
            ThrowOnDisposedWaveFormat = true
        };
        var raceSlice = new SlicedAudioSource(raceInner, wavPath, startCueFrames: 0, endCueFrames: 75);
        var gapless = new GaplessSampleProvider(t1, raceSlice);
        using var chain = new PlaybackChain
        {
            Gapless = gapless,
            Equalizer = new EqualizerSampleProvider(gapless, new EqualizerConfig()),
            Aggregator = new SampleAggregator(gapless, new SpectrumConfig { Enabled = false }),
            Volume = new VolumeSampleProvider(gapless),
            Output = null
        };

        var factory = new CountingCueSourceFactory(expected, wavPath, SampleRate, Channels, forbidSeeksAfterOpen: false);
        var disabledConfig = new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true));
        bool fallbackArmed = false;
        int contiguousAttempts = 0;

        var preparer = new GaplessNextTrackPreparer(
            factory,
            _ => ReplayGainTrackData.Empty,
            () => disabledConfig,
            (_, _) => { },
            (PlaybackChain target, Track track, IAudioSource candidate, bool preferAlbum, long version, ReplayGainTrackData rgData, out ReplayGainConfigSnapshot? armedSnapshot) =>
            {
                armedSnapshot = disabledConfig;
                fallbackArmed = target.Gapless.TryArmNext(track, candidate, version, disabledConfig.Config, rgData, preferAlbum, disabledConfig.Version);
                return fallbackArmed;
            },
            (PlaybackChain target, Track track, SharedAudioSourceHandle expectedHandle, long nextStart, long? nextEnd, bool preferAlbum, long version, ReplayGainTrackData rgData, out ReplayGainConfigSnapshot? armedSnapshot) =>
            {
                contiguousAttempts++;
                // Simulate audio thread retiring and disposing the handle after TrySnapshotActiveSlice released its pin
                expectedHandle.Dispose();
                Assert.Equal(1, raceInner.DisposeCount);

                var armed = target.Gapless.TryArmContiguousNext(
                    track, expectedHandle, nextStart, nextEnd, version, disabledConfig.Config, rgData, preferAlbum, disabledConfig.Version);
                if (!armed)
                {
                    armedSnapshot = null;
                    return ContiguousArmResult.FallbackToOpen;
                }

                armedSnapshot = disabledConfig;
                return ContiguousArmResult.Armed;
            });

        await preparer.PrepareAsync(chain, t2, preferAlbumGain: false, version: 1)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(1, contiguousAttempts);
        Assert.Equal(1, factory.CreateCount);
        Assert.True(fallbackArmed);
        Assert.Equal(t2.FilePath, chain.Gapless.SnapshotSlotFilePaths().NextFilePath);
    }

    private (string CuePath, string WavPath) CreateThreeTrackCueFixture()
    {
        var wavPath = Path.Combine(_tempRoot, "album.wav");
        var cuePath = Path.Combine(_tempRoot, "album.cue");
        File.WriteAllBytes(wavPath, []);
        File.WriteAllText(cuePath, """
            TITLE "Contiguous Album"
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Track One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Track Two"
                INDEX 01 00:01:00
              TRACK 03 AUDIO
                TITLE "Track Three"
                INDEX 01 00:02:00
            """);
        return (cuePath, wavPath);
    }

    private static Track MakeTrack(string path, TimeSpan? duration = null) =>
        new(path, Path.GetFileName(path), "Artist", "Album", null, null, null, null, duration ?? TimeSpan.Zero, null);

    private static float[] BuildRampSamples(int frames, int channels)
    {
        var data = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            data[f * channels] = (f + 1) / 1000000f;
            if (channels > 1)
                data[f * channels + 1] = -(f + 1.5f) / 1000000f;
        }
        return data;
    }

    private static float[] ReadAllSamples(GaplessSampleProvider provider, int chunkSize)
    {
        var list = new List<float>();
        var buf = new float[chunkSize];
        int read;
        while ((read = provider.Read(buf)) > 0)
        {
            for (int i = 0; i < read; i++)
                list.Add(buf[i]);
        }
        return [.. list];
    }

    private static float[] PullFloats(FakeWavePlayer player, int floatCount)
    {
        Assert.NotNull(player.WaveProvider);
        var bytes = new byte[floatCount * sizeof(float)];
        int readBytes = player.WaveProvider!.Read(bytes);
        var floats = new float[readBytes / sizeof(float)];
        MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, readBytes)).CopyTo(floats);
        return floats;
    }

    private static void DrainQueued(QueuedSynchronizationContext sync)
    {
        while (sync.TryRunNext()) { }
    }

    private static void WriteWavFloat32(string path, int sampleRate, int channels, float[] samples)
    {
        int dataBytes = samples.Length * 4;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVEfmt "u8);
        bw.Write(16);
        bw.Write((short)3);
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * 4);
        bw.Write((short)(channels * 4));
        bw.Write((short)32);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (var s in samples)
            bw.Write(s);
    }

    private sealed class CountingCueSourceFactory(
        float[] samples,
        string physicalWavPath,
        int sampleRate,
        int channels,
        bool forbidSeeksAfterOpen) : IAudioSourceFactory
    {
        private int _createCount;
        public int CreateCount => Volatile.Read(ref _createCount);
        public List<SeekRejectingAudioSource> CreatedSources { get; } = [];

        public IAudioSource Create(string path)
        {
            Interlocked.Increment(ref _createCount);
            if (!CueSheetCache.Default.TryGetTrack(path, out _, out var entry) || entry is null)
                throw new FileNotFoundException($"CUE track not found: {path}");

            var inner = new SeekRejectingAudioSource(samples, sampleRate, channels);
            CreatedSources.Add(inner);
            var slice = new SlicedAudioSource(inner, physicalWavPath, entry.StartCueFrames, entry.EndCueFrames);
            if (forbidSeeksAfterOpen)
                inner.ForbidSeeks = true;
            return slice;
        }
    }

    private sealed class SeekRejectingAudioSource : IAudioSource, ISampleProvider
    {
        private readonly float[] _samples;
        private readonly int _channels;
        private readonly WaveFormat _waveFormat;
        private long _cursorFrame;
        private int _seekCount;
        private int _disposeCount;

        public SeekRejectingAudioSource(float[] samples, int sampleRate, int channels)
        {
            _samples = samples;
            _channels = channels;
            _waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            TotalTime = TimeSpan.FromSeconds((samples.Length / channels) / (double)sampleRate);
        }

        public bool ForbidSeeks { get; set; }
        public bool ThrowOnDisposedWaveFormat { get; set; }
        public Action? OnSeek { get; set; }
        public int SeekCount => Volatile.Read(ref _seekCount);
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public ManualResetEventSlim DisposedSignal { get; } = new(false);
        public WaveFormat WaveFormat =>
            ThrowOnDisposedWaveFormat && Volatile.Read(ref _disposeCount) > 0
                ? throw new ObjectDisposedException(nameof(SeekRejectingAudioSource))
                : _waveFormat;
        public TimeSpan TotalTime { get; }

        public TimeSpan CurrentTime
        {
            get => TimeSpan.FromSeconds(_cursorFrame / (double)WaveFormat.SampleRate);
            set
            {
                Interlocked.Increment(ref _seekCount);
                if (ForbidSeeks)
                    throw new InvalidOperationException($"Unexpected seek to {value} after initial open.");

                long totalFrames = _samples.Length / _channels;
                _cursorFrame = Math.Clamp((long)Math.Round(value.TotalSeconds * WaveFormat.SampleRate), 0L, totalFrames);
                OnSeek?.Invoke();
            }
        }

        public ISampleProvider ToSampleProvider() => this;

        public int Read(Span<float> buffer)
        {
            int aligned = buffer.Length - (buffer.Length % _channels);
            long totalFrames = _samples.Length / _channels;
            long remaining = totalFrames - _cursorFrame;
            if (remaining <= 0 || aligned <= 0)
                return 0;

            int samplesToCopy = (int)Math.Min(aligned, remaining * _channels);
            _samples.AsSpan((int)(_cursorFrame * _channels), samplesToCopy).CopyTo(buffer);
            _cursorFrame += samplesToCopy / _channels;
            return samplesToCopy;
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            DisposedSignal.Set();
        }
    }

    private sealed class StubReplayGainService(ReplayGainConfig initialConfig) : IReplayGainService
    {
        private ReplayGainConfig _config = initialConfig;
        private ReplayGainPlaybackSnapshot _currentState = ReplayGainPlaybackSnapshot.Empty;

        public Dictionary<string, ReplayGainTrackData> TrackData { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ReplayGainConfig Config => Volatile.Read(ref _config);
        public ReplayGainScanSnapshot ScanSnapshot => ReplayGainScanSnapshot.Idle();
        public ReplayGainPlaybackSnapshot CurrentPlaybackState => Volatile.Read(ref _currentState);
        public int CachedTrackCount => TrackData.Count;

        public event Action<ReplayGainConfig>? ConfigChanged { add { } remove { } }
        public event Action<bool>? ActiveContextChanged { add { } remove { } }
        public event Action<string, bool>? NextContextChanged { add { } remove { } }
        public event Action<ReplayGainPlaybackSnapshot>? ActivePlaybackStateChanged { add { } remove { } }
        public event Action<IReadOnlySet<string>>? TrackDataUpdated;
        public event Action<ReplayGainScanSnapshot>? ScanStateChanged { add { } remove { } }

        public void UpdateConfig(ReplayGainConfig config) => Volatile.Write(ref _config, config);
        public Task EnsureCacheLoadedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ReplayGainTrackData ResolveTrackData(string filePath) =>
            TrackData.TryGetValue(filePath, out var data) ? data : ReplayGainTrackData.Empty;
        public void StageActivePlaybackContext(string filePath, bool preferAlbumGain) { }
        public bool ConsumeActivePlaybackContext(string filePath) => false;
        public void StageNextPlaybackContext(string filePath, bool preferAlbumGain) { }
        public bool ConsumeNextPlaybackContext(string filePath) => false;
        public void NotifyActiveContextChanged(bool preferAlbumGain) { }
        public void UpdateNextPlaybackContext(string filePath, bool preferAlbumGain) { }
        public void ReportActivePlaybackState(
            string? filePath, ReplayGainTrackData trackData, bool preferAlbumGain, ReplayGainResolution resolution)
            => Volatile.Write(ref _currentState, new ReplayGainPlaybackSnapshot(filePath, trackData, preferAlbumGain, resolution));
        public void RaiseTrackDataUpdated(IReadOnlySet<string> updatedPaths) => TrackDataUpdated?.Invoke(updatedPaths);
        public void EnqueueScan(ReplayGainScanRequest request) { }
        public void CancelScan() { }
        public Task ClearCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CleanupAsync() => Task.CompletedTask;
        public void Dispose() { }
    }
}
