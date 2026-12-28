// Views/Controls/SpectrumView.xaml.cs
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DPlayer.Models;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Controls;

/// <summary>
/// 音频频谱可视化控件 —— 默认显示 32 条垂直频谱柱，开启 UseAdaptiveLayout 时平滑插值为 48 条自适应高度柱。
/// 按需挂接 CompositionTarget.Rendering：柱体收敛、被挂起或控件不可见/卸载时自动解绑（空闲 0% 开销）。
/// </summary>
public partial class SpectrumView : UserControl
{
    private const int SourceBinCount = 32;
    private const int AdaptiveBarCount = 48;
    private const double DefaultBarSpacing = 2.0;
    private const double AdaptiveBarSpacing = 3.0;
    private const double DefaultCanvasHeight = 120.0;
    private const double MinBarHeight = 0.0;
    private const double DefaultMaxBarHeight = 118.0;
    private const double MinAdaptiveMaxHeight = 24.0;
    private const double IdleSnapThreshold = 0.4;
    private const double AnimationSmoothFactor = 0.3;
    private const double ConvergenceEpsilon = 0.25;

    private Rectangle[] _bars = [];
    private readonly LinearGradientBrush[] _darkGradients = new LinearGradientBrush[3];
    private readonly LinearGradientBrush[] _lightGradients = new LinearGradientBrush[3];
    private readonly SolidColorBrush[] _darkRainbowBrushes = CreateRainbowBrushes(SourceBinCount, 1.0f);
    private readonly SolidColorBrush[] _lightRainbowBrushes = CreateRainbowBrushes(SourceBinCount, 0.72f);
    private readonly SolidColorBrush[] _darkAdaptiveRainbowBrushes = CreateRainbowBrushes(AdaptiveBarCount, 1.0f);
    private readonly SolidColorBrush[] _lightAdaptiveRainbowBrushes = CreateRainbowBrushes(AdaptiveBarCount, 0.72f);
    private double[] _targetHeights = new double[SourceBinCount];
    private bool _isDarkTheme = ThemeManager.IsDarkEffective;
    private bool _isThemeSubscribed;
    private bool _isRenderingHooked;

    internal bool IsRenderingAttached => _isRenderingHooked;

    private int ActiveBarCount => UseAdaptiveLayout ? AdaptiveBarCount : SourceBinCount;
    private double CurrentBarSpacing => UseAdaptiveLayout ? AdaptiveBarSpacing : DefaultBarSpacing;
    private double CurrentMaxBarHeight => UseAdaptiveLayout ? Math.Max(MinAdaptiveMaxHeight, ActualHeight - 2.0) : DefaultMaxBarHeight;

