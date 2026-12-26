using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services.Audio;

internal sealed class CompositeAudioSourceFactory : IAudioSourceFactory
{
    private static readonly byte[] OggSignature = "OggS"u8.ToArray();
    private static readonly byte[] OpusHeadSignature = "OpusHead"u8.ToArray();

    private readonly CueSheetCache _cueCache;

    public static CompositeAudioSourceFactory Default { get; } = new();

    public CompositeAudioSourceFactory(CueSheetCache? cueCache = null)
        => _cueCache = cueCache ?? CueSheetCache.Default;

    public IAudioSource Create(string path)
    {
        if (TrackLocator.IsCueTrack(path))
        {
            if (!TryResolveCueSlice(path, out var physicalAudioPath, out var startCueFrames, out var endCueFrames))
                throw new FileNotFoundException($"CUE track not found: '{path}'.", TrackLocator.GetPhysicalPath(path));

            if (!File.Exists(physicalAudioPath))
                throw new FileNotFoundException($"CUE target audio file not found: '{physicalAudioPath}'.", physicalAudioPath);

            var inner = CreatePhysical(physicalAudioPath);
            try
            {
                return new SlicedAudioSource(inner, physicalAudioPath, startCueFrames, endCueFrames);
            }
            catch
            {
                inner.Dispose();
                throw;
            }
        }

        return CreatePhysical(path);
    }

    public IAudioSource CreatePhysical(string physicalAudioPath, bool requestFloatOutput = false)
    {
        var ext = Path.GetExtension(physicalAudioPath);

        if (string.Equals(ext, ".opus", StringComparison.OrdinalIgnoreCase))
            return new OggOpusAudioSource(physicalAudioPath);

        if (string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase))
            return IsOggOpusFile(physicalAudioPath)
                ? new OggOpusAudioSource(physicalAudioPath)
                : new VorbisAudioSource(physicalAudioPath);

        if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase))
            return TryCreateWithFallback(() => new WaveFileAudioSource(physicalAudioPath), physicalAudioPath, requestFloatOutput);

        if (string.Equals(ext, ".aiff", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".aif", StringComparison.OrdinalIgnoreCase))
            return TryCreateWithFallback(() => new AiffAudioSource(physicalAudioPath), physicalAudioPath, requestFloatOutput);

        return new MediaFoundationAudioSource(physicalAudioPath, requestFloatOutput);
    }

    public bool TryResolveCueSlice(
        string virtualPath,
        out string physicalAudioPath,
        out long startCueFrames,
        out long? endCueFrames)
    {
        physicalAudioPath = string.Empty;
        startCueFrames = 0;
        endCueFrames = null;

        if (!_cueCache.TryGetTrack(virtualPath, out _, out var entry) || entry is null)
            return false;

        physicalAudioPath = entry.AudioFilePath;
        startCueFrames = entry.StartCueFrames;
        endCueFrames = entry.EndCueFrames;
        return true;
    }

    public static long CueFramesToSampleFrames(long cueFrames, int sampleRate)
    {
        if (sampleRate % 75 == 0)
            return (cueFrames * sampleRate) / 75L;

        return (long)Math.Round(cueFrames * (sampleRate / 75.0));
    }

    private static IAudioSource TryCreateWithFallback(
        Func<IAudioSource> factory,
        string path,
        bool requestFloatOutput)
    {
        IAudioSource? candidate = null;
        try
        {
            candidate = factory();
            _ = candidate.ToSampleProvider();
            return candidate;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidDataException or InvalidOperationException)
        {
            candidate?.Dispose();
            return new MediaFoundationAudioSource(path, requestFloatOutput);
        }
    }

    private static bool IsOggOpusFile(string path)
    {
        Span<byte> header = stackalloc byte[64];
        int bytesRead;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bytesRead = fs.Read(header);
        }

        if (bytesRead < 28)
            return false;

        var data = header[..bytesRead];
        if (!data[..4].SequenceEqual(OggSignature))
            return false;

        int pageSegments = data[26];
        int payloadStart = 27 + pageSegments;
        if (payloadStart + OpusHeadSignature.Length > data.Length)
            return false;

        return data.Slice(payloadStart, OpusHeadSignature.Length).SequenceEqual(OpusHeadSignature);
    }
}
