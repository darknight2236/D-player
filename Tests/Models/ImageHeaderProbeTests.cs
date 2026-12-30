using System.Buffers.Binary;
using System.Text;
using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class ImageHeaderProbeTests
{
    [Theory]
    [InlineData(1500, 1500)]
    [InlineData(1920, 1080)]
    public void TryProbe_PngMinimalValidHeader_ReturnsExactDimensions(int width, int height)
    {
        var buf = new byte[33];
        ReadOnlySpan<byte> sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(buf);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8, 4), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(buf.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(20, 4), height);
        buf[24] = 8; // bit depth
        buf[25] = 6; // RGBA

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("PNG", width, height), info.Value);
    }

    [Theory]
    [InlineData(0xC0, 1200, 1200)] // SOF0 Baseline
    [InlineData(0xC2, 1200, 1200)] // SOF2 Progressive
    [InlineData(0xC2, 1600, 900)]  // Asymmetric width/height verification (JPEG stores Y=height before X=width)
    public void TryProbe_JpegWithApp0ComDhtAndMarkerPadding_ReturnsExactDimensions(
        byte sofMarker,
        int width,
        int height)
    {
        using var ms = new MemoryStream();
        // SOI
        ms.Write([0xFF, 0xD8]);

        // APP0 segment (FF E0, len 16)
        ms.Write([0xFF, 0xE0, 0x00, 0x10]);
        ms.Write(new byte[14]);

        // COM segment (FF FE, len 8)
        ms.Write([0xFF, 0xFE, 0x00, 0x08]);
        ms.Write("DPLYR!"u8);

        // DHT segment (FF C4, len 6) — must NOT be mistaken for an SOF marker!
        ms.Write([0xFF, 0xC4, 0x00, 0x06, 0x11, 0x22, 0x33, 0x44]);

        // Arbitrary 0xFF fill/padding bytes before SOF marker
        ms.Write([0xFF, 0xFF, 0xFF, 0xFF, sofMarker]);

        // SOF frame header: length=17 (2 + 1 + 2 + 2 + 1 + 3*3), precision=8, Y=height (BE), X=width (BE), Nf=3
        Span<byte> sofPayload = stackalloc byte[17];
        BinaryPrimitives.WriteUInt16BigEndian(sofPayload[..2], 17);
        sofPayload[2] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(sofPayload.Slice(3, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(sofPayload.Slice(5, 2), (ushort)width);
        sofPayload[7] = 3;
        ms.Write(sofPayload);

        var info = ImageHeaderProbe.TryProbe(ms.ToArray());

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("JPEG", width, height), info.Value);
    }

    [Theory]
    [InlineData(1400, 1400)]
    [InlineData(1400, 1050)]
    public void TryProbe_WebPVp8LossyHeader_ReturnsExactDimensions(int width, int height)
    {
        var buf = new byte[30];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 22);
        "WEBP"u8.CopyTo(buf.AsSpan(8, 4));
        "VP8 "u8.CopyTo(buf.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 10);
        // 3-byte keyframe tag (bit 0 == 0 for keyframe)
        buf[20] = 0x10;
        buf[21] = 0x00;
        buf[22] = 0x00;
        // VP8 start code 9D 01 2A
        buf[23] = 0x9D;
        buf[24] = 0x01;
        buf[25] = 0x2A;
        // Lower 14 bits = width/height; set top scale bits to verify 14-bit mask
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(26, 2), (ushort)(width | 0x4000));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(28, 2), (ushort)(height | 0x8000));

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("WebP", width, height), info.Value);
    }

    [Theory]
    [InlineData(1400, 1400)]
    [InlineData(1400, 900)]
    public void TryProbe_WebPVp8LosslessHeader_ReturnsExactDimensions(int width, int height)
    {
        var buf = new byte[25];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 17);
        "WEBP"u8.CopyTo(buf.AsSpan(8, 4));
        "VP8L"u8.CopyTo(buf.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 5);
        buf[20] = 0x2F; // VP8L signature
        uint packed = (uint)((width - 1) & 0x3FFF) | ((uint)((height - 1) & 0x3FFF) << 14);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(21, 4), packed);

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("WebP", width, height), info.Value);
    }

    [Theory]
    [InlineData(1400, 1400)]
    [InlineData(1400, 800)]
    public void TryProbe_WebPVp8ExtendedHeader_ReturnsExactDimensions(int width, int height)
    {
        var buf = new byte[30];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 22);
        "WEBP"u8.CopyTo(buf.AsSpan(8, 4));
        "VP8X"u8.CopyTo(buf.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 10);
        buf[20] = 0x10; // flags
        int wMinus1 = width - 1;
        int hMinus1 = height - 1;
        buf[24] = (byte)(wMinus1 & 0xFF);
        buf[25] = (byte)((wMinus1 >> 8) & 0xFF);
        buf[26] = (byte)((wMinus1 >> 16) & 0xFF);
        buf[27] = (byte)(hMinus1 & 0xFF);
        buf[28] = (byte)((hMinus1 >> 8) & 0xFF);
        buf[29] = (byte)((hMinus1 >> 16) & 0xFF);

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("WebP", width, height), info.Value);
    }

    [Theory]
    [InlineData("GIF87a", 600, 600)]
    [InlineData("GIF89a", 600, 600)]
    [InlineData("GIF89a", 640, 480)]
    public void TryProbe_GifHeader_ReturnsExactDimensions(string magic, ushort width, ushort height)
    {
        var buf = new byte[13];
        Encoding.ASCII.GetBytes(magic).CopyTo(buf.AsSpan(0, 6));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), width);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8, 2), height);

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("GIF", width, height), info.Value);
    }

    [Theory]
    [InlineData(800, 800, 800)]
    [InlineData(800, -800, 800)] // Top-down DIB negative height
    [InlineData(1024, -768, 768)]
    public void TryProbe_BmpHeaderIncludingNegativeTopDownHeight_ReturnsPositiveDimensions(
        int width,
        int rawHeight,
        int expectedHeight)
    {
        var buf = new byte[54];
        "BM"u8.CopyTo(buf.AsSpan(0, 2));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(2, 4), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(14, 4), 40); // BITMAPINFOHEADER
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(22, 4), rawHeight);

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("BMP", width, expectedHeight), info.Value);
    }

    [Fact]
    public void TryProbe_BmpOs2BitmapCoreHeader12Byte_ReturnsExactDimensions()
    {
        var buf = new byte[26];
        "BM"u8.CopyTo(buf.AsSpan(0, 2));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(2, 4), 26);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(14, 4), 12); // OS/2 BITMAPCOREHEADER
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(18, 2), 640);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20, 2), 480);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(22, 2), 1);  // planes
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(24, 2), 24); // bit count

        var info = ImageHeaderProbe.TryProbe(buf);

        Assert.NotNull(info);
        Assert.Equal(new ImageProbeInfo("BMP", 640, 480), info.Value);

        // Zero width in OS/2 BITMAPCOREHEADER must return null
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(18, 2), 0);
        Assert.Null(ImageHeaderProbe.TryProbe(buf));
    }

    [Fact]
    public void TryProbe_EmptyTruncatedAndRandomMalformedBuffers_ReturnNullWithoutThrowing()
    {
        Assert.Null(ImageHeaderProbe.TryProbe(ReadOnlySpan<byte>.Empty));

        // 3-byte truncated prefixes for every supported format
        Assert.Null(ImageHeaderProbe.TryProbe([0x89, 0x50, 0x4E]));
        Assert.Null(ImageHeaderProbe.TryProbe([0xFF, 0xD8, 0xFF]));
        Assert.Null(ImageHeaderProbe.TryProbe("RIF"u8));
        Assert.Null(ImageHeaderProbe.TryProbe("GIF"u8));
        Assert.Null(ImageHeaderProbe.TryProbe([0x42, 0x4D, 0x00]));

        // Truncated mid-header buffers
        Assert.Null(ImageHeaderProbe.TryProbe([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00]));
        Assert.Null(ImageHeaderProbe.TryProbe([0xFF, 0xD8, 0xFF, 0xD9])); // JPEG EOI without SOF
        Assert.Null(ImageHeaderProbe.TryProbe([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x20, 0x01])); // Truncated JPEG segment
        Assert.Null(ImageHeaderProbe.TryProbe("RIFF\x10\x00\x00\x00WEBPVP8 "u8)); // Truncated WebP chunk
        Assert.Null(ImageHeaderProbe.TryProbe("GIF89a\x10\x00"u8)); // Truncated GIF LSD

        // BMP with int.MinValue height must never throw Math.Abs OverflowException
        var badBmp = new byte[54];
        "BM"u8.CopyTo(badBmp.AsSpan(0, 2));
        BinaryPrimitives.WriteUInt32LittleEndian(badBmp.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(badBmp.AsSpan(18, 4), 800);
        BinaryPrimitives.WriteInt32LittleEndian(badBmp.AsSpan(22, 4), int.MinValue);
        Assert.Null(ImageHeaderProbe.TryProbe(badBmp));

        // Deterministic malformed buffers across sizes
        var rng = new Random(47);
        for (int len = 1; len <= 128; len++)
        {
            var randomBytes = new byte[len];
            rng.NextBytes(randomBytes);
            randomBytes[0] = 0x13; // Avoid accidental valid magic
            Assert.Null(ImageHeaderProbe.TryProbe(randomBytes));
        }
    }
}
