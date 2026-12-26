using NAudio.Vorbis;
using NAudio.Wave;

namespace DPlayer.Services.Audio;

/// <summary>
/// Wraps <see cref="VorbisWaveReader"/> with NVorbis 0.10.5 seek defenses:
/// 1) 250 ms tail-seek guard and seek exception catch transitioning cleanly to EOF;
/// 2) strict zero-seek reset that recreates the reader when Position remains non-zero.
/// </summary>
internal sealed class VorbisAudioSource : IAudioSource, ISampleFrameSeekable
{
    private readonly string _path;
    private readonly int _bytesPerFrame;
    private readonly long _tailGuardFrames;
    private readonly GuardedSampleProvider _sampleProvider;

    private VorbisWaveReader _reader;
    private bool _forcedEof;
    private bool _dirty;
    private bool _disposed;

    public VorbisAudioSource(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _reader = new VorbisWaveReader(path);
        WaveFormat = _reader.WaveFormat;
        _bytesPerFrame = Math.Max(1, WaveFormat.BlockAlign);
        TotalSampleFrames = Math.Max(0L, _reader.Length / _bytesPerFrame);
        TotalTime = _reader.TotalTime;
        _tailGuardFrames = Math.Max(1L, WaveFormat.SampleRate / 4L);
        _sampleProvider = new GuardedSampleProvider(this);
    }

    public WaveFormat WaveFormat { get; }
    public TimeSpan TotalTime { get; }
    public long TotalSampleFrames { get; }

    public long PositionSampleFrame
    {
        get => _forcedEof ? TotalSampleFrames : Math.Clamp(_reader.Position / _bytesPerFrame, 0L, TotalSampleFrames);
        set => SeekToFrame(value);
    }

    public TimeSpan CurrentTime
    {
        get => _forcedEof
            ? TotalTime
            : TimeSpan.FromTicks(Math.Clamp(_reader.CurrentTime.Ticks, 0L, Math.Max(0L, TotalTime.Ticks)));
        set
        {
            var clamped = TimeSpan.FromTicks(Math.Clamp(value.Ticks, 0L, Math.Max(0L, TotalTime.Ticks)));
            var targetFrame = (long)Math.Round(clamped.TotalSeconds * WaveFormat.SampleRate);
            SeekToFrame(targetFrame);
        }
    }

    public ISampleProvider ToSampleProvider() => _sampleProvider;

    private void SeekToFrame(long targetFrame)
    {
        if (_disposed) return;

        if (targetFrame <= 0)
        {
            ResetToStart();
            return;
        }

        if (TotalSampleFrames <= 0
            || targetFrame >= TotalSampleFrames
            || (TotalSampleFrames > _tailGuardFrames && targetFrame >= TotalSampleFrames - _tailGuardFrames))
        {
            _forcedEof = true;
            return;
        }

        try
        {
            _forcedEof = false;
            _dirty = true;
            _reader.Position = targetFrame * _bytesPerFrame;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or EndOfStreamException)
        {
            _forcedEof = true;
        }
    }

    private void ResetToStart()
    {
        _forcedEof = false;
        bool needsRecreate = _dirty;
        try
        {
            _reader.Position = 0;
            if (_reader.Position > 0)
                needsRecreate = true;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or EndOfStreamException)
        {
            needsRecreate = true;
        }

        if (!needsRecreate) return;

        try
        {
            var replacement = new VorbisWaveReader(_path);
            var previous = _reader;
            _reader = replacement;
            _dirty = false;
            previous.Dispose();
        }
        catch
        {
            _forcedEof = true;
        }
    }

    private int ReadSamples(Span<float> buffer)
    {
        if (_disposed || _forcedEof) return 0;

        int read = _reader.Read(buffer);
        if (read > 0)
            _dirty = true;
        else
            _forcedEof = true;

        return read;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _reader.Dispose();
    }

    private sealed class GuardedSampleProvider(VorbisAudioSource owner) : ISampleProvider
    {
        public WaveFormat WaveFormat => owner.WaveFormat;
        public int Read(Span<float> buffer) => owner.ReadSamples(buffer);
    }
}
