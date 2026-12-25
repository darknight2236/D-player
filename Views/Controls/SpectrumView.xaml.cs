// Views/Controls/SpectrumView.xaml.cs
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DPlayer.Models;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Controls;

/// <summary>
/// 音频频谱可视化控件 —— 显示 32 条垂直频谱柱，自适应深/浅双主题与多种配色方案。
/// 按需挂接 CompositionTarget.Rendering：柱体收敛或控件不可见/卸载时自动解绑（空闲 0% 开销）。
/// </summary>
public partial class SpectrumView : UserControl
{
    private const int BarCount = 32;
    private const double BarSpacing = 2.0;
    private const double MinBarHeight = 0.0;
    private const double MaxBarHeight = 118.0;
    private const double IdleSnapThreshold = 0.4;
    private const double AnimationSmoothFactor = 0.3;
    private const double ConvergenceEpsilon = 0.25;

    private readonly Rectangle[] _bars = new Rectangle[BarCount];
    private readonly LinearGradientBrush[] _darkGradients = new LinearGradientBrush[3];
    private readonly LinearGradientBrush[] _lightGradients = new LinearGradientBrush[3];
    private readonly SolidColorBrush[] _darkRainbowBrushes = new SolidColorBrush[BarCount];
    private readonly SolidColorBrush[] _lightRainbowBrushes = new SolidColorBrush[BarCount];
    private readonly double[] _targetHeights = new double[BarCount];
    private bool _isDarkTheme = ThemeManager.IsDarkEffective;
    private bool _isThemeSubscribed;
    private bool _isRenderingHooked;

    internal bool IsRenderingAttached => _isRenderingHooked;

    public SpectrumView()
    {
        InitializeComponent();
        InitializeBars();
        InitializeGradients();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                if (NeedsAnimation())
                    AttachRendering();
            }
            else
            {
                DetachRendering();
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
            _isThemeSubscribed = true;
        }

        bool isDark = ThemeManager.IsDarkEffective;
        if (_isDarkTheme != isDark)
        {
            _isDarkTheme = isDark;
            ApplyColorTheme(ColorTheme);
        }

