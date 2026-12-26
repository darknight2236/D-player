using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DPlayer.Views.Theming;

/// <summary>
/// PointerRevealOverlay 共享渲染资产：
/// - 全局冻结的 IGN 蓝噪抖动 256×256 径向光斑位图（深色 / 浅色 / 强调高光三套）；
/// - 按圆角构建裁剪与内缩描边几何；
/// - 构建 1px 跟随边缘扫光的径向画刷与画笔。
/// </summary>
internal static class PointerRevealAssets
{
    private const int SpotlightTextureSize = 256;

    private static BitmapSource? s_darkAutoSpotlight;
    private static BitmapSource? s_lightAutoSpotlight;
    private static BitmapSource? s_forcedLightSpotlight;

    public static BitmapSource GetSpotlightBitmap(bool isDark, PointerRevealTone tone)
    {
        if (tone == PointerRevealTone.Light)
            return s_forcedLightSpotlight ??= CreateDitheredSpotlightBitmap(255, 255, 255, 62.0f);

        if (isDark)
            return s_darkAutoSpotlight ??= CreateDitheredSpotlightBitmap(244, 238, 255, 42.0f);

        return s_lightAutoSpotlight ??= CreateDitheredSpotlightBitmap(124, 92, 255, 36.0f);
    }

    public static (RadialGradientBrush Brush, Pen Pen) CreateBorderPen(
        bool isDark,
        PointerRevealTone tone,
        Point pointerPos,
        double radius)
    {
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            RadiusX = radius,
            RadiusY = radius,
            Center = pointerPos,
            GradientOrigin = pointerPos
        };

        if (tone == PointerRevealTone.Light)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF), 0.52));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else if (isDark)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x6E, 0xF0, 0xE8, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 0xD2, 0xC0, 0xFF), 0.52));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0x7C, 0x5C, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x32, 0x8B, 0x5C, 0xF6), 0.52));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x7C, 0x5C, 0xFF), 1.0));
        }

        return (brush, new Pen(brush, 1.0));
    }

    public static Geometry BuildRoundedGeometry(Rect rect, CornerRadius cr)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
            return Geometry.Empty;

        var maxR = Math.Min(rect.Width, rect.Height) * 0.5;
        var tl = Math.Clamp(cr.TopLeft, 0, maxR);
        var tr = Math.Clamp(cr.TopRight, 0, maxR);
        var br = Math.Clamp(cr.BottomRight, 0, maxR);
        var bl = Math.Clamp(cr.BottomLeft, 0, maxR);

        if (Math.Abs(tl - tr) < 0.01 && Math.Abs(tl - br) < 0.01 && Math.Abs(tl - bl) < 0.01)
        {
            var uniform = new RectangleGeometry(rect, tl, tl);
            uniform.Freeze();
            return uniform;
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(rect.Left + tl, rect.Top), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(rect.Right - tr, rect.Top), true, false);
            if (tr > 0)
                ctx.ArcTo(new Point(rect.Right, rect.Top + tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, true, false);

            ctx.LineTo(new Point(rect.Right, rect.Bottom - br), true, false);
            if (br > 0)
                ctx.ArcTo(new Point(rect.Right - br, rect.Bottom), new Size(br, br), 0, false, SweepDirection.Clockwise, true, false);

            ctx.LineTo(new Point(rect.Left + bl, rect.Bottom), true, false);
            if (bl > 0)
                ctx.ArcTo(new Point(rect.Left, rect.Bottom - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, true, false);

            ctx.LineTo(new Point(rect.Left, rect.Top + tl), true, false);
            if (tl > 0)
                ctx.ArcTo(new Point(rect.Left + tl, rect.Top), new Size(tl, tl), 0, false, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        return geo;
    }

    internal static BitmapSource CreateDitheredSpotlightBitmap(byte r, byte g, byte b, float peakAlpha)
    {
        const int size = SpotlightTextureSize;
        var stride = size * 4;
        var pixels = new byte[stride * size];

        var center = (size - 1) * 0.5f;
        var invRadius = 1.0f / (size * 0.5f);
        var rFactor = r / 255.0f;
        var gFactor = g / 255.0f;
        var bFactor = b / 255.0f;

        for (var y = 0; y < size; y++)
        {
            var dy = (y - center) * invRadius;
            var dySq = dy * dy;
            var rowOffset = y * stride;
            var ignY = 0.00583715f * y;

            for (var x = 0; x < size; x++)
            {
                var dx = (x - center) * invRadius;
                var distSq = dx * dx + dySq;
                if (distSq >= 1.0f)
                    continue;

                var dist = MathF.Sqrt(distSq);
                var cosWeight = 0.5f * (1.0f + MathF.Cos(MathF.PI * dist));
                var weight = MathF.Pow(cosWeight, 1.35f);
                var alphaF = peakAlpha * weight;
                if (alphaF <= 0.001f)
                    continue;

                // Jimenez Interleaved Gradient Noise (IGN) 1-LSB 蓝噪抖动，消除同心圆阶梯色带
                var dot = 0.06711056f * x + ignY;
                var f1 = dot - MathF.Floor(dot);
                var p = 52.9829189f * f1;
                var ign = p - MathF.Floor(p);

                var a = (int)MathF.Floor(alphaF + ign);
                if (a <= 0)
                    continue;
                if (a > 255)
                    a = 255;

                var pr = Math.Clamp((int)MathF.Floor(alphaF * rFactor + ign), 0, a);
                var pg = Math.Clamp((int)MathF.Floor(alphaF * gFactor + ign), 0, a);
                var pb = Math.Clamp((int)MathF.Floor(alphaF * bFactor + ign), 0, a);

                var idx = rowOffset + (x * 4);
                pixels[idx] = (byte)pb;
                pixels[idx + 1] = (byte)pg;
                pixels[idx + 2] = (byte)pr;
                pixels[idx + 3] = (byte)a;
            }
        }

        var bmp = BitmapSource.Create(
            size, size,
            96.0, 96.0,
            PixelFormats.Pbgra32,
            null,
            pixels,
            stride);
        bmp.Freeze();
        return bmp;
    }
}
