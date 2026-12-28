using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DPlayer.Models;

namespace DPlayer.Views.DesktopLyrics;

/// <summary>
/// 轻量双遍矢量描边歌词绘制控件（无位图投影特效，几何与冻结画刷/画笔缓存复用）。
/// 绘制顺序：Pass 0 柔和下偏投影 → Pass 1 外圈深色圆角描边 → Pass 2 未侵蚀亮色渐变/纯色内填。
/// </summary>
internal sealed class OutlinedLyricTextControl : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(OutlinedLyricTextControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize),
        typeof(double),
        typeof(OutlinedLyricTextControl),
        new FrameworkPropertyMetadata(
            (double)DesktopLyricsLayoutPolicy.DefaultFontSize,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaletteKeyProperty = DependencyProperty.Register(
        nameof(PaletteKey),
        typeof(string),
        typeof(OutlinedLyricTextControl),
        new FrameworkPropertyMetadata(
            DesktopLyricsPaletteCatalog.DefaultKey,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPrimaryLineProperty = DependencyProperty.Register(
        nameof(IsPrimaryLine),
        typeof(bool),
        typeof(OutlinedLyricTextControl),
        new FrameworkPropertyMetadata(
            true,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextOpacityProperty = DependencyProperty.Register(
        nameof(TextOpacity),
        typeof(double),
        typeof(OutlinedLyricTextControl),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FixedSlotHeightProperty = DependencyProperty.Register(
        nameof(FixedSlotHeight),
        typeof(double),
        typeof(OutlinedLyricTextControl),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly FontFamily FallbackFontFamily = new("LXGW WenKai, Segoe UI Variable Text, Microsoft YaHei UI");
    private static readonly TranslateTransform ShadowOffsetTransform = CreateFrozenShadowTransform();

    // 几何缓存
    private Geometry? _cachedGeometry;
    private string _cachedText = string.Empty;
    private double _cachedFontSize;
    private bool _cachedIsPrimaryForGeometry;
    private double _cachedMaxWidth;
    private double _cachedPixelsPerDip;
    private double _cachedFixedSlotHeight;

    // 画刷/画笔缓存
    private string _cachedPaletteKey = string.Empty;
    private bool _cachedIsPrimaryForPaint;
    private double _cachedOpacity = -1.0;
    private Brush? _cachedFillBrush;
    private Brush? _cachedShadowBrush;
    private Pen? _cachedShadowPen;
    private Pen? _cachedStrokePen;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public string PaletteKey
    {
        get => (string)GetValue(PaletteKeyProperty);
        set => SetValue(PaletteKeyProperty, value);
    }

    public bool IsPrimaryLine
    {
        get => (bool)GetValue(IsPrimaryLineProperty);
        set => SetValue(IsPrimaryLineProperty, value);
    }

    public double TextOpacity
    {
        get => (double)GetValue(TextOpacityProperty);
        set => SetValue(TextOpacityProperty, value);
    }

    public double FixedSlotHeight
    {
        get => (double)GetValue(FixedSlotHeightProperty);
        set => SetValue(FixedSlotHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width;
        var height = FixedSlotHeight > 0.0 ? FixedSlotHeight : Math.Ceiling(FontSize * 1.45);
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var text = Text;
        if (string.IsNullOrWhiteSpace(text) || ActualWidth <= 0.0)
            return;

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (pixelsPerDip <= 0.0 || !double.IsFinite(pixelsPerDip))
            pixelsPerDip = 1.0;

        var maxWidth = Math.Max(1.0, ActualWidth);
        var fontSize = double.IsFinite(FontSize) && FontSize > 0.0
            ? FontSize
            : DesktopLyricsLayoutPolicy.DefaultFontSize;
        var isPrimary = IsPrimaryLine;
        var fixedSlot = FixedSlotHeight > 0.0 && double.IsFinite(FixedSlotHeight) ? FixedSlotHeight : 0.0;

        EnsureGeometryCache(text, fontSize, isPrimary, maxWidth, pixelsPerDip, fixedSlot);
        if (_cachedGeometry is null || _cachedGeometry.IsEmpty())
            return;

        var opacity = double.IsFinite(TextOpacity) ? Math.Clamp(TextOpacity, 0.0, 1.0) : 1.0;
        var paletteKey = DesktopLyricsPaletteCatalog.NormalizeKey(PaletteKey);
        EnsurePaintCache(paletteKey, isPrimary, opacity);

        // Pass 0：轻量偏移软阴影
        drawingContext.PushTransform(ShadowOffsetTransform);
        drawingContext.DrawGeometry(_cachedShadowBrush, _cachedShadowPen, _cachedGeometry);
        drawingContext.Pop();

        // Pass 1：外圈深色圆角描边
        drawingContext.DrawGeometry(null, _cachedStrokePen, _cachedGeometry);

        // Pass 2：未侵蚀亮色渐变/纯色内填
        drawingContext.DrawGeometry(_cachedFillBrush, null, _cachedGeometry);
    }

    private void EnsureGeometryCache(
        string text,
        double fontSize,
        bool isPrimary,
        double maxWidth,
        double pixelsPerDip,
        double fixedSlotHeight)
    {
        if (_cachedGeometry is not null
            && string.Equals(_cachedText, text, StringComparison.Ordinal)
            && Math.Abs(_cachedFontSize - fontSize) < 0.01
            && _cachedIsPrimaryForGeometry == isPrimary
            && Math.Abs(_cachedMaxWidth - maxWidth) < 0.01
            && Math.Abs(_cachedPixelsPerDip - pixelsPerDip) < 0.001
            && Math.Abs(_cachedFixedSlotHeight - fixedSlotHeight) < 0.01)
        {
            return;
        }

        var fontFamily = TryFindResource("LyricsFont") as FontFamily ?? FallbackFontFamily;
        var fontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium;

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(fontFamily, FontStyles.Normal, fontWeight, FontStretches.Normal),
            fontSize,
            Brushes.White,
            pixelsPerDip)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxTextWidth = maxWidth,
            TextAlignment = TextAlignment.Center,
        };

        var slotHeight = fixedSlotHeight > 0.0 ? fixedSlotHeight : formatted.Height;
        var originY = (slotHeight - formatted.Height) * 0.5;
        var geometry = formatted.BuildGeometry(new Point(0.0, originY));
        if (geometry.CanFreeze)
            geometry.Freeze();

        _cachedGeometry = geometry;
        _cachedText = text;
        _cachedFontSize = fontSize;
        _cachedIsPrimaryForGeometry = isPrimary;
        _cachedMaxWidth = maxWidth;
        _cachedPixelsPerDip = pixelsPerDip;
        _cachedFixedSlotHeight = fixedSlotHeight;
    }

    private void EnsurePaintCache(string paletteKey, bool isPrimary, double opacity)
    {
        if (_cachedFillBrush is not null
            && _cachedShadowBrush is not null
            && _cachedShadowPen is not null
            && _cachedStrokePen is not null
            && string.Equals(_cachedPaletteKey, paletteKey, StringComparison.Ordinal)
            && _cachedIsPrimaryForPaint == isPrimary
            && Math.Abs(_cachedOpacity - opacity) < 0.001)
        {
            return;
        }

        var palette = DesktopLyricsPaletteCatalog.Resolve(paletteKey);

        var shadowBrush = new SolidColorBrush(ToWpfColor(palette.DropShadow, opacity));
        shadowBrush.Freeze();

        var shadowPen = CreateRoundPen(shadowBrush, isPrimary ? 3.2 : 2.6);

        var strokeBrush = new SolidColorBrush(ToWpfColor(palette.OuterStroke, opacity));
        strokeBrush.Freeze();

        var strokePen = CreateRoundPen(strokeBrush, isPrimary ? 2.6 : 2.1);

        Brush fillBrush;
        if (isPrimary)
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.0, 0.0),
                EndPoint = new Point(0.0, 1.0),
            };
            gradient.GradientStops.Add(new GradientStop(ToWpfColor(palette.PrimaryTop, opacity), 0.0));
            gradient.GradientStops.Add(new GradientStop(ToWpfColor(palette.PrimaryMid, opacity), 0.55));
            gradient.GradientStops.Add(new GradientStop(ToWpfColor(palette.PrimaryBottom, opacity), 1.0));
            gradient.Freeze();
            fillBrush = gradient;
        }
        else
        {
            var solid = new SolidColorBrush(ToWpfColor(palette.SecondaryFill, opacity));
            solid.Freeze();
            fillBrush = solid;
        }

        _cachedPaletteKey = paletteKey;
        _cachedIsPrimaryForPaint = isPrimary;
        _cachedOpacity = opacity;
        _cachedShadowBrush = shadowBrush;
        _cachedShadowPen = shadowPen;
        _cachedStrokePen = strokePen;
        _cachedFillBrush = fillBrush;
    }

    private static Pen CreateRoundPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        return pen;
    }

    private static Color ToWpfColor(RgbaColor color, double opacity)
    {
        var alpha = (byte)Math.Clamp((int)Math.Round(color.A * opacity), 0, 255);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }

    private static TranslateTransform CreateFrozenShadowTransform()
    {
        var transform = new TranslateTransform(0.0, 1.5);
        transform.Freeze();
        return transform;
    }
}
