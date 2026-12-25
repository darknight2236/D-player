namespace DPlayer.Models;

/// <summary>从专辑封面提取并经过主题安全钳制的氛围主色（ARGB）。</summary>
public readonly record struct AlbumAccentColor(byte A, byte R, byte G, byte B);

/// <summary>
/// 从 BGRA32 封面像素缓冲提取低扰动氛围主色的纯算法实现（零 UI 框架依赖）。
/// </summary>
public static class AlbumAccentColorCalculator
{
    private const byte MinAlpha = 128;
    private const double MinValueThreshold = 0.14;
    private const double MaxHighlightValue = 0.96;
    private const double MaxHighlightSaturation = 0.18;
    private const double MinSaturationThreshold = 0.15;
    private const double MinValidPixelRatio = 0.03;
    private const double MinMeanResultantLength = 0.15;

    private const byte DarkThemeAlpha = 0x30;
    private const double DarkThemeMinS = 0.32;
    private const double DarkThemeMaxS = 0.58;
    private const double DarkThemeMinV = 0.62;
    private const double DarkThemeMaxV = 0.84;

    private const byte LightThemeAlpha = 0x26;
    private const double LightThemeMinS = 0.28;
    private const double LightThemeMaxS = 0.52;
    private const double LightThemeMinV = 0.58;
    private const double LightThemeMaxV = 0.78;

    /// <summary>
    /// 从 BGRA32 像素缓冲中计算适合作为动态氛围层着色使用的主色；
    /// 当输入无效、全灰/全黑/全白/全透明或主色相不明确时返回 <c>null</c>。
    /// </summary>
    public static AlbumAccentColor? Calculate(
        ReadOnlySpan<byte> bgra32Pixels,
        int width,
        int height,
        bool isDarkTheme)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var totalPixels = (long)width * height;
        if (totalPixels > bgra32Pixels.Length / 4)
        {
            return null;
        }

        double cosSum = 0;
        double sinSum = 0;
        double sSum = 0;
        double vSum = 0;
        double weightSum = 0;
        long validCount = 0;

        for (var p = 0L; p < totalPixels; p++)
        {
            var offset = (int)(p * 4);
            var aByte = bgra32Pixels[offset + 3];
            if (aByte < MinAlpha)
            {
                continue;
            }

            var r = bgra32Pixels[offset + 2] / 255.0;
            var g = bgra32Pixels[offset + 1] / 255.0;
            var b = bgra32Pixels[offset] / 255.0;

            var max = Math.Max(r, Math.Max(g, b));
            if (max < MinValueThreshold)
            {
                continue;
            }

            var min = Math.Min(r, Math.Min(g, b));
            var delta = max - min;
            var s = max <= 0.0 ? 0.0 : delta / max;

            if (s < MinSaturationThreshold || (max > MaxHighlightValue && s < MaxHighlightSaturation))
            {
                continue;
            }

            var hueDeg = ComputeHueDegrees(r, g, b, max, delta);
            var weight = s * (0.4 + 0.6 * max);
            var hueRad = hueDeg * (Math.PI / 180.0);

            cosSum += weight * Math.Cos(hueRad);
            sinSum += weight * Math.Sin(hueRad);
            sSum += weight * s;
            vSum += weight * max;
            weightSum += weight;
            validCount++;
        }

        if (validCount < totalPixels * MinValidPixelRatio || weightSum <= 0.0)
        {
            return null;
        }

        var vectorMagnitude = Math.Sqrt(cosSum * cosSum + sinSum * sinSum);
        if (vectorMagnitude / weightSum < MinMeanResultantLength)
        {
            return null;
        }

        var dominantHueDeg = Math.Atan2(sinSum, cosSum) * (180.0 / Math.PI);
        if (dominantHueDeg < 0.0)
        {
            dominantHueDeg += 360.0;
        }

        var avgS = sSum / weightSum;
        var avgV = vSum / weightSum;

        double targetS;
        double targetV;
        byte targetA;
        if (isDarkTheme)
        {
            targetS = Math.Clamp(avgS, DarkThemeMinS, DarkThemeMaxS);
            targetV = Math.Clamp(avgV, DarkThemeMinV, DarkThemeMaxV);
            targetA = DarkThemeAlpha;
        }
        else
        {
            targetS = Math.Clamp(avgS, LightThemeMinS, LightThemeMaxS);
            targetV = Math.Clamp(avgV, LightThemeMinV, LightThemeMaxV);
            targetA = LightThemeAlpha;
        }

        var (rOut, gOut, bOut) = HsvToRgbBytes(dominantHueDeg, targetS, targetV);
        return new AlbumAccentColor(targetA, rOut, gOut, bOut);
    }

    private static double ComputeHueDegrees(double r, double g, double b, double max, double delta)
    {
        if (delta <= 0.0)
        {
            return 0.0;
        }

        double hue;
        if (max == r)
        {
            hue = 60.0 * (((g - b) / delta) + (g < b ? 6.0 : 0.0));
        }
        else if (max == g)
        {
            hue = 60.0 * (((b - r) / delta) + 2.0);
        }
        else
        {
            hue = 60.0 * (((r - g) / delta) + 4.0);
        }

        return hue < 0.0 ? hue + 360.0 : hue;
    }

    private static (byte R, byte G, byte B) HsvToRgbBytes(double hueDeg, double s, double v)
    {
        var normalizedHue = hueDeg % 360.0;
        if (normalizedHue < 0.0)
        {
            normalizedHue += 360.0;
        }

        var c = v * s;
        var x = c * (1.0 - Math.Abs((normalizedHue / 60.0) % 2.0 - 1.0));
        var m = v - c;

        var (r1, g1, b1) = normalizedHue switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return (
            ToByte(r1 + m),
            ToByte(g1 + m),
            ToByte(b1 + m));
    }

    private static byte ToByte(double channel)
        => (byte)Math.Clamp((int)Math.Round(channel * 255.0), 0, 255);
}
