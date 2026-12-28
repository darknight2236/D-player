namespace DPlayer.Models;

/// <summary>
/// 纯托管 BGRA32 可分离盒式模糊计算器（零 UI 依赖，边缘钳位并强制输出不透明 Alpha）。
/// </summary>
public static class CoverBoxBlurCalculator
{
    public static bool TryBlurBgra32(
        ReadOnlySpan<byte> sourcePixels,
        int width,
        int height,
        int radius,
        int passes,
        Span<byte> destinationPixels)
    {
        if (width <= 0 || height <= 0 || radius < 0 || passes < 0)
            return false;

        long totalBytesLong;
        try
        {
            totalBytesLong = checked((long)width * height * 4);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (totalBytesLong > sourcePixels.Length || totalBytesLong > destinationPixels.Length)
            return false;

        var totalBytes = (int)totalBytesLong;
        if (passes == 0 || radius == 0)
        {
            sourcePixels[..totalBytes].CopyTo(destinationPixels[..totalBytes]);
            ForceOpaqueAlpha(destinationPixels[..totalBytes]);
            return true;
        }

        var work = new byte[totalBytes];
        var temp = new byte[totalBytes];
        sourcePixels[..totalBytes].CopyTo(work);

        for (var pass = 0; pass < passes; pass++)
        {
            BlurHorizontal(work, temp, width, height, radius);
            BlurVertical(temp, work, width, height, radius);
        }

        work.AsSpan().CopyTo(destinationPixels[..totalBytes]);
        ForceOpaqueAlpha(destinationPixels[..totalBytes]);
        return true;
    }

    private static void BlurHorizontal(byte[] source, byte[] destination, int width, int height, int radius)
    {
        var maxX = width - 1;
        var stride = width * 4;
        var windowSize = (long)radius * 2 + 1;
        var leftClampedCount = (long)radius + 1;
        var rightClampedCount = Math.Max(0L, (long)radius - maxX);
        var interiorMax = Math.Min(radius, maxX);

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * stride;
            long sumB = source[rowOffset] * leftClampedCount;
            long sumG = source[rowOffset + 1] * leftClampedCount;
            long sumR = source[rowOffset + 2] * leftClampedCount;

            for (var dx = 1; dx <= interiorMax; dx++)
            {
                var offset = rowOffset + dx * 4;
                sumB += source[offset];
                sumG += source[offset + 1];
                sumR += source[offset + 2];
            }

            if (rightClampedCount > 0)
            {
                var rightOffset = rowOffset + maxX * 4;
                sumB += source[rightOffset] * rightClampedCount;
                sumG += source[rightOffset + 1] * rightClampedCount;
                sumR += source[rightOffset + 2] * rightClampedCount;
            }

            for (var x = 0; x < width; x++)
            {
                var dstOffset = rowOffset + x * 4;
                destination[dstOffset] = (byte)(sumB / windowSize);
                destination[dstOffset + 1] = (byte)(sumG / windowSize);
                destination[dstOffset + 2] = (byte)(sumR / windowSize);
                destination[dstOffset + 3] = 255;

                if (x < maxX)
                {
                    var removeX = (int)Math.Clamp((long)x - radius, 0L, maxX);
                    var addX = (int)Math.Clamp((long)x + radius + 1, 0L, maxX);
                    var removeOffset = rowOffset + removeX * 4;
                    var addOffset = rowOffset + addX * 4;
                    sumB += source[addOffset] - source[removeOffset];
                    sumG += source[addOffset + 1] - source[removeOffset + 1];
                    sumR += source[addOffset + 2] - source[removeOffset + 2];
                }
            }
        }
    }

    private static void BlurVertical(byte[] source, byte[] destination, int width, int height, int radius)
    {
        var maxY = height - 1;
        var stride = width * 4;
        var windowSize = (long)radius * 2 + 1;
        var topClampedCount = (long)radius + 1;
        var bottomClampedCount = Math.Max(0L, (long)radius - maxY);
        var interiorMax = Math.Min(radius, maxY);

        for (var x = 0; x < width; x++)
        {
            var colOffset = x * 4;
            long sumB = source[colOffset] * topClampedCount;
            long sumG = source[colOffset + 1] * topClampedCount;
            long sumR = source[colOffset + 2] * topClampedCount;

            for (var dy = 1; dy <= interiorMax; dy++)
            {
                var offset = dy * stride + colOffset;
                sumB += source[offset];
                sumG += source[offset + 1];
                sumR += source[offset + 2];
            }

            if (bottomClampedCount > 0)
            {
                var bottomOffset = maxY * stride + colOffset;
                sumB += source[bottomOffset] * bottomClampedCount;
                sumG += source[bottomOffset + 1] * bottomClampedCount;
                sumR += source[bottomOffset + 2] * bottomClampedCount;
            }

            for (var y = 0; y < height; y++)
            {
                var dstOffset = y * stride + colOffset;
                destination[dstOffset] = (byte)(sumB / windowSize);
                destination[dstOffset + 1] = (byte)(sumG / windowSize);
                destination[dstOffset + 2] = (byte)(sumR / windowSize);
                destination[dstOffset + 3] = 255;

                if (y < maxY)
                {
                    var removeY = (int)Math.Clamp((long)y - radius, 0L, maxY);
                    var addY = (int)Math.Clamp((long)y + radius + 1, 0L, maxY);
                    var removeOffset = removeY * stride + colOffset;
                    var addOffset = addY * stride + colOffset;
                    sumB += source[addOffset] - source[removeOffset];
                    sumG += source[addOffset + 1] - source[removeOffset + 1];
                    sumR += source[addOffset + 2] - source[removeOffset + 2];
                }
            }
        }
    }

    private static void ForceOpaqueAlpha(Span<byte> pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;
    }
}
