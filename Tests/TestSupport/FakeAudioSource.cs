using System;
using System.Threading;
using NAudio.Wave;
using DPlayer.Services;

namespace DPlayer.Tests.TestSupport;

internal sealed class FakeAudioSource : IAudioSource
{
    private readonly WaveFormat _format;
    private int _disposeCount;
    private long _currentTimeTicks;

    public FakeAudioSource(TimeSpan totalTime, int sampleRate = 48000, int channels = 2)
    {
        _format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        TotalTime = totalTime;
        Provider = new FakeSampleProvider(_format, this, samples: null);
    }

    public FakeAudioSource(TimeSpan totalTime, float[] samples, int sampleRate = 48000, int channels = 2)
    {
        ArgumentNullException.ThrowIfNull(samples);
        _format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        TotalTime = totalTime;
        Provider = new FakeSampleProvider(_format, this, samples);
    }

    public WaveFormat WaveFormat => _format;
    public TimeSpan TotalTime { get; set; }

    public TimeSpan CurrentTime
    {
        get => TimeSpan.FromTicks(Volatile.Read(ref _currentTimeTicks));
        set
        {
            Volatile.Write(ref _currentTimeTicks, value.Ticks);
            Provider.SyncCursorFromTime(value, TotalTime);
        }
    }

    public int DisposeCount => Volatile.Read(ref _disposeCount);
    public ManualResetEventSlim DisposedSignal { get; } = new(false);
    public FakeSampleProvider Provider { get; }

    internal void SetCurrentTimeFromRead(TimeSpan time) =>
        Volatile.Write(ref _currentTimeTicks, time.Ticks);

    public ISampleProvider ToSampleProvider() => Provider;

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        DisposedSignal.Set();
    }
}

internal sealed class FakeSampleProvider : ISampleProvider
{
    private readonly FakeAudioSource? _owner;
    private readonly float[]? _samples;
    private int _cursor;

    public FakeSampleProvider(WaveFormat format)
        : this(format, owner: null, samples: null)
    {
    }

    internal FakeSampleProvider(WaveFormat format, FakeAudioSource? owner, float[]? samples)
    {
        WaveFormat = format;
        _owner = owner;
        _samples = samples;
    }

    public WaveFormat WaveFormat { get; }

    internal void SyncCursorFromTime(TimeSpan time, TimeSpan totalTime)
    {
        if (_samples is null) return;
        if (_samples.Length == 0 || totalTime.Ticks <= 0 || time <= TimeSpan.Zero)
        {
            Volatile.Write(ref _cursor, 0);
            return;
        }

        var ratio = Math.Clamp((double)time.Ticks / totalTime.Ticks, 0.0, 1.0);
        int channels = Math.Max(1, WaveFormat.Channels);
        int index = (int)Math.Round(ratio * _samples.Length);
        index -= index % channels;
        Volatile.Write(ref _cursor, Math.Clamp(index, 0, _samples.Length));
    }

    public int Read(Span<float> buffer)
    {
        if (_samples is null)
        {
            buffer.Clear();
            return buffer.Length;
        }

        int cursor = Volatile.Read(ref _cursor);
        int remaining = _samples.Length - cursor;
        if (remaining <= 0)
            return 0;

        int count = Math.Min(buffer.Length, remaining);
        _samples.AsSpan(cursor, count).CopyTo(buffer);
        cursor += count;
        Volatile.Write(ref _cursor, cursor);

        if (_owner is not null && _samples.Length > 0)
        {
            var ticks = (long)(_owner.TotalTime.Ticks * ((double)cursor / _samples.Length));
            _owner.SetCurrentTimeFromRead(TimeSpan.FromTicks(ticks));
        }

        return count;
    }
}

internal sealed class FakeAudioSourceFactory : IAudioSourceFactory
{
    private readonly Func<string, FakeAudioSource> _create;

    public FakeAudioSourceFactory(Func<string, FakeAudioSource> create) => _create = create;

    public FakeAudioSource Last { get; private set; } = null!;

    public IAudioSource Create(string path) => Last = _create(path);
}
