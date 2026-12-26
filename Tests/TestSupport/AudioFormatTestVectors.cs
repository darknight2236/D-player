using System.Buffers.Binary;
using System.Text;
using Concentus;
using Concentus.Enums;

namespace DPlayer.Tests.TestSupport;

internal static class AudioFormatTestVectors
{
    public static void WriteWavPcm16(string path, int sampleRate, int channels, float[] samples)
    {
        int dataBytes = samples.Length * 2;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * 2);
        bw.Write((short)(channels * 2));
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        foreach (var s in samples)
            bw.Write((short)Math.Round(Math.Clamp(s, -1f, 1f) * 32767f));
    }

    public static void WriteWavFloat32(string path, int sampleRate, int channels, float[] samples)
    {
        int dataBytes = samples.Length * 4;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);
        bw.Write((short)3);
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * 4);
        bw.Write((short)(channels * 4));
        bw.Write((short)32);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        foreach (var s in samples)
            bw.Write(s);
    }

    public static void WriteAiffPcm(string path, int sampleRate, int channels, int bitsPerSample, float[] samples)
    {
        int bytesPerSample = bitsPerSample / 8;
        int numFrames = samples.Length / channels;
        int soundDataLength = samples.Length * bytesPerSample;
        int ssndChunkPayload = 8 + soundDataLength;
        int formSize = 4 + (8 + 18) + (8 + ssndChunkPayload);

        var bytes = new List<byte>(formSize + 8);
        bytes.AddRange(Encoding.ASCII.GetBytes("FORM"));
        AddUInt32BE(bytes, (uint)formSize);
        bytes.AddRange(Encoding.ASCII.GetBytes("AIFF"));

        bytes.AddRange(Encoding.ASCII.GetBytes("COMM"));
        AddUInt32BE(bytes, 18);
        AddUInt16BE(bytes, (ushort)channels);
        AddUInt32BE(bytes, (uint)numFrames);
        AddUInt16BE(bytes, (ushort)bitsPerSample);
        AddExtended80BE(bytes, sampleRate);

        bytes.AddRange(Encoding.ASCII.GetBytes("SSND"));
        AddUInt32BE(bytes, (uint)ssndChunkPayload);
        AddUInt32BE(bytes, 0);
        AddUInt32BE(bytes, 0);

        foreach (var s in samples)
        {
            float clamped = Math.Clamp(s, -1f, 1f);
            if (bitsPerSample == 16)
            {
                short v = (short)Math.Round(clamped * 32767f);
                bytes.Add((byte)(v >> 8));
                bytes.Add((byte)(v & 0xFF));
            }
            else if (bitsPerSample == 24)
            {
                int v = (int)Math.Round(clamped * 8388607f);
                bytes.Add((byte)((v >> 16) & 0xFF));
                bytes.Add((byte)((v >> 8) & 0xFF));
                bytes.Add((byte)(v & 0xFF));
            }
        }

        File.WriteAllBytes(path, [.. bytes]);
    }

    public static byte[] BuildOggOpusBytes(
        int channels,
        ushort preSkip,
        short outputGainQ78,
        int packetFrames,
        int packetCount,
        int endTrimFrames,
        int forceMultiPagePacketAtIndex)
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        var encoder = OpusCodecFactory.CreateEncoder(48000, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = 128000;

        using var ms = new MemoryStream();
        const uint serial = 0x12345678u;
        uint pageSeq = 0;

        var head = new byte[19];
        Encoding.ASCII.GetBytes("OpusHead").CopyTo(head, 0);
        head[8] = 1;
        head[9] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10, 2), preSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12, 4), 48000);
        BinaryPrimitives.WriteInt16LittleEndian(head.AsSpan(16, 2), outputGainQ78);
        head[18] = 0;
        WriteOggPage(ms, serial, pageSeq++, headerType: 0x02, granule: 0, [head]);

        var vendor = Encoding.UTF8.GetBytes("DPlayerTest");
        var tags = new byte[8 + 4 + vendor.Length + 4];
        Encoding.ASCII.GetBytes("OpusTags").CopyTo(tags, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(tags.AsSpan(8, 4), (uint)vendor.Length);
        vendor.CopyTo(tags, 12);
        WriteOggPage(ms, serial, pageSeq++, headerType: 0x00, granule: 0, [tags]);

        var pcm = new float[packetFrames * channels];
        var encBuf = new byte[4000];
        long granule = 0;

        for (int p = 0; p < packetCount; p++)
        {
            for (int f = 0; f < packetFrames; f++)
            {
                long abs = (long)p * packetFrames + f;
                pcm[f * channels] = 0.4f * MathF.Sin(2f * MathF.PI * 440f * abs / 48000f);
                if (channels > 1)
                    pcm[f * channels + 1] = 0.4f * MathF.Sin(2f * MathF.PI * 660f * abs / 48000f);
            }

            int encodedLen = encoder.Encode(pcm, packetFrames, encBuf, encBuf.Length);
            var packet = encBuf[..encodedLen].ToArray();
            granule += packetFrames;
            bool isLast = p == packetCount - 1;
            long pageGranule = isLast ? granule - endTrimFrames : granule;
            byte headerType = isLast ? (byte)0x04 : (byte)0x00;

            if (p == forceMultiPagePacketAtIndex && packet.Length > 20)
            {
                if (packet.Length < 256)
                    packet = PadOpusPacket(packet, targetLength: 300);

                WriteRawContinuationPages(ms, serial, ref pageSeq, headerType, pageGranule, packet, firstPageBytes: 255);
            }
            else
            {
                WriteOggPage(ms, serial, pageSeq++, headerType, pageGranule, [packet]);
            }
        }

        return ms.ToArray();
    }

    private static void AddUInt16BE(List<byte> dst, ushort v)
    {
        dst.Add((byte)(v >> 8));
        dst.Add((byte)(v & 0xFF));
    }

    private static void AddUInt32BE(List<byte> dst, uint v)
    {
        dst.Add((byte)(v >> 24));
        dst.Add((byte)((v >> 16) & 0xFF));
        dst.Add((byte)((v >> 8) & 0xFF));
        dst.Add((byte)(v & 0xFF));
    }

    private static void AddExtended80BE(List<byte> dst, int sampleRate)
    {
        int exp = 16383 + 31;
        ulong mant = (ulong)sampleRate;
        while ((mant & (1UL << 31)) == 0)
        {
            mant <<= 1;
            exp--;
        }
        mant <<= 32;
        dst.Add((byte)((exp >> 8) & 0x7F));
        dst.Add((byte)(exp & 0xFF));
        Span<byte> m = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(m, mant);
        dst.AddRange(m);
    }

    private static byte[] PadOpusPacket(byte[] packet, int targetLength)
    {
        int padBytes = targetLength - packet.Length - 2;
        int padCountBytes = Math.Max(1, (padBytes + 253) / 254);
        padBytes = targetLength - packet.Length - 1 - padCountBytes;
        var padded = new byte[targetLength];
        padded[0] = (byte)((packet[0] & 0xFC) | 0x03);
        padded[1] = 0x41;
        int idx = 2;
        int rem = padBytes;
        while (rem >= 255)
        {
            padded[idx++] = 255;
            rem -= 254;
        }
        padded[idx++] = (byte)rem;
        packet.AsSpan(1).CopyTo(padded.AsSpan(idx));
        return padded;
    }

    private static void WriteRawContinuationPages(
        Stream dst,
        uint serial,
        ref uint pageSeq,
        byte finalHeaderType,
        long finalGranule,
        byte[] packet,
        int firstPageBytes)
    {
        WriteRawPage(dst, serial, pageSeq++, 0x00, -1, [255], packet.AsSpan(0, firstPageBytes));
        var remaining = packet.AsSpan(firstPageBytes);
        var laces = new List<byte>();
        int rem = remaining.Length;
        while (rem >= 255)
        {
            laces.Add(255);
            rem -= 255;
        }
        laces.Add((byte)rem);
        WriteRawPage(dst, serial, pageSeq++, (byte)(0x01 | finalHeaderType), finalGranule, [.. laces], remaining);
    }

    private static void WriteOggPage(
        Stream dst,
        uint serial,
        uint pageSeq,
        byte headerType,
        long granule,
        IReadOnlyList<byte[]> packets)
    {
        var laces = new List<byte>();
        using var body = new MemoryStream();
        foreach (var pkt in packets)
        {
            body.Write(pkt);
            int rem = pkt.Length;
            while (rem >= 255)
            {
                laces.Add(255);
                rem -= 255;
            }
            laces.Add((byte)rem);
        }
        WriteRawPage(dst, serial, pageSeq, headerType, granule, [.. laces], body.ToArray());
    }

    private static void WriteRawPage(
        Stream dst,
        uint serial,
        uint pageSeq,
        byte headerType,
        long granule,
        byte[] lacing,
        ReadOnlySpan<byte> payload)
    {
        var page = new byte[27 + lacing.Length + payload.Length];
        Encoding.ASCII.GetBytes("OggS").CopyTo(page, 0);
        page[4] = 0;
        page[5] = headerType;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6, 8), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14, 4), serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18, 4), pageSeq);
        page[26] = (byte)lacing.Length;
        lacing.CopyTo(page, 27);
        payload.CopyTo(page.AsSpan(27 + lacing.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22, 4), ComputeOggCrc32(page));
        dst.Write(page);
    }

    private static uint ComputeOggCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var b in data)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x80000000u) != 0 ? (crc << 1) ^ 0x04C11DB7u : crc << 1;
        }
        return crc;
    }
}
