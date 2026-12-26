using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DPlayer.Models;

namespace DPlayer.Views.Theming;

/// <summary>
/// 鼠标跟随泛光色调策略。
/// </summary>
public enum PointerRevealTone
{
    /// <summary>随当前深/浅主题自动切换（深色冷紫白柔光 / 浅色晴璃淡紫柔光）。</summary>
    Auto = 0,

    /// <summary>强制纯白高光（用于实心强调色主按钮、宝石球播放键与关闭键）。</summary>
    Light = 1
}

/// <summary>
/// Fluent Design 鼠标跟随泛光（Reveal Highlight）轻量叠层：
/// - 复用 PointerRevealAssets 预生成的 IGN 蓝噪抖动径向光斑位图，消除 8-bit 同心圆色带且移动时零堆分配；
/// - 同步绘制 1px 跟随指针的玻璃边缘扫光，严格按宿主圆角裁切；
/// - 自身 IsHitTestVisible=False，不拦截点击、拖拽、框选或右键菜单；
/// - 仅在悬停期间按需创建边缘画刷并订阅主题变更，Unloaded / 不可见时完整清理，支持列表虚拟化回收。
/// </summary>
public sealed class PointerRevealOverlay : FrameworkElement
{
    private static readonly Duration FadeInDuration = TimeSpan.FromMilliseconds(150);
    private static readonly Duration FadeOutDuration = TimeSpan.FromMilliseconds(180);
    private static readonly IEasingFunction RevealEasing = CreateFrozenEasing();

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius), typeof(CornerRadius), typeof(PointerRevealOverlay),
            new FrameworkPropertyMetadata(default(CornerRadius), OnGeometryPropertyChanged));

    public static readonly DependencyProperty MaxRadiusProperty =
        DependencyProperty.Register(
            nameof(MaxRadius), typeof(double), typeof(PointerRevealOverlay),
            new FrameworkPropertyMetadata(105.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderGlowRadiusProperty =
        DependencyProperty.Register(
            nameof(BorderGlowRadius), typeof(double), typeof(PointerRevealOverlay),
            new FrameworkPropertyMetadata(76.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowBorderGlowProperty =
        DependencyProperty.Register(
            nameof(ShowBorderGlow), typeof(bool), typeof(PointerRevealOverlay),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.Register(
            nameof(Tone), typeof(PointerRevealTone), typeof(PointerRevealOverlay),
            new FrameworkPropertyMetadata(PointerRevealTone.Auto, OnTonePropertyChanged));

    private readonly MouseEventHandler _previewMouseMoveHandler;

    private UIElement? _host;
    private bool _isHovered;
    private bool _hasActivePointer;
    private bool _isThemeSubscribed;
    private int _animationToken;
    private Point _pointerPos;

    private Geometry? _fillClipGeometry;
    private Geometry? _borderGeometry;
    private double _cachedWidth = -1;
    private double _cachedHeight = -1;
    private CornerRadius _cachedCornerRadius;

    private RadialGradientBrush? _borderBrush;
    private Pen? _borderPen;
    private bool _borderBrushIsDark;
    private PointerRevealTone _borderBrushTone;

    public PointerRevealOverlay()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = true;
        Opacity = 0.0;

        _previewMouseMoveHandler = OnHostPreviewMouseMove;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnSelfIsVisibleChanged;
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double MaxRadius
    {
        get => (double)GetValue(MaxRadiusProperty);
        set => SetValue(MaxRadiusProperty, value);
    }

    public double BorderGlowRadius
    {
        get => (double)GetValue(BorderGlowRadiusProperty);
        set => SetValue(BorderGlowRadiusProperty, value);
    }

    public bool ShowBorderGlow
    {
        get => (bool)GetValue(ShowBorderGlowProperty);
        set => SetValue(ShowBorderGlowProperty, value);
    }

    public PointerRevealTone Tone
    {
        get => (PointerRevealTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    private static IEasingFunction CreateFrozenEasing()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static void OnGeometryPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var overlay = (PointerRevealOverlay)d;
        overlay.InvalidateGeometryCache();
        overlay.InvalidateVisual();
    }

    private static void OnTonePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var overlay = (PointerRevealOverlay)d;
        overlay._borderBrush = null;
        overlay._borderPen = null;
        overlay.InvalidateVisual();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => AttachHost();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachHost();
        ResetVisualStateImmediately();
    }

    private void OnSelfIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            ResetVisualStateImmediately();
    }

    private void AttachHost()
    {
        var candidate = TemplatedParent as UIElement ?? VisualTreeHelper.GetParent(this) as UIElement;
        if (ReferenceEquals(_host, candidate))
            return;

        DetachHost();
        _host = candidate;
        if (_host is null)
            return;

        _host.MouseEnter += OnHostMouseEnter;
        _host.MouseLeave += OnHostMouseLeave;
        _host.IsEnabledChanged += OnHostIsEnabledChanged;
        _host.AddHandler(UIElement.PreviewMouseMoveEvent, _previewMouseMoveHandler, handledEventsToo: true);

        if (_host.IsMouseOver && _host.IsEnabled && IsVisible)
            ActivateAt(Mouse.GetPosition(this));
    }

    private void DetachHost()
    {
        UnsubscribeTheme();
        if (_host is null)
            return;

        _host.MouseEnter -= OnHostMouseEnter;
        _host.MouseLeave -= OnHostMouseLeave;
        _host.IsEnabledChanged -= OnHostIsEnabledChanged;
        _host.RemoveHandler(UIElement.PreviewMouseMoveEvent, _previewMouseMoveHandler);
        _host = null;
    }

    private void OnHostMouseEnter(object sender, MouseEventArgs e)
    {
        if (_host is not null && _host.IsEnabled && IsVisible)
            ActivateAt(e.GetPosition(this));
    }

    private void OnHostPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_host is null || !_host.IsEnabled || !IsVisible)
            return;

        var pos = e.GetPosition(this);
        if (!_isHovered)
        {
            ActivateAt(pos);
            return;
        }

        var dx = pos.X - _pointerPos.X;
        var dy = pos.Y - _pointerPos.Y;
        if ((dx * dx + dy * dy) < 0.25)
            return;

        _pointerPos = pos;
        InvalidateVisual();
    }

    private void OnHostMouseLeave(object sender, MouseEventArgs e) => Deactivate();

    private void OnHostIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            Deactivate();
    }

    private void ActivateAt(Point position)
    {
        _pointerPos = position;
        _hasActivePointer = true;
        var wasHovered = _isHovered;
        _isHovered = true;
        SubscribeTheme();
        InvalidateVisual();

        if (!wasHovered)
        {
            _animationToken++;
            var fadeIn = new DoubleAnimation
            {
                To = 1.0,
                Duration = FadeInDuration,
                EasingFunction = RevealEasing
            };
            BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
        }
    }

    private void Deactivate()
    {
        UnsubscribeTheme();
        if (!_isHovered)
            return;

        _isHovered = false;
        var token = ++_animationToken;
        var fadeOut = new DoubleAnimation
        {
            To = 0.0,
            Duration = FadeOutDuration,
            EasingFunction = RevealEasing
        };
        fadeOut.Completed += (_, _) =>
        {
            if (token == _animationToken && !_isHovered)
            {
                _hasActivePointer = false;
                InvalidateVisual();
            }
        };
        BeginAnimation(OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
    }

    private void ResetVisualStateImmediately()
    {
        UnsubscribeTheme();
        _isHovered = false;
        _hasActivePointer = false;
        _animationToken++;
        BeginAnimation(OpacityProperty, null);
        Opacity = 0.0;
    }

    private void SubscribeTheme()
    {
        if (_isThemeSubscribed)
            return;

        ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
        _isThemeSubscribed = true;
    }

    private void UnsubscribeTheme()
    {
        if (!_isThemeSubscribed)
            return;

        ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        _isThemeSubscribed = false;
    }

    private void OnEffectiveThemeChanged(AppThemeMode _)
    {
        if (!IsLoaded)
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                _borderBrush = null;
                _borderPen = null;
                InvalidateVisual();
            });
            return;
        }

        _borderBrush = null;
        _borderPen = null;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateGeometryCache();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (!_hasActivePointer || ActualWidth < 2 || ActualHeight < 2)
            return;

        var width = ActualWidth;
        var height = ActualHeight;
        EnsureGeometries(width, height);

        var isDark = ThemeManager.IsDarkEffective;
        var tone = Tone;

        var maxExtent = Math.Max(width, height);
        var effectiveRadius = Math.Clamp(maxExtent * 0.72, 36.0, Math.Max(36.0, MaxRadius));
        var spotlight = PointerRevealAssets.GetSpotlightBitmap(isDark, tone);

        if (_fillClipGeometry is not null)
        {
            drawingContext.PushClip(_fillClipGeometry);
            drawingContext.DrawImage(
                spotlight,
                new Rect(
                    _pointerPos.X - effectiveRadius,
                    _pointerPos.Y - effectiveRadius,
                    effectiveRadius * 2.0,
                    effectiveRadius * 2.0));
            drawingContext.Pop();
        }

        if (ShowBorderGlow && _borderGeometry is not null)
        {
            var borderRadius = Math.Clamp(maxExtent * 0.56, 28.0, Math.Max(28.0, BorderGlowRadius));
            EnsureBorderPen(isDark, tone, borderRadius);
            if (_borderBrush is not null && _borderPen is not null)
            {
                _borderBrush.Center = _pointerPos;
                _borderBrush.GradientOrigin = _pointerPos;
                _borderBrush.RadiusX = borderRadius;
                _borderBrush.RadiusY = borderRadius;
                drawingContext.DrawGeometry(null, _borderPen, _borderGeometry);
            }
        }
    }

    private void InvalidateGeometryCache()
    {
        _cachedWidth = -1;
        _cachedHeight = -1;
        _fillClipGeometry = null;
        _borderGeometry = null;
    }

    private void EnsureGeometries(double width, double height)
    {
        var cr = CornerRadius;
        if (_fillClipGeometry is not null &&
            Math.Abs(_cachedWidth - width) < 0.1 &&
            Math.Abs(_cachedHeight - height) < 0.1 &&
            _cachedCornerRadius == cr)
        {
            return;
        }

        _cachedWidth = width;
        _cachedHeight = height;
        _cachedCornerRadius = cr;

        _fillClipGeometry = PointerRevealAssets.BuildRoundedGeometry(new Rect(0, 0, width, height), cr);
        var insetRect = new Rect(0.5, 0.5, Math.Max(0, width - 1.0), Math.Max(0, height - 1.0));
        var insetCr = new CornerRadius(
            Math.Max(0, cr.TopLeft - 0.5),
            Math.Max(0, cr.TopRight - 0.5),
            Math.Max(0, cr.BottomRight - 0.5),
            Math.Max(0, cr.BottomLeft - 0.5));
        _borderGeometry = PointerRevealAssets.BuildRoundedGeometry(insetRect, insetCr);
    }

    private void EnsureBorderPen(bool isDark, PointerRevealTone tone, double radius)
    {
        if (_borderBrush is not null &&
            _borderPen is not null &&
            _borderBrushIsDark == isDark &&
            _borderBrushTone == tone)
        {
            return;
        }

        (_borderBrush, _borderPen) = PointerRevealAssets.CreateBorderPen(isDark, tone, _pointerPos, radius);
        _borderBrushIsDark = isDark;
        _borderBrushTone = tone;
    }
}
