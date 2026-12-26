using System.Buffers.Binary;
using Concentus;
using NAudio.Wave;

namespace DPlayer.Services.Audio;

/// <summary>
/// RFC 7845 Ogg Opus decoder outputting 48 kHz 32-bit IEEE float directly via Concentus.
/// Supports channel mapping family 0 (1-2 ch) and family 1 (3-8 ch), Q7.8 output_gain,
/// pre_skip and end-granule trimming, and 80 ms (3840-frame) preroll seeking.
/// </summary>
internal sealed class OggOpusAudioSource : IAudioSource, ISampleProvider, ISampleFrameSeekable
{
    public const int OpusSampleRate = 48000;
    private const int MaxPacketFrames = 5760; // 120 ms at 48 kHz
    private const long PrerollFrames = 3840L; // 80 ms at 48 kHz

    private static readonly byte[] OpusHeadMagic = "OpusHead"u8.ToArray();
    private static readonly byte[] OpusTagsMagic = "OpusTags"u8.ToArray();

    static OggOpusAudioSource() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    private readonly OggContainerReader _oggReader;
    private readonly IOpusDecoder? _decoder;
    private readonly IOpusMultiStreamDecoder? _multiStreamDecoder;
    private readonly int _channels;
    private readonly ushort _preSkip;
    private readonly float _outputGainLinear;
    private readonly float[] _decodeBuffer;

    private long _positionFrame;
    private long _skipFramesRemaining;
    private int _pendingOffset;
    private int _pendingCount;
    private bool _streamEnded;
    private bool _disposed;

    public OggOpusAudioSource(string path)
    {
        _oggReader = new OggContainerReader(path);
        try
        {
            if (!_oggReader.TryReadNextPacket(out var headPacket, out _, out _)
                || !TryParseOpusHead(headPacket, out _channels, out _preSkip, out short outputGainQ78, out byte mappingFamily, out byte streamCount, out byte coupledCount, out byte[] channelMapping))
            {
                throw new InvalidDataException($"Invalid Ogg Opus header (OpusHead) in '{path}'.");
            }

            if (!_oggReader.TryReadNextPacket(out var tagsPacket, out _, out _)
                || tagsPacket.Length < OpusTagsMagic.Length
                || !tagsPacket.AsSpan(0, OpusTagsMagic.Length).SequenceEqual(OpusTagsMagic))
            {
                throw new InvalidDataException($"Invalid Ogg Opus header (OpusTags) in '{path}'.");
            }

            _oggReader.MarkAudioStart();

            if (mappingFamily == 0 && _channels is 1 or 2)
            {
                _decoder = OpusCodecFactory.CreateDecoder(OpusSampleRate, _channels);
            }
            else if (mappingFamily == 1 && _channels is >= 3 and <= 8)
            {
                _multiStreamDecoder = OpusCodecFactory.CreateMultiStreamDecoder(
                    OpusSampleRate, _channels, streamCount, coupledCount, channelMapping);
            }
            else
            {
                throw new NotSupportedException($"Unsupported Opus mapping family {mappingFamily} with {_channels} channels.");
            }

            _outputGainLinear = outputGainQ78 == 0 ? 1.0f : MathF.Pow(10f, outputGainQ78 / 5120f);
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(OpusSampleRate, _channels);
            TotalSampleFrames = Math.Max(0L, _oggReader.FinalGranulePosition - _preSkip);
            TotalTime = TimeSpan.FromSeconds(TotalSampleFrames / (double)OpusSampleRate);
            _decodeBuffer = new float[MaxPacketFrames * _channels];
            _skipFramesRemaining = _preSkip;
        }
        catch
        {
            _oggReader.Dispose();
            throw;
        }
    }

    public WaveFormat WaveFormat { get; }
    public TimeSpan TotalTime { get; }
    public long TotalSampleFrames { get; }

    public long PositionSampleFrame
    {
        get => _positionFrame;
        set => SeekToFrame(value);
    }

    public TimeSpan CurrentTime
    {
        get => TimeSpan.FromSeconds(Math.Clamp(_positionFrame, 0L, TotalSampleFrames) / (double)OpusSampleRate);
        set => SeekToFrame((long)Math.Round(value.TotalSeconds * OpusSampleRate));
    }

    public ISampleProvider ToSampleProvider() => this;

