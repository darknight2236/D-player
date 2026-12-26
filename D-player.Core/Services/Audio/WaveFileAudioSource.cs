using NAudio.Wave;

namespace DPlayer.Services.Audio;

internal sealed class WaveFileAudioSource : IAudioSource, ISampleFrameSeekable
{
    private readonly WaveFileReader _reader;
    private readonly int _blockAlign;

    public WaveFileAudioSource(string path)
    {
        _reader = new WaveFileReader(path);
        _blockAlign = Math.Max(1, _reader.WaveFormat.BlockAlign);
        TotalSampleFrames = _reader.SampleCount;
    }

    public WaveFormat WaveFormat => _reader.WaveFormat;
    public TimeSpan TotalTime => _reader.TotalTime;
    public long TotalSampleFrames { get; }

    public long PositionSampleFrame
    {
        get => _reader.Position / _blockAlign;
        set
        {
            var clamped = Math.Clamp(value, 0L, TotalSampleFrames);
            _reader.Position = clamped * _blockAlign;
        }
    }

    public TimeSpan CurrentTime
    {
        get => _reader.CurrentTime;
        set
        {
            var clamped = TimeSpan.FromTicks(Math.Clamp(value.Ticks, 0L, Math.Max(0L, TotalTime.Ticks)));
            var targetFrame = (long)Math.Round(clamped.TotalSeconds * WaveFormat.SampleRate);
            PositionSampleFrame = targetFrame;
        }
    }

    public ISampleProvider ToSampleProvider() => _reader.ToSampleProvider();

    public void Dispose() => _reader.Dispose();
}
