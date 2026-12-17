using System;
using System.Collections.Generic;
using DPlayer.Services;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class ExclusiveWaveFormatNegotiatorTests
{
    private static readonly Guid MediaSubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid MediaSubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    private sealed class FloatSampleWaveProvider : IWaveProvider
    {
        private readonly float[] _samples;
        private int _index;

        public FloatSampleWaveProvider(int sampleRate, int channels, float[] samples)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _samples = samples;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<byte> buffer)
        {
            int samplesRequested = buffer.Length / 4;
            int remaining = _samples.Length - _index;
            int toCopy = Math.Min(samplesRequested, remaining);
            for (int i = 0; i < toCopy; i++)
            {
                BitConverter.TryWriteBytes(buffer.Slice(i * 4, 4), _samples[_index + i]);
            }

            _index += toCopy;
            return toCopy * 4;
        }
    }

    private sealed class ConstantByteWaveProvider : IWaveProvider
    {
        private readonly byte _value;

        public ConstantByteWaveProvider(WaveFormat waveFormat, byte value)
        {
            WaveFormat = waveFormat;
            _value = value;
        }

        public WaveFormat WaveFormat { get; }
        public int ReadCalls { get; private set; }

        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<byte> buffer)
        {
            ReadCalls++;
            int aligned = buffer.Length - (buffer.Length % WaveFormat.BlockAlign);
            buffer.Slice(0, aligned).Fill(_value);
            return aligned;
        }
    }

    private sealed class QueueByteWaveProvider : IWaveProvider
    {
        private readonly Queue<byte?> _chunks;

        public QueueByteWaveProvider(WaveFormat waveFormat, params byte?[] chunks)
        {
            WaveFormat = waveFormat;
            _chunks = new Queue<byte?>(chunks);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(Span<byte> buffer)
        {
            if (_chunks.Count == 0)
            {
                return 0;
            }

            var next = _chunks.Dequeue();
            if (next is null)
            {
                return 0;
            }

            int aligned = buffer.Length - (buffer.Length % WaveFormat.BlockAlign);
            buffer.Slice(0, aligned).Fill(next.Value);
            return aligned;
        }
    }

    private static string ClassifyFormat(WaveFormat format)
    {
        if (format is WaveFormatExtensible ext)
        {
            if (ext.SubFormat == MediaSubtypeIeeeFloat && ext.BitsPerSample == 32 && ext.ValidBitsPerSample == 32)
            {
                return "32f";
            }

            if (ext.SubFormat == MediaSubtypePcm)
            {
                if (ext.BitsPerSample == 32 && ext.ValidBitsPerSample == 32) return "32i";
                if (ext.BitsPerSample == 32 && ext.ValidBitsPerSample == 24) return "24in32";
                if (ext.BitsPerSample == 24 && ext.ValidBitsPerSample == 24) return "24p";
                if (ext.BitsPerSample == 16 && ext.ValidBitsPerSample == 16) return "16i";
            }
        }

        return $"other:{format.Encoding}:{format.BitsPerSample}";
    }

    [Fact]
    public void Negotiate_SelectsHighestPrioritySupportedBitDepth_Including32IntAnd24In32()
    {
        var source = new FloatSampleWaveProvider(48_000, 2, new[] { 0f, 0f });

        IWaveProvider NegotiateFor(params string[] allowed)
        {
            var set = new HashSet<string>(allowed, StringComparer.Ordinal);
            return ExclusiveWaveFormatNegotiator.Negotiate(
                source,
                fmt => fmt.SampleRate == 48_000 && fmt.Channels == 2 && set.Contains(ClassifyFormat(fmt)));
        }

        var p32f = NegotiateFor("32f", "32i", "24in32", "24p", "16i");
        var f32f = Assert.IsType<WaveFormatExtensible>(p32f.WaveFormat);
        Assert.Equal(MediaSubtypeIeeeFloat, f32f.SubFormat);
        Assert.Equal(32, f32f.BitsPerSample);
        Assert.Equal(32, f32f.ValidBitsPerSample);

        var p32i = NegotiateFor("32i", "24in32", "24p", "16i");
        var f32i = Assert.IsType<WaveFormatExtensible>(p32i.WaveFormat);
        Assert.Equal(MediaSubtypePcm, f32i.SubFormat);
        Assert.Equal(32, f32i.BitsPerSample);
        Assert.Equal(32, f32i.ValidBitsPerSample);

        // 模拟本机 NVIDIA High Definition Audio：仅支持 24-in-32 与 16-bit，绝不退化到 16-bit
        var p24in32 = NegotiateFor("24in32", "16i");
        var f24in32 = Assert.IsType<WaveFormatExtensible>(p24in32.WaveFormat);
        Assert.Equal(MediaSubtypePcm, f24in32.SubFormat);
        Assert.Equal(32, f24in32.BitsPerSample);
        Assert.Equal(24, f24in32.ValidBitsPerSample);

        var p24p = NegotiateFor("24p", "16i");
        var f24p = Assert.IsType<WaveFormatExtensible>(p24p.WaveFormat);
        Assert.Equal(MediaSubtypePcm, f24p.SubFormat);
        Assert.Equal(24, f24p.BitsPerSample);
        Assert.Equal(24, f24p.ValidBitsPerSample);

        var p16i = NegotiateFor("16i");
        var f16i = Assert.IsType<WaveFormatExtensible>(p16i.WaveFormat);
        Assert.Equal(MediaSubtypePcm, f16i.SubFormat);
        Assert.Equal(16, f16i.BitsPerSample);
        Assert.Equal(16, f16i.ValidBitsPerSample);

        Assert.Throws<NotSupportedException>(() =>
            ExclusiveWaveFormatNegotiator.Negotiate(source, _ => false));
    }

    [Fact]
    public void Negotiate_PcmConversions_ProduceExpectedLittleEndianBytes()
    {
        float[] input = { -1.0f, 0.0f, 0.5f, 1.0f };

        // 32-bit Integer PCM
        var p32i = ExclusiveWaveFormatNegotiator.Negotiate(
            new FloatSampleWaveProvider(48_000, 2, input),
            fmt => ClassifyFormat(fmt) == "32i");
        var buf32i = new byte[16];
        Assert.Equal(16, p32i.Read(buf32i));
        Assert.InRange(BitConverter.ToInt32(buf32i, 0), int.MinValue, -2147483647);
        Assert.Equal(0, BitConverter.ToInt32(buf32i, 4));
        Assert.InRange(Math.Abs(BitConverter.ToInt32(buf32i, 8) - 1073741824L), 0L, 1L);
        Assert.Equal(int.MaxValue, BitConverter.ToInt32(buf32i, 12));

        // 24-in-32 Container PCM（低 8 位恒为 0x00，高 24 位 MSB 对齐）
        var p24in32 = ExclusiveWaveFormatNegotiator.Negotiate(
            new FloatSampleWaveProvider(48_000, 2, input),
            fmt => ClassifyFormat(fmt) == "24in32");
        var buf24in32 = new byte[16];
        Assert.Equal(16, p24in32.Read(buf24in32));
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal((byte)0x00, buf24in32[i * 4]);
        }

        Assert.InRange(BitConverter.ToInt32(buf24in32, 0) >> 8, -8388608, -8388607);
        Assert.Equal(0, BitConverter.ToInt32(buf24in32, 4) >> 8);
        Assert.InRange(Math.Abs((BitConverter.ToInt32(buf24in32, 8) >> 8) - 4194304), 0, 1);
        Assert.Equal(8388607, BitConverter.ToInt32(buf24in32, 12) >> 8);

        // 24-bit Packed PCM（每样本 3 字节小端有符号整数）
        var p24p = ExclusiveWaveFormatNegotiator.Negotiate(
            new FloatSampleWaveProvider(48_000, 2, input),
            fmt => ClassifyFormat(fmt) == "24p");
        var buf24p = new byte[12];
        Assert.Equal(12, p24p.Read(buf24p));
        static int ReadSigned24(byte[] b, int o)
        {
            int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
            return (v & 0x800000) != 0 ? v | unchecked((int)0xFF000000) : v;
        }

        Assert.InRange(ReadSigned24(buf24p, 0), -8388608, -8388607);
        Assert.Equal(0, ReadSigned24(buf24p, 3));
        Assert.InRange(Math.Abs(ReadSigned24(buf24p, 6) - 4194304), 0, 1);
        Assert.Equal(8388607, ReadSigned24(buf24p, 9));

        // 16-bit Integer PCM
        var p16i = ExclusiveWaveFormatNegotiator.Negotiate(
            new FloatSampleWaveProvider(48_000, 2, input),
            fmt => ClassifyFormat(fmt) == "16i");
        var buf16i = new byte[8];
        Assert.Equal(8, p16i.Read(buf16i));
        Assert.InRange(BitConverter.ToInt16(buf16i, 0), short.MinValue, (short)-32767);
        Assert.Equal((short)0, BitConverter.ToInt16(buf16i, 2));
        Assert.InRange(Math.Abs(BitConverter.ToInt16(buf16i, 4) - 16384), 0, 1);
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(buf16i, 6));
    }

    [Fact]
    public void Negotiate_PcmConversions_ClampOverrangeSamplesAndAlignFrameReads()
    {
        float[] overrange = { +1.5f, -1.8f, float.NaN, float.PositiveInfinity, 0.25f, -0.25f };

        foreach (var target in new[] { "32i", "24in32", "24p", "16i" })
        {
            var provider = ExclusiveWaveFormatNegotiator.Negotiate(
                new FloatSampleWaveProvider(48_000, 2, overrange),
                fmt => ClassifyFormat(fmt) == target);

            int blockAlign = provider.WaveFormat.BlockAlign;
            int requested = blockAlign * 2 + 1; // 非整帧读取：应向下对齐到 2 帧（4 样本）
            var buffer = new byte[requested + 4];
            Array.Fill(buffer, (byte)0xCC);

            int read = provider.Read(buffer.AsSpan(0, requested));

            Assert.Equal(blockAlign * 2, read);
            Assert.Equal((byte)0xCC, buffer[read]); // 未越界覆写尾部

            switch (target)
            {
                case "32i":
                    Assert.Equal(int.MaxValue, BitConverter.ToInt32(buffer, 0));
                    Assert.InRange(BitConverter.ToInt32(buffer, 4), int.MinValue, -2147483647);
                    Assert.Equal(0, BitConverter.ToInt32(buffer, 8));
                    Assert.Equal(int.MaxValue, BitConverter.ToInt32(buffer, 12));
                    break;
                case "24in32":
                    Assert.Equal(8388607, BitConverter.ToInt32(buffer, 0) >> 8);
                    Assert.InRange(BitConverter.ToInt32(buffer, 4) >> 8, -8388608, -8388607);
                    Assert.Equal(0, BitConverter.ToInt32(buffer, 8) >> 8);
                    Assert.Equal(8388607, BitConverter.ToInt32(buffer, 12) >> 8);
                    break;
                case "24p":
                    static int Read24(byte[] b, int o)
                    {
                        int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
                        return (v & 0x800000) != 0 ? v | unchecked((int)0xFF000000) : v;
                    }

                    Assert.Equal(8388607, Read24(buffer, 0));
                    Assert.InRange(Read24(buffer, 3), -8388608, -8388607);
                    Assert.Equal(0, Read24(buffer, 6));
                    Assert.Equal(8388607, Read24(buffer, 9));
                    break;
                case "16i":
                    Assert.Equal(short.MaxValue, BitConverter.ToInt16(buffer, 0));
                    Assert.InRange(BitConverter.ToInt16(buffer, 2), short.MinValue, (short)-32767);
                    Assert.Equal((short)0, BitConverter.ToInt16(buffer, 4));
                    Assert.Equal(short.MaxValue, BitConverter.ToInt16(buffer, 6));
                    break;
            }
        }
    }

    [Fact]
    public void Negotiate_AdaptsMonoAndStereo_ButRejectsUnsupportedMultichannelWithoutDownmix()
    {
        // 1ch 源 -> 仅支持 2ch 设备：左右声道相等
        var monoSource = new FloatSampleWaveProvider(44_100, 1, new[] { 0.5f, -0.5f });
        var upmixed = ExclusiveWaveFormatNegotiator.Negotiate(
            monoSource,
            fmt => fmt.Channels == 2 && ClassifyFormat(fmt) == "16i");
        Assert.Equal(2, upmixed.WaveFormat.Channels);
        var stereoBuf = new byte[8];
        Assert.Equal(8, upmixed.Read(stereoBuf));
        Assert.Equal(BitConverter.ToInt16(stereoBuf, 0), BitConverter.ToInt16(stereoBuf, 2));
        Assert.Equal(BitConverter.ToInt16(stereoBuf, 4), BitConverter.ToInt16(stereoBuf, 6));

        // 2ch 源 -> 仅支持 1ch 设备：降为 1ch
        var stereoSource = new FloatSampleWaveProvider(44_100, 2, new[] { 0.5f, 0.5f });
        var downmixed = ExclusiveWaveFormatNegotiator.Negotiate(
            stereoSource,
            fmt => fmt.Channels == 1 && ClassifyFormat(fmt) == "16i");
        Assert.Equal(1, downmixed.WaveFormat.Channels);

        // 6ch (5.1) 源 -> 仅支持 2ch 设备：绝不下混丢弃声道，必须抛 NotSupportedException
        var surroundSource = new FloatSampleWaveProvider(48_000, 6, new float[12]);
        Assert.Throws<NotSupportedException>(() =>
            ExclusiveWaveFormatNegotiator.Negotiate(surroundSource, fmt => fmt.Channels == 2));
    }

    [Fact]
    public void SilenceGate_WhenPaused_OutputsZeroBytesWithoutPullingUpstream_AndResumesCleanly()
    {
        var format = new WaveFormatExtensible(48_000, 32, 2, useIeeeFloat: false, validBitsPerSample: 24, channelMask: 0);
        var upstream = new ConstantByteWaveProvider(format, 0x5A);
        var gate = new ExclusiveSilenceGateWaveProvider(upstream);

        int blockAlign = gate.WaveFormat.BlockAlign; // 8 bytes
        var buf = new byte[blockAlign * 2 + 1];

        // 1. 未暂停：拉取上游非零字节
        int r1 = gate.Read(buf, 0, blockAlign * 2);
        Assert.Equal(blockAlign * 2, r1);
        Assert.Equal(1, upstream.ReadCalls);
        for (int i = 0; i < r1; i++)
        {
            Assert.Equal((byte)0x5A, buf[i]);
        }

        // 2. 暂停：预填 0xFF、以非整帧 count 读取 → 返回对齐字节且全为 0x00，不拉取上游
        gate.IsPaused = true;
        Array.Fill(buf, (byte)0xFF);
        int r2 = gate.Read(buf, 0, blockAlign * 2 + 1);
        Assert.Equal(blockAlign * 2, r2);
        Assert.Equal(1, upstream.ReadCalls);
        for (int i = 0; i < r2; i++)
        {
            Assert.Equal((byte)0x00, buf[i]);
        }

        Assert.Equal((byte)0xFF, buf[r2]); // 未覆写对齐区外字节

        // 3. 恢复：重新拉取上游非零字节
        gate.IsPaused = false;
        int r3 = gate.Read(buf, 0, blockAlign * 2);
        Assert.Equal(blockAlign * 2, r3);
        Assert.Equal(2, upstream.ReadCalls);
        for (int i = 0; i < r3; i++)
        {
            Assert.Equal((byte)0x5A, buf[i]);
        }
    }

    [Fact]
    public void SilenceGate_AtEndOfStream_EmitsSingleAlignedSilentDrainBlock_ThenReturnsZero_AndRecoversOnSubsequentData()
    {
        var format = new WaveFormatExtensible(48_000, 32, 2, useIeeeFloat: false, validBitsPerSample: 24, channelMask: 0);
        // 序列：非零块 -> EOF -> EOF -> 回退 Seek 恢复非零块 -> EOF -> EOF
        var upstream = new QueueByteWaveProvider(format, 0x5A, null, null, 0x3C, null, null);
        var gate = new ExclusiveSilenceGateWaveProvider(upstream);

        int blockAlign = gate.WaveFormat.BlockAlign; // 8 bytes
        var buf = new byte[blockAlign * 2 + 3];

        // 1. 正常读取非零块
        int r1 = gate.Read(buf);
        Assert.Equal(blockAlign * 2, r1);
        for (int i = 0; i < r1; i++)
        {
            Assert.Equal((byte)0x5A, buf[i]);
        }

        // 2. 上游首次 EOF：输出 1 块整帧对齐全零静音，供 WASAPI 独占双缓冲排空尾音
        Array.Fill(buf, (byte)0xFF);
        int r2 = gate.Read(buf);
        Assert.Equal(blockAlign * 2, r2);
        for (int i = 0; i < r2; i++)
        {
            Assert.Equal((byte)0x00, buf[i]);
        }

        Assert.Equal((byte)0xFF, buf[r2]); // 未越过整帧对齐边界

        // 3. 上游再次 EOF：已排空 1 块，返回 0 结束流
        Assert.Equal(0, gate.Read(buf));

        // 4. 若随后上游恢复产出数据（如回拖 Seek），立即恢复透传
        int r4 = gate.Read(buf);
        Assert.Equal(blockAlign * 2, r4);
        for (int i = 0; i < r4; i++)
        {
            Assert.Equal((byte)0x3C, buf[i]);
        }

        // 5. 再次 EOF 仍会补送 1 块排空静音后再返回 0
        Array.Fill(buf, (byte)0xEE);
        int r5 = gate.Read(buf);
        Assert.Equal(blockAlign * 2, r5);
        for (int i = 0; i < r5; i++)
        {
            Assert.Equal((byte)0x00, buf[i]);
        }

        Assert.Equal(0, gate.Read(buf));
    }
}
