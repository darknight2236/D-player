using NAudio.Wave;

namespace DPlayer.Services.Audio;

internal readonly record struct CueSliceMetadata(string PhysicalAudioPath, long StartFrame, long? EndFrame);

internal sealed class SlicedAudioSource : IAudioSource
{
    private readonly SharedAudioSourceHandle _handle;
    private readonly int _sampleRate;
    private readonly long _startFrame;
    private readonly long? _sliceFrames;
    private readonly long? _knownTotalFrames;
    private readonly TimeSpan _startTime;
    private readonly SlicedSampleProvider _sampleProvider;

    private long _relativeFramesRead;
    private int _disposed;

    public SlicedAudioSource(
        IAudioSource inner,
        string physicalAudioPath,
        long startCueFrames,
        long? endCueFrames)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalAudioPath);

        _handle = new SharedAudioSourceHandle(inner);
        try
        {
            _sampleRate = Math.Max(1, _handle.SampleProvider.WaveFormat.SampleRate);
            _startFrame = CompositeAudioSourceFactory.CueFramesToSampleFrames(Math.Max(0L, startCueFrames), _sampleRate);
            long? endFrame = endCueFrames.HasValue
                ? Math.Max(_startFrame, CompositeAudioSourceFactory.CueFramesToSampleFrames(Math.Max(0L, endCueFrames.Value), _sampleRate))
                : null;

            _startTime = TimeSpan.FromSeconds(_startFrame / (double)_sampleRate);
            SliceMetadata = new CueSliceMetadata(physicalAudioPath, _startFrame, endFrame);
            (_sliceFrames, TotalTime) = ComputeEffectiveBounds(_handle, _sampleRate, _startFrame, endFrame, _startTime);
            _knownTotalFrames = ComputeKnownTotalFrames(_handle, _startFrame, _sliceFrames);
            _sampleProvider = new SlicedSampleProvider(this);

            if (_startFrame > 0)
                SeekInnerToAbsoluteFrame(_startFrame);
        }
        catch
        {
            _handle.ReleaseRef();
            throw;
        }
    }

    internal SlicedAudioSource(
        SharedAudioSourceHandle sharedHandle,
        string physicalAudioPath,
        long startFrame,
        long? endFrame)
    {
        ArgumentNullException.ThrowIfNull(sharedHandle);
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalAudioPath);

        _handle = sharedHandle;
        _sampleRate = Math.Max(1, _handle.SampleProvider.WaveFormat.SampleRate);
        _startFrame = Math.Max(0L, startFrame);
        long? normalizedEnd = endFrame.HasValue ? Math.Max(_startFrame, endFrame.Value) : null;

        _startTime = TimeSpan.FromSeconds(_startFrame / (double)_sampleRate);
        SliceMetadata = new CueSliceMetadata(physicalAudioPath, _startFrame, normalizedEnd);
        (_sliceFrames, TotalTime) = ComputeEffectiveBounds(_handle, _sampleRate, _startFrame, normalizedEnd, _startTime);
        _knownTotalFrames = ComputeKnownTotalFrames(_handle, _startFrame, _sliceFrames);
        _sampleProvider = new SlicedSampleProvider(this);
        // Contiguous handoff: zero seeks; stream sits directly at startFrame.
    }

    public CueSliceMetadata SliceMetadata { get; }
    internal SharedAudioSourceHandle SharedHandle => _handle;
    public WaveFormat WaveFormat => _handle.WaveFormat;
    public TimeSpan TotalTime { get; }

    public bool IsAtSliceEnd
        => _sliceFrames.HasValue && Volatile.Read(ref _relativeFramesRead) >= _sliceFrames.Value;

    public TimeSpan CurrentTime
    {
        get
        {
            long rel = Volatile.Read(ref _relativeFramesRead);
            if (_sliceFrames.HasValue)
            {
                rel = Math.Min(rel, _sliceFrames.Value);
            }
            else if (_knownTotalFrames.HasValue && rel >= _knownTotalFrames.Value)
            {
                return TotalTime;
            }

            var ticks = TimeSpan.FromSeconds(Math.Max(0L, rel) / (double)_sampleRate).Ticks;
            return TimeSpan.FromTicks(Math.Clamp(ticks, 0L, Math.Max(0L, TotalTime.Ticks)));
        }
        set
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var clamped = TimeSpan.FromTicks(Math.Clamp(value.Ticks, 0L, Math.Max(0L, TotalTime.Ticks)));
            long targetRelFrame = (long)Math.Round(clamped.TotalSeconds * _sampleRate);
            if (_sliceFrames.HasValue)
                targetRelFrame = Math.Clamp(targetRelFrame, 0L, _sliceFrames.Value);

            long targetAbsFrame = _startFrame + targetRelFrame;
            if (_handle.AudioSource is ISampleFrameSeekable seekable)
            {
                seekable.PositionSampleFrame = targetAbsFrame;
                long maxRelFrame = _sliceFrames ?? Math.Max(0L, seekable.TotalSampleFrames - _startFrame);
                long actualRelFrame = Math.Clamp(seekable.PositionSampleFrame - _startFrame, 0L, maxRelFrame);
                Volatile.Write(ref _relativeFramesRead, actualRelFrame);
                return;
            }

            _handle.AudioSource.CurrentTime = TimeSpan.FromSeconds(targetAbsFrame / (double)_sampleRate);
            var actualRelTicks = Math.Clamp((_handle.AudioSource.CurrentTime - _startTime).Ticks, 0L, Math.Max(0L, TotalTime.Ticks));
            var actualRelFrames = (long)Math.Round(TimeSpan.FromTicks(actualRelTicks).TotalSeconds * _sampleRate);
            Volatile.Write(ref _relativeFramesRead, actualRelFrames);
        }
    }

    public SlicedAudioSource? TryCreateContiguousContinuation(long nextStartFrame, long? nextEndFrame)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_handle.TryAcquireRef())
            return null;

        return new SlicedAudioSource(_handle, SliceMetadata.PhysicalAudioPath, nextStartFrame, nextEndFrame);
    }

    public ISampleProvider ToSampleProvider() => _sampleProvider;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _handle.ReleaseRef();
    }

    private void SeekInnerToAbsoluteFrame(long absFrame)
    {
        if (_handle.AudioSource is ISampleFrameSeekable seekable)
        {
            seekable.PositionSampleFrame = absFrame;
            return;
        }

        _handle.AudioSource.CurrentTime = TimeSpan.FromSeconds(absFrame / (double)_sampleRate);
    }

    private int ReadSlice(Span<float> buffer)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return 0;

        int channels = Math.Max(1, _sampleProvider.WaveFormat.Channels);
        int maxAlignedSamples = buffer.Length - (buffer.Length % channels);
        if (maxAlignedSamples <= 0)
            return 0;

        if (_sliceFrames.HasValue)
        {
            long remainingFrames = _sliceFrames.Value - Volatile.Read(ref _relativeFramesRead);
            if (remainingFrames <= 0)
                return 0;

            long maxSliceSamples = remainingFrames * channels;
            if (maxAlignedSamples > maxSliceSamples)
                maxAlignedSamples = (int)maxSliceSamples;
        }

        int read = _handle.SampleProvider.Read(buffer[..maxAlignedSamples]);
        if (read > 0)
            Interlocked.Add(ref _relativeFramesRead, read / channels);

        return read;
    }

    private static (long? SliceFrames, TimeSpan TotalTime) ComputeEffectiveBounds(
        SharedAudioSourceHandle handle,
        int sampleRate,
        long startFrame,
        long? endFrame,
        TimeSpan startTime)
    {
        TimeSpan innerTotal = handle.TotalTime;
        if (!endFrame.HasValue)
        {
            var remaining = innerTotal > TimeSpan.Zero ? innerTotal - startTime : TimeSpan.Zero;
            return (null, remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        }

        long rawFrames = Math.Max(0L, endFrame.Value - startFrame);
        if (innerTotal > TimeSpan.Zero)
        {
            long innerTotalFrames = handle.AudioSource is ISampleFrameSeekable seekable
                ? seekable.TotalSampleFrames
                : (long)Math.Round(innerTotal.TotalSeconds * sampleRate);
            long maxAvailable = Math.Max(0L, innerTotalFrames - startFrame);
            long effective = Math.Min(rawFrames, maxAvailable);
            return (effective, TimeSpan.FromSeconds(effective / (double)sampleRate));
        }

        return (rawFrames, TimeSpan.FromSeconds(rawFrames / (double)sampleRate));
    }

    private static long? ComputeKnownTotalFrames(SharedAudioSourceHandle handle, long startFrame, long? sliceFrames)
    {
        if (sliceFrames.HasValue)
            return sliceFrames.Value;

        return handle.AudioSource is ISampleFrameSeekable seekable
            ? Math.Max(0L, seekable.TotalSampleFrames - startFrame)
            : null;
    }

    private sealed class SlicedSampleProvider(SlicedAudioSource owner) : ISampleProvider
    {
        public WaveFormat WaveFormat => owner._handle.SampleProvider.WaveFormat;
        public int Read(Span<float> buffer) => owner.ReadSlice(buffer);
    }
}
