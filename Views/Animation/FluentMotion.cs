using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DPlayer.Views.Animation;

/// <summary>
/// Phase 49 统一高刷合成动效原语层（纯叶子命名空间，零视图耦合）：
/// 解锁 120 FPS 时间线帧率、尊重系统无障碍动画开关、提供防重入代际令牌、
/// 瞬态 BitmapCache 租约（停稳及卸载即清除以保护 ClearType 文字锐度）以及弹窗/按压附加行为。
/// </summary>
public static class FluentMotion
{
    public const int HighRefreshFrameRate = 120;
    public const double DefaultPressScale = 0.93;
    private const double DialogEntranceStartScale = 0.965;

    public static bool? ForceAnimationOverride { get; set; }

    public static bool IsAnimationEnabled => ForceAnimationOverride ?? SystemParameters.ClientAreaAnimation;

    public static IEasingFunction DecelerateEase { get; } =
        CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseOut });

    public static IEasingFunction EmphasizedDecelerateEase { get; } =
        CreateFrozenEase(new QuarticEase { EasingMode = EasingMode.EaseOut });

    public static IEasingFunction AccelerateEase { get; } =
        CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseIn });

    public static IEasingFunction TactileReleaseEase { get; } =
        CreateFrozenEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 });

    public static readonly Duration PressInDuration = new(TimeSpan.FromMilliseconds(90));
    public static readonly Duration PressOutDuration = new(TimeSpan.FromMilliseconds(160));
    public static readonly Duration PopupEntranceDuration = new(TimeSpan.FromMilliseconds(125));
    public static readonly Duration FilterCollapseDuration = new(TimeSpan.FromMilliseconds(125));
    public static readonly Duration FilterExpandDuration = new(TimeSpan.FromMilliseconds(150));
    public static readonly Duration TabSwitchDuration = new(TimeSpan.FromMilliseconds(145));
    public static readonly Duration DialogEntranceDuration = new(TimeSpan.FromMilliseconds(155));
    public static readonly Duration PageEntranceDuration = new(TimeSpan.FromMilliseconds(165));
    public static readonly Duration CrossfadeDuration = new(TimeSpan.FromMilliseconds(220));

    private static readonly DependencyProperty MotionTokenProperty =
        DependencyProperty.RegisterAttached("MotionToken", typeof(int), typeof(FluentMotion), new PropertyMetadata(0));

    private static readonly DependencyProperty HasUnloadCleanupProperty =
        DependencyProperty.RegisterAttached("HasUnloadCleanup", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false));

    public static readonly DependencyProperty EnableDialogEntranceProperty =
        DependencyProperty.RegisterAttached(
            "EnableDialogEntrance", typeof(bool), typeof(FluentMotion),
            new PropertyMetadata(false, OnEnableDialogEntranceChanged));

    public static readonly DependencyProperty EnableTactilePressProperty =
        DependencyProperty.RegisterAttached(
            "EnableTactilePress", typeof(bool), typeof(FluentMotion),
            new PropertyMetadata(false, TactilePressBehavior.OnEnableTactilePressChanged));

    public static readonly DependencyProperty PressScaleProperty =
        DependencyProperty.RegisterAttached(
            "PressScale", typeof(double), typeof(FluentMotion),
            new PropertyMetadata(DefaultPressScale));

    public static bool GetEnableDialogEntrance(DependencyObject element)
    { ArgumentNullException.ThrowIfNull(element); return (bool)element.GetValue(EnableDialogEntranceProperty); }

    public static void SetEnableDialogEntrance(DependencyObject element, bool value)
    { ArgumentNullException.ThrowIfNull(element); element.SetValue(EnableDialogEntranceProperty, value); }

    public static bool GetEnableTactilePress(DependencyObject element)
    { ArgumentNullException.ThrowIfNull(element); return (bool)element.GetValue(EnableTactilePressProperty); }

    public static void SetEnableTactilePress(DependencyObject element, bool value)
    { ArgumentNullException.ThrowIfNull(element); element.SetValue(EnableTactilePressProperty, value); }

    public static double GetPressScale(DependencyObject element)
    { ArgumentNullException.ThrowIfNull(element); return (double)element.GetValue(PressScaleProperty); }

    public static void SetPressScale(DependencyObject element, double value)
    { ArgumentNullException.ThrowIfNull(element); element.SetValue(PressScaleProperty, value); }

    public static DoubleAnimation CreateAnimation(
        double? from,
        double to,
        Duration duration,
        IEasingFunction? easing = null)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = duration,
            EasingFunction = easing,
        };
        if (from.HasValue)
            animation.From = from.Value;

        Timeline.SetDesiredFrameRate(animation, HighRefreshFrameRate);
        return animation;
    }

    public static int NextToken(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        int next = GetToken(element) + 1;
        element.SetValue(MotionTokenProperty, next);
        return next;
    }

    public static int GetToken(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(MotionTokenProperty);
    }

    public static void AttachTransientCache(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.CacheMode is null)
        {
            element.CacheMode = new BitmapCache
            {
                EnableClearType = false,
                RenderAtScale = 1.0,
                SnapsToDevicePixels = false,
            };
        }
    }

    public static void ClearTransientCache(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.CacheMode = null;
    }

    public static void PlayEntrance(
        FrameworkElement target,
        double offsetX,
        double offsetY,
        Duration? duration = null,
        double startOpacity = 0.0,
        bool useTransientCache = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        int token = NextToken(target);
        EnsureUnloadCleanupHooked(target);

        if (!IsAnimationEnabled || !target.IsLoaded)
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1.0;
            ClearTransformClocks(target);
            ClearTransientCache(target);
            return;
        }

        var translate = EnsureTranslateTransform(target);
        target.BeginAnimation(UIElement.OpacityProperty, null);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);

        target.Opacity = startOpacity;
        translate.X = offsetX;
        translate.Y = offsetY;

        if (useTransientCache)
            AttachTransientCache(target);
        else
            ClearTransientCache(target);

        var animDuration = duration ?? PageEntranceDuration;
        var fade = CreateAnimation(startOpacity, 1.0, animDuration, DecelerateEase);
        fade.Completed += (_, _) =>
        {
            if (GetToken(target) != token)
                return;

            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1.0;
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.X = 0.0;
            translate.Y = 0.0;
            ClearTransientCache(target);
        };

        target.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);

        if (Math.Abs(offsetX) > 1e-4)
        {
            var animX = CreateAnimation(offsetX, 0.0, animDuration, DecelerateEase);
            translate.BeginAnimation(TranslateTransform.XProperty, animX, HandoffBehavior.SnapshotAndReplace);
        }

        if (Math.Abs(offsetY) > 1e-4)
        {
            var animY = CreateAnimation(offsetY, 0.0, animDuration, DecelerateEase);
            translate.BeginAnimation(TranslateTransform.YProperty, animY, HandoffBehavior.SnapshotAndReplace);
        }
    }

    internal static TranslateTransform EnsureTranslateTransform(UIElement element)
        => EnsureTransform(element, static () => new TranslateTransform());

    internal static ScaleTransform EnsureScaleTransform(UIElement element)
        => EnsureTransform(element, static () => new ScaleTransform(1.0, 1.0));

    private static T EnsureTransform<T>(UIElement element, Func<T> factory) where T : Transform
    {
        if (element.RenderTransform is T existing && !existing.IsFrozen)
            return existing;

        if (element.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            foreach (var child in group.Children)
            {
                if (child is T grouped && !grouped.IsFrozen)
                    return grouped;
            }

            var added = factory();
            group.Children.Add(added);
            return added;
        }

        var created = factory();
        if (element.RenderTransform is null || ReferenceEquals(element.RenderTransform, Transform.Identity))
        {
            element.RenderTransform = created;
            return created;
        }

        var newGroup = new TransformGroup();
        newGroup.Children.Add(element.RenderTransform.IsFrozen ? element.RenderTransform.Clone() : element.RenderTransform);
        newGroup.Children.Add(created);
        element.RenderTransform = newGroup;
        return created;
    }

    internal static ScaleTransform? FindScaleTransform(UIElement element)
    {
        if (element.RenderTransform is ScaleTransform scale && !scale.IsFrozen)
            return scale;

        if (element.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            foreach (var child in group.Children)
            {
                if (child is ScaleTransform grouped && !grouped.IsFrozen)
                    return grouped;
            }
        }

        return null;
    }

    private static void ClearTransformClocks(UIElement element)
    {
        switch (element.RenderTransform)
        {
            case TranslateTransform translate when !translate.IsFrozen:
                ClearTranslate(translate);
                break;

            case ScaleTransform scale when !scale.IsFrozen:
                ClearScale(scale);
                break;

            case TransformGroup group when !group.IsFrozen:
                foreach (var child in group.Children)
                {
                    if (child is TranslateTransform t && !t.IsFrozen) ClearTranslate(t);
                    else if (child is ScaleTransform s && !s.IsFrozen) ClearScale(s);
                }
                break;
        }
    }

    private static void ClearTranslate(TranslateTransform translate)
    {
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.X = 0.0;
        translate.Y = 0.0;
    }

    private static void ClearScale(ScaleTransform scale)
    {
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
    }

    private static void EnsureUnloadCleanupHooked(FrameworkElement element)
    {
        if ((bool)element.GetValue(HasUnloadCleanupProperty))
            return;

        element.SetValue(HasUnloadCleanupProperty, true);
        element.Unloaded += OnEntranceElementUnloaded;
    }

    private static void OnEntranceElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target)
            return;

        NextToken(target);
        target.BeginAnimation(UIElement.OpacityProperty, null);
        target.Opacity = 1.0;
        ClearTransformClocks(target);
        ClearTransientCache(target);
    }

    private static void OnEnableDialogEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        element.Loaded -= OnDialogSurfaceLoaded;
        element.Unloaded -= OnDialogSurfaceUnloaded;

        if (e.NewValue is true)
        {
            element.Loaded += OnDialogSurfaceLoaded;
            element.Unloaded += OnDialogSurfaceUnloaded;
        }
    }

    private static void OnDialogSurfaceLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target)
            return;

        int token = NextToken(target);
        var scale = EnsureScaleTransform(target);
        target.RenderTransformOrigin = new Point(0.5, 0.5);

        if (!IsAnimationEnabled)
        {
            ClearDialogEntranceVisuals(target, scale);
            return;
        }

        target.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        target.Opacity = 0.0;
        scale.ScaleX = DialogEntranceStartScale;
        scale.ScaleY = DialogEntranceStartScale;
        AttachTransientCache(target);

        var fade = CreateAnimation(0.0, 1.0, DialogEntranceDuration, DecelerateEase);
        var scaleX = CreateAnimation(DialogEntranceStartScale, 1.0, DialogEntranceDuration, EmphasizedDecelerateEase);
        var scaleY = CreateAnimation(DialogEntranceStartScale, 1.0, DialogEntranceDuration, EmphasizedDecelerateEase);

        fade.Completed += (_, _) =>
        {
            if (GetToken(target) != token)
                return;

            ClearDialogEntranceVisuals(target, scale);
        };

        target.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY, HandoffBehavior.SnapshotAndReplace);
    }

    private static void OnDialogSurfaceUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target)
            return;

        NextToken(target);
        ClearDialogEntranceVisuals(target, FindScaleTransform(target));
    }

    private static void ClearDialogEntranceVisuals(FrameworkElement target, ScaleTransform? scale)
    {
        target.BeginAnimation(UIElement.OpacityProperty, null);
        target.Opacity = 1.0;

        if (scale is not null)
            ClearScale(scale);

        ClearTransientCache(target);
    }

    private static IEasingFunction CreateFrozenEase(EasingFunctionBase ease)
    {
        ease.Freeze();
        return ease;
    }
}
