using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class AlbumAccentColorCalculatorTests
{
    private static byte[] CreateSolidBgra32(int width, int height, byte b, byte g, byte r, byte a = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = a;
        }
        return pixels;
    }

    private static (double S, double V) ToSv(AlbumAccentColor color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var s = max <= 0.0 ? 0.0 : (max - min) / max;
        return (s, max);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Calculate_PureBlueAndWarmOrange_ReturnsMatchingHueAndThemeAlphaBounds(bool isDarkTheme)
    {
        var bluePixels = CreateSolidBgra32(8, 8, b: 230, g: 110, r: 30);
        var orangePixels = CreateSolidBgra32(8, 8, b: 25, g: 130, r: 240);

        var blueResult = AlbumAccentColorCalculator.Calculate(bluePixels, 8, 8, isDarkTheme);
        var orangeResult = AlbumAccentColorCalculator.Calculate(orangePixels, 8, 8, isDarkTheme);

        Assert.NotNull(blueResult);
        Assert.NotNull(orangeResult);

        var maxAlpha = isDarkTheme ? (byte)0x32 : (byte)0x28;
        Assert.InRange(blueResult.Value.A, (byte)1, maxAlpha);
        Assert.InRange(orangeResult.Value.A, (byte)1, maxAlpha);

        Assert.True(blueResult.Value.B > blueResult.Value.R,
            $"Expected B > R for blue cover, got R={blueResult.Value.R}, B={blueResult.Value.B}");
        Assert.True(orangeResult.Value.R > orangeResult.Value.B,
            $"Expected R > B for warm orange cover, got R={orangeResult.Value.R}, B={orangeResult.Value.B}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Calculate_AchromaticOrTransparentInputs_ReturnsNull(bool isDarkTheme)
    {
        var pureBlack = CreateSolidBgra32(8, 8, 0, 0, 0);
        var pureWhite = CreateSolidBgra32(8, 8, 255, 255, 255);
        var pureGray = CreateSolidBgra32(8, 8, 128, 128, 128);
        var lowSatGray = CreateSolidBgra32(8, 8, 120, 125, 130);
        var transparentColor = CreateSolidBgra32(8, 8, 255, 0, 0, a: 0);

        Assert.Null(AlbumAccentColorCalculator.Calculate(pureBlack, 8, 8, isDarkTheme));
        Assert.Null(AlbumAccentColorCalculator.Calculate(pureWhite, 8, 8, isDarkTheme));
        Assert.Null(AlbumAccentColorCalculator.Calculate(pureGray, 8, 8, isDarkTheme));
        Assert.Null(AlbumAccentColorCalculator.Calculate(lowSatGray, 8, 8, isDarkTheme));
        Assert.Null(AlbumAccentColorCalculator.Calculate(transparentColor, 8, 8, isDarkTheme));
    }

    [Fact]
    public void Calculate_InvalidDimensionsOrBuffers_ReturnsNullSafely()
    {
        var validPixels = CreateSolidBgra32(4, 4, 220, 100, 20);

        Assert.Null(AlbumAccentColorCalculator.Calculate(ReadOnlySpan<byte>.Empty, 8, 8, true));
        Assert.Null(AlbumAccentColorCalculator.Calculate(ReadOnlySpan<byte>.Empty, 0, 0, false));
        Assert.Null(AlbumAccentColorCalculator.Calculate(validPixels, 0, 4, true));
        Assert.Null(AlbumAccentColorCalculator.Calculate(validPixels, 4, 0, true));
        Assert.Null(AlbumAccentColorCalculator.Calculate(validPixels, -4, 4, true));
        Assert.Null(AlbumAccentColorCalculator.Calculate(validPixels, 4, -4, false));
        Assert.Null(AlbumAccentColorCalculator.Calculate(validPixels, 5, 4, true)); // 64 < 80 bytes
        Assert.Null(AlbumAccentColorCalculator.Calculate(validPixels, int.MaxValue, int.MaxValue, true));
    }

    [Theory]
    [InlineData(true, 0.32, 0.58, 0.62, 0.84, 0x32)]
    [InlineData(false, 0.28, 0.52, 0.58, 0.78, 0x28)]
    public void Calculate_ExtremeNeonColors_AreClampedToComfortableRange(
        bool isDarkTheme, double minS, double maxS, double minV, double maxV, byte maxAlpha)
    {
        // Extreme neon magenta: R=255, G=0, B=255 (S=1.0, V=1.0)
        var neonPixels = CreateSolidBgra32(8, 8, b: 255, g: 0, r: 255);

        var result = AlbumAccentColorCalculator.Calculate(neonPixels, 8, 8, isDarkTheme);

        Assert.NotNull(result);
        Assert.InRange(result.Value.A, (byte)1, maxAlpha);

        var (s, v) = ToSv(result.Value);
        const double tolerance = 0.02;
        Assert.InRange(s, minS - tolerance, maxS + tolerance);
        Assert.InRange(v, minV - tolerance, maxV + tolerance);
    }

    [Fact]
    public void Calculate_TooFewChromaticPixels_ReturnsNull()
    {
        // 10x10 = 100 pixels, only 2 pixels (~2% < 3%) are saturated blue, rest black
        var pixels = CreateSolidBgra32(10, 10, 0, 0, 0);
        for (var p = 0; p < 2; p++)
        {
            var offset = p * 4;
            pixels[offset] = 255;
            pixels[offset + 1] = 80;
            pixels[offset + 2] = 10;
            pixels[offset + 3] = 255;
        }

        Assert.Null(AlbumAccentColorCalculator.Calculate(pixels, 10, 10, true));
    }
}
