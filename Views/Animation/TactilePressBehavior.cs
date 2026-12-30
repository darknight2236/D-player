using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DPlayer.Views.Animation;

/// <summary>
/// 播控与动作按钮的轻弹性按压回弹行为（由 <see cref="FluentMotion.EnableTactilePressProperty"/> 委托挂载）：
/// 按下时 90ms 微缩至 PressScale，抬起 / 离焦 / 失活时 160ms BackEase 回弹至 1.0，并在停稳与卸载时卸除动画时钟。
/// </summary>
public static class TactilePressBehavior
{
    private const double MinPressScale = 0.70;
    private const double MaxPressScale = 1.0;

    private static readonly DependencyProperty PressTokenProperty =
        DependencyProperty.RegisterAttached(
            "PressToken",
            typeof(int),
            typeof(TactilePressBehavior),
            new PropertyMetadata(0));

    private static readonly DependencyProperty IsPressedVisualProperty =
        DependencyProperty.RegisterAttached(
            "IsPressedVisual",
            typeof(bool),
            typeof(TactilePressBehavior),
            new PropertyMetadata(false));

    internal static void OnEnableTactilePressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button)
            return;

        Detach(button);
        if (e.NewValue is true)
            Attach(button);
    }

    public static void Attach(ButtonBase button)
    {
        ArgumentNullException.ThrowIfNull(button);
        button.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        button.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
        button.MouseLeave += OnMouseLeave;
        button.LostMouseCapture += OnLostMouseCapture;
        button.IsEnabledChanged += OnIsEnabledChanged;
        button.Unloaded += OnUnloaded;
    }

    public static void Detach(ButtonBase button)
    {
        ArgumentNullException.ThrowIfNull(button);
        button.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        button.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
        button.MouseLeave -= OnMouseLeave;
        button.LostMouseCapture -= OnLostMouseCapture;
        button.IsEnabledChanged -= OnIsEnabledChanged;
        button.Unloaded -= OnUnloaded;

        ResetPressImmediate(button);
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ButtonBase button || !button.IsEnabled || !FluentMotion.IsAnimationEnabled)
            return;

        button.SetValue(IsPressedVisualProperty, true);
        NextPressToken(button);

        button.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = FluentMotion.EnsureScaleTransform(button);
        double targetScale = Math.Clamp(FluentMotion.GetPressScale(button), MinPressScale, MaxPressScale);

        var animX = FluentMotion.CreateAnimation(null, targetScale, FluentMotion.PressInDuration, FluentMotion.DecelerateEase);
        var animY = FluentMotion.CreateAnimation(null, targetScale, FluentMotion.PressInDuration, FluentMotion.DecelerateEase);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY, HandoffBehavior.SnapshotAndReplace);
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ButtonBase button)
            Release(button, animate: true);
    }

    private static void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is ButtonBase button)
            Release(button, animate: true);
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is ButtonBase button)
            Release(button, animate: true);
    }

    private static void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ButtonBase button && e.NewValue is false)
            Release(button, animate: true);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ButtonBase button)
            ResetPressImmediate(button);
    }

    private static void Release(ButtonBase button, bool animate)
    {
        if (!(bool)button.GetValue(IsPressedVisualProperty))
            return;

        button.SetValue(IsPressedVisualProperty, false);
        int token = NextPressToken(button);

        var scale = FluentMotion.FindScaleTransform(button);
        if (scale is null)
            return;

        if (!animate || !FluentMotion.IsAnimationEnabled || !button.IsLoaded)
        {
            ClearPressScaleClocks(scale);
            return;
        }

        var animX = FluentMotion.CreateAnimation(null, 1.0, FluentMotion.PressOutDuration, FluentMotion.TactileReleaseEase);
        var animY = FluentMotion.CreateAnimation(null, 1.0, FluentMotion.PressOutDuration, FluentMotion.TactileReleaseEase);
        animX.Completed += (_, _) =>
        {
            if (GetPressToken(button) != token)
                return;

            ClearPressScaleClocks(scale);
        };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY, HandoffBehavior.SnapshotAndReplace);
    }

    private static void ResetPressImmediate(ButtonBase button)
    {
        button.SetValue(IsPressedVisualProperty, false);
        NextPressToken(button);
        var scale = FluentMotion.FindScaleTransform(button);
        if (scale is not null)
            ClearPressScaleClocks(scale);
    }

    private static void ClearPressScaleClocks(ScaleTransform scale)
    {
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
    }

    private static int NextPressToken(UIElement element)
    {
        int next = GetPressToken(element) + 1;
        element.SetValue(PressTokenProperty, next);
        return next;
    }

    private static int GetPressToken(UIElement element)
        => (int)element.GetValue(PressTokenProperty);
}
