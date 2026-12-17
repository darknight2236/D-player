using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DPlayer.Services;

/// <summary>
/// WASAPI 独占模式高位深格式协商器。
/// 锁定音源原生采样率（绝不重采样），按 <c>32-bit IEEE Float → 32-bit Int → 24-in-32 Container → 24-bit Packed → 16-bit Int</c>
/// 依次探测设备原生支持的高位深 <see cref="WaveFormatExtensible"/>，补齐 NAudio.Wasapi 3.3.0 未内置
/// 32-bit Int 与 24-in-32 容器协商的缺口，并在热路径上保持零每帧堆分配。
/// </summary>
internal static class ExclusiveWaveFormatNegotiator
{
    private enum ExclusiveEncodingKind
    {
        IeeeFloat32,
        Int32,
        Int24In32,
        Int24Packed,
        Int16
    }

    private readonly record struct FormatCandidate(
        int BitsPerSample,
        bool UseIeeeFloat,
        int ValidBitsPerSample,
        ExclusiveEncodingKind Kind);

    private static readonly FormatCandidate[] Candidates =
    {
        new(32, true, 32, ExclusiveEncodingKind.IeeeFloat32),
        new(32, false, 32, ExclusiveEncodingKind.Int32),
        new(32, false, 24, ExclusiveEncodingKind.Int24In32),
        new(24, false, 24, ExclusiveEncodingKind.Int24Packed),
        new(16, false, 16, ExclusiveEncodingKind.Int16),
    };

    internal static IWaveProvider Negotiate(
        IWaveProvider sourceProvider,
        Func<WaveFormat, bool> isFormatSupported)
    {
        ArgumentNullException.ThrowIfNull(sourceProvider);
        ArgumentNullException.ThrowIfNull(isFormatSupported);

        var sourceFormat = sourceProvider.WaveFormat;
        int sampleRate = sourceFormat.SampleRate;
        int sourceChannels = sourceFormat.Channels;

        ReadOnlySpan<int> channelCandidates = sourceChannels switch
        {
            2 => [2, 1],
            1 => [1, 2],
            _ => [sourceChannels],
        };

        foreach (int targetChannels in channelCandidates)
        {
            foreach (var candidate in Candidates)
            {
                var format = new WaveFormatExtensible(
                    sampleRate,
                    candidate.BitsPerSample,
                    targetChannels,
                    candidate.UseIeeeFloat,
                    candidate.ValidBitsPerSample,
                    channelMask: 0);

                if (!isFormatSupported(format))
                {
                    continue;
                }

                var sampleProvider = AdaptChannels(sourceProvider.ToSampleProvider(), sourceChannels, targetChannels);
                return new ExclusivePcmWaveProvider(sampleProvider, format, candidate.Kind);
            }
        }

        throw new NotSupportedException(
            $"Device does not support exclusive output format for {sampleRate} Hz / {sourceChannels} ch.");
    }

    private static ISampleProvider AdaptChannels(ISampleProvider source, int sourceChannels, int targetChannels)
    {
        if (sourceChannels == targetChannels)
        {
            return source;
        }

        if (sourceChannels == 1 && targetChannels == 2)
        {
            return new MonoToStereoSampleProvider(source);
        }

        if (sourceChannels == 2 && targetChannels == 1)
        {
            return new StereoToMonoSampleProvider(source);
        }

        throw new NotSupportedException(
            $"Unsupported channel conversion from {sourceChannels} ch to {targetChannels} ch.");
    }

    private sealed class ExclusivePcmWaveProvider : IWaveProvider
    {
        private readonly ISampleProvider _source;
        private readonly ExclusiveEncodingKind _kind;
        private readonly int _bytesPerSample;
        private float[] _sampleBuffer = Array.Empty<float>();

        public ExclusivePcmWaveProvider(
            ISampleProvider source,
            WaveFormat waveFormat,
            ExclusiveEncodingKind kind)
        {
            _source = source;
            WaveFormat = waveFormat;
            _kind = kind;
            _bytesPerSample = waveFormat.BitsPerSample / 8;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return Read(buffer.AsSpan(offset, count));
        }

        public int Read(Span<byte> buffer)
        {
            int blockAlign = WaveFormat.BlockAlign;
            int alignedBytes = blockAlign > 0
                ? buffer.Length - (buffer.Length % blockAlign)
                : buffer.Length;

            if (alignedBytes <= 0)
            {
                return 0;
            }

            int samplesRequested = alignedBytes / _bytesPerSample;
            if (_sampleBuffer.Length < samplesRequested)
            {
                _sampleBuffer = new float[samplesRequested];
            }

            int samplesRead = _source.Read(_sampleBuffer.AsSpan(0, samplesRequested));
            int channels = WaveFormat.Channels;
            if (channels > 1)
            {
                samplesRead -= samplesRead % channels;
            }

            if (samplesRead <= 0)
            {
                return 0;
            }

            WriteSamples(buffer, samplesRead);
            return samplesRead * _bytesPerSample;
        }

