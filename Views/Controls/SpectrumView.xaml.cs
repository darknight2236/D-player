// Views/Controls/SpectrumView.xaml.cs
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DPlayer.Views.Controls;

/// <summary>
/// 音频频谱可视化控件 —— 显示 32 条垂直频谱柱，支持多种颜色主题。
/// 按需挂接 CompositionTarget.Rendering：柱体收敛或控件不可见/卸载时自动解绑（空闲 0% 开销）。
/// </summary>
public partial class SpectrumView : UserControl
{
    private const int BarCount = 32;
    private const double BarSpacing = 2.0;
    private const double MinBarHeight = 2.0;
    private const double MaxBarHeight = 118.0;
    private const double AnimationSmoothFactor = 0.3;
    private const double ConvergenceEpsilon = 0.25;

    private readonly Rectangle[] _bars = new Rectangle[BarCount];
    private readonly LinearGradientBrush[] _gradients = new LinearGradientBrush[3]; // 紫/蓝/绿
    private readonly SolidColorBrush[] _rainbowBrushes = new SolidColorBrush[BarCount]; // 彩虹：每柱一色
    private readonly double[] _targetHeights = new double[BarCount];
    private bool _isRenderingHooked;

    internal bool IsRenderingAttached => _isRenderingHooked;

    public SpectrumView()
    {
        InitializeComponent();
        InitializeBars();
        InitializeGradients();

        Loaded += (_, _) =>
        {
            if (NeedsAnimation())
                AttachRendering();
        };
        Unloaded += (_, _) => DetachRendering();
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
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = _gradients[0]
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
            double targetHeight = Math.Clamp(_targetHeights[i], MinBarHeight, MaxBarHeight);
            if (Math.Abs(targetHeight - bar.Height) >= ConvergenceEpsilon)
                return true;
        }
        return false;
    }

    private void InitializeGradients()
    {
        // 紫色主题 (index 0)
        _gradients[0] = CreateGradient(Color.FromRgb(0x7C, 0x4D, 0xFF), Color.FromRgb(0x9E, 0x7C, 0xFF));

        // 蓝色主题 (index 1)
        _gradients[1] = CreateGradient(Color.FromRgb(0x21, 0x96, 0xF3), Color.FromRgb(0x64, 0xB5, 0xF6));

        // 绿色主题 (index 2)
        _gradients[2] = CreateGradient(Color.FromRgb(0x4C, 0xAF, 0x50), Color.FromRgb(0x81, 0xC7, 0x84));

        // 彩虹主题 (index 3)：从左(红)到右(紫)均匀渐变
        var rainbowColors = new Color[BarCount];
        for (int i = 0; i < BarCount; i++)
        {
            float hue = 0f + (300f / 31f) * i; // 红(0°) → 紫(300°)
            rainbowColors[i] = HsvToRgb(hue, 1f, 1f);
        }

        for (int i = 0; i < BarCount; i++)
        {
            var brush = new SolidColorBrush(rainbowColors[i]);
            brush.Freeze();
            _rainbowBrushes[i] = brush;
        }
    }

    private LinearGradientBrush CreateGradient(Color bottom, Color top)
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
            {
                view._targetHeights[i] = MinBarHeight + data[i] * (MaxBarHeight - MinBarHeight);
            }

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
            for (int i = 0; i < BarCount; i++)
            {
                if (_bars[i] != null)
                    _bars[i].Fill = _rainbowBrushes[i];
            }
        }
        else
        {
            var brush = _gradients[Math.Clamp(theme, 0, 2)];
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

            double targetHeight = Math.Clamp(_targetHeights[i], MinBarHeight, MaxBarHeight);
            double currentHeight = bar.Height;
            double delta = targetHeight - currentHeight;

            if (Math.Abs(delta) < ConvergenceEpsilon)
            {
                bar.Height = targetHeight;
                continue;
            }

            double newHeight = currentHeight + delta * AnimationSmoothFactor;
            if (Math.Abs(targetHeight - newHeight) < ConvergenceEpsilon)
            {
                bar.Height = targetHeight;
            }
            else
            {
                bar.Height = newHeight;
                anyMoving = true;
            }
        }

        if (!anyMoving)
            DetachRendering();
    }
}
