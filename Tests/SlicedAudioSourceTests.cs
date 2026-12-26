using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Audio;
using DPlayer.Services.Cue;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests;

public sealed class SlicedAudioSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public SlicedAudioSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p42-t2-slice-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        CueSheetCache.Default.Clear();
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void CompositeAudioSourceFactory_SlicesCueTracksExactly_AndClampsAtEndFrame()
    {
        const int sampleRate = 44100;
        const int channels = 2;
        const int totalFrames = sampleRate * 3;
        var wavPath = Path.Combine(_tempRoot, "album.wav");
        var cuePath = Path.Combine(_tempRoot, "album.cue");

        var expected = BuildRampSamples(totalFrames, channels);
        WriteWavFloat32(wavPath, sampleRate, channels, expected);
        File.WriteAllText(cuePath, """
            TITLE "Ramp Album"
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

        var factory = new CompositeAudioSourceFactory();
        for (int track = 1; track <= 3; track++)
        {
            var virtualPath = TrackLocator.FormatCueTrack(cuePath, track);
            using var source = Assert.IsType<SlicedAudioSource>(factory.Create(virtualPath));
            Assert.Equal(TimeSpan.FromSeconds(1), source.TotalTime);
            Assert.Equal(TimeSpan.Zero, source.CurrentTime);

            var actual = ReadAllSamples(source.ToSampleProvider(), chunkSize: 1025); // odd chunk tests channel alignment
            Assert.Equal(sampleRate * channels, actual.Length);
            Assert.Equal(track < 3, source.IsAtSliceEnd);

            int offset = (track - 1) * sampleRate * channels;
            for (int i = 0; i < actual.Length; i++)
                Assert.Equal(expected[offset + i], actual[i]);

            Assert.Equal(TimeSpan.FromSeconds(1), source.CurrentTime);
            Assert.Equal(0, source.ToSampleProvider().Read(new float[64]));

            // Verify relative seek inside Track 02
            if (track == 2)
            {
                source.CurrentTime = TimeSpan.FromSeconds(0.5);
                Assert.Equal(0.5, source.CurrentTime.TotalSeconds, precision: 4);
                Assert.False(source.IsAtSliceEnd);
                var mid = new float[4];
                Assert.Equal(4, source.ToSampleProvider().Read(mid));
                int midIdx = offset + (sampleRate / 2) * channels;
                for (int i = 0; i < 4; i++)
                    Assert.Equal(expected[midIdx + i], mid[i]);
            }
        }
    }

    [Fact]
    public void SlicedAudioSource_TryCreateContiguousContinuation_SharesHandleWithZeroSeeksAndExactDisposal()
    {
        const int sampleRate = 44100;
        const int channels = 2;
        const int totalFrames = sampleRate * 3;
        var expected = BuildRampSamples(totalFrames, channels);
        var spy = new SeekCountingAudioSource(expected, sampleRate, channels);

        var t1 = new SlicedAudioSource(spy, @"C:\fake\album.wav", startCueFrames: 0, endCueFrames: 75);
        var handle = t1.SharedHandle;
        var combined = new List<float>();

        var s1 = ReadAllSamples(t1.ToSampleProvider(), chunkSize: 2048);
        combined.AddRange(s1);
        Assert.True(t1.IsAtSliceEnd);
        Assert.Equal(0, spy.SeekCount);

        var t2 = t1.TryCreateContiguousContinuation(nextStartFrame: sampleRate, nextEndFrame: sampleRate * 2);
        Assert.NotNull(t2);
        Assert.Same(handle, t2!.SharedHandle);

        // Disposing t1 must NOT dispose underlying source while t2 is still alive
        t1.Dispose();
        Assert.Equal(0, spy.DisposeCount);

        var s2 = ReadAllSamples(t2.ToSampleProvider(), chunkSize: 2048);
        combined.AddRange(s2);
        Assert.True(t2.IsAtSliceEnd);
        Assert.Equal(0, spy.SeekCount);

        var t3 = t2.TryCreateContiguousContinuation(nextStartFrame: sampleRate * 2, nextEndFrame: null);
        Assert.NotNull(t3);
        Assert.Same(handle, t3!.SharedHandle);

        t2.Dispose();
        Assert.Equal(0, spy.DisposeCount);

        var s3 = ReadAllSamples(t3.ToSampleProvider(), chunkSize: 2048);
        combined.AddRange(s3);
        Assert.Equal(0, spy.SeekCount);

        Assert.Equal(expected.Length, combined.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], combined[i]);

        t3.Dispose();
        Assert.Equal(1, spy.DisposeCount);
        Assert.Null(t3.TryCreateContiguousContinuation(0, null));
    }

    [Fact]
    public void SlicedAudioSource_ClampsOutOfBoundsCueEndTimeToInnerTotalTime()
    {
        const int sampleRate = 48000;
        const int channels = 2;
        const int totalFrames = sampleRate * 2; // 2 seconds
        var expected = BuildRampSamples(totalFrames, channels);
        var inner = new SeekCountingAudioSource(expected, sampleRate, channels);

        // Starts at 1.0s (75 cue frames), ends at 10.0s (750 cue frames) -> clamped to 1.0s remaining
        using var slice = new SlicedAudioSource(inner, @"C:\fake\short.wav", startCueFrames: 75, endCueFrames: 750);
        Assert.Equal(TimeSpan.FromSeconds(1), slice.TotalTime);

        var actual = ReadAllSamples(slice.ToSampleProvider(), chunkSize: 1024);
        Assert.Equal(sampleRate * channels, actual.Length);
        Assert.Equal(TimeSpan.FromSeconds(1), slice.CurrentTime);
        Assert.True(slice.IsAtSliceEnd);
    }

    [Fact]
    public void CueFramesToSampleFrames_UsesExactIntegerMathForMultiplesOf75()
    {
        Assert.Equal(44100L, CompositeAudioSourceFactory.CueFramesToSampleFrames(75, 44100));
        Assert.Equal(48000L, CompositeAudioSourceFactory.CueFramesToSampleFrames(75, 48000));
        Assert.Equal(588L, CompositeAudioSourceFactory.CueFramesToSampleFrames(1, 44100));
        Assert.Equal(640L, CompositeAudioSourceFactory.CueFramesToSampleFrames(1, 48000));
        Assert.Equal(2205L, CompositeAudioSourceFactory.CueFramesToSampleFrames(1, 165375));
        // Non-multiple of 75 falls back to rounded floating point
        Assert.Equal(1067L, CompositeAudioSourceFactory.CueFramesToSampleFrames(1, 80000));
    }

    [Fact]
    public void SlicedAudioSource_CurrentTimeSetter_ReadsBackTailClampedSeekPosition_AndNoOpsAfterDispose()
    {
        const int sampleRate = 8000;
        const int channels = 1;
        const int totalFrames = sampleRate * 2; // 2.0s; tail guard = last 0.25s (frame >= 14000)
        var samples = BuildRampSamples(totalFrames, channels);

        // Final open-ended slice starting at 1.0s (75 cue frames)
        var openInner = new SeekCountingAudioSource(samples, sampleRate, channels, tailGuardFrames: sampleRate / 4);
        var openSlice = new SlicedAudioSource(openInner, @"C:\fake\tail.ogg", startCueFrames: 75, endCueFrames: null);
        Assert.Equal(TimeSpan.FromSeconds(1), openSlice.TotalTime);

        openSlice.CurrentTime = TimeSpan.FromSeconds(0.90); // hits inner tail guard -> inner jumps to EOF
        Assert.Equal(openSlice.TotalTime, openSlice.CurrentTime);
        Assert.Equal(0, openSlice.ToSampleProvider().Read(new float[64]));

        int seeksBeforeDispose = openInner.SeekCount;
        openSlice.Dispose();
        openSlice.CurrentTime = TimeSpan.FromSeconds(0.25); // must be a safe no-op after Dispose
        Assert.Equal(seeksBeforeDispose, openInner.SeekCount);
        Assert.Equal(openSlice.TotalTime, openSlice.CurrentTime);

        // Bounded slice ending at inner EOF
        var boundedInner = new SeekCountingAudioSource(samples, sampleRate, channels, tailGuardFrames: sampleRate / 4);
        using var boundedSlice = new SlicedAudioSource(boundedInner, @"C:\fake\tail.ogg", startCueFrames: 75, endCueFrames: 150);
        Assert.Equal(TimeSpan.FromSeconds(1), boundedSlice.TotalTime);

        boundedSlice.CurrentTime = TimeSpan.FromSeconds(0.90); // inner jumps to EOF -> slice ends immediately
        Assert.Equal(boundedSlice.TotalTime, boundedSlice.CurrentTime);
        Assert.True(boundedSlice.IsAtSliceEnd);
        Assert.Equal(0, boundedSlice.ToSampleProvider().Read(new float[64]));
    }

    private static float[] BuildRampSamples(int frames, int channels)
    {
        var data = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            data[f * channels] = f / 1000000f;
            if (channels > 1)
                data[f * channels + 1] = -(f + 0.5f) / 1000000f;
        }
        return data;
    }

    private static float[] ReadAllSamples(ISampleProvider provider, int chunkSize)
    {
        var result = new List<float>();
        var buf = new float[chunkSize];
        int read;
        while ((read = provider.Read(buf)) > 0)
        {
            for (int i = 0; i < read; i++)
                result.Add(buf[i]);
        }
        return [.. result];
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

    private sealed class SeekCountingAudioSource : IAudioSource, ISampleFrameSeekable, ISampleProvider
    {
        private readonly float[] _samples;
        private readonly int _channels;
        private readonly long _tailGuardFrames;
        private long _cursorFrame;

        public SeekCountingAudioSource(float[] samples, int sampleRate, int channels, long tailGuardFrames = 0)
        {
            _samples = samples;
            _channels = channels;
            _tailGuardFrames = tailGuardFrames;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            TotalSampleFrames = samples.Length / channels;
            TotalTime = TimeSpan.FromSeconds(TotalSampleFrames / (double)sampleRate);
        }

        public int SeekCount { get; private set; }
        public int DisposeCount { get; private set; }
        public WaveFormat WaveFormat { get; }
        public TimeSpan TotalTime { get; }
        public long TotalSampleFrames { get; }

        public long PositionSampleFrame
        {
            get => _cursorFrame;
            set
            {
                SeekCount++;
                var clamped = Math.Clamp(value, 0, TotalSampleFrames);
                if (_tailGuardFrames > 0 && clamped >= Math.Max(1L, TotalSampleFrames - _tailGuardFrames))
                    clamped = TotalSampleFrames;
                _cursorFrame = clamped;
            }
        }

        public TimeSpan CurrentTime
        {
            get => TimeSpan.FromSeconds(_cursorFrame / (double)WaveFormat.SampleRate);
            set => PositionSampleFrame = (long)Math.Round(value.TotalSeconds * WaveFormat.SampleRate);
        }

        public ISampleProvider ToSampleProvider() => this;

        public int Read(Span<float> buffer)
        {
            int aligned = buffer.Length - (buffer.Length % _channels);
            long remaining = TotalSampleFrames - _cursorFrame;
            if (remaining <= 0 || aligned <= 0) return 0;
            int samplesToCopy = (int)Math.Min(aligned, remaining * _channels);
            _samples.AsSpan((int)(_cursorFrame * _channels), samplesToCopy).CopyTo(buffer);
            _cursorFrame += samplesToCopy / _channels;
            return samplesToCopy;
        }

        public void Dispose() => DisposeCount++;
    }
}
