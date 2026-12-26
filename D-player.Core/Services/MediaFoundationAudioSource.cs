using NAudio.Wave;

namespace DPlayer.Services;

internal sealed class MediaFoundationAudioSource : IAudioSource
{
    private readonly MediaFoundationReader _reader;

    public MediaFoundationAudioSource(string path, bool requestFloatOutput = false)
    {
        if (requestFloatOutput)
        {
            try
            {
                _reader = new MediaFoundationReader(
                    path,
                    new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
                return;
            }
            catch
            {
                // Fall back to default MediaFoundation settings when float output is unsupported.
            }
        }

        _reader = new MediaFoundationReader(path);
    }

    public WaveFormat WaveFormat => _reader.WaveFormat;
    public TimeSpan TotalTime => _reader.TotalTime;
    public TimeSpan CurrentTime
    {
        get => _reader.CurrentTime;
        set => _reader.CurrentTime = value;
    }

    public ISampleProvider ToSampleProvider() => _reader.ToSampleProvider();
    public void Dispose() => _reader.Dispose();
}

internal sealed class MediaFoundationAudioSourceFactory : IAudioSourceFactory
{
    public IAudioSource Create(string path) => new MediaFoundationAudioSource(path);
}