    public SpectrumView()
    {
        InitializeComponent();
        InitializeGradients();
        SizeChanged += (_, _) => RecalculateBarLayout();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                if (NeedsAnimation()) AttachRendering();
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

        if (NeedsAnimation()) AttachRendering();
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

    private void RebuildForLayoutMode()
    {
        SpectrumCanvas.Height = UseAdaptiveLayout ? double.NaN : DefaultCanvasHeight;
        _bars = [];
        _targetHeights = new double[ActiveBarCount];
        SpectrumCanvas.Children.Clear();
        UpdateTargetsFromData(SpectrumData);
        RecalculateBarLayout();
    }

    private void RecalculateBarLayout()
    {
        if (ActualWidth <= 0) return;

        int barCount = ActiveBarCount;
        double spacing = CurrentBarSpacing;
        double barWidth = Math.Max(0, (ActualWidth - (barCount - 1) * spacing) / barCount);

        if (_bars.Length != barCount)
        {
            _bars = new Rectangle[barCount];
            if (_targetHeights.Length != barCount)
                _targetHeights = new double[barCount];

            SpectrumCanvas.Children.Clear();
            double radius = UseAdaptiveLayout ? 2.5 : 2.0;
            for (int i = 0; i < barCount; i++)
            {
                var bar = new Rectangle
                {
                    Width = barWidth,
                    Height = MinBarHeight,
                    Visibility = Visibility.Collapsed,
                    RadiusX = radius,
                    RadiusY = radius
                };

                Canvas.SetLeft(bar, i * (barWidth + spacing));
                Canvas.SetBottom(bar, 0);
                SpectrumCanvas.Children.Add(bar);
                _bars[i] = bar;
            }

            ApplyColorTheme(ColorTheme);
            UpdateTargetsFromData(SpectrumData);
        }
        else
        {
            // 原地更新宽度与位置，保留每根柱子的 Fill（ColorTheme）与当前 Height。
            for (int i = 0; i < barCount; i++)
            {
                var bar = _bars[i];
                bar.Width = barWidth;
                Canvas.SetLeft(bar, i * (barWidth + spacing));
            }

            if (UseAdaptiveLayout)
                UpdateTargetsFromData(SpectrumData);
        }

        if (NeedsAnimation()) AttachRendering();
    }

    private void AttachRendering()
    {
        if (_isRenderingHooked || IsRenderingSuspended || !IsLoaded || !IsVisible)
            return;

        CompositionTarget.Rendering += OnRendering;
        _isRenderingHooked = true;
    }

    private void DetachRendering()
    {
        if (!_isRenderingHooked) return;

        CompositionTarget.Rendering -= OnRendering;
        _isRenderingHooked = false;
    }

    private bool NeedsAnimation()
    {
        if (IsRenderingSuspended || !IsLoaded || !IsVisible || _bars.Length == 0)
            return false;

        double maxHeight = CurrentMaxBarHeight;
        for (int i = 0; i < _bars.Length; i++)
        {
            double targetHeight = SanitizeTargetHeight(_targetHeights[i], maxHeight);
            double currentHeight = double.IsFinite(_bars[i].Height) ? _bars[i].Height : MinBarHeight;
            if (Math.Abs(targetHeight - currentHeight) >= ConvergenceEpsilon ||
                (targetHeight == MinBarHeight && currentHeight > MinBarHeight))
                return true;
        }
        return false;
    }

    private void InitializeGradients()
    {
        _darkGradients[0] = CreateGradient(Color.FromRgb(0x7C, 0x4D, 0xFF), Color.FromRgb(0xB8, 0x9E, 0xFF));
        _darkGradients[1] = CreateGradient(Color.FromRgb(0x21, 0x96, 0xF3), Color.FromRgb(0x7A, 0xC7, 0xFF));
        _darkGradients[2] = CreateGradient(Color.FromRgb(0x38, 0xA1, 0x69), Color.FromRgb(0x86, 0xE0, 0xA3));

        _lightGradients[0] = CreateGradient(Color.FromRgb(0x51, 0x2D, 0xA8), Color.FromRgb(0x7C, 0x4D, 0xFF));
        _lightGradients[1] = CreateGradient(Color.FromRgb(0x0D, 0x47, 0xA1), Color.FromRgb(0x21, 0x96, 0xF3));
        _lightGradients[2] = CreateGradient(Color.FromRgb(0x1B, 0x5E, 0x20), Color.FromRgb(0x43, 0xA0, 0x47));
    }

    private static SolidColorBrush[] CreateRainbowBrushes(int count, float value)
    {
        var brushes = new SolidColorBrush[count];
        float denom = Math.Max(1, count - 1);
        for (int i = 0; i < count; i++)
        {
            var brush = new SolidColorBrush(HsvToRgb(300f / denom * i, 0.90f, value));
            brush.Freeze();
            brushes[i] = brush;
        }
        return brushes;
    }

    private static LinearGradientBrush CreateGradient(Color bottom, Color top)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
        brush.GradientStops.Add(new GradientStop(bottom, 0));
        brush.GradientStops.Add(new GradientStop(top, 1));
        brush.Freeze();
        return brush;
    }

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
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static float SanitizeSample(float sample) =>
        float.IsFinite(sample) ? Math.Clamp(sample, 0f, 1f) : 0f;

    private static double ComputeTargetHeight(float sample, double maxHeight)
    {
        double clamped = SanitizeSample(sample);
        if (clamped <= 0.0) return MinBarHeight;
        double height = clamped * maxHeight;
        return height < IdleSnapThreshold ? MinBarHeight : height;
    }

    private static double SanitizeTargetHeight(double value, double maxHeight) =>
        !double.IsFinite(value) || value < IdleSnapThreshold
            ? MinBarHeight
            : Math.Clamp(value, MinBarHeight, maxHeight);

