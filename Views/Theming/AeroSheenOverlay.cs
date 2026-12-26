using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DPlayer.Models;

namespace DPlayer.Views.Theming;

/// <summary>
/// 顶层斜向玻璃泛光叠层：使用连续余弦包络 + Jimenez Interleaved Gradient Noise (IGN) 1-LSB 蓝噪抖动
/// 生成与屏幕物理像素 1:1 对齐的预乘位图，从数学上彻底消除 WPF 8-bit 线性渐变在低透明度下的阶梯色带。
/// 窗口静止时零重绘，缩放时轻量防抖重建，Unloaded 时自动退订并释放位图引用。
/// </summary>
public sealed class AeroSheenOverlay : FrameworkElement
{
    private const int MaxPixelWidth = 2560;
    private const int MaxPixelHeight = 1600;
    private const float DirX = 1.0f;
    private const float DirY = 0.68f;
    private const float DirLenSq = DirX * DirX + DirY * DirY;
    private const float StartY = 0.16f;
    private const float BandCenter = 0.44f;
    private const float BandHalfWidth = 0.25f;

    private const float DarkMaxAlpha = 9.0f;
    private const float DarkRedTint = 0.93f;
    private const float DarkGreenTint = 0.90f;
    private const float LightMaxAlpha = 44.0f;

    private BitmapSource? _bitmap;
    private int _renderedPixelWidth;
    private int _renderedPixelHeight;
    private bool _renderedIsDark;
    private bool _isThemeSubscribed;
    private DispatcherTimer? _resizeDebounceTimer;

    public AeroSheenOverlay()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
            _isThemeSubscribed = true;
        }

        RebuildBitmap(force: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
            _isThemeSubscribed = false;
        }

        StopResizeTimer();
        _bitmap = null;
        _renderedPixelWidth = 0;
        _renderedPixelHeight = 0;
    }

    private void OnEffectiveThemeChanged(AppThemeMode _)
    {
        if (!IsLoaded)
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => RebuildBitmap(force: true));
            return;
        }

        RebuildBitmap(force: true);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (!IsLoaded)
            return;

        if (_bitmap is null)
        {
            RebuildBitmap(force: false);
            return;
        }

        ScheduleResizeRebuild();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsLoaded)
            RebuildBitmap(force: true);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_bitmap is not null && ActualWidth > 0 && ActualHeight > 0)
        {
            drawingContext.DrawImage(_bitmap, new Rect(0, 0, ActualWidth, ActualHeight));
        }
    }

    private void ScheduleResizeRebuild()
    {
        if (_resizeDebounceTimer is null)
        {
            _resizeDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _resizeDebounceTimer.Tick += OnResizeDebounceTick;
        }

        _resizeDebounceTimer.Stop();
        _resizeDebounceTimer.Start();
    }

    private void OnResizeDebounceTick(object? sender, EventArgs e)
    {
        StopResizeTimer();
        if (IsLoaded)
            RebuildBitmap(force: false);
    }

    private void StopResizeTimer()
    {
        if (_resizeDebounceTimer is null)
            return;

        _resizeDebounceTimer.Stop();
        _resizeDebounceTimer.Tick -= OnResizeDebounceTick;
        _resizeDebounceTimer = null;
    }

    private void RebuildBitmap(bool force)
    {
        if (ActualWidth < 2 || ActualHeight < 2)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var targetW = Math.Clamp((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), 2, MaxPixelWidth);
        var targetH = Math.Clamp((int)Math.Ceiling(ActualHeight * dpi.DpiScaleY), 2, MaxPixelHeight);
        var isDark = ThemeManager.IsDarkEffective;

        if (!force &&
            _bitmap is not null &&
            _renderedPixelWidth == targetW &&
            _renderedPixelHeight == targetH &&
            _renderedIsDark == isDark)
        {
            return;
        }

        _bitmap = CreateDitheredSheenBitmap(targetW, targetH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, isDark);
        _renderedPixelWidth = targetW;
        _renderedPixelHeight = targetH;
        _renderedIsDark = isDark;
        InvalidateVisual();
    }

    internal static BitmapSource CreateDitheredSheenBitmap(
        int width,
        int height,
        double dpiX,
        double dpiY,
        bool isDark)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];

        var invW = 1.0f / width;
        var invH = 1.0f / height;
        var invHalfWidth = 1.0f / BandHalfWidth;
        var invDirLenSq = 1.0f / DirLenSq;
        var maxAlpha = isDark ? DarkMaxAlpha : LightMaxAlpha;
        var rTint = isDark ? DarkRedTint : 1.0f;
        var gTint = isDark ? DarkGreenTint : 1.0f;

        for (var y = 0; y < height; y++)
        {
            var ny = (y + 0.5f) * invH;
            var yProj = (ny - StartY) * DirY;
            var rowOffset = y * stride;
            var ignY = 0.00583715f * y;

            for (var x = 0; x < width; x++)
            {
                var nx = (x + 0.5f) * invW;
                var t = (nx * DirX + yProj) * invDirLenSq;
                var d = (t - BandCenter) * invHalfWidth;
                if (d <= -1.0f || d >= 1.0f)
                    continue;

                // C1 连续余弦钟形包络（边缘与峰值均零折角）
                var w = 0.5f * (1.0f + MathF.Cos(MathF.PI * d));
                var alphaF = maxAlpha * w;
                if (alphaF <= 0.001f)
                    continue;

                // Jimenez Interleaved Gradient Noise (IGN) 蓝噪随机舍入，消除 8-bit 阶梯色带
                var dot = 0.06711056f * x + ignY;
                var f1 = dot - MathF.Floor(dot);
                var p = 52.9829189f * f1;
                var ign = p - MathF.Floor(p);

                var a = (int)MathF.Floor(alphaF + ign);
                if (a <= 0)
                    continue;
                if (a > 255)
                    a = 255;

                var idx = rowOffset + (x * 4);
                var aByte = (byte)a;
                if (isDark)
                {
                    var r = (int)MathF.Floor(alphaF * rTint + ign);
                    var g = (int)MathF.Floor(alphaF * gTint + ign);
                    pixels[idx] = aByte;                         // B (premultiplied)
                    pixels[idx + 1] = (byte)Math.Min(a, Math.Max(0, g)); // G
                    pixels[idx + 2] = (byte)Math.Min(a, Math.Max(0, r)); // R
                    pixels[idx + 3] = aByte;                     // A
                }
                else
                {
                    pixels[idx] = aByte;
                    pixels[idx + 1] = aByte;
                    pixels[idx + 2] = aByte;
                    pixels[idx + 3] = aByte;
                }
            }
        }

        var bmp = BitmapSource.Create(
            width, height,
            dpiX > 0 ? dpiX : 96.0,
            dpiY > 0 ? dpiY : 96.0,
            PixelFormats.Pbgra32,
            null,
            pixels,
            stride);
        bmp.Freeze();
        return bmp;
    }
}
