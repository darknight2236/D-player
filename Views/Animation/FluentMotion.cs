using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using DPlayer.Models;

namespace DPlayer.Views.Animation;

/// <summary>
/// Phase 49 统一高刷清晰文字合成动效原语层（纯叶子命名空间，零视图耦合）：
/// 1) 全局拦截 TextBlock/TextBox/Popup/ContextMenu 并在动画期挂载 LayoutUpdated 渲染前锁定，确保动态或异步生成的文本均为 TextHintingMode.Fixed；
/// 2) 面板与弹窗进场采用 CompositionTarget.Rendering + 物理设备像素对齐步进（零半像素劈裂笔画、零 Transform AnimationClock、零 PushOpacity 透明离屏层）。
/// </summary>
public static class FluentMotion
{
    public const int HighRefreshFrameRate = 120;
    public const double DefaultPressScale = 0.93;
    private const double DialogEntranceOffsetY = 6.0;

    private static readonly Dictionary<FrameworkElement, ActiveSlideSession> ActiveSlides = [];
    private static bool _isRenderingHooked;
    private static bool _isLockingLayout;

    static FluentMotion()
    {
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnTextElementLoaded));
        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnTextElementLoaded));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnPopupOwnerOpened));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler(OnPopupOwnerOpened));
    }

    public static bool? ForceAnimationOverride { get; set; }
    public static bool IsAnimationEnabled => ForceAnimationOverride ?? SystemParameters.ClientAreaAnimation;

    public static IEasingFunction DecelerateEase { get; } = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseOut });
    public static IEasingFunction EmphasizedDecelerateEase { get; } = CreateFrozenEase(new QuarticEase { EasingMode = EasingMode.EaseOut });
    public static IEasingFunction AccelerateEase { get; } = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseIn });
    public static IEasingFunction TactileReleaseEase { get; } = CreateFrozenEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 });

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
        DependencyProperty.RegisterAttached("EnableDialogEntrance", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, OnEnableDialogEntranceChanged));

    public static readonly DependencyProperty LockPopupTextProperty =
        DependencyProperty.RegisterAttached("LockPopupText", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, OnLockPopupTextChanged));

    public static readonly DependencyProperty EnableTactilePressProperty =
        DependencyProperty.RegisterAttached("EnableTactilePress", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, TactilePressBehavior.OnEnableTactilePressChanged));

    public static readonly DependencyProperty PressScaleProperty =
        DependencyProperty.RegisterAttached("PressScale", typeof(double), typeof(FluentMotion), new PropertyMetadata(DefaultPressScale));

    public static bool GetEnableDialogEntrance(DependencyObject element) { ArgumentNullException.ThrowIfNull(element); return (bool)element.GetValue(EnableDialogEntranceProperty); }
    public static void SetEnableDialogEntrance(DependencyObject element, bool value) { ArgumentNullException.ThrowIfNull(element); element.SetValue(EnableDialogEntranceProperty, value); }

    public static bool GetLockPopupText(DependencyObject element) { ArgumentNullException.ThrowIfNull(element); return (bool)element.GetValue(LockPopupTextProperty); }
    public static void SetLockPopupText(DependencyObject element, bool value) { ArgumentNullException.ThrowIfNull(element); element.SetValue(LockPopupTextProperty, value); }

    public static bool GetEnableTactilePress(DependencyObject element) { ArgumentNullException.ThrowIfNull(element); return (bool)element.GetValue(EnableTactilePressProperty); }
    public static void SetEnableTactilePress(DependencyObject element, bool value) { ArgumentNullException.ThrowIfNull(element); element.SetValue(EnableTactilePressProperty, value); }

    public static double GetPressScale(DependencyObject element) { ArgumentNullException.ThrowIfNull(element); return (double)element.GetValue(PressScaleProperty); }
    public static void SetPressScale(DependencyObject element, double value) { ArgumentNullException.ThrowIfNull(element); element.SetValue(PressScaleProperty, value); }

    public static DoubleAnimation CreateAnimation(double? from, double to, Duration duration, IEasingFunction? easing = null)
    {
        var animation = new DoubleAnimation { To = to, Duration = duration, EasingFunction = easing };
        if (from.HasValue) animation.From = from.Value;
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

    public static void LockCrispTextSubtree(DependencyObject? root)
    {
        if (root is null) return;
        TextOptions.SetTextHintingMode(root, TextHintingMode.Fixed);
        if (root is not Visual && root is not Visual3D) return;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
            LockCrispTextSubtree(VisualTreeHelper.GetChild(root, i));
    }

    public static void ClearTransientCache(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.CacheMode = null;
    }

    public static void PlayEntrance(FrameworkElement target, double offsetX, double offsetY, Duration? duration = null, double startOpacity = 1.0)
    {
        ArgumentNullException.ThrowIfNull(target);
        int token = NextToken(target);
        EnsureUnloadCleanupHooked(target);
        StopActiveSlide(target);
        ClearTransientCache(target);
        LockCrispTextSubtree(target);

        _ = startOpacity;
        target.BeginAnimation(UIElement.OpacityProperty, null);
        target.Opacity = 1.0;

        if (!IsAnimationEnabled || !target.IsLoaded || (Math.Abs(offsetX) <= 1e-4 && Math.Abs(offsetY) <= 1e-4))
        {
            ClearTransformClocks(target);
            return;
        }

        var translate = EnsureTranslateTransform(target);
        StartDevicePixelSlide(target, translate, offsetX, offsetY, duration ?? PageEntranceDuration, token, useQuartic: false);
    }

    private static void StartDevicePixelSlide(FrameworkElement target, TranslateTransform translate, double offsetX, double offsetY, Duration duration, int token, bool useQuartic)
    {
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);

        var dpi = VisualTreeHelper.GetDpi(target);
        translate.X = MotionTransitionPlanner.SnapSignedOffsetToDevicePixel(offsetX, dpi.DpiScaleX);
        translate.Y = MotionTransitionPlanner.SnapSignedOffsetToDevicePixel(offsetY, dpi.DpiScaleY);

        double durationMs = duration.HasTimeSpan ? Math.Max(16.0, duration.TimeSpan.TotalMilliseconds) : 155.0;
        var session = new ActiveSlideSession(target, translate, offsetX, offsetY, durationMs, token, useQuartic);
        target.LayoutUpdated += session.LayoutUpdatedHandler;
        ActiveSlides[target] = session;
        EnsureRenderingHook();
    }

    private static void StopActiveSlide(FrameworkElement target)
    {
        if (ActiveSlides.Remove(target, out var session))
            target.LayoutUpdated -= session.LayoutUpdatedHandler;

        if (ActiveSlides.Count == 0 && _isRenderingHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isRenderingHooked = false;
        }
    }

    private static void EnsureRenderingHook()
    {
        if (_isRenderingHooked || ActiveSlides.Count == 0) return;
        CompositionTarget.Rendering += OnCompositionRendering;
        _isRenderingHooked = true;
    }

    private static void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (ActiveSlides.Count == 0)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isRenderingHooked = false;
            return;
        }

        List<FrameworkElement>? finished = null;
        foreach (var (target, session) in ActiveSlides)
        {
            if (GetToken(target) != session.Token || !target.IsLoaded)
            {
                (finished ??= []).Add(target);
                continue;
            }

            double t = Math.Clamp(Stopwatch.GetElapsedTime(session.StartTimestamp).TotalMilliseconds / session.DurationMs, 0.0, 1.0);
            if (t >= 1.0)
            {
                ClearTranslate(session.Translate);
                (finished ??= []).Add(target);
                continue;
            }

            double eased = session.UseQuartic ? MotionTransitionPlanner.EvaluateQuarticOut(t) : 1.0 - Math.Pow(1.0 - t, 3.0);
            var dpi = VisualTreeHelper.GetDpi(target);
            session.Translate.X = MotionTransitionPlanner.SnapSignedOffsetToDevicePixel(session.StartX * (1.0 - eased), dpi.DpiScaleX);
            session.Translate.Y = MotionTransitionPlanner.SnapSignedOffsetToDevicePixel(session.StartY * (1.0 - eased), dpi.DpiScaleY);
        }

        if (finished is not null)
        {
            foreach (var item in finished) StopActiveSlide(item);
        }
    }

    internal static TranslateTransform EnsureTranslateTransform(UIElement element) => EnsureTransform(element, static () => new TranslateTransform());
    internal static ScaleTransform EnsureScaleTransform(UIElement element) => EnsureTransform(element, static () => new ScaleTransform(1.0, 1.0));
    internal static ScaleTransform? FindScaleTransform(UIElement element) => FindTransform<ScaleTransform>(element);

    private static T EnsureTransform<T>(UIElement element, Func<T> factory) where T : Transform
    {
        if (FindTransform<T>(element) is { } found) return found;
        var created = factory();
        if (element.RenderTransform is TransformGroup group && !group.IsFrozen) { group.Children.Add(created); return created; }
        if (element.RenderTransform is null || ReferenceEquals(element.RenderTransform, Transform.Identity)) { element.RenderTransform = created; return created; }

        var newGroup = new TransformGroup();
        newGroup.Children.Add(element.RenderTransform.IsFrozen ? element.RenderTransform.Clone() : element.RenderTransform);
        newGroup.Children.Add(created);
        element.RenderTransform = newGroup;
        return created;
    }

    private static T? FindTransform<T>(UIElement element) where T : Transform
    {
        if (element.RenderTransform is T direct && !direct.IsFrozen) return direct;
        if (element.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            foreach (var child in group.Children)
                if (child is T grouped && !grouped.IsFrozen) return grouped;
        }
        return null;
    }

    private static void ClearTransformClocks(UIElement element)
    {
        if (FindTransform<TranslateTransform>(element) is { } translate) ClearTranslate(translate);
        if (FindTransform<ScaleTransform>(element) is { } scale) ClearScale(scale);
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
        if ((bool)element.GetValue(HasUnloadCleanupProperty)) return;
        element.SetValue(HasUnloadCleanupProperty, true);
        element.Unloaded += OnEntranceElementUnloaded;
    }

    private static void OnEntranceElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target) return;
        NextToken(target);
        StopActiveSlide(target);
        target.BeginAnimation(UIElement.OpacityProperty, null);
        target.Opacity = 1.0;
        ClearTransformClocks(target);
        ClearTransientCache(target);
    }

    private static void OnTextElementLoaded(object sender, RoutedEventArgs e) { if (sender is DependencyObject element) LockCrispTextSubtree(element); }
    private static void OnPopupOwnerOpened(object sender, RoutedEventArgs e) { if (sender is DependencyObject owner) LockCrispTextSubtree(owner); }
    private static void OnPopupOpened(object? sender, EventArgs e) { if (sender is Popup { Child: { } child }) LockCrispTextSubtree(child); }

    private static void OnLockPopupTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Popup popup) return;
        popup.Opened -= OnPopupOpened;
        if (e.NewValue is true) popup.Opened += OnPopupOpened;
    }

    private static void OnEnableDialogEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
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
        if (sender is not FrameworkElement target) return;
        int token = NextToken(target);
        StopActiveSlide(target);
        var translate = EnsureTranslateTransform(target);
        ClearTransientCache(target);
        LockCrispTextSubtree(target);
        target.BeginAnimation(UIElement.OpacityProperty, null);
        target.Opacity = 1.0;

        if (!IsAnimationEnabled) { ClearDialogEntranceVisuals(target, translate); return; }
        StartDevicePixelSlide(target, translate, 0.0, DialogEntranceOffsetY, DialogEntranceDuration, token, useQuartic: true);
    }

    private static void OnDialogSurfaceUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target) return;
        NextToken(target);
        StopActiveSlide(target);
        ClearDialogEntranceVisuals(target, FindTransform<TranslateTransform>(target));
    }

    private static void ClearDialogEntranceVisuals(FrameworkElement target, TranslateTransform? translate)
    {
        target.BeginAnimation(UIElement.OpacityProperty, null);
        target.Opacity = 1.0;
        if (translate is not null) ClearTranslate(translate);
        ClearTransientCache(target);
    }

    private static IEasingFunction CreateFrozenEase(EasingFunctionBase ease) { ease.Freeze(); return ease; }

    private sealed class ActiveSlideSession
    {
        public ActiveSlideSession(FrameworkElement target, TranslateTransform translate, double startX, double startY, double durationMs, int token, bool useQuartic)
        {
            Translate = translate;
            StartX = startX;
            StartY = startY;
            DurationMs = durationMs;
            Token = token;
            UseQuartic = useQuartic;
            StartTimestamp = Stopwatch.GetTimestamp();
            LayoutUpdatedHandler = (_, _) =>
            {
                if (_isLockingLayout || !target.IsLoaded) return;
                try { _isLockingLayout = true; LockCrispTextSubtree(target); }
                finally { _isLockingLayout = false; }
            };
        }

        public TranslateTransform Translate { get; }
        public double StartX { get; }
        public double StartY { get; }
        public double DurationMs { get; }
        public int Token { get; }
        public bool UseQuartic { get; }
        public long StartTimestamp { get; }
        public EventHandler LayoutUpdatedHandler { get; }
    }
}
