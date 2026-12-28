using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class CoverBoxBlurCalculatorTests
{
    [Fact]
    public void TryBlurBgra32_EmptyBuffers_ReturnsFalse()
    {
        var ok = CoverBoxBlurCalculator.TryBlurBgra32([], 1, 1, radius: 1, passes: 1, []);
        Assert.False(ok);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    [InlineData(-1, 2)]
    [InlineData(2, -1)]
    public void TryBlurBgra32_InvalidDimensions_ReturnsFalse(int width, int height)
    {
        var buf = new byte[64];
        var ok = CoverBoxBlurCalculator.TryBlurBgra32(buf, width, height, radius: 1, passes: 1, buf);
        Assert.False(ok);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(-2, -3)]
    public void TryBlurBgra32_NegativeRadiusOrPasses_ReturnsFalse(int radius, int passes)
    {
        var src = new byte[16];
        var dst = new byte[16];
        Assert.False(CoverBoxBlurCalculator.TryBlurBgra32(src, 2, 2, radius, passes, dst));
    }

    [Fact]
    public void TryBlurBgra32_ShortDestinationOrSourceBuffer_ReturnsFalse()
    {
        var src = new byte[16];
        var shortDst = new byte[15];
        Assert.False(CoverBoxBlurCalculator.TryBlurBgra32(src, 2, 2, radius: 1, passes: 1, shortDst));

        var shortSrc = new byte[15];
        var dst = new byte[16];
        Assert.False(CoverBoxBlurCalculator.TryBlurBgra32(shortSrc, 2, 2, radius: 1, passes: 1, dst));
    }

    [Fact]
    public void TryBlurBgra32_OverflowingDimensions_ReturnsFalse()
    {
        var buf = new byte[64];
        Assert.False(CoverBoxBlurCalculator.TryBlurBgra32(buf, int.MaxValue, 4, radius: 1, passes: 1, buf));
        Assert.False(CoverBoxBlurCalculator.TryBlurBgra32(buf, int.MaxValue, int.MaxValue, radius: 1, passes: 1, buf));
    }

    [Fact]
    public void TryBlurBgra32_SinglePixel_PreservesBgrAndForcesOpaqueAlpha()
    {
        byte[] src = [17, 128, 244, 0];
        byte[] dst = [0, 0, 0, 0];

        Assert.True(CoverBoxBlurCalculator.TryBlurBgra32(src, 1, 1, radius: 4, passes: 2, dst));
        Assert.Equal([17, 128, 244, 255], dst);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    public void TryBlurBgra32_ZeroRadiusOrZeroPasses_CopiesBgrVerbatimAndForcesOpaqueAlpha(int radius, int passes)
    {
        byte[] src =
        [
            10, 20, 30, 0,
            40, 50, 60, 123,
        ];
        var dst = new byte[src.Length];

        Assert.True(CoverBoxBlurCalculator.TryBlurBgra32(src, 2, 1, radius, passes, dst));
        Assert.Equal([10, 20, 30, 255, 40, 50, 60, 255], dst);
    }

    [Fact]
    public void TryBlurBgra32_NonSquareSharpEdge_SoftensMonotonicallyForcesAlphaAndSecondPassIsSmoother()
    {
        const int width = 5;
        const int height = 2;
        var src = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte value = x < 3 ? (byte)0 : (byte)255;
                int offset = (y * width + x) * 4;
                src[offset] = value;
                src[offset + 1] = value;
                src[offset + 2] = value;
                src[offset + 3] = (byte)(x * 30);
            }
        }

        var onePass = new byte[src.Length];
        var twoPass = new byte[src.Length];

        Assert.True(CoverBoxBlurCalculator.TryBlurBgra32(src, width, height, radius: 1, passes: 1, onePass));
        Assert.True(CoverBoxBlurCalculator.TryBlurBgra32(src, width, height, radius: 1, passes: 2, twoPass));

        for (int i = 0; i < src.Length; i += 4)
        {
            Assert.Equal(255, onePass[i + 3]);
            Assert.Equal(255, twoPass[i + 3]);
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width - 1; x++)
            {
                int curr = (y * width + x) * 4;
                int next = curr + 4;
                Assert.True(onePass[curr] <= onePass[next]);
                Assert.True(twoPass[curr] <= twoPass[next]);
            }

            // Sharp transition between x=2 and x=3 should be softened on pass 1.
            int p2 = (y * width + 2) * 4;
            int p3 = (y * width + 3) * 4;
            Assert.InRange(onePass[p2], 1, 254);
            Assert.InRange(onePass[p3], 1, 254);
        }

        Assert.True(ComputeEdgeEnergy(twoPass, width) < ComputeEdgeEnergy(onePass, width));
    }

    private static double ComputeEdgeEnergy(byte[] pixels, int width)
    {
        double sum = 0;
        for (int x = 0; x < width - 1; x++)
        {
            int diff = pixels[(x + 1) * 4] - pixels[x * 4];
            sum += diff * diff;
        }
        return sum;
    }
}