    private static void SetBarHeight(Rectangle bar, double height, double targetHeight, double maxHeight)
    {
        double resolved = !double.IsFinite(height) ||
                          height <= MinBarHeight ||
                          (targetHeight == MinBarHeight && height < IdleSnapThreshold)
            ? MinBarHeight
            : Math.Clamp(height, MinBarHeight, maxHeight);

        bar.Height = resolved;
        bar.Visibility = resolved > MinBarHeight ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTargetsFromData(float[]? data)
    {
        if (data is null || data.Length < SourceBinCount) return;

        int barCount = ActiveBarCount;
        if (_targetHeights.Length != barCount)
            _targetHeights = new double[barCount];

        double maxHeight = CurrentMaxBarHeight;
        if (barCount == SourceBinCount)
        {
            for (int i = 0; i < SourceBinCount; i++)
                _targetHeights[i] = ComputeTargetHeight(data[i], maxHeight);
            return;
        }

        for (int i = 0; i < barCount; i++)
        {
            double srcPos = i * (SourceBinCount - 1.0) / (barCount - 1.0);
            int lo = (int)srcPos;
            int hi = Math.Min(lo + 1, SourceBinCount - 1);
            double frac = srcPos - lo;
            float interpolated = (float)(SanitizeSample(data[lo]) * (1.0 - frac) + SanitizeSample(data[hi]) * frac);
            _targetHeights[i] = ComputeTargetHeight(interpolated, maxHeight);
        }
    }

    public static readonly DependencyProperty SpectrumDataProperty =
        DependencyProperty.Register(nameof(SpectrumData), typeof(float[]), typeof(SpectrumView),
            new PropertyMetadata(new float[SourceBinCount], OnSpectrumDataChanged));

    public float[] SpectrumData
    {
        get => (float[])GetValue(SpectrumDataProperty);
        set => SetValue(SpectrumDataProperty, value);
    }

    public static readonly DependencyProperty ColorThemeProperty =
        DependencyProperty.Register(nameof(ColorTheme), typeof(int), typeof(SpectrumView),
            new PropertyMetadata(0, OnColorThemeChanged));

    public int ColorTheme
    {
        get => (int)GetValue(ColorThemeProperty);
        set => SetValue(ColorThemeProperty, value);
    }

    public static readonly DependencyProperty UseAdaptiveLayoutProperty =
        DependencyProperty.Register(nameof(UseAdaptiveLayout), typeof(bool), typeof(SpectrumView),
            new PropertyMetadata(false, OnUseAdaptiveLayoutChanged));

    public bool UseAdaptiveLayout
    {
        get => (bool)GetValue(UseAdaptiveLayoutProperty);
        set => SetValue(UseAdaptiveLayoutProperty, value);
    }

    public static readonly DependencyProperty IsRenderingSuspendedProperty =
        DependencyProperty.Register(nameof(IsRenderingSuspended), typeof(bool), typeof(SpectrumView),
            new PropertyMetadata(false, OnIsRenderingSuspendedChanged));

    public bool IsRenderingSuspended
    {
        get => (bool)GetValue(IsRenderingSuspendedProperty);
        set => SetValue(IsRenderingSuspendedProperty, value);
    }

    private static void OnSpectrumDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpectrumView view && e.NewValue is float[] data && data.Length >= SourceBinCount)
        {
            view.UpdateTargetsFromData(data);
            if (view.NeedsAnimation()) view.AttachRendering();
        }
    }

    private static void OnColorThemeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpectrumView view && e.NewValue is int theme)
            view.ApplyColorTheme(theme);
    }

    private static void OnUseAdaptiveLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpectrumView view)
            view.RebuildForLayoutMode();
    }

    private static void OnIsRenderingSuspendedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SpectrumView view) return;
        if (e.NewValue is true)
        {
            view.DetachRendering();
        }
        else if (view.NeedsAnimation())
        {
            view.AttachRendering();
            view.InvalidateVisual();
        }
    }

    private void ApplyColorTheme(int theme)
    {
        if (theme == 3)
        {
            var rainbow = UseAdaptiveLayout
                ? (_isDarkTheme ? _darkAdaptiveRainbowBrushes : _lightAdaptiveRainbowBrushes)
                : (_isDarkTheme ? _darkRainbowBrushes : _lightRainbowBrushes);
            for (int i = 0; i < _bars.Length && i < rainbow.Length; i++)
                _bars[i].Fill = rainbow[i];
            return;
        }

        var gradients = _isDarkTheme ? _darkGradients : _lightGradients;
        var brush = gradients[Math.Clamp(theme, 0, 2)];
        foreach (var bar in _bars)
            bar.Fill = brush;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (IsRenderingSuspended || !IsLoaded || !IsVisible || _bars.Length == 0)
        {
            DetachRendering();
            return;
        }

        double maxHeight = CurrentMaxBarHeight;
        bool anyMoving = false;
        for (int i = 0; i < _bars.Length; i++)
        {
            var bar = _bars[i];
            double targetHeight = SanitizeTargetHeight(_targetHeights[i], maxHeight);
            double currentHeight = double.IsFinite(bar.Height) ? bar.Height : MinBarHeight;
            double delta = targetHeight - currentHeight;

            if (Math.Abs(delta) < ConvergenceEpsilon)
            {
                SetBarHeight(bar, targetHeight, targetHeight, maxHeight);
                continue;
            }

            double newHeight = currentHeight + delta * AnimationSmoothFactor;
            if (Math.Abs(targetHeight - newHeight) < ConvergenceEpsilon ||
                (targetHeight == MinBarHeight && newHeight < IdleSnapThreshold))
            {
                SetBarHeight(bar, targetHeight, targetHeight, maxHeight);
            }
            else
            {
                SetBarHeight(bar, newHeight, targetHeight, maxHeight);
                anyMoving = true;
            }
        }

        if (!anyMoving) DetachRendering();
    }
}