        if (NeedsAnimation())
            AttachRendering();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
            _isThemeSubscribed = false;
        }

        DetachRendering();
    }

    private void OnEffectiveThemeChanged(AppThemeMode mode)
    {
        _isDarkTheme = mode == AppThemeMode.Dark;
        ApplyColorTheme(ColorTheme);
        InvalidateVisual();
    }

    private void InitializeBars()
    {
        // 等待 ActualWidth 可用
        SizeChanged += (_, _) => RecalculateBarLayout();
    }

    private void RecalculateBarLayout()
    {
        if (ActualWidth <= 0) return;

        double barWidth = Math.Max(0, (ActualWidth - (BarCount - 1) * BarSpacing) / BarCount);

        if (_bars[0] == null)
        {
            SpectrumCanvas.Children.Clear();
            for (int i = 0; i < BarCount; i++)
            {
                var bar = new Rectangle
                {
                    Width = barWidth,
                    Height = MinBarHeight,
                    Visibility = Visibility.Collapsed,
                    RadiusX = 2,
                    RadiusY = 2
                };

                Canvas.SetLeft(bar, i * (barWidth + BarSpacing));
                Canvas.SetBottom(bar, 0);

                SpectrumCanvas.Children.Add(bar);
                _bars[i] = bar;
            }

            ApplyColorTheme(ColorTheme);
        }
        else
        {
            // 原地更新宽度与位置，保留每根柱子的 Fill（ColorTheme）与当前 Height。
            for (int i = 0; i < BarCount; i++)
            {
                var bar = _bars[i];
                if (bar == null) continue;
                bar.Width = barWidth;
                Canvas.SetLeft(bar, i * (barWidth + BarSpacing));
            }
        }

        if (NeedsAnimation())
            AttachRendering();
    }

    private void AttachRendering()
    {
        if (_isRenderingHooked || !IsLoaded || !IsVisible)
            return;

        CompositionTarget.Rendering += OnRendering;
        _isRenderingHooked = true;
    }

    private void DetachRendering()
    {
        if (!_isRenderingHooked)
            return;

        CompositionTarget.Rendering -= OnRendering;
        _isRenderingHooked = false;
    }

    private bool NeedsAnimation()
    {
        if (!IsLoaded || !IsVisible || _bars[0] == null)
            return false;

        for (int i = 0; i < BarCount; i++)
        {
            var bar = _bars[i];
            if (bar == null) continue;

            double targetHeight = SanitizeTargetHeight(_targetHeights[i]);
            double currentHeight = double.IsFinite(bar.Height) ? bar.Height : MinBarHeight;
            if (Math.Abs(targetHeight - currentHeight) >= ConvergenceEpsilon)
                return true;

            if (targetHeight == MinBarHeight && currentHeight > MinBarHeight)
                return true;
        }
        return false;
    }

    private void InitializeGradients()
    {
        // 深色主题（柔和亮紫 / 冰蓝 / 翡翠绿）
        _darkGradients[0] = CreateGradient(Color.FromRgb(0x7C, 0x4D, 0xFF), Color.FromRgb(0xB8, 0x9E, 0xFF));
        _darkGradients[1] = CreateGradient(Color.FromRgb(0x21, 0x96, 0xF3), Color.FromRgb(0x7A, 0xC7, 0xFF));
        _darkGradients[2] = CreateGradient(Color.FromRgb(0x38, 0xA1, 0x69), Color.FromRgb(0x86, 0xE0, 0xA3));

        // 浅色主题（加深下端饱和度与明度对比，避免在霜白底上发淡）
        _lightGradients[0] = CreateGradient(Color.FromRgb(0x51, 0x2D, 0xA8), Color.FromRgb(0x7C, 0x4D, 0xFF));
        _lightGradients[1] = CreateGradient(Color.FromRgb(0x0D, 0x47, 0xA1), Color.FromRgb(0x21, 0x96, 0xF3));
        _lightGradients[2] = CreateGradient(Color.FromRgb(0x1B, 0x5E, 0x20), Color.FromRgb(0x43, 0xA0, 0x47));

        // 彩虹主题 (index 3)：从左(红)到右(紫)均匀渐变，深/浅主题分别控制亮度
        for (int i = 0; i < BarCount; i++)
        {
            float hue = 0f + (300f / 31f) * i;

            var darkBrush = new SolidColorBrush(HsvToRgb(hue, 0.90f, 1.0f));
            darkBrush.Freeze();
            _darkRainbowBrushes[i] = darkBrush;

            var lightBrush = new SolidColorBrush(HsvToRgb(hue, 0.90f, 0.72f));
            lightBrush.Freeze();
            _lightRainbowBrushes[i] = lightBrush;
        }
    }

    private static LinearGradientBrush CreateGradient(Color bottom, Color top)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 1),
            EndPoint = new Point(0, 0)
        };
        brush.GradientStops.Add(new GradientStop(bottom, 0));
        brush.GradientStops.Add(new GradientStop(top, 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>HSV 转 RGB（h: 0-360, s: 0-1, v: 0-1）</summary>
    private static Color HsvToRgb(float h, float s, float v)
    {
        float c = v * s;
        float x = c * (1 - MathF.Abs(h / 60 % 2 - 1));
        float m = v - c;
        float r, g, b;

        if (h < 60) { r = c; g = x; b = 0; }
        else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; }
        else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }

        return Color.FromRgb(
            (byte)((r + m) * 255),
            (byte)((g + m) * 255),
            (byte)((b + m) * 255));
    }

    private static double ComputeTargetHeight(float sample)
    {
        if (!float.IsFinite(sample) || sample <= 0f)
            return MinBarHeight;

        double height = Math.Clamp((double)sample, 0.0, 1.0) * MaxBarHeight;
        return height < IdleSnapThreshold ? MinBarHeight : height;
    }

    private static double SanitizeTargetHeight(double value)
    {
        if (!double.IsFinite(value) || value < IdleSnapThreshold)
            return MinBarHeight;

        return Math.Clamp(value, MinBarHeight, MaxBarHeight);
    }

    private static void SetBarHeight(Rectangle bar, double height, double targetHeight)
    {
        double resolved = !double.IsFinite(height) ||
                          height <= MinBarHeight ||
                          (targetHeight == MinBarHeight && height < IdleSnapThreshold)
            ? MinBarHeight
            : Math.Clamp(height, MinBarHeight, MaxBarHeight);

        bar.Height = resolved;
        bar.Visibility = resolved > MinBarHeight ? Visibility.Visible : Visibility.Collapsed;
    }

    // 依赖属性：频谱数据
    public static readonly DependencyProperty SpectrumDataProperty =
        DependencyProperty.Register(
            nameof(SpectrumData),
            typeof(float[]),
            typeof(SpectrumView),
            new PropertyMetadata(new float[32], OnSpectrumDataChanged));

    public float[] SpectrumData
    {
        get => (float[])GetValue(SpectrumDataProperty);
        set => SetValue(SpectrumDataProperty, value);
    }

    // 依赖属性：颜色主题
    public static readonly DependencyProperty ColorThemeProperty =
        DependencyProperty.Register(
            nameof(ColorTheme),
            typeof(int),
            typeof(SpectrumView),
            new PropertyMetadata(0, OnColorThemeChanged));

    public int ColorTheme
    {
        get => (int)GetValue(ColorThemeProperty);
        set => SetValue(ColorThemeProperty, value);
    }

    private static void OnSpectrumDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpectrumView view && e.NewValue is float[] data && data.Length >= BarCount)
        {
            for (int i = 0; i < BarCount; i++)
                view._targetHeights[i] = ComputeTargetHeight(data[i]);

            if (view.NeedsAnimation())
                view.AttachRendering();
        }
    }

    private static void OnColorThemeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpectrumView view && e.NewValue is int theme)
            view.ApplyColorTheme(theme);
    }

    private void ApplyColorTheme(int theme)
    {
        if (theme == 3) // 彩虹主题：每个柱子不同颜色
        {
            var rainbow = _isDarkTheme ? _darkRainbowBrushes : _lightRainbowBrushes;
            for (int i = 0; i < BarCount; i++)
            {
                if (_bars[i] != null)
                    _bars[i].Fill = rainbow[i];
            }
        }
        else
        {
            var gradients = _isDarkTheme ? _darkGradients : _lightGradients;
            var brush = gradients[Math.Clamp(theme, 0, 2)];
            foreach (var bar in _bars)
            {
                if (bar != null)
                    bar.Fill = brush;
            }
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsLoaded || !IsVisible || _bars[0] == null)
        {
            DetachRendering();
            return;
        }

        bool anyMoving = false;
        for (int i = 0; i < BarCount; i++)
        {
            var bar = _bars[i];
            if (bar == null) continue;

            double targetHeight = SanitizeTargetHeight(_targetHeights[i]);
            double currentHeight = double.IsFinite(bar.Height) ? bar.Height : MinBarHeight;
            double delta = targetHeight - currentHeight;

            if (Math.Abs(delta) < ConvergenceEpsilon)
            {
                SetBarHeight(bar, targetHeight, targetHeight);
                continue;
            }

            double newHeight = currentHeight + delta * AnimationSmoothFactor;
            if (Math.Abs(targetHeight - newHeight) < ConvergenceEpsilon ||
                (targetHeight == MinBarHeight && newHeight < IdleSnapThreshold))
            {
                SetBarHeight(bar, targetHeight, targetHeight);
            }
            else
            {
                SetBarHeight(bar, newHeight, targetHeight);
                anyMoving = true;
            }
        }

        if (!anyMoving)
            DetachRendering();
    }
}
