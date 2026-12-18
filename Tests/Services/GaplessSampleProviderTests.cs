using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class GaplessSampleProviderTests
{
    private static Track MakeTrack(string path, TimeSpan? duration = null) => new(
        FilePath: path,
        Title: path,
        Artist: "Artist",
        Album: "Album",
        Genre: null,
        Year: null,
        SampleRate: null,
        AlbumArt: null,
        Duration: duration ?? TimeSpan.Zero,
        TrackNumber: null);

    [Fact]
    public void Read_TwoCompatibleTracks_ConcatenatesAcrossPartialBoundaryWithZeroSilenceGap()
    {
        var trackA = MakeTrack(@"C:\music\a.flac");
        var trackB = MakeTrack(@"C:\music\b.flac");
        var sourceA = new FiniteAudioSource([1f, 2f, 3f, 4f, 5f, 6f], TimeSpan.FromSeconds(3));
        var sourceB = new FiniteAudioSource([10f, 20f, 30f, 40f, 50f, 60f], TimeSpan.FromSeconds(4));

        var transitioned = new List<Track>();
        int sourceADisposeAtTransition = -1;

        using var provider = new GaplessSampleProvider(trackA, sourceA, next =>
        {
            transitioned.Add(next);
            sourceADisposeAtTransition = sourceA.DisposeCount;
        });

        Assert.True(provider.TryArmNext(trackB, sourceB));

        var firstChunk = new float[8];
        int read1 = provider.Read(firstChunk);

        Assert.Equal(8, read1);
        Assert.Equal([1f, 2f, 3f, 4f, 5f, 6f, 10f, 20f], firstChunk);
        var actualB = Assert.Single(transitioned);
        Assert.Equal(trackB.FilePath, actualB.FilePath);
        Assert.Equal(TimeSpan.FromSeconds(4), actualB.Duration);
        Assert.Equal(48000, actualB.SampleRate);
        Assert.Equal(0, sourceADisposeAtTransition);
        Assert.Equal(trackB.FilePath, provider.ActiveTrack.FilePath);

        var secondChunk = new float[8];
        int read2 = provider.Read(secondChunk);
        Assert.Equal(4, read2);
        Assert.Equal([30f, 40f, 50f, 60f], secondChunk[..4]);

        int read3 = provider.Read(secondChunk);
        Assert.Equal(0, read3);

        Assert.True(sourceA.DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, sourceA.DisposeCount);
        Assert.Equal(0, sourceB.DisposeCount);
    }

    [Fact]
    public void Read_PartialTailAndUltraShortMiddleTrack_ConcatenatesSampleAccuratelyAcrossThreeTracksInSingleBuffer()
    {
        var trackA = MakeTrack(@"C:\music\a.flac");
        var trackB = MakeTrack(@"C:\music\b-interlude.flac");
        var trackC = MakeTrack(@"C:\music\c.flac");

        var sourceA = new FiniteAudioSource([1f, 2f, 3f, 4f], TimeSpan.FromSeconds(1), maxChunkSamples: 2);
        var sourceB = new FiniteAudioSource([10f, 20f], TimeSpan.FromMilliseconds(50));
        var sourceC = new FiniteAudioSource([100f, 200f, 300f, 400f], TimeSpan.FromSeconds(2));

        var transitioned = new List<Track>();
        GaplessSampleProvider? provider = null;
        provider = new GaplessSampleProvider(trackA, sourceA, next =>
        {
            transitioned.Add(next);
            if (next.FilePath == trackB.FilePath)
            {
                Assert.True(provider!.TryArmNext(trackC, sourceC));
            }
        });

        using (provider)
        {
            Assert.True(provider.TryArmNext(trackB, sourceB));

            var buffer = new float[8];
            int read = provider.Read(buffer);

            Assert.Equal(8, read);
            Assert.Equal([1f, 2f, 3f, 4f, 10f, 20f, 100f, 200f], buffer);
            Assert.Equal(
                [trackB.FilePath, trackC.FilePath],
                transitioned.Select(t => t.FilePath).ToArray());
            Assert.Equal(trackC.FilePath, provider.ActiveTrack.FilePath);
        }
    }

    [Fact]
    public void TryArmNext_IncompatibleSampleRateOrChannels_ReturnsFalseWithoutTakingOwnership()
    {
        var trackA = MakeTrack(@"C:\music\48k-stereo.flac");
        var track96k = MakeTrack(@"C:\music\96k-stereo.flac");
        var trackMono = MakeTrack(@"C:\music\48k-mono.flac");

        var sourceA = new FiniteAudioSource([1f, 2f, 3f, 4f], TimeSpan.FromSeconds(2), sampleRate: 48000, channels: 2);
        var source96k = new FiniteAudioSource([9f, 9f], TimeSpan.FromSeconds(2), sampleRate: 96000, channels: 2);
        var sourceMono = new FiniteAudioSource([8f, 8f], TimeSpan.FromSeconds(2), sampleRate: 48000, channels: 1);

        using var provider = new GaplessSampleProvider(trackA, sourceA);

        Assert.False(provider.TryArmNext(track96k, source96k));
        Assert.False(provider.TryArmNext(trackMono, sourceMono));
        Assert.Equal(0, source96k.DisposeCount);
        Assert.Equal(0, sourceMono.DisposeCount);

        var buf = new float[8];
        Assert.Equal(4, provider.Read(buf));
        Assert.Equal([1f, 2f, 3f, 4f], buf[..4]);
        Assert.Equal(0, provider.Read(buf));

        source96k.Dispose();
        sourceMono.Dispose();
    }

    [Fact]
    public void ReplaceNext_ClearNext_AndDispose_ReleaseUnconsumedAndActiveSourcesExactlyOnce()
    {
        var trackA = MakeTrack(@"C:\music\a.flac");
        var trackB1 = MakeTrack(@"C:\music\b1.flac");
        var trackB2 = MakeTrack(@"C:\music\b2.flac");
        var trackB3 = MakeTrack(@"C:\music\b3.flac");
        var trackB4 = MakeTrack(@"C:\music\b4.flac");

        var sourceA = new FiniteAudioSource([1f, 2f], TimeSpan.FromSeconds(1));
        var sourceB1 = new FiniteAudioSource([3f, 4f], TimeSpan.FromSeconds(1));
        var sourceB2 = new FiniteAudioSource([5f, 6f], TimeSpan.FromSeconds(1));
        var sourceB3 = new FiniteAudioSource([7f, 8f], TimeSpan.FromSeconds(1));
        var sourceB4 = new FiniteAudioSource([9f, 10f], TimeSpan.FromSeconds(1));

        var provider = new GaplessSampleProvider(trackA, sourceA);

        Assert.True(provider.TryArmNext(trackB1, sourceB1));
        Assert.Equal(0, sourceB1.DisposeCount);

        Assert.True(provider.TryArmNext(trackB2, sourceB2));
        Assert.Equal(1, sourceB1.DisposeCount);
        Assert.Equal(0, sourceB2.DisposeCount);

        provider.ClearNext();
        Assert.Equal(1, sourceB2.DisposeCount);

        Assert.True(provider.TryArmNext(trackB3, sourceB3));
        provider.Dispose();
        provider.Dispose();

        Assert.Equal(1, sourceA.DisposeCount);
        Assert.Equal(1, sourceB3.DisposeCount);
        Assert.Equal(0, provider.Read(new float[4]));
        Assert.False(provider.TryArmNext(trackB4, sourceB4));
        Assert.Equal(0, sourceB4.DisposeCount);

        sourceB4.Dispose();
    }

    [Fact]
    public async Task ConcurrentPinOperations_DuringSlotTransition_NeverAccessDisposedSource()
    {
        const int transitionCount = 50;
        var allSources = new List<FiniteAudioSource>(transitionCount + 1);
        var initialSource = new FiniteAudioSource([1f, 2f], TimeSpan.FromSeconds(5), detectConcurrentDispose: true);
        allSources.Add(initialSource);

        var provider = new GaplessSampleProvider(MakeTrack(@"C:\music\track-0.flac"), initialSource);
        using var stopCts = new CancellationTokenSource();
        Exception? readerFailure = null;

        var readerTask = Task.Run(() =>
        {
            try
            {
                while (!stopCts.IsCancellationRequested)
                {
                    _ = provider.TryGetCurrentTime();
                    _ = provider.SnapshotActiveState();
                    _ = provider.TrySeek(TimeSpan.FromSeconds(1));
                }
            }
            catch (Exception ex)
            {
                readerFailure = ex;
            }
        }, TestContext.Current.CancellationToken);

        try
        {
            var buf = new float[2];
            for (int i = 1; i <= transitionCount; i++)
            {
                var nextSource = new FiniteAudioSource(
                    [i, i + 0.5f],
                    TimeSpan.FromSeconds(5),
                    detectConcurrentDispose: true);
                allSources.Add(nextSource);

                Assert.True(provider.TryArmNext(MakeTrack($@"C:\music\track-{i}.flac"), nextSource));
                // 第一次读完当前槽，第二次触发 EOF 切槽并读出新槽样本
                int read = provider.Read(buf);
                Assert.Equal(2, read);
                if (i == 1)
                {
                    read = provider.Read(buf);
                    Assert.Equal(2, read);
                }
            }

            Assert.Equal($@"C:\music\track-{transitionCount}.flac", provider.ActiveTrack.FilePath);
        }
        finally
        {
            stopCts.Cancel();
            await readerTask;
            provider.Dispose();
        }

        Assert.Null(readerFailure);

        foreach (var src in allSources)
        {
            Assert.True(src.DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(1, src.DisposeCount);
            Assert.Equal(0, src.ConcurrentDisposeViolations);
            Assert.Equal(0, src.AccessAfterDisposeViolations);
        }
    }

    private sealed class FiniteAudioSource : IAudioSource, ISampleProvider
    {
        private readonly float[] _samples;
        private readonly int _maxChunkSamples;
        private readonly bool _detectConcurrentDispose;
        private int _cursor;
        private int _disposeCount;
        private int _activeAccessors;
        private int _concurrentDisposeViolations;
        private int _accessAfterDisposeViolations;
        private long _currentTimeTicks;

        public FiniteAudioSource(
            float[] samples,
            TimeSpan totalTime,
            int sampleRate = 48000,
            int channels = 2,
            int maxChunkSamples = int.MaxValue,
            bool detectConcurrentDispose = false)
        {
            _samples = samples;
            _maxChunkSamples = maxChunkSamples;
            _detectConcurrentDispose = detectConcurrentDispose;
            TotalTime = totalTime;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        }

        public WaveFormat WaveFormat { get; }
        public TimeSpan TotalTime { get; }
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public int ConcurrentDisposeViolations => Volatile.Read(ref _concurrentDisposeViolations);
        public int AccessAfterDisposeViolations => Volatile.Read(ref _accessAfterDisposeViolations);
        public ManualResetEventSlim DisposedSignal { get; } = new(false);

        public TimeSpan CurrentTime
        {
            get
            {
                EnterAccess();
                try
                {
                    return TimeSpan.FromTicks(Volatile.Read(ref _currentTimeTicks));
                }
                finally
                {
                    ExitAccess();
                }
            }
            set
            {
                EnterAccess();
                try
                {
                    Volatile.Write(ref _currentTimeTicks, value.Ticks);
                }
                finally
                {
                    ExitAccess();
                }
            }
        }

        public ISampleProvider ToSampleProvider() => this;

        public int Read(Span<float> buffer)
        {
            EnterAccess();
            try
            {
                int remaining = _samples.Length - _cursor;
                if (remaining <= 0) return 0;

                int count = Math.Min(buffer.Length, Math.Min(remaining, _maxChunkSamples));
                _samples.AsSpan(_cursor, count).CopyTo(buffer);
                _cursor += count;
                if (_samples.Length > 0)
                {
                    var ticks = (long)(TotalTime.Ticks * ((double)_cursor / _samples.Length));
                    Volatile.Write(ref _currentTimeTicks, ticks);
                }
                return count;
            }
            finally
            {
                ExitAccess();
            }
        }

        public void Dispose()
        {
            if (_detectConcurrentDispose && Volatile.Read(ref _activeAccessors) > 0)
            {
                Interlocked.Increment(ref _concurrentDisposeViolations);
            }

            Interlocked.Increment(ref _disposeCount);
            DisposedSignal.Set();
        }

        private void EnterAccess()
        {
            Interlocked.Increment(ref _activeAccessors);
            if (Volatile.Read(ref _disposeCount) > 0)
            {
                Interlocked.Increment(ref _accessAfterDisposeViolations);
            }
            if (_detectConcurrentDispose)
            {
                Thread.SpinWait(20);
            }
        }

        private void ExitAccess()
        {
            if (_detectConcurrentDispose && Volatile.Read(ref _disposeCount) > 0)
            {
                Interlocked.Increment(ref _concurrentDisposeViolations);
            }
            Interlocked.Decrement(ref _activeAccessors);
        }
    }
}
