using NAudio.Wave;

namespace DPlayer.Services.Audio;

internal sealed class SharedAudioSourceHandle : IDisposable
{
    private int _refCount = 1;

    public SharedAudioSourceHandle(IAudioSource audioSource)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        AudioSource = audioSource;
        SampleProvider = audioSource.ToSampleProvider();
    }

    public WaveFormat WaveFormat => AudioSource.WaveFormat;
    public TimeSpan TotalTime => AudioSource.TotalTime;
    public IAudioSource AudioSource { get; }
    public ISampleProvider SampleProvider { get; }

    public bool TryAcquireRef()
    {
        while (true)
        {
            var current = Volatile.Read(ref _refCount);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                return true;
        }
    }

    public void ReleaseRef()
    {
        while (true)
        {
            var current = Volatile.Read(ref _refCount);
            if (current <= 0) return;
            if (Interlocked.CompareExchange(ref _refCount, current - 1, current) == current)
            {
                if (current == 1)
                    AudioSource.Dispose();
                return;
            }
        }
    }

    public void Dispose() => ReleaseRef();
}