        private void WriteSamples(Span<byte> destination, int sampleCount)
        {
            var samples = _sampleBuffer;
            switch (_kind)
            {
                case ExclusiveEncodingKind.IeeeFloat32:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(
                            destination.Slice(i * 4, 4),
                            SanitizeAndClamp(samples[i]));
                    }

                    break;

                case ExclusiveEncodingKind.Int32:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float clamped = SanitizeAndClamp(samples[i]);
                        int value = (int)Math.Clamp(
                            Math.Round(clamped * 2147483647.0),
                            int.MinValue,
                            int.MaxValue);
                        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4, 4), value);
                    }

                    break;

                case ExclusiveEncodingKind.Int24In32:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float clamped = SanitizeAndClamp(samples[i]);
                        int sample24 = (int)Math.Clamp(
                            Math.Round(clamped * 8388607.0),
                            -8388608,
                            8388607);
                        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4, 4), sample24 << 8);
                    }

                    break;

                case ExclusiveEncodingKind.Int24Packed:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float clamped = SanitizeAndClamp(samples[i]);
                        int sample24 = (int)Math.Clamp(
                            Math.Round(clamped * 8388607.0),
                            -8388608,
                            8388607);
                        int pos = i * 3;
                        destination[pos] = (byte)sample24;
                        destination[pos + 1] = (byte)(sample24 >> 8);
                        destination[pos + 2] = (byte)(sample24 >> 16);
                    }

                    break;

                case ExclusiveEncodingKind.Int16:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float clamped = SanitizeAndClamp(samples[i]);
                        short value = (short)Math.Clamp(
                            Math.Round(clamped * 32767.0),
                            short.MinValue,
                            short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), value);
                    }

                    break;
            }
        }

        private static float SanitizeAndClamp(float sample) =>
            float.IsNaN(sample) ? 0f : Math.Clamp(sample, -1.0f, 1.0f);
    }
}

/// <summary>
/// WASAPI 独占模式暂停期间的软件静音门控与曲尾双缓冲排空。
/// 当 <see cref="IsPaused"/> 为真时不拉取上游音频源（冻结播放位置），而是向硬件环形缓冲持续写入
/// 整帧对齐的全 <c>0x00</c> 数字静音字节，从而既锁住外置 DAC 时钟又避免 DMA 残音循环；
/// 当上游解码源首次返回 <c>0</c> 字节（真实 EOF）时记录 <see cref="ReachedEndOfStream"/> 并先输出
/// 1 块整帧对齐的全零静音缓冲让乒乓双缓冲最后一块真实尾音播完，下一次读到 <c>0</c> 再返回 <c>0</c> 结束流。
/// </summary>
internal sealed class ExclusiveSilenceGateWaveProvider : IWaveProvider
{
    private readonly IWaveProvider _source;
    private volatile bool _isPaused;
    private volatile bool _reachedEndOfStream;
    private bool _emittedEofDrainFrame;

    public ExclusiveSilenceGateWaveProvider(IWaveProvider source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public bool IsPaused
    {
        get => _isPaused;
        set => _isPaused = value;
    }

    public bool ReachedEndOfStream => _reachedEndOfStream;

    public void ResetEndOfStream()
    {
        _reachedEndOfStream = false;
        _emittedEofDrainFrame = false;
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Read(buffer.AsSpan(offset, count));
    }

    public int Read(Span<byte> buffer)
    {
        int blockAlign = WaveFormat.BlockAlign;
        int aligned = blockAlign > 0 ? buffer.Length - (buffer.Length % blockAlign) : buffer.Length;
        if (aligned <= 0)
        {
            return 0;
        }

        if (_isPaused)
        {
            buffer.Slice(0, aligned).Clear();
            return aligned;
        }

        int read = _source.Read(buffer.Slice(0, aligned));
        if (read > 0)
        {
            _reachedEndOfStream = false;
            _emittedEofDrainFrame = false;
            return read;
        }

        _reachedEndOfStream = true;
        if (!_emittedEofDrainFrame)
        {
            _emittedEofDrainFrame = true;
            buffer.Slice(0, aligned).Clear();
            return aligned;
        }

        return 0;
    }
}