    public int Read(Span<float> buffer)
    {
        if (_disposed || buffer.Length < _channels) return 0;

        int alignedLimit = buffer.Length - (buffer.Length % _channels);
        int written = 0;

        while (written < alignedLimit)
        {
            long remainingOutputFrames = TotalSampleFrames - _positionFrame;
            if (remainingOutputFrames <= 0)
            {
                _streamEnded = true;
                break;
            }

            if (_pendingCount > 0)
            {
                int maxCopySamples = (int)Math.Min(alignedLimit - written, Math.Min(_pendingCount, remainingOutputFrames * _channels));
                maxCopySamples -= maxCopySamples % _channels;
                if (maxCopySamples <= 0) break;

                _decodeBuffer.AsSpan(_pendingOffset, maxCopySamples).CopyTo(buffer[written..]);
                _pendingOffset += maxCopySamples;
                _pendingCount -= maxCopySamples;
                written += maxCopySamples;
                _positionFrame += maxCopySamples / _channels;
                continue;
            }

            if (_streamEnded || !DecodeNextPacketIntoPending())
                break;
        }

        return written;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _oggReader.Dispose();
    }

    private void SeekToFrame(long targetFrame)
    {
        if (_disposed) return;

        long clamped = Math.Clamp(targetFrame, 0L, TotalSampleFrames);
        _pendingOffset = 0;
        _pendingCount = 0;
        _streamEnded = false;

        ResetDecoderState();

        if (clamped >= TotalSampleFrames)
        {
            _positionFrame = TotalSampleFrames;
            _skipFramesRemaining = 0;
            _streamEnded = true;
            return;
        }

        long targetGranule = clamped + _preSkip;
        long prerollGranule = clamped == 0 ? 0L : Math.Max(0L, targetGranule - PrerollFrames);
        long landedGranule = _oggReader.SeekToGranule(prerollGranule);

        _skipFramesRemaining = Math.Max(0L, targetGranule - landedGranule);
        _positionFrame = clamped;
    }

    private bool DecodeNextPacketIntoPending()
    {
        if (!_oggReader.TryReadNextPacket(out var packet, out _, out bool isEos))
        {
            _streamEnded = true;
            return false;
        }

        int decodedFrames = _decoder is not null
            ? _decoder.Decode(packet, _decodeBuffer, MaxPacketFrames, decode_fec: false)
            : _multiStreamDecoder!.DecodeMultistream(packet, _decodeBuffer, MaxPacketFrames, decode_fec: false);

        if (isEos)
            _streamEnded = true;

        if (decodedFrames <= 0)
            return !isEos;

        int startFrame = 0;
        if (_skipFramesRemaining > 0)
        {
            int skip = (int)Math.Min(_skipFramesRemaining, decodedFrames);
            _skipFramesRemaining -= skip;
            startFrame = skip;
        }

        int usableFrames = decodedFrames - startFrame;
        if (usableFrames <= 0)
            return true;

        int startSample = startFrame * _channels;
        int sampleCount = usableFrames * _channels;

        if (_outputGainLinear != 1.0f)
        {
            var slice = _decodeBuffer.AsSpan(startSample, sampleCount);
            for (int i = 0; i < slice.Length; i++)
                slice[i] *= _outputGainLinear;
        }

        _pendingOffset = startSample;
        _pendingCount = sampleCount;
        return true;
    }

    private void ResetDecoderState()
    {
        _decoder?.ResetState();
        _multiStreamDecoder?.ResetState();
    }

    private static bool TryParseOpusHead(
        byte[] packet,
        out int channels,
        out ushort preSkip,
        out short outputGainQ78,
        out byte mappingFamily,
        out byte streamCount,
        out byte coupledCount,
        out byte[] channelMapping)
    {
        channels = 0;
        preSkip = 0;
        outputGainQ78 = 0;
        mappingFamily = 0;
        streamCount = 0;
        coupledCount = 0;
        channelMapping = [];

        if (packet.Length < 19 || !packet.AsSpan(0, 8).SequenceEqual(OpusHeadMagic))
            return false;

        if ((packet[8] >> 4) != 0)
            return false;

        channels = packet[9];
        if (channels < 1)
            return false;

        preSkip = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(10, 2));
        outputGainQ78 = BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(16, 2));
        mappingFamily = packet[18];

        if (mappingFamily == 1)
        {
            if (packet.Length < 21 + channels)
                return false;

            streamCount = packet[19];
            coupledCount = packet[20];
            channelMapping = packet.AsSpan(21, channels).ToArray();
        }

        return true;
    }
}
